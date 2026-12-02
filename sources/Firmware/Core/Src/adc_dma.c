/*
 * adc_dma.c
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 10-04-2026
 *
 * DMA-модуль для независимых АЦП (ADC1 + ADC2) от триггера TIM8
 */

#include "adc_dma.h"
#include "spectrum.h"
#include "usb_audio.h"
#include "usb_cdc.h"
#include "cat_ts2000.h"
#include "dsp.h"
#include "led_pcb.h"
#include <string.h>

#include <stdbool.h>
#include <math.h>
#include <stdio.h>

extern ADC_HandleTypeDef hadc1;
extern ADC_HandleTypeDef hadc2;
extern TIM_HandleTypeDef htim8;

// Текущее значение ARR для TIM8 (частотная подстройка для согласованием с потребителями)
static volatile uint32_t tim8_arr_current = TIM8_ARR_BASE;
// Флаг режима запуска TIM8
volatile bool flagTIM8PWMActive = false;
// Флаг перестройки частоты
volatile bool flagLOTuneActive = false;
// Флаг сбора статистики работы FIFO
volatile bool flagShowFifoStat = false;

// DMA буферы (D2 SRAM)
__attribute__((section(".RAM_D2")))
volatile uint16_t adc1_buffer[ADC_BUFFER_SIZE];
__attribute__((section(".RAM_D2")))
volatile uint16_t adc2_buffer[ADC_BUFFER_SIZE];

// Аудио FIFO указатели
__attribute__((section(".RAM_D2")))
int16_t audio_ring[AUDIO_RING_SIZE];
volatile uint32_t audio_wr_ptr = 0;
volatile uint32_t audio_rd_ptr = 0;

// Временный буфер для обработки блока (D2 SRAM)
__attribute__((section(".RAM_D2")))
static int16_t temp_block[ADC_BUFFER_SIZE];

// Буфер после децимации
__attribute__((section(".RAM_D2")))
static int16_t decim_block[ADC_BUFFER_SIZE];

// Статистика кольцевого буфера (FIFO)
static volatile uint32_t ring_overflow_cnt 		= 0;		// АЦП не успел записать (буфер полон)
static volatile uint32_t ring_underrun_cnt 		= 0;		// USB/ЦАП не успели прочитать (буфер пуст)
static volatile uint32_t push_block_cnt    		= 0;		// Счётчик вызовов обработки
static volatile bool     flagAudioStreamReady 	= false;	// Флаг готовности потока

// Запуск таймера TIM8
void TIM8_Start(void)
{
	// Текущий режим работы таймера
	static bool tim8_pwm_current = true;

	// Если режим не изменился, выходим
	if (tim8_pwm_current == flagTIM8PWMActive) return;

	// Останавливаем для обоих режимов
	HAL_TIM_PWM_Stop(&htim8, TIM_CHANNEL_2);
	HAL_TIM_Base_Stop(&htim8);

	if (flagTIM8PWMActive)
	{
		// Запускаем с ШИМ
		HAL_TIM_PWM_Start(&htim8, TIM_CHANNEL_2);
	}
	else
	{
		// Запускаем в базовом режиме
		HAL_TIM_Base_Start(&htim8);
	}

	// Запоминаем текущий режим
	tim8_pwm_current = flagTIM8PWMActive;
}

// Сброс FIFO
void FIFO_Reset(void)
{
	memset((void*)adc1_buffer, 0, sizeof(adc1_buffer));
	memset((void*)adc2_buffer, 0, sizeof(adc2_buffer));
	memset((void*)audio_ring, 0, sizeof(audio_ring));
	audio_wr_ptr = 0;
	audio_rd_ptr = 0;
	flagAudioStreamReady = false;

	ADC_DMA_ResetStats();
}

// Старт ADC-DMA
void ADC_DMA_Start(void)
{
	// Обнуление буферов, флагов и указателей
	FIFO_Reset();

	// Сброс статистики
	ADC_DMA_ResetStats();

	HAL_ADCEx_Calibration_Start(&hadc1, ADC_CALIB_FACTOR_OFFSET_REGOFFSET, ADC_SINGLE_ENDED);
	HAL_ADCEx_Calibration_Start(&hadc2, ADC_CALIB_FACTOR_OFFSET_REGOFFSET, ADC_SINGLE_ENDED);

	// Здесь каналы инвертированы, т.к. на схеме стенда ошибка в наименовании каналов I/Q
	HAL_ADC_Start_DMA(&hadc1, (uint32_t*)adc2_buffer, ADC_BUFFER_SIZE);
	HAL_ADC_Start_DMA(&hadc2, (uint32_t*)adc1_buffer, ADC_BUFFER_SIZE);

	// Инициализация текущего значения ARR таймера TIM8
	tim8_arr_current = TIM8_ARR_BASE;

	// Запуск триггера таймера TIM8
	TIM8_Start();
}

// Чтение из FIFO
uint32_t AUDIO_Read(int16_t *dst, uint32_t samples)
{
	uint32_t available = (audio_wr_ptr - audio_rd_ptr) & (AUDIO_RING_SIZE - 1);

	// Ждём заполнения буфера, минимум на 50% перед стартом потока
	if (!flagAudioStreamReady)
	{
		if (available < (AUDIO_RING_SIZE / 2)) return 0;
		// Поднимаем флаг готовности потока
		flagAudioStreamReady = true;
	}

	// Если данных меньше, чем просит хост, считаем недочёт, заполняем остаток нулями
	if (samples > available)
	{
		ring_underrun_cnt++;
		uint32_t real = available;
		uint32_t pad  = samples - real;

		__disable_irq();
		uint32_t rd = audio_rd_ptr;
		uint32_t first = AUDIO_RING_SIZE - rd;
		if (real <= first)
			memcpy(dst, &audio_ring[rd], real * sizeof(int16_t));
		else
		{
			memcpy(dst, &audio_ring[rd], first * sizeof(int16_t));
			memcpy(&dst[first], &audio_ring[0], (real - first) * sizeof(int16_t));
		}
		audio_rd_ptr = (audio_rd_ptr + real) & (AUDIO_RING_SIZE - 1);
		__enable_irq();

		memset(&dst[real], 0, pad * sizeof(int16_t));
		return samples;
	}

	// Чтение FIFO
	__disable_irq();
	uint32_t rd = audio_rd_ptr;
	uint32_t first = AUDIO_RING_SIZE - rd;
	if (samples <= first)
		memcpy(dst, &audio_ring[rd], samples * sizeof(int16_t));
	else
	{
		memcpy(dst, &audio_ring[rd], first * sizeof(int16_t));
		memcpy(&dst[first], &audio_ring[0], (samples - first) * sizeof(int16_t));
	}
	audio_rd_ptr = (audio_rd_ptr + samples) & (AUDIO_RING_SIZE - 1);
	__enable_irq();

	return samples;
}

// Обработка буфера ADC-DMA
static void AUDIO_PushBlock(uint32_t offset)
{
	if (OperatingMode == TX) return;

	push_block_cnt++;

	// Если USB подключен, но захват аудио хостом не активен — пропускаем обработку
	if (usb_mounted && !audio_streaming)
	{
		__disable_irq();
		audio_wr_ptr = 0;
		audio_rd_ptr = 0;
		flagAudioStreamReady = false;
		__enable_irq();
		return;
	}

	uint32_t count = ADC_BUFFER_SIZE / 2;	// 128 I/Q пар в половине DMA-буфера

	// Если идет перестройка частоты — пишем тишину
	if (flagLOTuneActive)
	{
		__disable_irq();
		for (uint32_t k = 0; k < count; k += 2)
		{
			uint32_t next_wr = (audio_wr_ptr + 2) & (AUDIO_RING_SIZE - 1);
			if (next_wr == audio_rd_ptr) audio_rd_ptr = (audio_rd_ptr + 2) & (AUDIO_RING_SIZE - 1);

			audio_ring[audio_wr_ptr] = 0;
			audio_ring[(audio_wr_ptr + 1) & (AUDIO_RING_SIZE - 1)] = 0;
			audio_wr_ptr = next_wr;
		}
		__enable_irq();
		return;
	}

	// ========================================================================
	// 1: Конвертация 16-bit ADC → signed int16_t I/Q
	// ========================================================================
	for (uint32_t i = 0; i < count; i++)
	{
		uint32_t idx = offset + i;
		int32_t raw_i_tmp, raw_q_tmp;

		// Данные SDR (панорама, демодулятор ЦАП) всегда в одной ориентации.
		// Инверсия I/Q для UAC1 применяется только к USB-потоку (usb_audio.c).
		raw_i_tmp = (int32_t)adc1_buffer[idx] - 32768;
		raw_q_tmp = (int32_t)adc2_buffer[idx] - 32768;

		// Клиппинг в диапазон int16_t
		if (raw_i_tmp > 32767) raw_i_tmp = 32767;
		else if (raw_i_tmp < -32768) raw_i_tmp = -32768;
		if (raw_q_tmp > 32767) raw_q_tmp = 32767;
		else if (raw_q_tmp < -32768) raw_q_tmp = -32768;

		temp_block[i * 2]     = (int16_t)raw_i_tmp;
		temp_block[i * 2 + 1] = (int16_t)raw_q_tmp;
	}

	// ========================================================================
	// 2: Применяем DSP-коррекции (по всему блоку)
	// ========================================================================
	DSP_DC_Corr_Process(temp_block, ADC_BUFFER_SIZE);
	DSP_Amp_Corr_Process(temp_block, ADC_BUFFER_SIZE, iq_amp_bal_coeff);
	DSP_Phase_Corr_Process(temp_block, ADC_BUFFER_SIZE, iq_phase_corr_deg);

	// ========================================================================
	// 3: FIR децимация 2:1 (96 kHz → 48 kHz) (CMSIS-DSP)
	// ========================================================================
	DSP_Decimate_Process(temp_block, decim_block, ADC_BUFFER_SIZE);

	// ========================================================================
	// 4: Подача данных в спектр (после коррекций и децимации, до демодуляции)
	// ========================================================================
	// Кормим спектр сразу после децимации — это "сырой" эфир после DSP-коррекций
	// Формат: интерливинг I/Q, int16_t, 48 kHz — идентично ЦАП-пути
	// Количество пар: out_count / 2, т.к. out_count = общее число сэмплов (I+Q)
	uint32_t n_pairs = (ADC_BUFFER_SIZE / 2) / 2;	// обычно 64 пары
	FeedSpectrum(decim_block, n_pairs);

	// ========================================================================
	// 5: Запись в кольцевой буфер
	// ========================================================================
	__disable_irq();
	for (uint32_t i = 0; i < count; i += 2)
	{
		int16_t i_val = decim_block[i];
		int16_t q_val = decim_block[i + 1];

		uint32_t next_wr = (audio_wr_ptr + 2) & (AUDIO_RING_SIZE - 1);
		if (next_wr == audio_rd_ptr)
		{
			ring_overflow_cnt++;
			audio_rd_ptr = (audio_rd_ptr + 2) & (AUDIO_RING_SIZE - 1);
		}

		audio_ring[audio_wr_ptr] = i_val;
		audio_ring[(audio_wr_ptr + 1) & (AUDIO_RING_SIZE - 1)] = q_val;
		audio_wr_ptr = next_wr;
	}
	__enable_irq();
}

// DMA callbacks Half
void HAL_ADC_ConvHalfCpltCallback(ADC_HandleTypeDef* hadc)
{
	if (hadc->Instance == ADC1)
	{
		AUDIO_PushBlock(0);
	}
}

// DMA callbacks Full
void HAL_ADC_ConvCpltCallback(ADC_HandleTypeDef* hadc)
{
	if (hadc->Instance == ADC1)
	{
		AUDIO_PushBlock(ADC_BUFFER_SIZE / 2);
	}
}

// ============================================================================
// Вывод статистики FIFO в CDC/LCD
// ============================================================================
void ADC_DMA_PrintStats(void)
{
	char buf[64];
	uint32_t ov = ring_overflow_cnt;
	uint32_t un = ring_underrun_cnt;
	uint32_t cb = push_block_cnt;
	uint16_t fill = (audio_wr_ptr - audio_rd_ptr) & (AUDIO_RING_SIZE - 1);
	int32_t arr_diff = (int32_t)tim8_arr_current - (int32_t)TIM8_ARR_BASE;

	// Формируем строку статистики (короткая версия для LCD)
	snprintf(buf, sizeof(buf),
			"F:%4u O:%lu U:%lu A:%+d",
	        fill, ov, un, (int)arr_diff);

	if (usb_mounted)
	{
		// USB подключен: одна строка сервисного ответа
		char cdc_buf[160];
		snprintf(cdc_buf, sizeof(cdc_buf),
		         "@FIFO F=%u/%u O=%lu U=%lu CB=%lu R=%d ARR=%lu(%+d);\r\n",
		         fill, AUDIO_RING_SIZE, (unsigned long)ov, (unsigned long)un,
		         (unsigned long)cb, flagAudioStreamReady,
		         (unsigned long)tim8_arr_current, (int)arr_diff);
		cat_write_str(cdc_buf);
	}
	else
	{
		// USB не подключен, выводим на LCD в координаты (45, 38)
		ST7789_DrawFillRectangle_DMA(45, 39, CurrentWidth - 1, 48, BLACK);
		// Цвет: GREEN если всё ок, RED если есть ошибки
		uint16_t color = (un > 0 || ov > 0) ? RED : GREEN;
		ST7789_DrawStringOneByteFonts(45, 39, buf, color, BLACK, X1);
	}
}

// Сброс статистики
void ADC_DMA_ResetStats(void)
{
	__disable_irq();
	ring_overflow_cnt = 0;
	ring_underrun_cnt = 0;
	push_block_cnt    = 0;
	flagAudioStreamReady = false;
	__enable_irq();
}

// Авто-вывод статистики
void ADC_DMA_Stats_Update(void)
{
	if (OperatingMode == TX) return;

	static uint32_t last_print_stats = 0;

	uint32_t now = HAL_GetTick();

	if (now - last_print_stats >= FIFO_STATUS_UPDATE_PERIOD)
	{
		last_print_stats = now;
		ADC_DMA_PrintStats();
	}
}

// Автоподстройка частоты таймера TIM8 для АЦП по заполнению буфера FIFO
void ADC_DMA_AutoTune(void)
{
	if (OperatingMode == TX) return;

	static uint32_t last_tune = 0;
	uint32_t now = HAL_GetTick();

	if (now - last_tune < TIM8_TUNE_PERIOD) return;
	last_tune = now;

	// Не подстраиваем, пока поток не готов
	if (!flagAudioStreamReady) return;

	uint16_t fill = (audio_wr_ptr - audio_rd_ptr) & (AUDIO_RING_SIZE - 1);

	// Если буфер пустеет (читаем быстрее), уменьшаем ARR, таймер тикает чаще, АЦП пишет быстрее
	if (fill < TIM8_FILL_MIN && tim8_arr_current > TIM8_ARR_MIN)
	{
		tim8_arr_current--;
		htim8.Instance->ARR = tim8_arr_current;
	}
	// Если буфер переполняется (пишем быстрее), увеличиваем ARR, таймер тикает реже, АЦП пишет медленнее
	else if (fill > TIM8_FILL_MAX && tim8_arr_current < TIM8_ARR_MAX)
	{
		tim8_arr_current++;
		htim8.Instance->ARR = tim8_arr_current;
	}

	// Вывод статистики
	if (flagShowFifoStat) ADC_DMA_Stats_Update();
}
