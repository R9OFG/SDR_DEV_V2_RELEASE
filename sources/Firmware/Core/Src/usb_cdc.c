/*
 * usb_cdc.c
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 26-11-2026
 *
 * Модуль статуса USB для составного устройства UAC1 + CDC.
 * Сам CDC-порт обслуживается в cat_ts2000.c.
 */

#include "usb_cdc.h"
#include "led_pcb.h"
#include "adc_dma.h"
#include "st7789.h"
#include "cat_ts2000.h"
#include "usb_audio.h"
#include "setup_process.h"

//--------------------------------------------------------------------+
// Флаги состояния
//--------------------------------------------------------------------+
bool usb_mounted = true;
bool usb_suspended = false;
static bool usb_display_dirty = false;

//--------------------------------------------------------------------+
// Отрисовка статуса USB в области рамки
//--------------------------------------------------------------------+
void USB_Status_OnDisplay(void)
{
	// Область водопада/спектра (спектр или подсказка) рисует
	// SpectrumArea_OnDisplay() в main.c, здесь только сбрасываем флаг.
	usb_display_dirty = false;
}

//--------------------------------------------------------------------+
// Инициализация
//--------------------------------------------------------------------+
void usb_cdc_init(void)
{
	usb_mounted = false;
	usb_suspended = false;
	usb_display_dirty = false;
	LED_OFF();  // Светодиод выключен при старте

	// Первоначальная отрисовка статуса
	USB_Status_OnDisplay();
}

//--------------------------------------------------------------------+
// Обработчики событий TinyUSB
//--------------------------------------------------------------------+
void tud_mount_cb(void)
{
	usb_mounted = true;
	usb_suspended = false;
	usb_display_dirty = true;		// Нужно обновить дисплей
	ADC_DMA_ResetStats();			// Сброс статистики отладки
}

void tud_umount_cb(void)
{
	usb_mounted = false;
	usb_suspended = true;
	audio_streaming = false;
	cat_tx_reset();					// Сбрасываем очередь ответов CAT
	usb_display_dirty = true;		// Нужно обновить дисплей
	ADC_DMA_ResetStats();			// Сброс статистики отладки
	cat_ptt_force_rx();				// Не оставляем CAT-PTT при потере USB
}

void tud_suspend_cb(bool remote_wakeup_en)
{
	(void) remote_wakeup_en;
	usb_suspended = true;
	usb_mounted = false;
	audio_streaming = false;
	cat_tx_reset();					// Сбрасываем очередь ответов CAT
	usb_display_dirty = true;		// Нужно обновить дисплей
	ADC_DMA_ResetStats();			// Сброс статистики отладки
	cat_ptt_force_rx();				// Не оставляем CAT-PTT при уходе ПК в сон
}

void tud_resume_cb(void)
{
	// Устройство остаётся сконфигурированным после выхода из suspend
	usb_suspended = false;
	usb_mounted = true;
	usb_display_dirty = true;
}
