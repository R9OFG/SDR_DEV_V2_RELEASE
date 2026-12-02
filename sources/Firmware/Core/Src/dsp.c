/*
 * dsp.c
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 07-04-2026
 *
 * Модуль цифровой обработки сигнала (ЦОС)
 */

#include "dsp.h"
#include "usb_cdc.h"
#include "adc_dma.h"
#include "spectrum.h"
#include <math.h>

// Инстансы фильтрации и децимации 2:1
arm_fir_decimate_instance_q15 dsp_decim_I;
arm_fir_decimate_instance_q15 dsp_decim_Q;

static q15_t decim_state_I[DSP_DECIM_TAPS + ADC_BUFFER_SIZE];
static q15_t decim_state_Q[DSP_DECIM_TAPS + ADC_BUFFER_SIZE];

// Массив коэффициентов FIR LPF для децимации 96k в 48k
static q15_t decim_coeffs_q15[DSP_DECIM_TAPS];

// Блоки DC коррекции
DSP_DC_Block_t dc_i;
DSP_DC_Block_t dc_q;

// Коэффициент амплитудной коррекции
volatile float iq_amp_bal_coeff = 1.0f;

// Фазовая коррекция (угол в градусах, + = поворот Q вперёд)
volatile float iq_phase_corr_deg = 0.0f;

// Знак сдвига частоты для CW: -1 = вниз (низкие диапазоны), +1 = вверх (высокие)
volatile int8_t cw_pitch_sign = 1;

// FIR коэффициенты SSB фильтра
static float ssb_hr[DSP_SSB_TAPS];
static float ssb_hi[DSP_SSB_TAPS];

// Инстансы FIR-SSB
static arm_fir_instance_f32 fir_I_hr;
static arm_fir_instance_f32 fir_Q_hi;

static float fir_state_I_hr[DSP_SSB_TAPS + DSP_SSB_BLOCK_SIZE] __attribute__((aligned(16)));
static float fir_state_Q_hi[DSP_SSB_TAPS + DSP_SSB_BLOCK_SIZE] __attribute__((aligned(16)));

// Буферы SSB
static float iBuf[DSP_SSB_BLOCK_SIZE] __attribute__((aligned(16)));
static float qBuf[DSP_SSB_BLOCK_SIZE] __attribute__((aligned(16)));

// FIR коэффициенты CW фильтра
float cw_hr[DSP_CW_TAPS];
float cw_hi[DSP_CW_TAPS];

// Буферы CW
static float cw_iBuf[DSP_SSB_BLOCK_SIZE] __attribute__((aligned(16)));
static float cw_qBuf[DSP_SSB_BLOCK_SIZE] __attribute__((aligned(16)));

static arm_fir_instance_f32 fir_I_cw;
static arm_fir_instance_f32 fir_Q_cw;

static float fir_state_I_cw[DSP_CW_TAPS + DSP_SSB_BLOCK_SIZE] __attribute__((aligned(16)));
static float fir_state_Q_cw[DSP_CW_TAPS + DSP_SSB_BLOCK_SIZE] __attribute__((aligned(16)));

// FIR коэффициенты AM фильтра (низкочастотный, применяется к I и Q независимо)
static float am_lp[DSP_AM_TAPS];

// Инстансы FIR-AM
static arm_fir_instance_f32 fir_I_am;
static arm_fir_instance_f32 fir_Q_am;

// Состояния FIR-AM
static float fir_state_I_am[DSP_AM_TAPS + DSP_SSB_BLOCK_SIZE] __attribute__((aligned(16)));
static float fir_state_Q_am[DSP_AM_TAPS + DSP_SSB_BLOCK_SIZE] __attribute__((aligned(16)));

// Буферы для AM-обработки
static float am_iBuf[DSP_SSB_BLOCK_SIZE] __attribute__((aligned(16)));
static float am_qBuf[DSP_SSB_BLOCK_SIZE] __attribute__((aligned(16)));

// FM детектор — предыдущие нормированные I/Q
static float fm_i_prev = 0.0f;
static float fm_q_prev = 0.0f;

// AM детектор — состояние IIR DC-блокиратора
static float am_dc_state = 0.0f;

// FM аудио ФНЧ — состояние 1st-order IIR LPF и коэффициент
static float fm_lpf_iir = 0.0f;
static float fm_lpf_alpha = 0.0f;

// FM IQ пред-фильтр: 2nd-order Butterworth LPF (применяется к I и Q независимо)
// Ограничивает шумовую полосу до ±DSP_FM_IQ_LPF_HZ перед дискриминатором
static float fm_bpf_b0, fm_bpf_b1, fm_bpf_b2;
static float fm_bpf_a1, fm_bpf_a2;
static float fm_bpf_I_x1, fm_bpf_I_x2, fm_bpf_I_y1, fm_bpf_I_y2;
static float fm_bpf_Q_x1, fm_bpf_Q_x2, fm_bpf_Q_y1, fm_bpf_Q_y2;

// FM DC-блокиратор на выходе дискриминатора (убирает DC от расстройки VFO)
static float fm_dc_x_prev = 0.0f;
static float fm_dc_y_prev = 0.0f;
#define DSP_FM_DC_ALPHA  0.9995f   // fc ≈ 1.6 Гц @ 48 кГц

// Параметры и состояние AGC
DSP_AGC_Params_t dsp_agc_params =
{
    // Порог AGC (dBFS) — целевой уровень выходного аудиосигнала.
    // AGC будет изменять усиление так, чтобы средний уровень сигнала стремился к этому значению.
    // Диапазон: -40 … 0 dBFS. Обычно для SSB: -12 … -3 dBFS
    .threshold_db = -5.0f,

    // Время атаки (мс) — скорость уменьшения усиления, когда входной сигнал резко увеличивается.
    // Меньшее значение - быстрее подавляются громкие всплески.
    // Диапазон: 0.1 … 10 ms. Обычно для SSB: 0.5 … 3 ms
    .attack_ms = 0.5f,

    // Время спада (мс) — скорость восстановления усиления, когда сигнал уменьшается.
    // Большое значение делает звук более стабильным и уменьшает "дыхание шума".
    // Диапазон: 50 … 2000 ms. Обычно для SSB: 200 … 800 ms
    .decay_ms = 50.0f,

    // Максимальное усиление AGC (dB). Ограничивает усиление слабых сигналов.
    // Диапазон: 0 … 60 dB. Обычно: 30 … 45 dB
    .max_gain_db = 40.0f,

    // Минимальное усиление AGC (dB) — максимальное ослабление при очень сильном сигнале.
    // Диапазон: -60 … 0 dB. Обычно: -30 … -10 dB
    .min_gain_db = -20.0f
};

DSP_AGC_State_t agc_state =
{
    .gain_linear = 1.0f,
    .envelope_avg = 0.0f
};

// Текущий уровень S-метра
uint8_t current_s_level = 0;

// ============================================================================
// FreqShift: цифровой NCO-микшер для режима FreeTune
// Сдвигает I/Q сигнал по частоте перед демодуляцией, не меняя VFO
// ============================================================================

// Состояние NCO (Numerically Controlled Oscillator)
static float nco_re      = 1.0f;   // Вещественная часть текущей фазы
static float nco_im      = 0.0f;   // Мнимая часть текущей фазы
static float nco_step_re = 1.0f;   // cos(-2π*f/Fs) — шаг поворота фазы
static float nco_step_im = 0.0f;   // sin(-2π*f/Fs) — шаг поворота фазы
static int32_t nco_hz    = 0;      // Текущая частота сдвига [Гц]

// Установка частоты сдвига при FreeTune
// shift_hz — желаемый сдвиг в Гц (положительный = вверх, отрицательный = вниз)
// 0 = микшер отключён (прозрачный режим)
void DSP_FreqShift_SetFreq(int32_t shift_hz)
{
    if (shift_hz == nco_hz) return;
    nco_hz = shift_hz;

    if (shift_hz == 0)
    {
        nco_step_re = 1.0f;
        nco_step_im = 0.0f;
        nco_re      = 1.0f;
        nco_im      = 0.0f;
        return;
    }

    // Вычислить шаг поворота пазора: e^(-j*2π*f/Fs)
    float omega  = 2.0f * (float)M_PI * (float)shift_hz / DSP_SAMPLE_RATE;
    nco_step_re  = cosf(omega);
    nco_step_im  = sinf(omega);
    // Фазу НЕ сбрасываем — плавный переход без щелчка
}

// Применить частотный сдвиг к буферу I/Q при FreeTune
// iq      — буфер [I,Q,I,Q,...] int16_t
// samples — общее количество int16_t значений (в 2 раза больше числа I/Q пар)
void DSP_FreqShift_Process(int16_t *iq, uint32_t samples)
{
    if (nco_hz == 0) return;  // Нулевой сдвиг — пропускаем

    uint32_t n_pairs = samples / 2;
    float re = nco_re;
    float im = nco_im;

    for (uint32_t i = 0; i < n_pairs; i++)
    {
        float I = (float)iq[i * 2];
        float Q = (float)iq[i * 2 + 1];

        // Комплексное умножение: (I + jQ) * (re + j*im)
        iq[i * 2]     = (int16_t)(I * re - Q * im);
        iq[i * 2 + 1] = (int16_t)(I * im + Q * re);

        // Поворот пазора: (re, im) *= (step_re, step_im)
        float new_re = re * nco_step_re - im * nco_step_im;
        float new_im = re * nco_step_im + im * nco_step_re;
        re = new_re;
        im = new_im;
    }

    // Нормализация фазы через каждый блок (предотвращает накопление ошибок)
    float mag_sq = re * re + im * im;
    if (mag_sq < 0.999f || mag_sq > 1.001f)
    {
        float mag = sqrtf(mag_sq);
        if (mag > 0.0001f) { re /= mag; im /= mag; }
    }

    nco_re = re;
    nco_im = im;
}
// ============================================================================

// Калькуляция фильтра нижних частот для децимации 2:1 с заданной полосой и количеством тапов
void DSP_Decimator_CalcFIR(float bw, int taps)
{
    int N = taps - 1;

    for (int n = 0; n < taps; n++)
    {
        int k = n - N / 2;

        // Окно Хэмминга
        float w = 0.54f - 0.46f * cosf(2.0f * M_PI * n / N);

        float h;
        if (k == 0)
        {
            h = 2.0f * bw / DSP_SAMPLE_RATE;
        }
        else
        {
            float a = 2.0f * M_PI * bw * k / DSP_SAMPLE_RATE;
            h = sinf(a) / (M_PI * k);
        }

        // Применяем окно и преобразуем в q15
        decim_coeffs_q15[n] = (q15_t)(h * 32768.0f * w);
    }
}

// Инициализация дециматора
void DSP_Decimator_Init(void)
{
	// Калькуляция коэффициентов ФНЧ для децимации
    DSP_Decimator_CalcFIR(DSP_DECIM_FIR_BW, DSP_DECIM_TAPS);

    // Канал I
    arm_fir_decimate_init_q15(
        &dsp_decim_I,
        DSP_DECIM_TAPS,
        DSP_DECIM_FACTOR,
        decim_coeffs_q15,
        decim_state_I,
        ADC_BUFFER_SIZE / 2
    );

    // Канал Q
    arm_fir_decimate_init_q15(
        &dsp_decim_Q,
        DSP_DECIM_TAPS,
        DSP_DECIM_FACTOR,
        decim_coeffs_q15,
        decim_state_Q,
        ADC_BUFFER_SIZE / 2
    );
}

// Выполнение фильтрации и децимации 2:1
void DSP_Decimate_Process(int16_t *in, int16_t *out, uint32_t samples)
{
    uint32_t pairs = samples / 2;

    static q15_t i_buf[ADC_BUFFER_SIZE / 2];
    static q15_t q_buf[ADC_BUFFER_SIZE / 2];

    static q15_t i_out[ADC_BUFFER_SIZE / 4];
    static q15_t q_out[ADC_BUFFER_SIZE / 4];

    // 1. Разделяем
    for (uint32_t i = 0; i < pairs; i++)
    {
        i_buf[i] = in[2*i];
        q_buf[i] = in[2*i + 1];
    }

    // 2. FIR + decimate
    arm_fir_decimate_q15(&dsp_decim_I, i_buf, i_out, pairs);
    arm_fir_decimate_q15(&dsp_decim_Q, q_buf, q_out, pairs);

    // 3. Собираем обратно
    uint32_t out_pairs = pairs / DSP_DECIM_FACTOR;

    for (uint32_t i = 0; i < out_pairs; i++)
    {
        out[2*i]     = i_out[i];
        out[2*i + 1] = q_out[i];
    }
}

// -----------------------------------------------------------------------------
// Расчёт коэффициентов комплексного FIR фильтра для SSB
//
// Алгоритм:
// Формируется комплексный полосовой FIR фильтр:
//
//      h[n] = hr[n] + j*hi[n]
//
// где:
//      hr[n] - действительная часть импульсной характеристики
//      hi[n] - мнимая часть (квадратурная компонента)
//
// hr и hi образуют Hilbert-пару, что обеспечивает фазовый сдвиг ~90°
// между каналами I и Q.
//
// Фильтр выделяет полосу частот:
//      DSP_SSB_B0 ... DSP_SSB_BW   (обычно 250...2400 Гц)
//
// Используется окно Хэмминга для уменьшения боковых лепестков.
//
// Важная особенность:
// Сам FIR фильтр одинаковый для USB и LSB.
// Выбор боковой полосы происходит на этапе демодуляции:
//
//      USB = I - Q
//      LSB = I + Q
//
// Таким образом реализуется классический Phasing SSB demodulator.
//
// Параметры:
// DSP_SAMPLE_RATE  - частота дискретизации
// DSP_SSB_TAPS     - длина FIR фильтра
// DSP_SSB_B0       - нижняя граница полосы (обычно ~250 Гц)
// DSP_SSB_BW       - верхняя граница полосы (обычно ~2400 Гц)
//
// Результат:
// ssb_hr[] - коэффициенты FIR для I канала
// ssb_hi[] - коэффициенты FIR для Q канала
// -----------------------------------------------------------------------------
void DSP_SSB_CalcFIR(void)
{
    int N = DSP_SSB_TAPS - 1;
    int mid = (DSP_SSB_TAPS - 1) / 2;

    // Фильтр всегда одинаковый
    float f1 = DSP_SSB_B0;
    float f2 = DSP_SSB_BW;

    for (int n = 0; n < DSP_SSB_TAPS; n++)
    {
        int k = n - mid;

        // окно Хэмминга
        float w = 0.54f - 0.46f * cosf(2.0f * M_PI * n / N);

        if (k == 0)
        {
            ssb_hr[n] = 2.0f * (f2 - f1) / DSP_SAMPLE_RATE * w;
            ssb_hi[n] = 0.0f;
        }
        else
        {
            float a = 2.0f * M_PI * f2 * k / DSP_SAMPLE_RATE;
            float b = 2.0f * M_PI * f1 * k / DSP_SAMPLE_RATE;

            ssb_hr[n] = (sinf(a) - sinf(b)) / (M_PI * k) * w;
            ssb_hi[n] = (cosf(b) - cosf(a)) / (M_PI * k) * w;
        }
    }
}

// -----------------------------------------------------------------------------
// Расчёт коэффициентов комплексного FIR фильтра для CW с возможностью сдвига
//
// Алгоритм:
// Формируется узкополосный комплексный FIR фильтр для CW (телеграф) сигналов.
// Полоса фильтра примерно DSP_CW_BW (~500 Гц), применяется окно Хэмминга
// для уменьшения боковых лепестков. Фильтр смещён на частоту +/- DSP_CW_PITCH_HZ.
//
// Особенности:
// - Мнимая часть фильтра hi[n] используется для комплексного сдвига частоты
// - Знак сдвига определяется переменной cw_pitch_sign (-1 или +1)
// - Фильтр используется для I и Q каналов отдельно
// - Сдвиг позволяет управлять положительной или отрицательной частотой
//   в зависимости от диапазона (низкие/высокие КВ-диапазоны)
//
// Параметры:
// DSP_SAMPLE_RATE   - частота дискретизации
// DSP_CW_TAPS       - длина FIR фильтра
// DSP_CW_BW         - ширина полосы CW (~500 Гц)
// DSP_CW_PITCH_HZ   - фиксированный тон демодуляции (Гц)
// cw_pitch_sign     - знак сдвига: -1 = вниз, +1 = вверх
//
// Результат:
// cw_hr[] - коэффициенты FIR для I канала
// cw_hi[] - коэффициенты FIR для Q канала (с учётом сдвига на +/- DSP_CW_PITCH_HZ)
// -----------------------------------------------------------------------------
void DSP_CW_CalcFIR(void)
{
    int N = DSP_CW_TAPS - 1;
    int mid = N / 2;

    // Определяем знак сдвига: +600 Гц или -600 Гц
    float pitch_shift = DSP_CW_PITCH_HZ * (float)cw_pitch_sign;

    // Границы полосы относительно сдвинутой центральной частоты
    float f_center = pitch_shift;
    float f1 = f_center - DSP_CW_BW * 0.5f;
    float f2 = f_center + DSP_CW_BW * 0.5f;

    for (int n = 0; n < DSP_CW_TAPS; n++)
    {
        int k = n - mid;

        // Окно Хэмминга (применяется ВСЕГДА, включая случай k == 0)
        float w = 0.54f - 0.46f * cosf(2.0f * M_PI * n / N);

        // Фаза комплексного сдвига частоты
        float phase = 2.0f * M_PI * pitch_shift * k / DSP_SAMPLE_RATE;
        float cos_p = cosf(phase);
        float sin_p = sinf(phase);

        float hr, hi;
        if (k == 0)
        {
            // Центральный коэффициент полосового фильтра
            hr = 2.0f * (f2 - f1) / DSP_SAMPLE_RATE;
            hi = 0.0f;
        }
        else
        {
            // Базовый полосовой FIR (без сдвига)
            float a = 2.0f * M_PI * f2 * k / DSP_SAMPLE_RATE;
            float b = 2.0f * M_PI * f1 * k / DSP_SAMPLE_RATE;

            hr = (sinf(a) - sinf(b)) / (M_PI * k);
            hi = (cosf(b) - cosf(a)) / (M_PI * k);
        }

        // Комплексный сдвиг частоты + применение окна Хэмминга
        // ВАЖНО: окно применяется к обоим компонентам для корректной АЧХ
        cw_hr[n] = (hr * cos_p - hi * sin_p) * w;
        cw_hi[n] = (hr * sin_p + hi * cos_p) * w;
    }

    // Инициализация инстансов FIR с новыми коэффициентами
    arm_fir_init_f32(&fir_I_cw, DSP_CW_TAPS, cw_hr, fir_state_I_cw, DSP_SSB_BLOCK_SIZE);
    arm_fir_init_f32(&fir_Q_cw, DSP_CW_TAPS, cw_hi, fir_state_Q_cw, DSP_SSB_BLOCK_SIZE);
}

// -----------------------------------------------------------------------------
// Установка знака сдвига частоты для CW в зависимости от индекса диапазона
//
// Алгоритм:
// - Для низких диапазонов (160м...40м, BandIndex < BAND_30): сдвиг вниз (-600 Гц)
// - Для высоких диапазонов (30м...10м, BandIndex >= BAND_30): сдвиг вверх (+600 Гц)
//
// Это соответствует общепринятой практике в любительской радиосвязи:
// на низких диапазонах чаще слушают в минус, на высоких — в плюс.
//
// Параметры:
// band_index - текущий индекс диапазона из enum Band_e (определяется в main.h)
//
// После установки знака автоматически пересчитываются коэффициенты CW-фильтра.
// -----------------------------------------------------------------------------
void DSP_CW_SetPitchSign(uint8_t band_index)
{
    // BAND_30 — граница переключения знака (определяется в main.h)
    if (band_index < BAND_30)
    {
        cw_pitch_sign = -1;  // Низкие диапазоны: сдвиг вниз (-600 Гц)
    }
    else
    {
        cw_pitch_sign = 1;   // Высокие диапазоны: сдвиг вверх (+600 Гц)
    }

    // Пересчёт коэффициентов фильтра с новым знаком сдвига
    DSP_CW_CalcFIR();
}

// -----------------------------------------------------------------------------
// Расчёт коэффициентов низкочастотного FIR фильтра для AM
//
// Алгоритм:
// Формируется симметричный НЧ-фильтр с полосой ±DSP_AM_BW/2 (±3 кГц)
// Используется окно Хэмминга для снижения боковых лепестков.
//
// Фильтр применяется к I и Q каналам НЕЗАВИСИМО перед детектором огибающей.
//
// Параметры:
// DSP_SAMPLE_RATE  - частота дискретизации (48 кГц)
// DSP_AM_TAPS      - длина FIR (32)
// DSP_AM_BW        - полная полоса пропускания (6000 Гц)
//
// Результат:
// am_lp[] - коэффициенты FIR (одинаковые для I и Q)
// -----------------------------------------------------------------------------
void DSP_AM_CalcFIR(void)
{
    int N = DSP_AM_TAPS - 1;
    int mid = N / 2;
    float fc = DSP_AM_BW / 2.0f;  // частота среза: 3000 Гц

    for (int n = 0; n < DSP_AM_TAPS; n++)
    {
        int k = n - mid;

        // Окно Хэмминга
        float w = 0.54f - 0.46f * cosf(2.0f * M_PI * n / N);

        if (k == 0)
        {
            am_lp[n] = 2.0f * fc / DSP_SAMPLE_RATE * w;
        }
        else
        {
            float a = 2.0f * M_PI * fc * k / DSP_SAMPLE_RATE;
            am_lp[n] = sinf(a) / (M_PI * k) * w;
        }
    }

    // Инициализация инстансов FIR
    arm_fir_init_f32(&fir_I_am, DSP_AM_TAPS, am_lp, fir_state_I_am, DSP_SSB_BLOCK_SIZE);
    arm_fir_init_f32(&fir_Q_am, DSP_AM_TAPS, am_lp, fir_state_Q_am, DSP_SSB_BLOCK_SIZE);
}

// -----------------------------------------------------------------------------
// Инициализация модуля DSP
void DSP_Init(void)
{
	// Антиалиасинг
	DSP_Decimator_Init();

    // -------------------------------
    // Инициализация блоков DC коррекции
    // -------------------------------
    dc_i.x_prev = 0.0f;
    dc_i.y_prev = 0.0f;
    dc_q.x_prev = 0.0f;
    dc_q.y_prev = 0.0f;

    // -------------------------------
    // Расчет FIR SSB
    // -------------------------------
    DSP_SSB_CalcFIR();

    // Инициализация FIR для SSB
    arm_fir_init_f32(&fir_I_hr, DSP_SSB_TAPS, ssb_hr, fir_state_I_hr, DSP_SSB_BLOCK_SIZE);
    arm_fir_init_f32(&fir_Q_hi, DSP_SSB_TAPS, ssb_hi, fir_state_Q_hi, DSP_SSB_BLOCK_SIZE);

    // -------------------------------
    // Расчет FIR CW
    // -------------------------------
    // Установка дефолтного знака сдвига (будет переопределено при первой смене диапазона)
    cw_pitch_sign = 1;
    DSP_CW_CalcFIR();  // FIR для CW инициализируется внутри DSP_CW_CalcFIR()

    // -------------------------------
	// Расчет FIR AM
	// -------------------------------
	DSP_AM_CalcFIR();

    // -------------------------------
    // Инициализация FM
    // -------------------------------
    // alpha для IIR LPF: fc = DSP_FM_AUDIO_BW, Fs = DSP_SAMPLE_RATE
    fm_lpf_alpha = 1.0f - expf(-2.0f * (float)M_PI * DSP_FM_AUDIO_BW / DSP_SAMPLE_RATE);
    fm_i_prev = 0.0f;
    fm_q_prev = 0.0f;
    fm_lpf_iir = 0.0f;
    am_dc_state = 0.0f;

    // Коэффициенты 2nd-order Butterworth IQ пред-фильтра (bilinear transform)
    // H(z) = (b0 + b1*z^-1 + b2*z^-2) / (1 + a1*z^-1 + a2*z^-2)
    {
        float K    = tanf((float)M_PI * DSP_FM_IQ_LPF_HZ / DSP_SAMPLE_RATE);
        float K2   = K * K;
        float Krt2 = K * 1.41421356f;   // K * sqrt(2)
        float D    = 1.0f + Krt2 + K2;
        fm_bpf_b0 = K2 / D;
        fm_bpf_b1 = 2.0f * fm_bpf_b0;
        fm_bpf_b2 = fm_bpf_b0;
        fm_bpf_a1 = 2.0f * (K2 - 1.0f) / D;
        fm_bpf_a2 = (1.0f - Krt2 + K2) / D;
    }
    fm_bpf_I_x1 = fm_bpf_I_x2 = fm_bpf_I_y1 = fm_bpf_I_y2 = 0.0f;
    fm_bpf_Q_x1 = fm_bpf_Q_x2 = fm_bpf_Q_y1 = fm_bpf_Q_y2 = 0.0f;
    fm_dc_x_prev = 0.0f;
    fm_dc_y_prev = 0.0f;

    // -------------------------------
    // Инициализация AGC
    // -------------------------------
    float fs = DSP_SAMPLE_RATE;

    // Корректный расчёт alpha: tau = time_ms * 0.001 [сек]
    // alpha = 1 - exp(-1 / (tau * Fs))
    agc_state.alpha_attack = 1.0f - expf(-1.0f / (dsp_agc_params.attack_ms * 0.001f * fs));
    agc_state.alpha_decay  = 1.0f - expf(-1.0f / (dsp_agc_params.decay_ms  * 0.001f * fs));

    agc_state.thresh_lin   = powf(10.0f, dsp_agc_params.threshold_db / 20.0f);
    agc_state.max_gain_lin = powf(10.0f, dsp_agc_params.max_gain_db / 20.0f);
    agc_state.min_gain_lin = powf(10.0f, dsp_agc_params.min_gain_db / 20.0f);

    agc_state.gain_linear  = 1.0f;
    agc_state.envelope_avg = 0.0f;
    agc_state.hang_counter = 0;

    // Hang Time: 250 мс в сэмплах (настраивается)
    agc_state.hang_time_samples = (uint32_t)(0.250f * fs);

    // Инициализация каскадных Notch Filter
	// Внимание: состояние dsp_notch_enabled здесь НЕ сбрасываем —
	// оно загружается из флеша в SETUP_ReadFromExtFlash().
	for (uint8_t i = 0; i < DSP_NOTCH_COUNT; i++)
	{
		dsp_notch_states[i].notch_freq_hz = 0.0f;
		dsp_notch_states[i].b0 = 1.0f;
		dsp_notch_states[i].b1 = 0.0f;
		dsp_notch_states[i].b2 = 0.0f;
		dsp_notch_states[i].a1 = 0.0f;
		dsp_notch_states[i].a2 = 0.0f;
		dsp_notch_states[i].x1 = 0.0f;
		dsp_notch_states[i].x2 = 0.0f;
		dsp_notch_states[i].y1 = 0.0f;
		dsp_notch_states[i].y2 = 0.0f;
	}
}

// Сброс накопленного состояния фильтров/АРУ/нотча без изменения настроек.
// Нужен при возврате из TX в RX: старые истории фильтров дают щелчок/артефакты.
void DSP_ResetState(void)
{
    memset(decim_state_I, 0, sizeof(decim_state_I));
    memset(decim_state_Q, 0, sizeof(decim_state_Q));

    memset(fir_state_I_hr, 0, sizeof(fir_state_I_hr));
    memset(fir_state_Q_hi, 0, sizeof(fir_state_Q_hi));
    memset(fir_state_I_cw, 0, sizeof(fir_state_I_cw));
    memset(fir_state_Q_cw, 0, sizeof(fir_state_Q_cw));
    memset(fir_state_I_am, 0, sizeof(fir_state_I_am));
    memset(fir_state_Q_am, 0, sizeof(fir_state_Q_am));

    dc_i.x_prev = 0.0f;
    dc_i.y_prev = 0.0f;
    dc_q.x_prev = 0.0f;
    dc_q.y_prev = 0.0f;

    fm_i_prev = 0.0f;
    fm_q_prev = 0.0f;
    fm_lpf_iir = 0.0f;
    fm_bpf_I_x1 = 0.0f; fm_bpf_I_x2 = 0.0f; fm_bpf_I_y1 = 0.0f; fm_bpf_I_y2 = 0.0f;
    fm_bpf_Q_x1 = 0.0f; fm_bpf_Q_x2 = 0.0f; fm_bpf_Q_y1 = 0.0f; fm_bpf_Q_y2 = 0.0f;
    fm_dc_x_prev = 0.0f;
    fm_dc_y_prev = 0.0f;
    am_dc_state = 0.0f;

    nco_re = 1.0f;
    nco_im = 0.0f;

    agc_state.gain_linear = 1.0f;
    agc_state.envelope_avg = 0.0f;
    agc_state.hang_counter = 0;

    for (uint8_t i = 0; i < DSP_NOTCH_COUNT; i++)
    {
        dsp_notch_states[i].x1 = 0.0f;
        dsp_notch_states[i].x2 = 0.0f;
        dsp_notch_states[i].y1 = 0.0f;
        dsp_notch_states[i].y2 = 0.0f;
    }
}

// DC коррекция
void DSP_DC_Corr_Process(int16_t *buffer, uint32_t samples)
{
    if (!SetupData.DC_Corr) return;

    // Предварительно загружаем константу для ускорения
    const float alpha = DSP_DC_CORR_ALPHA;

    for (uint32_t n = 0; n < samples; n += 2)
    {
        // Загрузка значений
        float fi = (float)buffer[n];
        float fq = (float)buffer[n + 1];

        // I канал
        float temp_i = fi - dc_i.x_prev + (alpha * dc_i.y_prev);
        dc_i.x_prev = fi;
        dc_i.y_prev = temp_i;

        // Q канал
        float temp_q = fq - dc_q.x_prev + (alpha * dc_q.y_prev);
        dc_q.x_prev = fq;
        dc_q.y_prev = temp_q;

        // Ограничение
        temp_i = fmaxf(-32768.0f, fminf(32767.0f, temp_i));
        temp_q = fmaxf(-32768.0f, fminf(32767.0f, temp_q));

        buffer[n] = (int16_t)temp_i;
        buffer[n + 1] = (int16_t)temp_q;
    }
}

// -----------------------------------------------------------------------------
// Амплитудная коррекция (баланс I/Q каналов)
// iq_buffer - буфер чередующихся отсчётов [I0,Q0,I1,Q1,...] int16
// samples   - общее количество элементов в буфере (должно быть чётным)
// coeff     - текущий коэффициен коррекции
//
// Алгоритм:
// 1. Применение коэффициента баланса к Q-каналу (I-канал — эталон)
// 2. Ограничение результата диапазоном 16-битного знакового целого
//
// Параметры:
// SetupData.Amp_Corr_Enable - флаг включения коррекции
// DSP_AMP_CORR_RATIO        - отношение амплитуд Q/I
//                             >1.0 — усиление Q-канала
//                             <1.0 — ослабление Q-канала
//                             1.0 — без изменений
//
// Оптимизация:
// - Загрузка констант до цикла
// - Обработка пар сэмплов без разделения на массивы
// -----------------------------------------------------------------------------
void DSP_Amp_Corr_Process(int16_t *iq_buffer, uint32_t samples, float coeff)
{
	if (!SetupData.AMP_Corr) return;

	// Обработка буфера попарно (I и Q идут подряд)
	for (uint32_t n = 0; n < samples; n += 2)
	{
		// I-канал (чётные индексы) — проходит без изменений
		// Оставляем как есть, он служит эталоном

		// Q-канал (нечётные индексы) — применяем коррекцию
		{
			float val = (float)iq_buffer[n + 1] * coeff;

			// Клиппинг в диапазон int16
			if (val > 32767.0f)
			{
				val = 32767.0f;
			}
			else if (val < -32768.0f)
			{
				val = -32768.0f;
			}

			iq_buffer[n + 1] = (int16_t)val;
		}
	}
}

// -----------------------------------------------------------------------------
// Фазовая коррекция (упрощённая модель для малых углов)
// iq_buffer - буфер чередующихся отсчётов [I0,Q0,I1,Q1,...] int16
// samples   - общее количество элементов в буфере (должно быть чётным)
// phase_deg - угол коррекции в градусах (+ = компенсация отставания Q)
//
// Алгоритм (линейное приближение для |φ| < 10°):
// 1. Преобразование градусов в радианы: k = deg * PI / 180
// 2. Коррекция только Q-канала: Q' = Q - k·I
// 3. Клиппинг результата в диапазон int16
//
// Параметры:
// SetupData.Phase_Corr  - флаг включения коррекции
// iq_phase_corr_deg     - угол в градусах (диапазон: -10.0...+10.0)
//
// Примечание:
// - Положительный коэффициент компенсирует отставание фазы в канале Q
// - Отрицательный — опережение фазы в канале Q
// - I-канал не изменяется (служит эталоном)
//
// Оптимизация:
// - Один проход по буферу, без тригонометрии в цикле
// - Минимум операций: 2 умножения, 1 вычитание на пару сэмплов
// -----------------------------------------------------------------------------
void DSP_Phase_Corr_Process(int16_t *iq_buffer, uint32_t samples, float phase_deg)
{
	if (!SetupData.PH_Corr) return;

	// Преобразование градусов в радианы (коэффициент коррекции)
	// Для малых углов: k ≈ sin(φ) ≈ φ [рад]
	const float k = phase_deg * (M_PI / 180.0f);

	// Быстрый выход если коэффициент пренебрежимо мал
	if (fabsf(k) < 0.001f) return;

	// Обработка буфера попарно (I и Q идут подряд)
	for (uint32_t n = 0; n < samples; n += 2)
	{
		// Загрузка значений в float для точности вычислений
		float i_val = (float)iq_buffer[n];
		float q_val = (float)iq_buffer[n + 1];

		// Применение коррекции к Q-каналу: Q' = Q - k·I
		{
			float q_new = q_val - k * i_val;

			// Клиппинг в диапазон int16
			if (q_new > 32767.0f)
			{
				q_new = 32767.0f;
			}
			else if (q_new < -32768.0f)
			{
				q_new = -32768.0f;
			}

			// Запись результата (I-канал остаётся без изменений)
			iq_buffer[n + 1] = (int16_t)q_new;
		}
	}
}

// -----------------------------------------------------------------------------
// SSB демодуляция
// iq          - входной буфер I/Q данных (формат: I,Q,I,Q,... int16)
// audio       - выходной буфер аудиосигнала (int16)
// samples     - количество элементов во входном буфере iq
// is_usb_mode - флаг режима: 1=USB (I-Q), 0=LSB (I+Q)
//
// Алгоритм:
// 1. Разделение входного потока I/Q на два массива (I и Q) и перевод в float
// 2. FIR фильтрация I и Q каналов (CMSIS-DSP) с использованием in-place буферов
// 3. SSB демодуляция:
//      USB = I - Q
//      LSB = I + Q
// 4. Ограничение уровня сигнала и преобразование в int16
//
// Оптимизация:
// - FIR выполняется "in-place" (результат записывается обратно в iBuf/qBuf)
// - убраны промежуточные буферы iF/qF
// - уменьшается количество операций чтения/записи памяти
// - снижена нагрузка на CPU (особенно на Cortex-M7)
// -----------------------------------------------------------------------------
void DSP_SSB_Process(int16_t *iq, int16_t *audio, uint32_t samples, uint8_t is_usb_mode)
{
    uint32_t n = samples / 2;
    if (n > DSP_SSB_BLOCK_SIZE) n = DSP_SSB_BLOCK_SIZE;

    // Разделение I и Q компонентов с преобразованием в float
    for (uint32_t i = 0; i < n; i++)
    {
        iBuf[i] = (float)iq[i * 2];
        qBuf[i] = (float)iq[i * 2 + 1];
    }

    // FIR фильтрация (in-place)
    arm_fir_f32(&fir_I_hr, iBuf, iBuf, n);
    arm_fir_f32(&fir_Q_hi, qBuf, qBuf, n);

    // SSB демодуляция
    if (is_usb_mode)
    {
        for (uint32_t i = 0; i < n; i++)
        {
            float s = iBuf[i] - qBuf[i];

            if (s > 32767.0f) s = 32767.0f;
            else if (s < -32768.0f) s = -32768.0f;

            audio[i] = (int16_t)s;
        }
    }
    else
    {
        for (uint32_t i = 0; i < n; i++)
        {
            float s = iBuf[i] + qBuf[i];

            if (s > 32767.0f) s = 32767.0f;
            else if (s < -32768.0f) s = -32768.0f;

            audio[i] = (int16_t)s;
        }
    }
}

// -----------------------------------------------------------------------------
// Демодуляция CW с учётом смещённого комплексного FIR фильтра
//
// iq      - входной буфер I/Q данных (формат: I,Q,I,Q,... int16)
// audio   - выходной буфер аудиосигнала (int16)
// samples - количество элементов во входном буфере iq
//
// Алгоритм:
// 1. Разделение входного потока I/Q на два массива (I и Q) и перевод в float
// 2. FIR фильтрация I и Q каналов с использованием комплексного узкополосного
//    CW фильтра (с центральной частотой +/- DSP_CW_PITCH_HZ)
// 3. Демодуляция фазинг-методом: audio = I - Q
//    (для CW используем аналогично USB, т.к. фильтр уже сдвинут)
// 4. Ограничение уровня сигнала и преобразование в int16
//
// Особенности:
// - Знак сдвига частоты определяется переменной cw_pitch_sign
// - FIR выполняется "in-place" (результат записывается обратно в cw_iBuf/cw_qBuf)
// - Фильтр учитывает сдвиг центральной частоты, что позволяет
//   демодулировать сигналы выше или ниже несущей в зависимости от диапазона
// - Убраны промежуточные буферы для снижения нагрузки на CPU
// -----------------------------------------------------------------------------
void DSP_CW_Process(int16_t *iq, int16_t *audio, uint32_t samples)
{
    uint32_t n = samples / 2;
    if (n > DSP_SSB_BLOCK_SIZE) n = DSP_SSB_BLOCK_SIZE;

    for (uint32_t i = 0; i < n; i++)
    {
        cw_iBuf[i] = (float)iq[i * 2];
        cw_qBuf[i] = (float)iq[i * 2 + 1];
    }

    arm_fir_f32(&fir_I_cw, cw_iBuf, cw_iBuf, n);
    arm_fir_f32(&fir_Q_cw, cw_qBuf, cw_qBuf, n);

    for (uint32_t i = 0; i < n; i++)
    {
        float s = cw_iBuf[i] - cw_qBuf[i];

        if (s > 32767.0f) s = 32767.0f;
        else if (s < -32768.0f) s = -32768.0f;

        audio[i] = (int16_t)s;
    }
}

// -----------------------------------------------------------------------------
// Демодуляция FM (узкополосная, NFM)
//
// iq      - входной буфер I/Q (формат: I,Q,I,Q,... int16)
// audio   - выходной буфер аудио (int16)
// samples - количество элементов во входном буфере iq
//
// Алгоритм: кросс-произведение соседних I/Q — FM дискриминатор без arctan.
//
//   cross(n) = I(n-1)*Q(n) - Q(n-1)*I(n)
//
// Для нормированных входных сигналов (амплитуда = 1) cross(n) ≈ sin(Δφ(n)),
// где Δφ(n) — мгновенное изменение фазы за один отсчёт.
// При малых отклонениях sin(Δφ) ≈ Δφ = 2π * f_inst / Fs,
// откуда f_inst = cross * Fs / (2π).
//
// Масштабирование к диапазону int16:
//   scale = Fs / (2π * DSP_FM_DEVIATION_HZ) * 32767
//
// После дискриминатора применяется ФНЧ (DSP_FM_AUDIO_BW = 3000 Гц)
// для подавления высокочастотных составляющих.
// AGC обрабатывает итоговый аудиосигнал штатно.
// -----------------------------------------------------------------------------
void DSP_FM_Process(int16_t *iq, int16_t *audio, uint32_t samples)
{
    uint32_t n = samples / 2;
    if (n > DSP_SSB_BLOCK_SIZE) n = DSP_SSB_BLOCK_SIZE;

    // Масштаб: нормированный cross → int16 при максимальном отклонении
    const float scale = (DSP_SAMPLE_RATE / (2.0f * (float)M_PI * DSP_FM_DEVIATION_HZ)) * 32767.0f;

    for (uint32_t i = 0; i < n; i++)
    {
        float fi = (float)iq[i * 2];
        float fq = (float)iq[i * 2 + 1];

        // 2nd-order Butterworth IQ пред-фильтр (fc = DSP_FM_IQ_LPF_HZ)
        // Ограничивает шумовую полосу до ±6 кГц перед дискриминатором
        float fi_f = fm_bpf_b0*fi + fm_bpf_b1*fm_bpf_I_x1 + fm_bpf_b2*fm_bpf_I_x2
                   - fm_bpf_a1*fm_bpf_I_y1 - fm_bpf_a2*fm_bpf_I_y2;
        fm_bpf_I_x2 = fm_bpf_I_x1; fm_bpf_I_x1 = fi;
        fm_bpf_I_y2 = fm_bpf_I_y1; fm_bpf_I_y1 = fi_f;

        float fq_f = fm_bpf_b0*fq + fm_bpf_b1*fm_bpf_Q_x1 + fm_bpf_b2*fm_bpf_Q_x2
                   - fm_bpf_a1*fm_bpf_Q_y1 - fm_bpf_a2*fm_bpf_Q_y2;
        fm_bpf_Q_x2 = fm_bpf_Q_x1; fm_bpf_Q_x1 = fq;
        fm_bpf_Q_y2 = fm_bpf_Q_y1; fm_bpf_Q_y1 = fq_f;

        // FM дискриминатор с нормировкой по амплитуде² (amplitude-independent)
        float cross = fm_i_prev * fq_f - fm_q_prev * fi_f;
        float norm  = fi_f * fi_f + fq_f * fq_f;

        fm_i_prev = fi_f;
        fm_q_prev = fq_f;

        float s = (norm > 1.0f) ? (cross / norm * scale) : 0.0f;

        // 1st-order IIR LPF (fc = DSP_FM_AUDIO_BW)
        fm_lpf_iir += fm_lpf_alpha * (s - fm_lpf_iir);
        s = fm_lpf_iir;

        // DC-блокиратор: убирает постоянную составляющую от расстройки VFO
        float s_dc = DSP_FM_DC_ALPHA * (fm_dc_y_prev + s - fm_dc_x_prev);
        fm_dc_x_prev = s;
        fm_dc_y_prev = s_dc;
        s = s_dc;

        if (s > 32767.0f) s = 32767.0f;
        else if (s < -32768.0f) s = -32768.0f;
        audio[i] = (int16_t)s;
    }
}

// -----------------------------------------------------------------------------
// Демодуляция AM (FIR-фильтр 6 кГц + детектор огибающей + DC-блокиратор)
//
// iq      - входной буфер I/Q (формат: I,Q,I,Q,... int16)
// audio   - выходной буфер аудио (int16)
// samples - количество элементов во входном буфере iq
//
// Алгоритм:
// 1. Разделение I/Q и перевод в float
// 2. FIR-фильтрация I и Q (НЧ 3 кГц) для ограничения полосы до ±3 кГц
// 3. Детектор огибающей: env = sqrt(I² + Q²)
// 4. IIR DC-блокиратор удаляет несущую
// 5. Масштабирование ×2 и клиппинг
// -----------------------------------------------------------------------------
void DSP_AM_Process(int16_t *iq, int16_t *audio, uint32_t samples)
{
    uint32_t n = samples / 2;
    if (n > DSP_SSB_BLOCK_SIZE) n = DSP_SSB_BLOCK_SIZE;

    // 1. Разделение I/Q + перевод в float
    for (uint32_t i = 0; i < n; i++)
    {
        am_iBuf[i] = (float)iq[i * 2];
        am_qBuf[i] = (float)iq[i * 2 + 1];
    }

    // 2. FIR-фильтрация I и Q (НЧ 3 кГц)
    arm_fir_f32(&fir_I_am, am_iBuf, am_iBuf, n);
    arm_fir_f32(&fir_Q_am, am_qBuf, am_qBuf, n);

    // 3-5. Детектор огибающей + DC-блокиратор + масштабирование
    for (uint32_t i = 0; i < n; i++)
    {
        // Огибающая
        float env = sqrtf(am_iBuf[i] * am_iBuf[i] + am_qBuf[i] * am_qBuf[i]);

        // IIR DC-блокиратор: удаляем несущую
        am_dc_state = DSP_AM_DC_ALPHA * am_dc_state + (1.0f - DSP_AM_DC_ALPHA) * env;
        float s = (env - am_dc_state) * 2.0f;

        // Клиппинг
        if (s > 32767.0f) s = 32767.0f;
        else if (s < -32768.0f) s = -32768.0f;

        audio[i] = (int16_t)s;
    }
}

// -----------------------------------------------------------------------------
// Обработка блока с AGC (исправленная версия)
// buffer  - буфер int16 аудио
// samples - количество сэмплов
// -----------------------------------------------------------------------------
void DSP_AGC_Process(int16_t *buffer, uint32_t samples)
{
    uint32_t i;
    float sample, out, gain;

    /* --------------------------------------------------------------------------
     * Если АРУ выключена — применяем последнее усиление и выходим
     * -------------------------------------------------------------------------- */
    if (!SetupData.AGC)
    {
        gain = agc_state.gain_linear;  /* <- используем последнее значение гейна */

        for (i = 0; i < samples; i++)
        {
            sample = (float)buffer[i] * (1.0f / 32768.0f);
            out = sample * gain;

            if (out > 1.0f) out = 1.0f;
            else if (out < -1.0f) out = -1.0f;

            buffer[i] = (int16_t)(out * 32767.0f);
        }
        return;
    }

    /* --------------------------------------------------------------------------
     * Основной код АРУ (без изменений)
     * -------------------------------------------------------------------------- */
    float env_avg = agc_state.envelope_avg;
    uint32_t hang = agc_state.hang_counter;
    float env, alpha_a, alpha_d, thresh_lin, max_gain, min_gain, required_gain;
    const float noise_gate = 0.001f;

    gain = agc_state.gain_linear;
    alpha_a = agc_state.alpha_attack;
    alpha_d = agc_state.alpha_decay;
    thresh_lin = agc_state.thresh_lin;
    max_gain = agc_state.max_gain_lin;
    min_gain = agc_state.min_gain_lin;

    for (i = 0; i < samples; i++)
    {
        sample = (float)buffer[i] * (1.0f / 32768.0f);
        env = fabsf(sample);

        if (env > env_avg)
            env_avg += alpha_a * (env - env_avg);
        else
            env_avg += alpha_d * (env - env_avg);

        if (env_avg < noise_gate)
            env_avg = noise_gate;

        required_gain = thresh_lin / (env_avg + 1e-9f);
        if (required_gain > max_gain) required_gain = max_gain;
        if (required_gain < min_gain) required_gain = min_gain;

        if (env_avg > thresh_lin * 1.5f)
            hang = agc_state.hang_time_samples;
        else if (hang > 0)
        {
            hang--;
            if (required_gain > gain)
                required_gain = gain;
        }

        if (required_gain < gain)
            gain += alpha_a * (required_gain - gain);
        else
            gain += alpha_d * (required_gain - gain);

        out = sample * gain;
        if (out > 1.0f) out = 1.0f;
        else if (out < -1.0f) out = -1.0f;

        buffer[i] = (int16_t)(out * 32767.0f);
    }

    agc_state.gain_linear = gain;
    agc_state.envelope_avg = env_avg;
    agc_state.hang_counter = hang;
}

// -----------------------------------------------------------------------------
// Расчёт уровня для S-метра по готовому спектру в дБ
// С динамическими границами полосы
// -----------------------------------------------------------------------------
uint8_t DSP_Calc_SMeter_FromSpectrum(const float *spectrum_mag, uint32_t fft_size,
                                     const DSP_SMeter_SearchParams_t *params)
{
    // Быстрая проверка
    if (!spectrum_mag || fft_size == 0 || !params) return 0;

    const float fs = DSP_SAMPLE_RATE;

    // 1. Применяем сдвиг к границам
    float f_start = params->f_start_hz + params->shift_hz;
    float f_end   = params->f_end_hz   + params->shift_hz;

    // 2. Пересчёт границ в индексы массива (с учётом FFT-shift: 0 Гц в центре)
    // Формула: idx = (freq + Fs/2) / Fs * fft_size
    int idx_start = (int)((f_start + fs/2.0f) / fs * (float)fft_size);
    int idx_end   = (int)((f_end   + fs/2.0f) / fs * (float)fft_size);

    // Защита от выхода за границы
    if (idx_start < 0) idx_start = 0;
    if (idx_end >= (int)fft_size) idx_end = fft_size - 1;
    if (idx_start >= idx_end) return 0;

    // 3. Поиск пика — максимально быстро
    float peak_db = spectrum_mag[idx_start];

    for (int i = idx_start + 1; i <= idx_end; i++)
    {
        if (spectrum_mag[i] > peak_db)
            peak_db = spectrum_mag[i];
    }

    // 4. Быстрый порог отсечки
    if (peak_db < -120.0f) return 0;

    // 5. Калибровка и расчёт позиции
    float rel_to_s9 = peak_db + SetupData.SMetr_corr;
    uint8_t position;

    if (rel_to_s9 < -48.0f)
    {
        position = 0;  // Ниже S1
    }
    else if (rel_to_s9 < 0.0f)
    {
        // S1...S9: шаг 6 дБ
        position = 1 + (uint8_t)((rel_to_s9 + 48.0f) * 0.1666667f);
        if (position > 9) position = 9;
    }
    else
    {
        // Выше S9: шаг 10 дБ
        position = 9 + (uint8_t)(rel_to_s9 * 0.1f);
        if (position > 15) position = 15;
    }

    // 6. «Лёгкое» сглаживание — быстрый отклик без задержек
    static uint8_t s_smooth = 0;

    if (position > s_smooth + 2)
        s_smooth = position;
    else if (position < s_smooth - 1)
        s_smooth = position;
    else if (position > s_smooth)
        s_smooth++;
    else if (position < s_smooth)
        s_smooth--;

    return s_smooth;
}

// ============================================================================
// Notch Filter: тестовая версия
// ============================================================================

volatile bool dsp_notch_enabled = false;
DSP_Notch_State_t dsp_notch_states[DSP_NOTCH_COUNT] = {0};

// -----------------------------------------------------------------------------
// Расчёт коэффициентов биквадратного режекторного фильтра
// Использует альтернативную формулировку для лучшей численной стабильности
// -----------------------------------------------------------------------------
static void _Notch_CalcCoeffs(float freq_hz, float *b0, float *b1, float *b2, float *a1, float *a2)
{
    const float Q = DSP_NOTCH_Q_FACTOR;

    // Нормированная частота
    float w0 = 2.0f * M_PI * freq_hz / DSP_SAMPLE_RATE;
    float cos_w0 = cosf(w0);
    float sin_w0 = sinf(w0);

    // Более устойчивый расчёт alpha через тангенс (избегаем деления на малое)
    float alpha = sin_w0 / (2.0f * Q);

    // Предварительный расчёт с повышенной точностью
    float a0 = 1.0f + alpha;
    float a0_inv = 1.0f / a0;

    // Коэффициенты числителя (нули на единичной окружности)
    *b0 = a0_inv;
    *b1 = -2.0f * cos_w0 * a0_inv;
    *b2 = a0_inv;

    // Коэффициенты знаменателя (полюса)
    *a1 = *b1;  // Для notch: a1 = b1
    *a2 = (1.0f - alpha) * a0_inv;
    // dc_gain для этой формулировки всегда равен 1.0 аналитически:
    // (b0+b1+b2) = (2-2*cos_w0)/(1+alpha) = (1+a1+a2), нормировка не нужна
}

// -----------------------------------------------------------------------------
// Установка частот подавления для каскадных нотч-фильтров
//
// Параметры:
// freqs_hz - массив частот [Гц] для подавления (count элементов)
//            каждая частота должна быть в диапазоне DSP_SSB_B0...DSP_SSB_BW
// count    - количество активных нотчей (0..DSP_NOTCH_COUNT)
//            слоты [count..DSP_NOTCH_COUNT-1] будут переведены в прозрачный режим
//
// Примечание:
// Вызывать при изменении набора помех, не в реальном времени.
// Гистерезис 10 Гц предотвращает лишние пересчёты при флуктуациях пиков.
// -----------------------------------------------------------------------------
void DSP_Notch_SetFreqs(const float *freqs_hz, uint8_t count)
{
    for (uint8_t i = 0; i < DSP_NOTCH_COUNT; i++)
    {
        float freq_hz = (i < count) ? freqs_hz[i] : 0.0f;
        float old_freq = dsp_notch_states[i].notch_freq_hz;

        // Если частота вне рабочего диапазона — слот неактивен (прозрачный режим)
        if (freq_hz < DSP_SSB_B0 || freq_hz > DSP_SSB_BW)
        {
            if (old_freq >= DSP_SSB_B0)
            {
                // Выключаем только если был активен — сброс состояний обязателен
                dsp_notch_states[i].b0 = 1.0f;
                dsp_notch_states[i].b1 = 0.0f;
                dsp_notch_states[i].b2 = 0.0f;
                dsp_notch_states[i].a1 = 0.0f;
                dsp_notch_states[i].a2 = 0.0f;
                dsp_notch_states[i].notch_freq_hz = 0.0f;
                dsp_notch_states[i].x1 = 0.0f; dsp_notch_states[i].x2 = 0.0f;
                dsp_notch_states[i].y1 = 0.0f; dsp_notch_states[i].y2 = 0.0f;
            }
            continue;
        }

        // Гистерезис: не пересчитываем если сдвиг меньше 10 Гц
        if (old_freq >= DSP_SSB_B0 && fabsf(freq_hz - old_freq) < 10.0f)
            continue;

        _Notch_CalcCoeffs(freq_hz,
            &dsp_notch_states[i].b0, &dsp_notch_states[i].b1, &dsp_notch_states[i].b2,
            &dsp_notch_states[i].a1, &dsp_notch_states[i].a2);
        dsp_notch_states[i].notch_freq_hz = freq_hz;

        dsp_notch_states[i].x1 = 0.0f; dsp_notch_states[i].x2 = 0.0f;
        dsp_notch_states[i].y1 = 0.0f; dsp_notch_states[i].y2 = 0.0f;
    }
}

// -----------------------------------------------------------------------------
// Обработка аудио: биквадратный режекторный фильтр
//
// Алгоритм:
// 1. Если фильтр выключен или частота = 0 — быстрый выход
// 2. Прямая форма I: y[n] = b0*x[n] + b1*x[n-1] + b2*x[n-2] - a1*y[n-1] - a2*y[n-2]
// 3. Клиппинг результата в диапазон int16
//
// Параметры:
// audio   - буфер аудиосэмплов после демодуляции [int16]
// samples - количество сэмплов в буфере
//
// Примечание:
// - Функция оптимизирована для real-time: минимум проверок в цикле
// - Коэффициенты кэшируются в локальные переменные для скорости
// -----------------------------------------------------------------------------
void DSP_Notch_ProcessAudio(int16_t *audio, uint32_t samples)
{
    if (!dsp_notch_enabled) return;

    // Применяем каскадно все активные нотч-фильтры
    for (uint8_t n = 0; n < DSP_NOTCH_COUNT; n++)
    {
        DSP_Notch_State_t *s = &dsp_notch_states[n];
        if (s->notch_freq_hz < DSP_SSB_B0) continue;  // слот неактивен — пропускаем

        // Кэшируем коэффициенты и состояния в локальные переменные
        const float b0 = s->b0, b1 = s->b1, b2 = s->b2;
        const float a1 = s->a1, a2 = s->a2;
        float x1 = s->x1, x2 = s->x2;
        float y1 = s->y1, y2 = s->y2;

        // Прямая форма I (Direct Form I): y[n] = b0*x[n] + b1*x[n-1] + b2*x[n-2] - a1*y[n-1] - a2*y[n-2]
        for (uint32_t i = 0; i < samples; i++)
        {
            float x = (float)audio[i];
            float y = b0*x + b1*x1 + b2*x2 - a1*y1 - a2*y2;
            x2 = x1; x1 = x;
            y2 = y1; y1 = y;
            if (y > 32767.0f) y = 32767.0f;
            else if (y < -32768.0f) y = -32768.0f;
            audio[i] = (int16_t)y;
        }

        s->x1 = x1; s->x2 = x2;
        s->y1 = y1; s->y2 = y2;
    }
}
