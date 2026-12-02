/*
 * spectrum.h
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 07-04-2026
 *
 * Заголовочный файл модуля спектроанализатора SDR
 */

#ifndef SPECTRUM_H_
#define SPECTRUM_H_

#include "main.h"

#define FFT_SIZE        		1024U		// Размер FFT (должен быть степенью 2)
#define FFT_FULL        		FFT_SIZE	// Полный размер спектра
#define SMOOTH_ALPHA 			0.3f		// Сглаживание спектра водопада
#define WINDOW_SCALE 			1.0f		// Масштаб окна
#define SPECTRUM_CALC_PERIOD	5			// Период калькуляции спектра в тиках
#define WATERFALL_UPDATE_PERIOD	10			// Период обновления спектра водопада в тиках

// Координаты области спектра на дисплее
#define SPECTRUM_Y_TOP      	(CurrentHeight - 85U + 1U)
#define SPECTRUM_Y_BOTTOM   	(CurrentHeight - 30U - 1U)
#define SPECTRUM_X_LEFT     	1U
#define SPECTRUM_X_RIGHT    	(CurrentWidth - 2U)
// Размер области спектра
#define SPECTRUM_HEIGHT     	55U
#define SPECTRUM_WIDTH      	318U
// Параметры оверлея
#define OVERLAY_Y       		0			// Отступ от верха области спектра водопада (пиксели)
#define OVERLAY_H       		54			// Высота вертикальной линии маркера
#define OVERLAY_COLOR   		YELLOW		// Цвет маркера (0xFFE0 в RGB565)
#define OVERLAY_BG      		BLACK		// Цвет подложки (чёрный) для контраста

extern int16_t iq_for_spectrum[FFT_SIZE * 2];
extern volatile uint32_t tick_s_meter;
extern volatile bool spectrum_calc_ready;
extern volatile bool spectrum_draw_busy;
extern volatile uint8_t wf_update_divider;
extern const uint16_t wf_bin_map[SPECTRUM_WIDTH][2];
extern const float wf_weight_map[SPECTRUM_WIDTH];

void Spectrum_Init(void);
void FeedSpectrum(int16_t *iq, uint32_t pairs);
void Spectrum_Calculate(void);
void Spectrum_UpdateDisplay(void);
uint8_t Spectrum_GetTopNPeaks(const float *spectrum_mag, uint32_t fft_size,
                              uint8_t mode, float demod_center_hz,
                              float *peaks, uint8_t n_max);

#endif /* SPECTRUM_H_ */
