/*
 * spectrum.c
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 07-04-2026
 *
 * Модуль вычисления и отображения спектра SDR.
 */

#include "spectrum.h"
#include "usb_cdc.h"
#include "st7789.h"
#include "dac_dma.h"
#include "dsp.h"
#include "programm.h"
#include "arm_math.h"
#include <math.h>
#include <string.h>

__attribute__((section(".RAM_D2"), aligned(32)))
static float32_t fft_buf[FFT_SIZE*2U];

__attribute__((section(".RAM_D2")))
static float32_t spectrum_mag[FFT_FULL];

__attribute__((section(".RAM_D2")))
static float32_t spectrum_smoothed[FFT_FULL];

__attribute__((section(".RAM_D2")))
static float32_t window[FFT_SIZE];

__attribute__((section(".RAM_D2"), aligned(32)))
static uint16_t spectrum_fb[SPECTRUM_HEIGHT][SPECTRUM_WIDTH];

__attribute__((section(".RAM_D2"), aligned(32)))
int16_t iq_for_spectrum[FFT_SIZE * 2];
static uint32_t iq_idx = 0;

static arm_cfft_instance_f32 fft_inst;

// Счетчик задержки обновления индикатора S-метра
volatile uint32_t tick_s_meter = 0;
// Флаги синхронизации
volatile bool spectrum_calc_ready = false; // Расчёт завершён, можно рисовать
volatile bool spectrum_draw_busy = false;  // Идёт отрисовка
// Индекс базы для кольцевого буфера водопада
static uint32_t wf_base_row = 0;

// -----------------------------------------------------------------------------
// Вспомогательная функция: нарисовать вертикальную линию с подложкой
// buf   - линейный буфер кадра [0..SPECTRUM_HEIGHT*SPECTRUM_WIDTH-1]
// width - ширина экрана (SPECTRUM_WIDTH)
// x     - X-координата линии (0..width-1)
// y     - Y-координата начала линии
// h     - высота линии
// color - цвет линии (RGB565)
// -----------------------------------------------------------------------------
static inline void _DrawVLineOverlay(uint16_t *buf, uint32_t width, uint32_t x, uint32_t y, uint32_t h, uint16_t color)
{
	if (x >= width) return;

	for (uint32_t dy = 0; dy < h; dy++)
	{
		uint32_t idx = (y + dy) * width + x;
		if (idx >= width * SPECTRUM_HEIGHT) continue;

		// Сам маркер — ЧЁРНЫЙ (внутри)
		buf[idx] = OVERLAY_BG;  // BLACK

		// Края — ЖЁЛТЫЕ (для контраста)
		if (x > 0)      buf[idx - 1] = color;  // YELLOW слева
		if (x < width-1) buf[idx + 1] = color;  // YELLOW справа
	}
}

// -----------------------------------------------------------------------------
// Вспомогательная функция: нарисовать вертикальную линию 1 пиксель (красная, без обводки)
// Для центральной несущей FM/AM и якорной стороны SSB
// -----------------------------------------------------------------------------
static inline void _DrawVLineOverlay_RedSingle(uint16_t *buf, uint32_t width, uint32_t x, uint32_t y, uint32_t h)
{
    if (x >= width) return;

    for (uint32_t dy = 0; dy < h; dy++)
    {
        uint32_t idx = (y + dy) * width + x;
        if (idx >= width * SPECTRUM_HEIGHT) continue;

        // Только красный пиксель, без обводки — ширина 1 пиксель
        buf[idx] = RED;
    }
}

// -----------------------------------------------------------------------------
// Отрисовка маркеров полосы пропускания для текущего режима
// Вызывается из Spectrum_UpdateDisplay() после заполнения draw_buf
// -----------------------------------------------------------------------------
static void _DrawBandwidthOverlay(uint16_t *draw_buf)
{
    float ft_offset = freetune_enabled ? (float)freetune_offset_hz : 0.0f;
    uint8_t mode = BandsArray[BandIndex].bandMode;

    // CW: одна линия на частоте питча (+/-600 Гц) — чёрная с жёлтой обводкой
    if (mode == CW)
    {
        float cw_freq = ft_offset + DSP_CW_PITCH_HZ * (float)cw_pitch_sign;
        uint32_t bin = (uint32_t)((cw_freq + DSP_SAMPLE_RATE/2.0f) / DSP_SAMPLE_RATE * SPECTRUM_WIDTH);
        _DrawVLineOverlay(draw_buf, SPECTRUM_WIDTH, bin, OVERLAY_Y, OVERLAY_H, YELLOW);
    }
    // FM: границы девиации (чёрные с жёлтой обводкой) + центр (красный, 1 пиксель)
    else if (mode == FM)
    {
        // Границы +/-2500 Гц — чёрные с жёлтой обводкой
        uint32_t bin_lo = (uint32_t)((ft_offset - DSP_FM_DEVIATION_HZ + DSP_SAMPLE_RATE/2.0f) / DSP_SAMPLE_RATE * SPECTRUM_WIDTH);
        uint32_t bin_hi = (uint32_t)((ft_offset + DSP_FM_DEVIATION_HZ + DSP_SAMPLE_RATE/2.0f) / DSP_SAMPLE_RATE * SPECTRUM_WIDTH);
        _DrawVLineOverlay(draw_buf, SPECTRUM_WIDTH, bin_lo, OVERLAY_Y, OVERLAY_H, YELLOW);
        _DrawVLineOverlay(draw_buf, SPECTRUM_WIDTH, bin_hi, OVERLAY_Y, OVERLAY_H, YELLOW);

        // Центр (несущая) — красная линия, ширина 1 пиксель
        uint32_t bin_center = (uint32_t)((ft_offset + DSP_SAMPLE_RATE/2.0f) / DSP_SAMPLE_RATE * SPECTRUM_WIDTH);
        _DrawVLineOverlay_RedSingle(draw_buf, SPECTRUM_WIDTH, bin_center, OVERLAY_Y, OVERLAY_H);
    }
    // AM: границы полосы ±3 кГц + центр (красный, 1 пиксель)
    else if (mode == AM)
    {
        // Границы +/-(DSP_AM_BW/2) = ±3000 Гц — чёрные с жёлтой обводкой
        float am_half_bw = DSP_AM_BW / 2.0f;

        uint32_t bin_lo = (uint32_t)((ft_offset - am_half_bw + DSP_SAMPLE_RATE/2.0f) / DSP_SAMPLE_RATE * SPECTRUM_WIDTH);
        uint32_t bin_hi = (uint32_t)((ft_offset + am_half_bw + DSP_SAMPLE_RATE/2.0f) / DSP_SAMPLE_RATE * SPECTRUM_WIDTH);
        _DrawVLineOverlay(draw_buf, SPECTRUM_WIDTH, bin_lo, OVERLAY_Y, OVERLAY_H, YELLOW);
        _DrawVLineOverlay(draw_buf, SPECTRUM_WIDTH, bin_hi, OVERLAY_Y, OVERLAY_H, YELLOW);

        // Центр (несущая) — красная линия, ширина 1 пиксель
        uint32_t bin_center = (uint32_t)((ft_offset + DSP_SAMPLE_RATE/2.0f) / DSP_SAMPLE_RATE * SPECTRUM_WIDTH);
        _DrawVLineOverlay_RedSingle(draw_buf, SPECTRUM_WIDTH, bin_center, OVERLAY_Y, OVERLAY_H);
    }
    // SSB (USB/LSB): две границы, якорная сторона выделена красным
    else if (mode == USB || mode == LSB)
    {
        float f_half_bw = DSP_SSB_BW / 2.0f;
        float f_center = 0.0f;

        if (mode == USB)
            f_center = ft_offset + (DSP_SSB_B0 + DSP_SSB_BW) / 2.0f;
        else
            f_center = ft_offset - (DSP_SSB_B0 + DSP_SSB_BW) / 2.0f;

        uint32_t bin1 = (uint32_t)((f_center - f_half_bw + DSP_SAMPLE_RATE/2.0f) / DSP_SAMPLE_RATE * SPECTRUM_WIDTH);
        uint32_t bin2 = (uint32_t)((f_center + f_half_bw + DSP_SAMPLE_RATE/2.0f) / DSP_SAMPLE_RATE * SPECTRUM_WIDTH);

        if (mode == USB)
        {
            // USB: якорь — нижняя граница (ближе к 0 Гц)
            // Сначала рисуем чёрную с жёлтой обводкой
            _DrawVLineOverlay(draw_buf, SPECTRUM_WIDTH, bin1, OVERLAY_Y, OVERLAY_H, YELLOW);
            // Потом поверх — красную 1 пиксель (акцент на якоре)
            _DrawVLineOverlay_RedSingle(draw_buf, SPECTRUM_WIDTH, bin1, OVERLAY_Y, OVERLAY_H);

            // Дальняя граница — только чёрная с жёлтой обводкой
            _DrawVLineOverlay(draw_buf, SPECTRUM_WIDTH, bin2, OVERLAY_Y, OVERLAY_H, YELLOW);
        }
        else // LSB
        {
            // LSB: дальняя граница — только чёрная с жёлтой обводкой
            _DrawVLineOverlay(draw_buf, SPECTRUM_WIDTH, bin1, OVERLAY_Y, OVERLAY_H, YELLOW);

            // Якорь — верхняя граница (ближе к 0 Гц)
            // Сначала чёрная с жёлтой обводкой
            _DrawVLineOverlay(draw_buf, SPECTRUM_WIDTH, bin2, OVERLAY_Y, OVERLAY_H, YELLOW);
            // Потом поверх — красная 1 пиксель
            _DrawVLineOverlay_RedSingle(draw_buf, SPECTRUM_WIDTH, bin2, OVERLAY_Y, OVERLAY_H);
        }
    }
}

// -----------------------------------------------------------------------------
// Инициализация водопада
// -----------------------------------------------------------------------------
void Spectrum_Init(void)
{
	arm_cfft_init_f32(&fft_inst, FFT_SIZE);

	for(uint32_t i = 0; i < FFT_SIZE; i++)
	{
	    float32_t x = (2.0f * M_PI * i) / (FFT_SIZE - 1U);

	    window[i] =
	        0.35875f
	      - 0.48829f * cosf(x)
	      + 0.14128f * cosf(2.0f * x)
	      - 0.01168f * cosf(3.0f * x);
	}

	memset(spectrum_smoothed, 0, sizeof(spectrum_smoothed));
	memset(spectrum_fb, 0, sizeof(spectrum_fb));
}

// -----------------------------------------------------------------------------
// Цветовая насыщенность водопада
// -----------------------------------------------------------------------------
static uint16_t AmpToColor(float32_t db)
{
	// Инвертируем знак при приведении к float
	// Во флеш хранятся модули: 30 в -30.0f, 120 в -120.0f
	float top_f   = -((float)SetupData.plotTop);
	float range_f = -((float)SetupData.plotRange);

	// Ограничение снизу (шумовой пол)
	if (db <= range_f) return 0x000F;

	// Ограничение сверху (насыщение)
	if (db >= top_f) return 0xFFFF;

	// Нормализация: t = 0.0 (на range) ... 1.0 (на top)
	float t = (db - range_f) / (top_f - range_f);

	// Формирование цвета в формате RGB565
	// R: 5 бит (0-31), G: 6 бит (0-63), B: 5 бит (0-31)
	uint8_t r = (uint8_t)(t * 31.0f);
	uint8_t g = (uint8_t)(t * 63.0f);
	uint8_t b = (uint8_t)(15.0f + t * (31.0f - 15.0f));

	return (uint16_t)((r << 11) | (g << 5) | b);
}

// -----------------------------------------------------------------------------
// Отправка I/Q пар в буфер спектра
// iq    - буфер формата [I,Q,I,Q,...] int16
// pairs - количество I/Q пар
// -----------------------------------------------------------------------------
void FeedSpectrum(int16_t *iq, uint32_t pairs)
{
    for (uint32_t i = 0; i < pairs; i++)
    {
        iq_for_spectrum[iq_idx*2]   = iq[i*2];
        iq_for_spectrum[iq_idx*2+1] = iq[i*2+1];
        iq_idx = (iq_idx + 1) & (FFT_SIZE - 1);
        if (iq_idx == 0) spectrum_ready = true;
    }
}

// -----------------------------------------------------------------------------
// Быстрый расчёт спектра (FFT, dB, S-метр, подготовка строки водопада)
// -----------------------------------------------------------------------------
void Spectrum_Calculate(void)
{
    // 1. Копирование входных данных
    static int16_t fft_input[FFT_SIZE * 2]
        __attribute__((section(".RAM_D2"), aligned(32)));

    __disable_irq();
    memcpy(fft_input, iq_for_spectrum, FFT_SIZE * 2 * sizeof(int16_t));
    spectrum_ready = false;
    __enable_irq();

    // 2. Подготовка FFT буфера (Blackman-Harris + нормализация)
    const float32_t norm = 32768.0f; // нормализация I/Q +/-1
    float32_t i_val = 0.0f;
    float32_t q_val = 0.0f;
    float32_t w = 0.0f;

    for(uint32_t i = 0; i < FFT_SIZE; i++)
    {
        i_val = (float32_t)fft_input[i*2] / norm;
        // Панорама/водопад — в ориентации, к которой привыкли (зеркало от сырых I/Q).
        // Галка Swap IQ UAC1 на панораму не влияет.
        q_val = -(float32_t)fft_input[i*2+1] / norm;
        w = window[i];

        fft_buf[i*2]   = i_val * w;
        fft_buf[i*2+1] = q_val * w;
    }

    // 3. FFT
    arm_cfft_f32(&fft_inst, fft_buf, 0U, 1U);

    // 4. Амплитуда → dB без sqrt, с динамическим ограничением
    float32_t db_max = -1000.0f;

    for(uint32_t i = 0; i < FFT_FULL; i++)
    {
        uint32_t src = (i + FFT_SIZE/2U) % FFT_SIZE;  // FFT-shift
        float32_t re = fft_buf[src*2];
        float32_t im = fft_buf[src*2+1];
        float32_t power = re*re + im*im;
        float32_t db = 10.0f * log10f(power + 1e-20f) - 30.0f; // Компенсация окна
        if(db > db_max) db_max = db;
        spectrum_mag[i] = db; // Временно сохраняем
    }

    // динамический верх спектра
    float top_f   = db_max + 3.0f;
    float range_f = -((float)SetupData.plotRange);

    // сглаживание
    for(uint32_t i = 0; i < FFT_FULL; i++)
    {
        float db = spectrum_mag[i];
        if(db < range_f) db = range_f;
        if(db > top_f) db = top_f;

        // адаптивное сглаживание
        float alpha = SMOOTH_ALPHA;

        spectrum_smoothed[i] = alpha * db + (1.0f - alpha) * spectrum_smoothed[i];
        spectrum_mag[i] = spectrum_smoothed[i];
    }

    // 5. S-метр — расчёт в полосе текущего режима с учётом freetune
    DSP_SMeter_SearchParams_t sm_params = {0};
	uint8_t mode = BandsArray[BandIndex].bandMode;

	sm_params.shift_hz = freetune_enabled ? (float)freetune_offset_hz : 0.0f;

	float half_bw = 0.0f;

	switch (mode)
	{
		case USB:
			sm_params.f_start_hz = DSP_SSB_B0;          // +250 Гц
			sm_params.f_end_hz   = DSP_SSB_BW;          // +2700 Гц
			break;
		case LSB:
			sm_params.f_start_hz = -DSP_SSB_BW;         // -2700 Гц
			sm_params.f_end_hz   = -DSP_SSB_B0;         // -250 Гц
			break;
		case CW:
			// CW: полоса вокруг питча с учётом знака
			float pitch = DSP_CW_PITCH_HZ * (float)cw_pitch_sign;
			half_bw = DSP_CW_BW * 0.5f;
			sm_params.f_start_hz = pitch - half_bw;     // например, +350 Гц
			sm_params.f_end_hz   = pitch + half_bw;     // например, +850 Гц
			break;
		case AM:
			// AM: симметричная полоса ±3 кГц
			half_bw = DSP_AM_BW * 0.5f;
			sm_params.f_start_hz = -half_bw;            // -3000 Гц
			sm_params.f_end_hz   =  half_bw;            // +3000 Гц
			break;
		case FM:
			// FM: полоса девиации ±2.5 кГц
			sm_params.f_start_hz = -DSP_FM_DEVIATION_HZ; // -2500 Гц
			sm_params.f_end_hz   =  DSP_FM_DEVIATION_HZ; // +2500 Гц
			break;
		default:
			// Fallback: USB-полоса
			sm_params.f_start_hz = DSP_SSB_B0;
			sm_params.f_end_hz   = DSP_SSB_BW;
			break;
	}

	current_s_level = DSP_Calc_SMeter_FromSpectrum(spectrum_mag, FFT_FULL, &sm_params);

	// 6. Авто-настройка каскадных нотч-фильтров
	// Ищем до DSP_NOTCH_COUNT тональных пиков внутри полосы демодуляции
	// и пересчитываем их в частоты аудиосигнала (notch работает по звуку).
	if (dsp_notch_enabled)
	{
		float peak_freqs[DSP_NOTCH_COUNT];
		float demod_center = freetune_enabled ? (float)freetune_offset_hz : 0.0f;
		uint8_t n_peaks = Spectrum_GetTopNPeaks(spectrum_mag, FFT_FULL, mode, demod_center,
		                                        peak_freqs, DSP_NOTCH_COUNT);
		DSP_Notch_SetFreqs(peak_freqs, n_peaks);
	}

    // 7. Подготовка новой строки водопада
    uint32_t new_row = (wf_base_row + SPECTRUM_HEIGHT - 1) % SPECTRUM_HEIGHT;

    for(uint32_t x = 0; x < SPECTRUM_WIDTH; x++)
    {
        float pos = ((float)x / (SPECTRUM_WIDTH - 1)) * (FFT_FULL - 1);
        uint32_t bin0 = (uint32_t)pos;
        uint32_t bin1 = bin0 + 1;
        if(bin1 >= FFT_FULL) bin1 = FFT_FULL - 1;
        float weight = pos - (float)bin0;

        float db = spectrum_mag[bin0] * (1.0f - weight) + spectrum_mag[bin1] * weight;

        spectrum_fb[new_row][x] = AmpToColor(db);
    }

    // 8. Сдвиг водопада
    wf_base_row = (wf_base_row + 1) % SPECTRUM_HEIGHT;

    // 9. Флаг готовности
    spectrum_calc_ready = true;
}

// -----------------------------------------------------------------------------
// Тяжёлая отрисовка готового кадра (вызывать реже, чем расчет FFT)
// -----------------------------------------------------------------------------
void Spectrum_UpdateDisplay(void)
{
	// Проверяем флаги: есть что рисовать и не занято ли уже
	if (!spectrum_calc_ready) return;
	if (spectrum_draw_busy) return;

	spectrum_draw_busy = true;

	// Собираем кадр в линейный буфер для отрисовки одним вызовом DMA
	static uint16_t draw_buf[SPECTRUM_HEIGHT * SPECTRUM_WIDTH] __attribute__((section(".RAM_D2")));

	for(uint32_t y = 0; y < SPECTRUM_HEIGHT; y++)
	{
		// Правильный порядок строк
		// wf_base_row указывает на "верх" (старую строку) в кольцевом буфере
		uint32_t src_row = (wf_base_row + y) % SPECTRUM_HEIGHT;

		// Копируем строку в линейный буфер для DMA
		memcpy(&draw_buf[y * SPECTRUM_WIDTH], &spectrum_fb[src_row][0], SPECTRUM_WIDTH * sizeof(uint16_t));
	}

	// ========================================================================
	// Отрисовка оверлея, маркеры полосы пропускания поверх водопада
	// ========================================================================
	// Маркеры рисуются в draw_buf перед отправкой в DMA, поэтому они:
	// 1. Не скроллятся вместе с водопадом (висят неподвижно)
	// 2. Всегда видны поверх любого сигнала
	// 3. Обновляются при изменении режима или freetune_offset_hz
	_DrawBandwidthOverlay(draw_buf);
	// ========================================================================

	// Рисуем кадр через DMA
	ST7789_DrawImage_DMA(SPECTRUM_X_LEFT, SPECTRUM_Y_TOP, SPECTRUM_WIDTH, SPECTRUM_HEIGHT, draw_buf);

	spectrum_draw_busy = false;
	spectrum_calc_ready = false;
}

// -----------------------------------------------------------------------------
// Поиск N сильнейших пиков в полосе пропускания SSB
//
// Алгоритм поиска:
// 1. Находим глобальный максимум в диапазоне
// 2. Запоминаем бин, исключаем окрестность +/-min_sep_bins
// 3. Повторяем для следующего пика
//
// Параметры:
// spectrum_mag - массив амплитуд спектра в дБ (с учётом FFT-shift)
// fft_size     - размер БПФ
// is_usb_mode  - 1=USB (положительные частоты), 0=LSB
// peaks        - выходной массив частот [Гц], размер >= n_max
// n_max        - максимальное число пиков для поиска
//
// Результат: количество найденных пиков (0..n_max)
// -----------------------------------------------------------------------------
uint8_t Spectrum_GetTopNPeaks(const float *spectrum_mag, uint32_t fft_size,
                              uint8_t mode, float demod_center_hz,
                              float *peaks, uint8_t n_max)
{
	if (!spectrum_mag || fft_size == 0 || !peaks || n_max == 0) return 0;

	const float fs = DSP_SAMPLE_RATE;
	const float b0_hz = DSP_SSB_B0;
	const float bw = DSP_SSB_BW;
	const float threshold_db  = -70.0f;
	const float tonality_db   = 12.0f;  // Пик должен превышать соседей ≥12 дБ — признак несущей
	const int   neighbor_span = 6;      // Бины для оценки локального фона (±6)
	// Разрешение: 100 Гц / (Fs/fft_size) = бинов на 100 Гц
	const int   min_sep_bins  = (int)(100.0f / fs * (float)fft_size) + 1;

	// Полоса демодуляции в координатах комплексного спектра (до сдвига FreeTune)
	float f_start, f_end;
	if (mode == USB)
	{
		f_start = demod_center_hz + b0_hz;
		f_end   = demod_center_hz + bw;
	}
	else if (mode == LSB)
	{
		f_start = demod_center_hz - bw;
		f_end   = demod_center_hz - b0_hz;
	}
	else
	{
		// AM/FM/CW: тон слышен на |f - центр|, ищем по обе стороны
		f_start = demod_center_hz - bw;
		f_end   = demod_center_hz + bw;
	}

	int idx_start = (int)((f_start + fs/2.0f) / fs * (float)fft_size);
	int idx_end   = (int)((f_end   + fs/2.0f) / fs * (float)fft_size);

	if (idx_start < 0) idx_start = 0;
	if (idx_end >= (int)fft_size) idx_end = fft_size - 1;
	if (idx_start >= idx_end) return 0;

	// Единый список исключений: и найденные нотч-пики, и пропущенные нетональные
	// Размер: до 3 нотчей + до 5 нетональных пиков = 8
	int  excl_bins[8];
	uint8_t n_excl = 0;
	uint8_t found  = 0;

	// Максимум 8 итераций (n_max тональных + несколько нетональных)
	for (int iter = 0; iter < 8 && found < n_max; iter++)
	{
		// Ищем сильнейший пик вне зон исключения
		float peak_val = threshold_db;
		int   peak_bin = -1;

		for (int i = idx_start; i <= idx_end; i++)
		{
			bool skip = false;
			for (uint8_t j = 0; j < n_excl; j++)
			{
				int d = i - excl_bins[j];
				if (d < 0) d = -d;
				if (d < min_sep_bins) { skip = true; break; }
			}
			if (!skip && spectrum_mag[i] > peak_val)
			{
				peak_val = spectrum_mag[i];
				peak_bin = i;
			}
		}

		if (peak_bin < 0) break;

		// Всегда добавляем в зону исключения, чтобы не находить снова
		if (n_excl < 8) excl_bins[n_excl++] = peak_bin;

		// -----------------------------------------------------------------
		// Проверка тональности: CW-несущая стоит резко над соседними бинами,
		// голос — нет. Сравниваем пик с усреднённым фоном ±neighbor_span бинов.
		// -----------------------------------------------------------------
		float nbr_sum = 0.0f;
		int   nbr_cnt = 0;
		for (int k = peak_bin - neighbor_span; k <= peak_bin + neighbor_span; k++)
		{
			if (k == peak_bin || k < idx_start || k > idx_end) continue;
			nbr_sum += spectrum_mag[k];
			nbr_cnt++;
		}
		if (nbr_cnt > 0 && peak_val - (nbr_sum / (float)nbr_cnt) < tonality_db)
			continue;  // Нетональный сигнал (голос/шум) — пропускаем, ищем дальше

		// -----------------------------------------------------------------
		// Параболическая интерполяция: точность ~1/10 бина вместо ±0.5 бина.
		// Критично при Q=30: полоса нотча (f0/Q ≈ 33 Гц) < разрешения FFT (46.9 Гц).
		// -----------------------------------------------------------------
		float precise_bin = (float)peak_bin;
		if (peak_bin > idx_start && peak_bin < idx_end)
		{
			float ml = spectrum_mag[peak_bin - 1];
			float mc = peak_val;
			float mr = spectrum_mag[peak_bin + 1];
			float denom = ml - 2.0f * mc + mr;
			if (denom < -1e-6f)  // Убеждаемся что это максимум, а не плато
				precise_bin += 0.5f * (ml - mr) / denom;
		}

		// Частота пика в комплексном спектре (относительно VFO), затем —
		// частота тона в демодулированном звуке
		float base_hz = precise_bin / (float)fft_size * fs - fs * 0.5f;
		float audio_hz;

		if (mode == USB)      audio_hz = base_hz - demod_center_hz;
		else if (mode == LSB) audio_hz = demod_center_hz - base_hz;
		else                  audio_hz = fabsf(base_hz - demod_center_hz);

		if (audio_hz < b0_hz || audio_hz > bw) continue;

		peaks[found++] = audio_hz;
	}

	return found;
}
