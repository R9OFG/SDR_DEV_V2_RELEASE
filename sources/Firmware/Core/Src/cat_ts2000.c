/*
 * cat_ts2000.c
 *
 * Author: ENTHRU.NET
 *
 * Modified: 26-11-2026
 *
 * CAT-интерфейс по протоколу Kenwood TS-2000 + сервисный протокол SDR_DEV
 * на единственном USB CDC.
 *
 * Команды CAT (завершаются ';'):
 *   ID, PS, AI, FA, FB, MD, IF, RX, TX, FR, FT, AG, KS, VX
 *
 * Сервисные команды (завершаются ';'):
 *   @PING;
 *   @ID;  @VER;
 *   @STAT;
 *   @GET NAME;          например @GET AMP;
 *   @SET NAME VALUE;    например @SET AMP 1.025;
 *   Короткие формы: @AMP; / @AMP 1.025;
 *
 * Имена сервисных параметров:
 *   LO VFO FTOFF MODE AMP AMPC PH PHC DC AGC NOTCH SWAPIQ SWAPENC
 *   VOL XTAL DRV TIM8 TIM15 FREE FIFO PTT BAND
 *
 * Ответ — всегда одна строка, завершённая ';'.
 * Самопроизвольных сообщений нет, кроме периодической статистики FIFO,
 * включаемой явно командой "@SET FIFO 1;".
 */

#include "cat_ts2000.h"
#include "programm.h"
#include "encoder.h"
#include "dsp.h"
#include "si5351a.h"

// Версия прошивки, отдаётся в приложение по @VER
#define FW_VERSION "2.0.0 beta"
#include "setup_process.h"
#include "dac_dma.h"
#include "adc_dma.h"
#include "w25q64_ospi.h"

#include <stdio.h>
#include <string.h>
#include <stdlib.h>
#include <ctype.h>

//--------------------------------------------------------------------+
// Буфер приёма команды
//--------------------------------------------------------------------+
#define CAT_CMD_BUF_SIZE    96

// Очередь передачи: ответы не блокируют главный цикл
#define CAT_TX_BUF_SIZE     512

// Аренда CAT-PTT приложения: если команды не приходят дольше этого времени — RX
#define CAT_PTT_LEASE_MS    2000U

// Максимальное непрерывное время CAT-передачи (защита от зависшего клиента)
#define CAT_PTT_MAX_MS      300000U

static char     cat_cmd_buf[CAT_CMD_BUF_SIZE];
static uint8_t  cat_cmd_idx = 0;
static bool     cat_connected = false;

static bool     cat_ptt_active = false;      // TX запущен по CAT
static bool     cat_ptt_supervised = false;  // PTT приложения под надзором
static uint32_t cat_ptt_last_seen = 0;       // Время последней команды при надзоре
static uint32_t cat_ptt_start_ms = 0;        // Время начала CAT-передачи

static char     vfo_rx = '0';   // 0 = A, 1 = B
static char     vfo_tx = '0';   // 0 = A, 1 = B
static bool     cat_ai_enabled = false;  // AI1: авто-информация (принимаем, но не шлём)

// Split: TX на VFO B (FB), RX на VFO A (FA)
volatile bool   cat_split_enabled = false;

//--------------------------------------------------------------------+
// Очередь передачи (кольцевой буфер)
//--------------------------------------------------------------------+
static uint8_t  cat_tx_buf[CAT_TX_BUF_SIZE];
static uint16_t cat_tx_head  = 0;   // куда пишем
static uint16_t cat_tx_tail  = 0;   // откуда читаем
static uint16_t cat_tx_count = 0;   // сколько байт в очереди

//--------------------------------------------------------------------+
// Вспомогательные функции
//--------------------------------------------------------------------+

// Сброс очереди передачи
void cat_tx_reset(void)
{
	cat_tx_head  = 0;
	cat_tx_tail  = 0;
	cat_tx_count = 0;
}

// Постановка строки в очередь (кадр не разрывается)
void cat_write_str(const char *s)
{
	if (!s) return;

	uint16_t len = (uint16_t)strlen(s);
	if (len == 0) return;

	// Если кадр целиком не помещается — отбрасываем его
	if (len > (uint16_t)(CAT_TX_BUF_SIZE - cat_tx_count)) return;

	for (uint16_t i = 0; i < len; i++)
	{
		cat_tx_buf[cat_tx_head] = (uint8_t)s[i];
		if (++cat_tx_head >= CAT_TX_BUF_SIZE) cat_tx_head = 0;
	}

	cat_tx_count += len;
}

// Отправка накопленных данных в TinyUSB (без ожидания)
static void cat_tx_flush(void)
{
	while (cat_tx_count > 0)
	{
		uint32_t space = tud_cdc_n_write_available(CAT_CDC_ITF);
		if (space == 0) break;

		uint16_t chunk = (cat_tx_count < space) ? cat_tx_count : (uint16_t)space;

		// Кольцо может быть разрывным — пишем до его конца
		uint16_t linear = (uint16_t)(CAT_TX_BUF_SIZE - cat_tx_tail);
		if (linear > chunk) linear = chunk;

		uint32_t written = tud_cdc_n_write(CAT_CDC_ITF, &cat_tx_buf[cat_tx_tail], linear);
		if (written == 0) break;

		cat_tx_tail += (uint16_t)written;
		if (cat_tx_tail >= CAT_TX_BUF_SIZE) cat_tx_tail = 0;
		cat_tx_count -= (uint16_t)written;

		tud_cdc_n_write_flush(CAT_CDC_ITF);

		if (written < linear) break;	// FIFO заполнился
	}
}

static void cat_error(void)
{
	cat_write_str("?;");
}

static void svc_error(const char *reason)
{
	char resp[48];
	snprintf(resp, sizeof(resp), "@ERR %s;", reason);
	cat_write_str(resp);
}

// Эффективная частота RX: VFO + смещение FreeTune
static uint32_t svc_rx_freq(void)
{
	int32_t f = (int32_t)BandsArray[BandIndex].bandFreqVFORX;
	if (freetune_enabled) f += freetune_offset_hz;
	if (f < 0) f = 0;
	return (uint32_t)f;
}

// Установка абсолютной частоты RX с выходом из FreeTune
static bool svc_apply_rx_freq(uint32_t freq)
{
	if (freq < (uint32_t)FREQ_MIN || freq > (uint32_t)BAND_10_MAX) return false;

	if (freetune_enabled || freetune_offset_hz != 0)
	{
		freetune_enabled = false;
		freetune_offset_hz = 0;
		DSP_FreqShift_SetFreq(0);
		FTUNE_Label_Update();
	}

	BAND_Range_Change_Check((int32_t)freq);
	FREQ_OnDisplay(BandsArray[BandIndex].bandFreqVFORX);
	return true;
}

static const char* svc_mode_str(uint8_t mode)
{
	switch (mode)
	{
		case LSB: return "LSB";
		case USB: return "USB";
		case CW:  return "CW";
		case FM:  return "FM";
		case AM:  return "AM";
		default:  return "UNKNOWN";
	}
}

static int svc_mode_from_str(const char *s)
{
	char up[8];
	uint8_t i = 0;

	while (s[i] && i < sizeof(up) - 1)
	{
		up[i] = (char)toupper((unsigned char)s[i]);
		i++;
	}
	up[i] = '\0';

	if (strcmp(up, "LSB") == 0) return LSB;
	if (strcmp(up, "USB") == 0) return USB;
	if (strcmp(up, "CW")  == 0) return CW;
	if (strcmp(up, "FM")  == 0) return FM;
	if (strcmp(up, "AM")  == 0) return AM;
	return -1;
}

static bool svc_parse_bool(const char *s, bool *out)
{
	char up[8];
	uint8_t i = 0;

	while (s[i] && i < sizeof(up) - 1)
	{
		up[i] = (char)toupper((unsigned char)s[i]);
		i++;
	}
	up[i] = '\0';

	if (strcmp(up, "1") == 0 || strcmp(up, "ON") == 0 || strcmp(up, "TRUE") == 0)
	{
		*out = true;
		return true;
	}
	if (strcmp(up, "0") == 0 || strcmp(up, "OFF") == 0 || strcmp(up, "FALSE") == 0)
	{
		*out = false;
		return true;
	}
	return false;
}

static void svc_set_mode(uint8_t mode)
{
	if (mode > AM) return;

	BandsArray[BandIndex].bandMode = mode;
	BAND_StoreMode(mode);
	if (mode == CW) DSP_CW_SetPitchSign((uint8_t)BandIndex);
	MODE_OnDisplay((MODE)mode);
	USER_MarkActivity();
}

// Переключение на диапазон по номеру: 1..10 (160,80,60,40,30,20,17,15,12,10 м).
// Частота и мода берутся из сохранённых настроек диапазона (флеш).
static bool svc_set_band(uint32_t n)
{
	if (n < 1 || n > 10) return false;

	BANDS band = (BANDS)(n - 1);

	// Сохраняем частоту/моду диапазона, с которого уходим
	USER_SaveCurrentBandToFlash();

	// Важно: даже если BandIndex уже совпадает (например, слушали
	// вещательный диапазон внутри этой же «корзины»), всё равно
	// восстанавливаем любительские частоту/моду из памяти.
	BandIndex = band;

	// Восстанавливаем сохранённые любительские частоту и моду
	BAND_ApplyMemory(BandIndex);

	// При смене диапазона сбрасываем FreeTune
	if (freetune_enabled)
	{
		freetune_offset_hz = 0;
		DSP_FreqShift_SetFreq(0);
	}

	// Восстанавливаем моду и коррекции диапазона
	MODE_OnDisplay(BandsArray[BandIndex].bandMode);
	BAND_ApplyCorrections();

	if (BandsArray[BandIndex].bandMode == CW)
		DSP_CW_SetPitchSign((uint8_t)BandIndex);

	oldBbandMode = BandsArray[BandIndex].bandMode;
	oldBandFreqVFOTX = BandsArray[BandIndex].bandFreqVFOTX;

	// Перестройка на сохранённую частоту (с mute синтезатора)
	BAND_Range_Change_Check((int32_t)BandsArray[BandIndex].bandFreqVFORX);
	FREQ_OnDisplay(BandsArray[BandIndex].bandFreqVFORX);
	FTUNE_Label_Update();

	BAND_SaveAllToFlash();
	USER_SaveCurrentBandToFlash();
	return true;
}

static bool svc_set_drv(uint32_t value)
{
	uint8_t index;

	switch (value)
	{
		case SI_DRV_2MA: index = 0; break;
		case SI_DRV_4MA: index = 1; break;
		case SI_DRV_6MA: index = 2; break;
		case SI_DRV_8MA: index = 3; break;
		default: return false;
	}

	SetupData.siCLKDrv = (uint32_t)value;
	currentSiDrvIdx = (int8_t)index;

	if (flagSI5351A)
	{
		SI5351A_SetDrvClk(SI_CLK0_CTRL, (uint8_t)value);
		SI5351A_SetDrvClk(SI_CLK1_CTRL, (uint8_t)value);
	}

	SETUP_WriteParam(PARAM_2, SetupData.siCLKDrv);
	return true;
}

static bool svc_set_amp(float value)
{
	if (value < 0.5f || value > 1.5f) return false;

	iq_amp_bal_coeff = value;

	uint32_t scaled = (uint32_t)(value * 1000.0f + 0.5f);
	BandsArray[BandIndex].ampCoeff = scaled;
	WL_WriteParam(BAND_GetKey_AmpCoeff(BandIndex), scaled);
	return true;
}

static bool svc_set_phase(float value)
{
	if (value < -10.0f || value > 10.0f) return false;

	iq_phase_corr_deg = value;

	uint32_t scaled = (uint32_t)(value * 10000.0f + 100000.0f + 0.5f);
	BandsArray[BandIndex].phaseCoeff = scaled;
	WL_WriteParam(BAND_GetKey_PhaseCoeff(BandIndex), scaled);
	return true;
}

static bool svc_set_xtal(uint32_t value)
{
	if (value < (uint32_t)FREQ_MIN || value > (uint32_t)BAND_10_MAX) return false;

	SetupData.freqSiXtall = value;
	SETUP_WriteParam(PARAM_1, value);

	// Режим калибровки: перестраиваемся на частоту эталонного сигнала
	BAND_Range_Change_Check((int32_t)RX_FREQ_TUNE);
	return true;
}

static void svc_set_free(bool on)
{
	freetune_enabled = on;

	if (!on)
	{
		freetune_offset_hz = 0;
		DSP_FreqShift_SetFreq(0);
		FREQ_OnDisplay(BandsArray[BandIndex].bandFreqVFORX);
	}

	FTUNE_Label_Update();

	// Сохраняем состояние FTUN во флеш
	SETUP_WriteParam(PARAM_13, freetune_enabled ? 1u : 0u);

	USER_MarkActivity();
}

static void svc_set_ptt(bool on)
{
	if (on)
	{
		OperatingMode = TX;
		TX_ON();
		cat_ptt_active = true;
		cat_ptt_start_ms = HAL_GetTick();
	}
	else
	{
		OperatingMode = RX;
		TX_OFF();
		cat_ptt_active = false;
		cat_ptt_supervised = false;
		cat_ptt_start_ms = 0;
	}
}

// Принудительное снятие CAT-PTT (USB unmount/suspend, таймаут надзора)
void cat_ptt_force_rx(void)
{
	if (!cat_ptt_active && !cat_ptt_supervised) return;

	OperatingMode = RX;
	TX_OFF();
	cat_ptt_active = false;
	cat_ptt_supervised = false;
	cat_ptt_start_ms = 0;
}

//--------------------------------------------------------------------+
// Форматирование чисел с фиксированной точкой (без float printf)
//--------------------------------------------------------------------+

// Округление float до целого со знаком
static int32_t round_scaled(float v, float mul)
{
	return (int32_t)(v * mul + ((v >= 0.0f) ? 0.5f : -0.5f));
}

// scaled=1025, dec=3 -> "1.025";  scaled=-3500, dec=4 -> "-0.3500"
static void fmt_fixed(char *dst, int32_t scaled, uint8_t dec)
{
	char *p = dst;

	if (scaled < 0)
	{
		*p++ = '-';
		scaled = -scaled;
	}

	uint32_t div = 1;
	for (uint8_t i = 0; i < dec; i++) div *= 10U;

	uint32_t ip = (uint32_t)scaled / div;
	uint32_t fp = (uint32_t)scaled % div;

	if (dec)
		p += sprintf(p, "%lu.%0*lu", (unsigned long)ip, (int)dec, (unsigned long)fp);
	else
		p += sprintf(p, "%lu", (unsigned long)ip);

	*p = '\0';
}

//--------------------------------------------------------------------+
// Сервисный GET
//--------------------------------------------------------------------+
static void svc_stat(char *resp, size_t n)
{
	char amp_s[12];
	char ph_s[14];

	fmt_fixed(amp_s, round_scaled(iq_amp_bal_coeff, 1000.0f), 3);
	fmt_fixed(ph_s,  round_scaled(iq_phase_corr_deg, 10000.0f), 4);

	snprintf(resp, n,
		"@STAT LO=%lu VFO=%lu FTOFF=%ld BAND=%d MODE=%s AUDIO=%u "
		"AMP=%s AMPC=%u PH=%s PHC=%u DC=%u AGC=%u NOTCH=%u "
		"SWAPIQ=%u SWAPENC=%u VOL=%d XTAL=%lu DRV=%u "
		"TIM8=%u TIM15=%u FT=%u TX=%u;",
		(unsigned long)svc_rx_freq(),
		(unsigned long)BandsArray[BandIndex].bandFreqVFORX,
		(long)(freetune_enabled ? freetune_offset_hz : 0),
		(int)BandIndex + 1,
		svc_mode_str(BandsArray[BandIndex].bandMode),
		(unsigned)SetupData.audioOutDemod,
		amp_s,
		(unsigned)SetupData.AMP_Corr,
		ph_s,
		(unsigned)SetupData.PH_Corr,
		(unsigned)SetupData.DC_Corr,
		(unsigned)SetupData.AGC,
		(unsigned)dsp_notch_enabled,
		(unsigned)SetupData.swapIQ_UAC1,
		(unsigned)SetupData.swapRotate_ENC,
		(int)dac_volume,
		(unsigned long)SetupData.freqSiXtall,
		(unsigned)SetupData.siCLKDrv,
		(unsigned)flagTIM8PWMActive,
		(unsigned)tim15_pwm_active,
		(unsigned)freetune_enabled,
		(unsigned)(OperatingMode == TX));
}

static void svc_get(const char *name)
{
	char resp[320];

	if (strcmp(name, "STAT") == 0)
	{
		svc_stat(resp, sizeof(resp));
		cat_write_str(resp);
		return;
	}
	if (strcmp(name, "PING") == 0) { cat_write_str("@PONG;"); return; }
	if (strcmp(name, "ID") == 0)   { cat_write_str("@ID SDR_DEV;"); return; }
	if (strcmp(name, "VER") == 0)  { cat_write_str("@VER " FW_VERSION ";"); return; }

	if (strcmp(name, "LO") == 0)
		snprintf(resp, sizeof(resp), "@LO %lu;", (unsigned long)svc_rx_freq());
	else if (strcmp(name, "VFO") == 0)
		snprintf(resp, sizeof(resp), "@VFO %lu;", (unsigned long)BandsArray[BandIndex].bandFreqVFORX);
	else if (strcmp(name, "FTOFF") == 0)
		snprintf(resp, sizeof(resp), "@FTOFF %ld;", (long)(freetune_enabled ? freetune_offset_hz : 0));
	else if (strcmp(name, "BAND") == 0)
		snprintf(resp, sizeof(resp), "@BAND %d;", (int)BandIndex + 1);
	else if (strcmp(name, "MODE") == 0)
		snprintf(resp, sizeof(resp), "@MODE %s;", svc_mode_str(BandsArray[BandIndex].bandMode));
	else if (strcmp(name, "AUDIO") == 0)
		snprintf(resp, sizeof(resp), "@AUDIO %u;", (unsigned)SetupData.audioOutDemod);
	else if (strcmp(name, "AMP") == 0)
	{
		char s[12];
		fmt_fixed(s, round_scaled(iq_amp_bal_coeff, 1000.0f), 3);
		snprintf(resp, sizeof(resp), "@AMP %s;", s);
	}
	else if (strcmp(name, "AMPC") == 0)
		snprintf(resp, sizeof(resp), "@AMPC %u;", (unsigned)SetupData.AMP_Corr);
	else if (strcmp(name, "PH") == 0)
	{
		char s[14];
		fmt_fixed(s, round_scaled(iq_phase_corr_deg, 10000.0f), 4);
		snprintf(resp, sizeof(resp), "@PH %s;", s);
	}
	else if (strcmp(name, "PHC") == 0)
		snprintf(resp, sizeof(resp), "@PHC %u;", (unsigned)SetupData.PH_Corr);
	else if (strcmp(name, "DC") == 0)
		snprintf(resp, sizeof(resp), "@DC %u;", (unsigned)SetupData.DC_Corr);
	else if (strcmp(name, "AGC") == 0)
		snprintf(resp, sizeof(resp), "@AGC %u;", (unsigned)SetupData.AGC);
	else if (strcmp(name, "NOTCH") == 0)
		snprintf(resp, sizeof(resp), "@NOTCH %u;", (unsigned)dsp_notch_enabled);
	else if (strcmp(name, "SWAPIQ") == 0)
		snprintf(resp, sizeof(resp), "@SWAPIQ %u;", (unsigned)SetupData.swapIQ_UAC1);
	else if (strcmp(name, "SWAPENC") == 0)
		snprintf(resp, sizeof(resp), "@SWAPENC %u;", (unsigned)SetupData.swapRotate_ENC);
	else if (strcmp(name, "VOL") == 0)
		snprintf(resp, sizeof(resp), "@VOL %d;", (int)dac_volume);
	else if (strcmp(name, "XTAL") == 0)
		snprintf(resp, sizeof(resp), "@XTAL %lu;", (unsigned long)SetupData.freqSiXtall);
	else if (strcmp(name, "DRV") == 0)
		snprintf(resp, sizeof(resp), "@DRV %u;", (unsigned)SetupData.siCLKDrv);
	else if (strcmp(name, "TIM8") == 0)
		snprintf(resp, sizeof(resp), "@TIM8 %u;", (unsigned)flagTIM8PWMActive);
	else if (strcmp(name, "TIM15") == 0)
		snprintf(resp, sizeof(resp), "@TIM15 %u;", (unsigned)tim15_pwm_active);
	else if (strcmp(name, "FT") == 0 || strcmp(name, "FREE") == 0)
		snprintf(resp, sizeof(resp), "@FT %u;", (unsigned)freetune_enabled);
	else if (strcmp(name, "TX") == 0 || strcmp(name, "PTT") == 0)
		snprintf(resp, sizeof(resp), "@TX %u;", (unsigned)(OperatingMode == TX));
	else if (strcmp(name, "FIFO") == 0)
	{
		ADC_DMA_PrintStats();
		return;
	}
	else
	{
		svc_error("UNKNOWN");
		return;
	}

	cat_write_str(resp);
}

//--------------------------------------------------------------------+
// Сервисный SET
//--------------------------------------------------------------------+
static void svc_set(const char *name, const char *value)
{
	char *end = NULL;
	bool on = false;

	if (!value)
	{
		svc_error("VALUE");
		return;
	}

	if (strcmp(name, "BAND") == 0)
	{
		uint32_t n = (uint32_t)strtoul(value, &end, 10);
		if (end == value || !svc_set_band(n)) { svc_error("VALUE"); return; }
	}
	else if (strcmp(name, "TIM8") == 0)
	{
		if (!svc_parse_bool(value, &on)) { svc_error("VALUE"); return; }
		flagTIM8PWMActive = on;
		TIM8_Start();
	}
	else if (strcmp(name, "TIM15") == 0)
	{
		if (!svc_parse_bool(value, &on)) { svc_error("VALUE"); return; }
		tim15_pwm_active = on;
		TIM15_Start();
	}
	else if (strcmp(name, "DC") == 0)
	{
		if (!svc_parse_bool(value, &on)) { svc_error("VALUE"); return; }
		SetupData.DC_Corr = on ? 1u : 0u;
		SETUP_WriteParam(PARAM_5, SetupData.DC_Corr);
	}
	else if (strcmp(name, "AMPC") == 0)
	{
		if (!svc_parse_bool(value, &on)) { svc_error("VALUE"); return; }
		SetupData.AMP_Corr = on ? 1u : 0u;
		SETUP_WriteParam(PARAM_6, SetupData.AMP_Corr);
	}
	else if (strcmp(name, "PHC") == 0)
	{
		if (!svc_parse_bool(value, &on)) { svc_error("VALUE"); return; }
		SetupData.PH_Corr = on ? 1u : 0u;
		SETUP_WriteParam(PARAM_7, SetupData.PH_Corr);
	}
	else if (strcmp(name, "AGC") == 0)
	{
		if (!svc_parse_bool(value, &on)) { svc_error("VALUE"); return; }
		SetupData.AGC = on ? 1u : 0u;
		SETUP_WriteParam(PARAM_8, SetupData.AGC);
		AGC_Label_Update();
	}
	else if (strcmp(name, "NOTCH") == 0)
	{
		if (!svc_parse_bool(value, &on)) { svc_error("VALUE"); return; }
		dsp_notch_enabled = on;
		SETUP_WriteParam(PARAM_14, dsp_notch_enabled ? 1u : 0u);
		NOTCH_Label_Update();
	}
	else if (strcmp(name, "SWAPIQ") == 0)
	{
		if (!svc_parse_bool(value, &on)) { svc_error("VALUE"); return; }
		SetupData.swapIQ_UAC1 = on ? 1u : 0u;
		SETUP_WriteParam(PARAM_3, SetupData.swapIQ_UAC1);
	}
	else if (strcmp(name, "SWAPENC") == 0)
	{
		if (!svc_parse_bool(value, &on)) { svc_error("VALUE"); return; }
		SetupData.swapRotate_ENC = on ? 1u : 0u;
		SETUP_WriteParam(PARAM_4, SetupData.swapRotate_ENC);
	}
	else if (strcmp(name, "FREE") == 0 || strcmp(name, "FT") == 0)
	{
		if (!svc_parse_bool(value, &on)) { svc_error("VALUE"); return; }
		svc_set_free(on);
	}
	else if (strcmp(name, "AUDIO") == 0)
	{
		// Выход USB-аудио: 0 = I/Q, 1 = Demod. Сохраняем в настройках.
		if (!svc_parse_bool(value, &on)) { svc_error("VALUE"); return; }
		SetupData.audioOutDemod = on ? 1u : 0u;
		SETUP_WriteParam(PARAM_12, SetupData.audioOutDemod);
		spectrum_area_dirty = true;
	}
	else if (strcmp(name, "FTOFF") == 0)
	{
		// Смещение точки демодуляции внутри полосы (FreeTune), Гц.
		// Используется приложением: дисплей SDR показывает VFO + смещение.
		long v = strtol(value, &end, 10);
		if (end == value || v < -(long)FREETUNE_EDGE_HZ || v > (long)FREETUNE_EDGE_HZ)
		{
			svc_error("VALUE");
			return;
		}

		if (v != 0) freetune_enabled = true;
		freetune_offset_hz = (int32_t)v;
		DSP_FreqShift_SetFreq((int32_t)v);

		int32_t disp = (int32_t)BandsArray[BandIndex].bandFreqVFORX + (int32_t)v;
		if (disp < 0) disp = 0;
		FREQ_OnDisplay((uint32_t)disp);
		FTUNE_Label_Update();
	}
	else if (strcmp(name, "FIFO") == 0)
	{
		if (!svc_parse_bool(value, &on)) { svc_error("VALUE"); return; }
		flagShowFifoStat = on;
	}
	else if (strcmp(name, "PTT") == 0)
	{
		if (!svc_parse_bool(value, &on)) { svc_error("VALUE"); return; }
		svc_set_ptt(on);
		if (on)
		{
			// PTT приложения: продлевается любой следующей командой (@STAT)
			cat_ptt_supervised = true;
			cat_ptt_last_seen = HAL_GetTick();
		}
	}
	else if (strcmp(name, "TX") == 0)
	{
		if (!svc_parse_bool(value, &on)) { svc_error("VALUE"); return; }
		svc_set_ptt(on);
	}
	else if (strcmp(name, "AMP") == 0)
	{
		float v = strtof(value, &end);
		if (end == value || !svc_set_amp(v)) { svc_error("VALUE"); return; }
	}
	else if (strcmp(name, "PH") == 0)
	{
		float v = strtof(value, &end);
		if (end == value || !svc_set_phase(v)) { svc_error("VALUE"); return; }
	}
	else if (strcmp(name, "VOL") == 0)
	{
		unsigned long v = strtoul(value, &end, 10);
		if (end == value || v > DAC_VOLUME_MAX) { svc_error("VALUE"); return; }
		dac_volume = (int8_t)v;
		VOL_Label_Update();
		SETUP_WriteParam(PARAM_23, (uint32_t)v);
	}
	else if (strcmp(name, "LO") == 0)
	{
		unsigned long v = strtoul(value, &end, 10);
		if (end == value || !svc_apply_rx_freq((uint32_t)v)) { svc_error("VALUE"); return; }
	}
	else if (strcmp(name, "XTAL") == 0)
	{
		unsigned long v = strtoul(value, &end, 10);
		if (end == value || !svc_set_xtal((uint32_t)v)) { svc_error("VALUE"); return; }
	}
	else if (strcmp(name, "DRV") == 0)
	{
		unsigned long v = strtoul(value, &end, 0);
		if (end == value || !svc_set_drv((uint32_t)v)) { svc_error("VALUE"); return; }
	}
	else if (strcmp(name, "MODE") == 0)
	{
		int mode = svc_mode_from_str(value);
		if (mode < 0) { svc_error("VALUE"); return; }
		svc_set_mode((uint8_t)mode);
	}
	else
	{
		svc_error("UNKNOWN");
		return;
	}

	// Ответ — актуальное значение параметра
	svc_get(name);
}

//--------------------------------------------------------------------+
// Диспетчер сервисных команд
//--------------------------------------------------------------------+
static void svc_process(const char *cmd)
{
	char name[16];
	char sub[16];
	const char *p = cmd;
	uint8_t i = 0;

	while (*p && *p != ' ' && i < sizeof(name) - 1)
	{
		name[i++] = (char)toupper((unsigned char)*p++);
	}
	name[i] = '\0';

	while (*p == ' ') p++;
	const char *value = (*p) ? p : NULL;

	if (strcmp(name, "GET") == 0)
	{
		if (!value) { svc_error("NAME"); return; }

		i = 0;
		while (*value && *value != ' ' && i < sizeof(sub) - 1)
		{
			sub[i++] = (char)toupper((unsigned char)*value++);
		}
		sub[i] = '\0';

		svc_get(sub);
		return;
	}

	if (strcmp(name, "SET") == 0)
	{
		if (!value) { svc_error("NAME"); return; }

		i = 0;
		while (*value && *value != ' ' && i < sizeof(sub) - 1)
		{
			sub[i++] = (char)toupper((unsigned char)*value++);
		}
		sub[i] = '\0';

		while (*value == ' ') value++;
		svc_set(sub, (*value) ? value : NULL);
		return;
	}

	// Короткие формы: @AMP;  @AMP 1.025;
	if (value) svc_set(name, value);
	else       svc_get(name);
}

//--------------------------------------------------------------------+
// CAT-команды Kenwood
//--------------------------------------------------------------------+
static char mode_to_cat(uint8_t mode)
{
	switch (mode)
	{
		case LSB: return '1';
		case USB: return '2';
		case CW:  return '3';
		case FM:  return '4';
		case AM:  return '5';
		default:  return '1';
	}
}

static int cat_to_mode(char c)
{
	switch (c)
	{
		case '1': return LSB;
		case '2': return USB;
		case '3': return CW;   // CW-U
		case '7': return CW;   // CW-R -> CW
		case '4': return FM;
		case '5': return AM;
		case '6': return LSB;  // FSK -> LSB
		default:  return -1;
	}
}

static void cat_process(const char *cmd)
{
	char resp[96];
	uint32_t freq;

	// Любая команда от приложения подтверждает аренду PTT
	if (cat_ptt_supervised) cat_ptt_last_seen = HAL_GetTick();

	// Сервисный протокол
	if (cmd[0] == '@')
	{
		svc_process(cmd + 1);
		return;
	}

	// --- FA: VFO A (RX) ---
	if (strncmp(cmd, "FA", 2) == 0)
	{
		if (cmd[2] == '\0')
		{
			snprintf(resp, sizeof(resp), "FA%011lu;", (unsigned long)svc_rx_freq());
			cat_write_str(resp);
		}
		else
		{
			freq = (uint32_t)strtoul(cmd + 2, NULL, 10);
			if (!svc_apply_rx_freq(freq)) cat_error();
		}
		return;
	}

	// --- FB: VFO B (TX) ---
	if (strncmp(cmd, "FB", 2) == 0)
	{
		if (cmd[2] == '\0')
		{
			snprintf(resp, sizeof(resp), "FB%011lu;", (unsigned long)BandsArray[BandIndex].bandFreqVFOTX);
			cat_write_str(resp);
		}
		else
		{
			freq = (uint32_t)strtoul(cmd + 2, NULL, 10);
			if (freq >= (uint32_t)FREQ_MIN && freq <= (uint32_t)BAND_10_MAX)
			{
				BandsArray[BandIndex].bandFreqVFOTX = freq;
				USER_MarkActivity();
			}
			else
			{
				cat_error();
			}
		}
		return;
	}

	// --- ID ---
	if (strcmp(cmd, "ID") == 0)
	{
		cat_write_str("ID019;");
		return;
	}

	// --- PS ---
	if (strncmp(cmd, "PS", 2) == 0)
	{
		if (cmd[2] == '\0') cat_write_str("PS1;");
		return;
	}

	// --- AI: авто-информация (принимаем AI0/AI1, отдаём состояние) ---
	if (strncmp(cmd, "AI", 2) == 0)
	{
		if (cmd[2] == '\0')
			cat_write_str(cat_ai_enabled ? "AI1;" : "AI0;");
		else if (cmd[2] == '0' || cmd[2] == '1')
			cat_ai_enabled = (cmd[2] == '1');
		return;
	}

	// --- MD ---
	if (strncmp(cmd, "MD", 2) == 0)
	{
		if (cmd[2] == '\0')
		{
			snprintf(resp, sizeof(resp), "MD%c;", mode_to_cat(BandsArray[BandIndex].bandMode));
			cat_write_str(resp);
		}
		else
		{
			int new_mode = cat_to_mode(cmd[2]);
			if (new_mode >= 0) svc_set_mode((uint8_t)new_mode);
			else cat_error();
		}
		return;
	}

	// --- IF ---
	if (strcmp(cmd, "IF") == 0)
	{
		freq = (vfo_rx == '0')
			? svc_rx_freq()
			: BandsArray[BandIndex].bandFreqVFOTX;

		char tx_ch   = (OperatingMode == TX) ? '1' : '0';
		char mode_ch = mode_to_cat(BandsArray[BandIndex].bandMode);
		char split_ch = cat_split_enabled ? '1' : '0';

		snprintf(resp, sizeof(resp),
				 "IF%011lu"
				 "0000"
				 "+00000"
				 "0"
				 "0"
				 "000"
				 "%c"
				 "%c"
				 "0"
				 "0"
				 "%c"
				 "0"
				 "00"
				 "0"
				 ";",
				 (unsigned long)freq,
				 tx_ch,
				 mode_ch,
				 split_ch);

		cat_write_str(resp);
		return;
	}

	// --- SP: split (TX на VFO B) ---
	if (strncmp(cmd, "SP", 2) == 0)
	{
		if (cmd[2] == '\0')
		{
			snprintf(resp, sizeof(resp), "SP%c;", cat_split_enabled ? '1' : '0');
			cat_write_str(resp);
		}
		else if (cmd[2] == '0' || cmd[2] == '1')
		{
			cat_split_enabled = (cmd[2] == '1');
		}
		return;
	}

	// --- SM: S-метр (SM0; -> SM0xxxx;) ---
	// current_s_level: 0…15 (S0…S9+60), масштабируем в 0…240
	if (strncmp(cmd, "SM", 2) == 0)
	{
		if (cmd[2] == '\0' || (cmd[2] == '0' && cmd[3] == '\0'))
		{
			uint16_t level = (uint16_t)current_s_level * 16U;
			if (level > 255U) level = 255U;
			snprintf(resp, sizeof(resp), "SM0%04u;", (unsigned)level);
			cat_write_str(resp);
		}
		return;
	}

	// --- KS ---
	if (strcmp(cmd, "KS") == 0)
	{
		cat_write_str("KS000;");
		return;
	}

	// --- RX / TX (PTT) ---
	if (strcmp(cmd, "RX") == 0)
	{
		svc_set_ptt(false);
		return;
	}

	if (strcmp(cmd, "TX") == 0)
	{
		svc_set_ptt(true);
		return;
	}

	// --- FR: выбор VFO приёма ---
	if (strncmp(cmd, "FR", 2) == 0)
	{
		if (cmd[2] == '\0')
		{
			snprintf(resp, sizeof(resp), "FR%c;", vfo_rx);
			cat_write_str(resp);
		}
		else if (cmd[2] == '0' || cmd[2] == '1')
		{
			vfo_rx = cmd[2];
		}
		return;
	}

	// --- FT: выбор VFO передачи ---
	if (strncmp(cmd, "FT", 2) == 0)
	{
		if (cmd[2] == '\0')
		{
			snprintf(resp, sizeof(resp), "FT%c;", vfo_tx);
			cat_write_str(resp);
		}
		else if (cmd[2] == '0' || cmd[2] == '1')
		{
			vfo_tx = cmd[2];
		}
		return;
	}

	// --- AG ---
	if (strncmp(cmd, "AG", 2) == 0)
	{
		if (cmd[2] == '\0' || (cmd[2] == '0' && cmd[3] == '\0'))
			cat_write_str("AG0000;");
		return;
	}

	// --- VX ---
	if (strncmp(cmd, "VX", 2) == 0)
	{
		if (cmd[2] == '\0') cat_write_str("VX0;");
		return;
	}

	// --- PC: мощность TX (заглушка, 0 Вт) ---
	if (strncmp(cmd, "PC", 2) == 0)
	{
		if (cmd[2] == '\0') cat_write_str("PC000;");
		return;
	}

	// --- GT: AGC (заглушка: 002 = slow) ---
	if (strncmp(cmd, "GT", 2) == 0)
	{
		if (cmd[2] == '\0') cat_write_str("GT002;");
		return;
	}

	// --- RA: аттенюатор (заглушка: 00 = выключен) ---
	if (strncmp(cmd, "RA", 2) == 0)
	{
		if (cmd[2] == '\0') cat_write_str("RA00;");
		return;
	}

	// --- неизвестная команда ---
	cat_error();
}

//--------------------------------------------------------------------+
// Публичный интерфейс
//--------------------------------------------------------------------+
void cat_ts2000_init(void)
{
	cat_cmd_idx = 0;
	cat_connected = false;
	cat_ptt_active = false;
	cat_ptt_supervised = false;
	cat_ptt_last_seen = 0;
	cat_ptt_start_ms = 0;
	vfo_rx = '0';
	vfo_tx = '0';
	cat_split_enabled = false;
	cat_tx_reset();
	memset(cat_cmd_buf, 0, sizeof(cat_cmd_buf));
}

void cat_ts2000_task(void)
{
	bool connected = tud_cdc_n_connected(CAT_CDC_ITF);

	if (connected != cat_connected)
	{
		cat_connected = connected;
		cat_cmd_idx = 0;
	}

	// Читаем байты независимо от DTR: некоторые CAT-клиенты его не поднимают
	while (tud_cdc_n_available(CAT_CDC_ITF))
	{
		char ch = (char)tud_cdc_n_read_char(CAT_CDC_ITF);

		if (ch == ';')
		{
			if (cat_cmd_idx > 0)
			{
				cat_cmd_buf[cat_cmd_idx] = '\0';
				cat_process(cat_cmd_buf);
			}
			cat_cmd_idx = 0;
		}
		else if (ch >= 32 && ch <= 126)
		{
			if (cat_cmd_idx < CAT_CMD_BUF_SIZE - 1)
				cat_cmd_buf[cat_cmd_idx++] = ch;
			else
				cat_cmd_idx = 0;	// переполнение — сброс
		}
		// CR/LF и управляющие символы игнорируем
	}

	// Надзор за PTT приложения: нет команд дольше CAT_PTT_LEASE_MS — принудительный RX
	if (cat_ptt_supervised && (HAL_GetTick() - cat_ptt_last_seen > CAT_PTT_LEASE_MS))
	{
		cat_ptt_force_rx();
	}

	// Жёсткий предел непрерывной CAT-передачи (защита от зависшего внешнего клиента)
	if (cat_ptt_active && (HAL_GetTick() - cat_ptt_start_ms > CAT_PTT_MAX_MS))
	{
		cat_ptt_force_rx();
	}

	// Отправляем накопленные ответы (неблокирующе)
	cat_tx_flush();
}
