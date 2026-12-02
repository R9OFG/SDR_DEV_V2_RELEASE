/*
 * dsp.h
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 07-04-2026
 *
 * Модуль цифровой обработки сигнала (ЦОС)
 */

#ifndef DSP_H_
#define DSP_H_

#include "main.h"
#include <stdint.h>
#include <stdbool.h>
#include "arm_math.h"

// Конфигурация DSP Decimatora (96k в 48k)
#define DSP_DECIM_FACTOR	2			// Фактор децимации
#define DSP_DECIM_FIR_BW	11000.0f	// Полоса пропускания фильтра в Гц
#define DSP_DECIM_TAPS		48    		// Кол-во коэффициентов фильтра

// Конфигурация DSP-DC коррекции
#define DSP_DC_CORR_ALPHA	0.995f		// Альфа коэффициент DC коррекции

// Конфигурация DSP-SSB
#define DSP_SAMPLE_RATE		48000.0f	// Fs
#define DSP_SSB_TAPS     	48
// Кол-во коэффициентов фильтра SSB (подбирается)
#define DSP_SSB_B0       	250.0f		// F1 полоса заграждения фильтра SSB от нуля
#define DSP_SSB_BW       	2700.0f		// F2 полоса пропускания фильтра SSB
#define DSP_SSB_BLOCK_SIZE 	256			// Размер блока демодуляции SSB 128/256

// Конфигурация DSP-CW
#define DSP_CW_TAPS     	48        	// длина FIR
#define DSP_CW_BW       	500.0f    	// ширина полосы CW фильтра
#define DSP_CW_PITCH_HZ		600.0f		// фиксированный тон демодуляции CW (Гц)

// Конфигурация DSP-FM (узкополосная FM, NFM)
#define DSP_FM_DEVIATION_HZ	2500.0f		// максимальное отклонение NFM (Гц)
#define DSP_FM_AUDIO_BW		3000.0f		// полоса аудио после детектора (Гц)
#define DSP_FM_IQ_LPF_HZ	6000.0f		// пред-фильтр IQ перед дискриминатором (Гц)
										// Карсон: 2*(dev+aud) = 2*(2500+3000) = 11000 → fc=5500-6000

// Конфигурация DSP-AM
#define DSP_AM_DC_ALPHA     0.9995f     // коэффициент IIR DC-блокиратора
#define DSP_AM_TAPS         48          // длина FIR фильтра AM (низкочастотный)
#define DSP_AM_BW           6000.0f     // полоса пропускания AM: ±3 кГц (всего 6 кГц)

// Структура DC-блокиратора
typedef struct
{
    float x_prev;
    float y_prev;
} DSP_DC_Block_t;

// Параметры поиска пика для S-метра
typedef struct
{
    float f_start_hz;     // Нижняя граница поиска [Гц] относительно 0 Гц
    float f_end_hz;       // Верхняя граница поиска [Гц] относительно 0 Гц
    float shift_hz;       // Сдвиг полосы (freetune) [Гц]
} DSP_SMeter_SearchParams_t;

// Параметры AGC
typedef struct
{
	float threshold_db;     // целевой уровень сигнала [dBFS], обычно -20...-3
	float attack_ms;        // время атаки [мс], 1...10 для SSB
	float decay_ms;         // время спада [мс], 200...800 для SSB
	float max_gain_db;      // максимум усиления [dB], обычно 20...40
	float min_gain_db;      // минимум усиления [dB], обычно -30...-10
} DSP_AGC_Params_t;


// Состояние AGC
typedef struct
{
	float gain_linear;      // текущий коэффициент усиления (линейный)
	float envelope_avg;     // сглаженная огибающая сигнала

	// Коэффициенты сглаживания (рассчитываются при инициализации)
	float alpha_attack;
	float alpha_decay;

	// Пороговые значения в линейной шкале
	float thresh_lin;
	float max_gain_lin;
	float min_gain_lin;

	// Для реализации Hang Time (задержка перед восстановлением усиления)
	uint32_t hang_counter;
	uint32_t hang_time_samples;

} DSP_AGC_State_t;

extern volatile float iq_amp_bal_coeff;
extern volatile float iq_phase_corr_deg;
extern DSP_AGC_Params_t dsp_agc_params;
extern uint8_t current_s_level;
extern volatile int8_t cw_pitch_sign;

// ============================================================================
// FreqShift: цифровой микшер для режима FreeTune
// Сдвигает I/Q сигнал по частоте на shift_hz Гц перед демодуляцией
// ============================================================================

void DSP_FreqShift_SetFreq(int32_t shift_hz);
void DSP_FreqShift_Process(int16_t *iq, uint32_t samples);
void DSP_Decimator_Init(void);
void DSP_Decimate_Process(int16_t *in, int16_t *out, uint32_t samples);
void DSP_SSB_CalcFIR(void);
void DSP_CW_CalcFIR(void);
void DSP_CW_SetPitchSign(uint8_t band_index);
void DSP_AM_CalcFIR(void);
void DSP_Init(void);
void DSP_ResetState(void);
void DSP_DC_Corr_Process(int16_t *buffer, uint32_t samples);
void DSP_Amp_Corr_Process(int16_t *iq_buffer, uint32_t samples, float coeff);
void DSP_Phase_Corr_Process(int16_t *iq_buffer, uint32_t samples, float phase_deg);
void DSP_SSB_Process(int16_t *iq, int16_t *audio, uint32_t samples, uint8_t is_usb_mode);
void DSP_CW_Process(int16_t *iq, int16_t *audio, uint32_t samples);
void DSP_FM_Process(int16_t *iq, int16_t *audio, uint32_t samples);
void DSP_AM_Process(int16_t *iq, int16_t *audio, uint32_t samples);
void DSP_AGC_Process(int16_t *buffer, uint32_t samples);
uint8_t DSP_Calc_SMeter_FromSpectrum(const float *spectrum_mag, uint32_t fft_size, const DSP_SMeter_SearchParams_t *params);

// ============================================================================
// DSP-Notch Filter: простой фиксированный режектор - тестовая версия
// ============================================================================
// Алгоритм:
// 1. Задаём частоту подавления (notch_freq_hz) в диапазоне SSB фильтра
// 2. Рассчитываем коэффициенты биквадратного IIR-фильтра (RBJ formula)
// 3. Применяем фильтр к аудиопотоку
// 4. Если notch_freq_hz = 0 — фильтр прозрачен (сигнал проходит без изменений)
// ============================================================================

// Параметры режектора
#define DSP_NOTCH_Q_FACTOR      30.0f       // Добротность: ширина подавления
#define DSP_NOTCH_COUNT         3           // Кол-во каскадных нотч-фильтров

// Состояние одного биквадратного нотч-фильтра
typedef struct {
    float notch_freq_hz;        // Частота подавления [Гц], 0 = слот неактивен
    float b0, b1, b2, a1, a2;	// Коэффициенты биквада
    float x1, x2, y1, y2;		// Состояния фильтра (линии задержки)
} DSP_Notch_State_t;

extern volatile bool dsp_notch_enabled;
extern DSP_Notch_State_t dsp_notch_states[DSP_NOTCH_COUNT];

// freqs_hz[0..count-1] — частоты для подавления; слоты [count..DSP_NOTCH_COUNT-1] будут выключены
void DSP_Notch_SetFreqs(const float *freqs_hz, uint8_t count);
void DSP_Notch_ProcessAudio(int16_t *audio, uint32_t samples);

#endif /* DSP_H_ */
