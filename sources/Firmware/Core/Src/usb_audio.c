/*
 * usb_audio.c
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 07-04-2026
 *
 * Аудио-модуль для составного устройства CDC + UAC1
 * TinyUSB UAC1 IN-only
 */

#include "usb_audio.h"
#include "programm.h"
#include "usb_cdc.h"
#include "tusb.h"
#include "led_pcb.h"
#include "adc_dma.h"
#include <string.h>
#include "dsp.h"
#include "setup_process.h"
#include "dac_dma.h"

// Буфер изохронной передачи
static int16_t audio_buf[AUDIO_SAMPLE_COUNT] __attribute__((aligned(4)));
static const int16_t audio_silence[AUDIO_SAMPLE_COUNT] = {0};
bool audio_streaming = false;

//--------------------------------------------------------------------+
// Обработчики контрольных запросов
//--------------------------------------------------------------------+
bool tud_audio_get_req_entity_cb(uint8_t rhport, tusb_control_request_t const * p_request)
{
	(void)rhport;
	uint8_t entityID = TU_U16_HIGH(p_request->wIndex);
	uint8_t ctrlSel = TU_U16_HIGH(p_request->wValue);
	if (entityID != 0x03) return false;
	if (ctrlSel == AUDIO10_FU_CTRL_MUTE) { uint8_t mute = 0; return tud_control_xfer(rhport, p_request, &mute, 1); }
	if (ctrlSel == AUDIO10_FU_CTRL_VOLUME) { static const int16_t volume[2] = {0x0000, 0x8000}; return tud_control_xfer(rhport, p_request, (void*)volume, tu_min8(p_request->wLength, 2)); }
	return false;
}

bool tud_audio_set_req_entity_cb(uint8_t rhport, tusb_control_request_t const * p_request, uint8_t *pBuff)
{ (void)rhport; (void)p_request; (void)pBuff; return true; }

//--------------------------------------------------------------------+
// Обработчик установки интерфейса
//--------------------------------------------------------------------+
bool tud_audio_set_itf_cb(uint8_t rhport, tusb_control_request_t const * p_request)
{
	(void)rhport;
	uint8_t itf = TU_U16_LOW(p_request->wIndex);
	uint8_t alt = TU_U16_LOW(p_request->wValue);
	if (itf == 3)
	{
		if (alt == 1)
		{
			// Поток идет на хост
			audio_streaming = true;
		}
		else
		{
			// Поток не идет на хост
			audio_streaming = false;
			//if(usb_mounted) LED_ON();
		}
	}
	return true;
}

//--------------------------------------------------------------------+
// Callback передачи (ISR)
//--------------------------------------------------------------------+
bool tud_audio_tx_done_isr(uint8_t rhport, uint16_t n_bytes_sent, uint8_t func_id, uint8_t ep_in, uint8_t cur_alt_setting)
{
	(void)rhport; (void)n_bytes_sent; (void)func_id; (void)ep_in; (void)cur_alt_setting;

	// Выходим, если включили передачу
	if (OperatingMode == TX) return true;

	// Шаг 2: Чтение 48 пар I/Q (96 сэмплов int16) из кольцевого буфера
	if (AUDIO_Read(audio_buf, AUDIO_SAMPLE_COUNT) < AUDIO_SAMPLE_COUNT)
	{
		// Буфер пуст (underrun) — отправляем тишину для предотвращения щелчков
		tud_audio_write(audio_silence, sizeof(audio_silence));
		return true;
	}

	// Swap IQ UAC1: только для I/Q-потока в USB (как и написано в настройке).
	// Панорама и собственный демодулятор SDR эту галку не учитывают.
	if (SetupData.swapIQ_UAC1 && !SetupData.audioOutDemod)
	{
		for (uint32_t i = 0; i + 1 < AUDIO_SAMPLE_COUNT; i += 2)
		{
			int16_t t = audio_buf[i];
			audio_buf[i] = audio_buf[i + 1];
			audio_buf[i + 1] = t;
		}
	}

	// Инверсия I/Q в USB-аудио: приложение должно слышать те же боковые
	// полосы, что и собственный демодулятор SDR (он тоже инвертирован).
	for (uint32_t i = 1; i < AUDIO_SAMPLE_COUNT; i += 2)
	{
		int32_t qv = -(int32_t)audio_buf[i];
		if (qv > 32767) qv = 32767;
		else if (qv < -32768) qv = -32768;
		audio_buf[i] = (int16_t)qv;
	}

	// FreeTune: сдвиг частоты демодуляции (до деmod, после спектра)
	if (SetupData.audioOutDemod && freetune_enabled && freetune_offset_hz != 0)
		DSP_FreqShift_Process(audio_buf, AUDIO_SAMPLE_COUNT);

	// Шаг 3: Если режим "Demod" — демодулируем и пакуем моно → стерео
	if (SetupData.audioOutDemod)
	{
		static int16_t mono_buf[AUDIO_SAMPLE_COUNT / 2];
		uint8_t mode = BandsArray[BandIndex].bandMode;

		if (mode == CW)
			DSP_CW_Process(audio_buf, mono_buf, AUDIO_SAMPLE_COUNT);
		else if (mode == FM)
			DSP_FM_Process(audio_buf, mono_buf, AUDIO_SAMPLE_COUNT);
		else if (mode == AM)
			DSP_AM_Process(audio_buf, mono_buf, AUDIO_SAMPLE_COUNT);
		else
			DSP_SSB_Process(audio_buf, mono_buf, AUDIO_SAMPLE_COUNT, mode == USB);

		DSP_Notch_ProcessAudio(mono_buf, AUDIO_SAMPLE_COUNT / 2);
		DSP_AGC_Process(mono_buf, AUDIO_SAMPLE_COUNT / 2);

		// Моно → стерео (L = R = audio)
		for (uint32_t i = AUDIO_SAMPLE_COUNT / 2; i > 0; i--)
		{
			audio_buf[(i - 1) * 2]     = mono_buf[i - 1];
			audio_buf[(i - 1) * 2 + 1] = mono_buf[i - 1];
		}
	}

	// Шаг 4: Отправка данных в USB-стек
	// Передаём буфер в TinyUSB для передачи через UAC1 IN-эндпоинт
	tud_audio_write(audio_buf, sizeof(audio_buf));

	return true;
}
