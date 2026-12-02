/*
 * usb_cdc.h
 *
 * Author: R9OFG.RU
 *
 * Модуль статуса USB для составного устройства UAC1 + CDC.
 * Сам CDC-порт (CAT TS-2000 + сервисные команды @) обслуживается
 * в cat_ts2000.c.
 */

#ifndef USB_CDC_H_
#define USB_CDC_H_

#include "tusb.h"
#include <stdbool.h>

extern bool usb_mounted;          // Флаг подключения к хосту
extern bool usb_suspended;        // Флаг режима энергосбережения

void usb_cdc_init(void);
void USB_Status_OnDisplay(void);

void tud_mount_cb(void);
void tud_umount_cb(void);
void tud_suspend_cb(bool remote_wakeup_en);
void tud_resume_cb(void);

#endif /* USB_CDC_H_ */
