/*
 * setup_process.h
 *
 * Created:		12.09.2025
 * Author:		HTTPS://R9OFG.RU
 *
 * Modified:	24.03.2026
 *
 */

#ifndef SETUP_PROCESS_H_
#define SETUP_PROCESS_H_

#include "main.h"
#include "stdbool.h"

#define RX_FREQ_TUNE		9995000ul	// Частота RX USB для контроля коррекции частоты опорника SI5351 (эталонная станция на 9996)

#define SMETR_CORR_MIN		10			// Минимальное значение коррекции показания S-metra
#define SMETR_CORR_MAX		90			// Максимальное значение коррекции показания S-metra
#define SMETR_CORR_STEP		1			// Шаг смены значения коррекции показания S-metra
#define SMETR_CORR_DEF		55			// Значение коррекции показания S-metra по умолчанию

#define PLOT_TOP_MIN		0			// Минимальное значение верхней границы спектра водопада
#define PLOT_TOP_MAX		40			// Макисмальное значение верхней границы спектра водопада
#define PLOT_TOP_STEP		5			// Шаг смены значения верхней границы спектра водопада
#define PLOT_TOP_DEF		5			// Значение верхней границы спектра водопада по умолчанию

#define PLOT_RANGE_MIN		50			// Минимальное значение диапазона спектра водопада
#define PLOT_RANGE_MAX		90			// Макисмальное значение диапазона спектра водопада
#define PLOT_RANGE_STEP		5			// Шаг смены значения верхней диапазона спектра водопада
#define PLOT_RANGE_DEF		70			// Значение диапазона спектра водопада по умолчанию

#define DAC_VOLUME_MIN		0			// Минимальное значение уровня громкости DAC
#define DAC_VOLUME_MAX		100			// Макисмальное значение уровня громкости DAC
#define DAC_VOLUME_STEP		1			// Шаг смены уровня громкости DAC
#define DAC_VOLUME_DEF		50			// Значение уровня громкости DAC по умолчанию

//Перечисление страниц настроек
typedef enum {
	Page_1					= 0,		// Первая страница
	Page_2					= 1,		// Вторая страница
	Page_3					= 2			// Третья страница
} PAGES;

//Перечисление параметров страницы
typedef enum {
	Param_1					= 0,		// Параметр 1
	Param_2					= 1,		// Параметр 2
	Param_3					= 2,		// Параметр 3
	Param_4					= 3 		// Параметр 4
} PARAMS;

//Структура для хранения настроек
typedef struct {
	uint32_t freqSiXtall;				// 1.Частота опорника SI5351
	uint32_t siCLKDrv;					// 2.Ток драйвера SI5351
	uint32_t swapIQ_UAC1;				// 3.Инверсия каналов I и Q для передачи в UAC1
	uint32_t swapRotate_ENC;			// 4.Инверсия вращения энкодера

	uint32_t DC_Corr;					// 5.DC коррекция
	uint32_t AMP_Corr;					// 6.Амплитудная коррекция - не реализовано
	uint32_t PH_Corr;					// 7.Фазовая коррекция - не реализовано
	uint32_t AGC;						// 8.Автоматическая регулировка усиления по аудио

	uint32_t SMetr_corr;				// 9.Коррекция показаний S-metra
	uint32_t plotTop;					// 10.Верхняя граница спектра водопада
	uint32_t plotRange;					// 11.Диапазон спектра водопада
	uint32_t audioOutDemod;				// 12.Вывод в UAC1: 0=I/Q, 1=демодулированное аудио
} SETUP_Data;

extern SETUP_Data SetupData;
extern volatile PAGES SetupPageIndex;
extern volatile PAGES OldPagesIndex;
extern volatile PARAMS SetupParamIndex;
extern volatile bool ChangeSetParam;

void SETUP_ReadFromExtFlash(void);
void SETUP_WriteParam(uint32_t param_id, uint32_t value);
void SETUP_WriteToExtFlash(void);
void VALUE_ParamOnDisplay(void);
void SET_ParamOnDisplay(void);
void PAGE_OnDisplay(void);

#endif /* SETUP_PROCESS_H_ */
