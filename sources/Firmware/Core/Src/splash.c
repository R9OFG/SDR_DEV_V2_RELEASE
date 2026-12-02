/*
 * splash.c
 *
 * Заставка при запуске:
 *   Travel-SDR
 *   rev. 2.0.0 beta
 *   by R9OFG
 *
 * Три строки равномерно распределены по высоте экрана
 * и отцентрированы по горизонтали.
 */

#include "splash.h"
#include "st7789.h"

#define SPLASH_LINES	3

// Подбор масштаба: уменьшаем, пока строка не впишется в экран с полями
static uint8_t splash_fit_scale(const char *text, uint8_t max_scale, uint16_t margin)
{
	uint8_t scale = max_scale;

	while (scale > 1 &&
	       ST7789_GetStringWidthOneByteFonts((char *)text, scale) > (uint16_t)(CurrentWidth - margin))
	{
		scale--;
	}

	return scale;
}

// Вывод строки по центру горизонтали; centerY — вертикальный центр строки
static void splash_draw_centered(uint16_t centerY, const char *text, uint8_t scale, uint16_t color)
{
	uint16_t width  = ST7789_GetStringWidthOneByteFonts((char *)text, scale);
	uint16_t height = (uint16_t)ST7789_FONT_ONE_BYTE_HEIGHT * scale;

	uint16_t x = (CurrentWidth > width)  ? (uint16_t)((CurrentWidth - width) / 2) : 0;
	uint16_t y = (centerY > height / 2)  ? (uint16_t)(centerY - height / 2)      : 0;

	ST7789_DrawStringOneByteFonts(x, y, (char *)text, color, BLACK, scale);
}

void Splash_OnDisplay(void)
{
	const char *lines[SPLASH_LINES] = { "Travel-SDR", "rev. 2.0.0 beta", "by R9OFG" };
	const uint8_t scales[SPLASH_LINES] = { X3, X2, X2 };

	ST7789_FillScreen_DMA(BLACK, ST7789_FULL_PIXEL);

	// Высота одной полосы: центры полос дают равномерное распределение по экрану
	uint16_t band = CurrentHeight / SPLASH_LINES;

	for (uint8_t i = 0; i < SPLASH_LINES; i++)
	{
		uint16_t centerY = (uint16_t)(band * i + band / 2);

		uint8_t  scale = splash_fit_scale(lines[i], scales[i], 16);
		uint16_t color = (i == 0) ? WHITE : SILVER;

		splash_draw_centered(centerY, lines[i], scale, color);
	}
}
