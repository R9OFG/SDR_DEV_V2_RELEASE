/*
 * dac_dma.c
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 07-04-2026
 *
 * DMA-модуль для внутреннего ЦАП (DAC1) от триггера TIM8
 * Выход ЦАП через OPAMP1 на PC4
 */

#include "dac_dma.h"
#include "led_pcb.h"
#include "usb_cdc.h"
#include "adc_dma.h"
#include "dsp.h"
#include "usb_audio.h"
#include "spectrum.h"
#include "programm.h"
#include "main.h"
#include <math.h>
#include <string.h>

extern DAC_HandleTypeDef hdac1;
extern OPAMP_HandleTypeDef hopamp1;
extern TIM_HandleTypeDef htim15;

// Флаг режима запуска TIM15
volatile bool tim15_pwm_active = false;

// Буфер DAC
__attribute__((section(".RAM_D2")))
volatile uint16_t dac_buffer[DAC_BUFFER_SIZE];

// Флаг готовности спектра
volatile bool spectrum_ready = false;

// Усиление
static float dac_gain = 1.0f;
// Уровень громкости в % 0...100
volatile int8_t dac_volume = DAC_VOLUME_DEF;
// Флаг установки уровня громкости энкодером
volatile bool dac_set_volume = false;

// Состояние
volatile bool flag_dac_active = false;

// Плавное нарастание после старта ЦАП (защита от щелчка/артефактов)
static float dac_fade = 0.0f;
#define DAC_FADE_MS 50.0f

// Заполнение DAC буфера
void DAC_DMA_FillBuffer(uint16_t *buf, uint16_t len)
{
    // Статические буферы вместо стека
    static int16_t audio_samples[256] __attribute__((section(".RAM_D2")));
    static int16_t iq_samples[512] __attribute__((section(".RAM_D2")));

    uint32_t read_count = AUDIO_Read(iq_samples, len * 2);

    // Проверка на полную порцию данных
    if (read_count < len * 2)
    {
        // Недостаточно данных — заполняем тишиной
        for(uint32_t i=0; i<len; i++) buf[i] = 2048;
        return;
    }

    uint32_t audio_count = read_count / 2;

    // Ориентация I/Q для собственного демодулятора SDR (независимо от
    // галки Swap IQ UAC1): I' = Q, Q' = -I.
    // USB-поток для ПК обрабатывается отдельно в usb_audio.c.
    for (uint32_t i = 0; i + 1 < read_count; i += 2)
    {
        int32_t iv = (int32_t)iq_samples[i + 1];
        int32_t qv = -(int32_t)iq_samples[i];

        if (iv > 32767) iv = 32767;
        else if (iv < -32768) iv = -32768;
        if (qv > 32767) qv = 32767;
        else if (qv < -32768) qv = -32768;

        iq_samples[i]     = (int16_t)iv;
        iq_samples[i + 1] = (int16_t)qv;
    }

    // FreeTune: сдвиг частоты демодуляции относительно VFO
    if (freetune_enabled && freetune_offset_hz != 0)
        DSP_FreqShift_Process(iq_samples, read_count);

    // Демодуляция
    if (BandsArray[BandIndex].bandMode == CW)
    {
        DSP_CW_Process(iq_samples, audio_samples, read_count);
    }
    else if (BandsArray[BandIndex].bandMode == FM)
    {
        DSP_FM_Process(iq_samples, audio_samples, read_count);
    }
    else if (BandsArray[BandIndex].bandMode == AM)
    {
        DSP_AM_Process(iq_samples, audio_samples, read_count);
    }
    else
    {
        DSP_SSB_Process(iq_samples, audio_samples, read_count, BandsArray[BandIndex].bandMode == USB);
    }

    // Notch: вырезание тональника
    DSP_Notch_ProcessAudio(audio_samples, audio_count);

    // Применение АРУ
    DSP_AGC_Process(audio_samples, audio_count);

	// -----------------------------------------------------------------------------
	// Цикл конвертации: Аудио (16-bit signed) в ЦАП (12-bit unsigned)
	// -----------------------------------------------------------------------------
	// Алгоритм:
	// 1. Выборка сэмпла из буфера демодуляции (или 0 при underrun)
	// 2. Применение коэффициента громкости (dac_gain) во флоате
	// 3. Клиппинг в диапазон int16 (защита от переполнения при усилении)
	// 4. Корректный сдвиг 16→12 бит через int32 (сохранение знака!)
	// 5. Ограничение результата диапазоном 12-битного знакового числа
	// 6. Сдвиг в диапазон ЦАП: [-2048...+2047] → [0...4095]
	//
	// Важно:
	// - Сдвиг выполняется в int32, чтобы избежать потери знака при >>
	// - Клиппинг до сдвига предотвращает артефакты на громких сигналах
	// - Финальное приведение к uint16_t безопасно, т.к. значение уже в [0..4095]
	// -----------------------------------------------------------------------------
	for (uint32_t i = 0; i < len; i++)
	{
		// Берём сэмпл (или 0, если данных не хватило — underrun)
		int16_t sample = (i < audio_count) ? audio_samples[i] : 0;

		// Применение гейна (float-умножение для точности) и плавного старта
		float sample_f = (float)sample * dac_gain * dac_fade;

		if (dac_fade < 1.0f)
		{
			dac_fade += 1.0f / (48000.0f * DAC_FADE_MS * 0.001f);
			if (dac_fade > 1.0f) dac_fade = 1.0f;
		}

		// Клиппинг во флоате (защита от переполнения при усилении)
		if (sample_f > 32767.0f) sample_f = 32767.0f;
		else if (sample_f < -32768.0f) sample_f = -32768.0f;

		// Конвертация 16bit → 12bit

		// 1. Сдвиг в int32 (сохраняем знак при арифметическом сдвиге)
		//    Важно: сдвигаем флоат, приведённый к int32, а не int16 напрямую
		int32_t shifted = (int32_t)sample_f >> 4;

		// 2. Ограничение диапазона 12-битного знакового числа [-2048...+2047]
		//    Защита на случай, если сдвиг не обрезал старшие биты корректно
		if (shifted < -2048) shifted = -2048;
		if (shifted >  2047) shifted =  2047;

		// 3. Сдвиг в диапазон ЦАП: знаковое [-2048..+2047] → беззнаковое [0..4095]
		//    2048 — это середина диапазона 12-битного ЦАП (нулевой уровень)
		buf[i] = (uint16_t)(shifted + 2048);
	}
}

// DMA половина буфера
void HAL_DAC_ConvHalfCpltCallbackCh1(DAC_HandleTypeDef* hdac)
{
	if (hdac->Instance == DAC1)
	{
		//Toggle_LED(); // Debug

		DAC_DMA_FillBuffer((uint16_t*)&dac_buffer[0], DAC_BUFFER_SIZE/2);
	}
}

// DMA полный буффер
void HAL_DAC_ConvCpltCallbackCh1(DAC_HandleTypeDef* hdac)
{
	if (hdac->Instance == DAC1)
	{
		//Toggle_LED(); // Debug

		DAC_DMA_FillBuffer((uint16_t*)&dac_buffer[DAC_BUFFER_SIZE/2], DAC_BUFFER_SIZE/2);
	}
}

// Запуск TIM15
void TIM15_Start(void)
{
	static bool tim15_pwm_current = true;

	if (tim15_pwm_current == tim15_pwm_active) return;

    HAL_TIM_PWM_Stop(&htim15, TIM_CHANNEL_1);
    HAL_TIM_Base_Stop(&htim15);

    if (tim15_pwm_active)
    	HAL_TIM_PWM_Start(&htim15, TIM_CHANNEL_1);
    else
    	HAL_TIM_Base_Start(&htim15);

    tim15_pwm_current = tim15_pwm_active;
}

// Старт DAC-DMA
void DAC_DMA_Start(void)
{
	// Старт TIM15
	TIM15_Start();

	// Старт OPAMP1
	HAL_OPAMP_Start(&hopamp1);

	// Буфер — в тишину, затем плавное нарастание (без щелчка)
	for (uint32_t i = 0; i < DAC_BUFFER_SIZE; i++) dac_buffer[i] = 2048;
	dac_fade = 0.0f;

	// Старт DAC1
	HAL_DAC_Start_DMA(&hdac1, DAC_CHANNEL_1, (uint32_t*)dac_buffer, DAC_BUFFER_SIZE, DAC_ALIGN_12B_R);

	//Установка уровня громкости аудио
	DAC_DMA_SetGain(dac_volume);

	flag_dac_active = true;
}

// Стоп DAC-DMA
void DAC_DMA_Stop(void)
{
	HAL_DAC_Stop_DMA(&hdac1, DAC_CHANNEL_1);

	HAL_OPAMP_Stop(&hopamp1);

	flag_dac_active = false;
}

// Установка уровня громкости: 0 (тишина) ... 100 (полная громкость)
void DAC_DMA_SetGain(uint8_t volume_percent)
{
    if (volume_percent > DAC_VOLUME_MAX) volume_percent = DAC_VOLUME_MAX;

    if (volume_percent == 0)
    {
        dac_gain = 0.0f;
    }
    else
    {
        // Более плавная кривая: кубический корень из линейной шкалы
        // 50% → ~0.8, 20% → ~0.58, 10% → ~0.46
        float linear = (float)volume_percent * 0.01f;
        //dac_gain = powf(linear, 0.33f);  // кубический корень

        // Или вариант с явным смещением, чтобы даже на малых уровнях был сигнал:
        dac_gain = 0.1f + 0.9f * powf(linear, 0.5f);  // минимум 10% гейна
    }
}

// Инициализация
void DAC_DMA_Init(void)
{
	for(uint32_t i=0;i<DAC_BUFFER_SIZE;i++) dac_buffer[i] = 2048;

	DAC_DMA_Start();
}

// Проверка на USB подключение к ПК
void DAC_DMA_USB_Check(void)
{
	static bool prev_mounted = true;

	if (usb_mounted == prev_mounted) return;

	if (usb_mounted)
		DAC_DMA_Stop();
	else
		DAC_DMA_Start();

	prev_mounted = usb_mounted;
}
