/*
 * adc_dma.h
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 10-04-2026
 *
 * DMA-модуль для независимых АЦП (ADC1 + ADC2) от триггера TIM8
 */

#ifndef ADC_DMA_H_
#define ADC_DMA_H_

#include "main.h"

#define ADC_BUFFER_SIZE				256U	// Размер DMA буфера
#define AUDIO_RING_SIZE				8192U	// Размер аудио FIFO (должен быть степенью 2)
#define TIM8_ARR_BASE  				2864U	// Базовое значение ARR для TIM8 (частотная подстройка)
#define TIM8_ARR_MIN				2861U	// Минимальное значение ARR для TIM8 (частотная подстройка)
#define TIM8_ARR_MAX				2867U	// Максимальное значение ARR для TIM8 (частотная подстройка)
#define TIM8_FILL_MIN				3500U	// Минимальный порог автоподстройки ARR для TIM8 (частотная подстройка)
#define TIM8_FILL_MAX				4500U	// Максимальный порог автоподстройки ARR для TIM8 (частотная подстройка)
#define TIM8_TUNE_PERIOD			5000U	// Период автоподстройки частоты TIM8 в мс ARR для TIM8 (частотная подстройка)
#define FIFO_STATUS_UPDATE_PERIOD	10000U	// Период автоподстройки частоты TIM8 в мс ARR для TIM8 (частотная подстройка)

extern volatile uint16_t adc1_buffer[ADC_BUFFER_SIZE];
extern volatile uint16_t adc2_buffer[ADC_BUFFER_SIZE];
extern int16_t  audio_ring[AUDIO_RING_SIZE];
extern volatile uint32_t audio_wr_ptr;
extern volatile uint32_t audio_rd_ptr;
extern volatile bool flagTIM8PWMActive;
extern volatile bool flagLOTuneActive;
extern volatile bool flagShowFifoStat;

void TIM8_Start(void);
void FIFO_Reset(void);
void ADC_DMA_Start(void);
uint32_t AUDIO_Read(int16_t *dst, uint32_t samples);
void ADC_DMA_PrintStats(void);
void ADC_DMA_ResetStats(void);
void ADC_DMA_AutoTune(void);

#endif /* ADC_DMA_H_ */
