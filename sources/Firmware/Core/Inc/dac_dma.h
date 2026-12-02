/*
 * dac_dma.h
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 07-04-2026
 *
 * DMA-модуль для внутреннего ЦАП (DAC1) от триггера TIM8
 * Выход через OPAMP1 на PC4
 */

#ifndef DAC_DMA_H_
#define DAC_DMA_H_

#include "main.h"
#include "spectrum.h"
#include "stdbool.h"

#define DAC_BUFFER_SIZE 256U

extern volatile bool tim15_pwm_active;

extern volatile uint16_t dac_buffer[DAC_BUFFER_SIZE];
extern volatile bool flag_dac_active;

extern volatile bool spectrum_ready;

extern volatile int8_t dac_volume;
extern volatile bool dac_set_volume;

void DAC_DMA_FillBuffer(uint16_t *buf, uint16_t len);
void TIM15_Start(void);
void DAC_DMA_Start(void);
void DAC_DMA_Stop(void);
void DAC_DMA_SetGain(uint8_t volume_percent);
void DAC_DMA_Init(void);
void DAC_DMA_USB_Check(void);

#endif /* DAC_DMA_H_ */
