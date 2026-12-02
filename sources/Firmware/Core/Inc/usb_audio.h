/*
 * usb_audio.h
 *
 * Author: R9OFG.RU
 *
 * Modified: 07-04-2026
 *
 * Аудио-модуль для составного устройства CDC + UAC1
 */

#ifndef USB_AUDIO_H_
#define USB_AUDIO_H_

#include "tusb.h"

#define AUDIO_IN_PACKET		192
#define AUDIO_SAMPLE_COUNT	96

extern bool audio_streaming;

// Обработчики контрольных запросов UAC1
bool tud_audio_get_req_entity_cb(uint8_t rhport, tusb_control_request_t const * p_request);
bool tud_audio_set_req_entity_cb(uint8_t rhport, tusb_control_request_t const * p_request, uint8_t *pBuff);
bool tud_audio_set_itf_cb(uint8_t rhport, tusb_control_request_t const * p_request);

#endif /* USB_AUDIO_H_ */
