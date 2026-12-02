/*
 * programm.h
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 10-04-2026
 *
 */

#ifndef SRC_PROGRAMM_H_
#define SRC_PROGRAMM_H_

#include "main.h"
#include "si5351a.h"
#include <stdbool.h>

#define RELEASE_NUM				1.0f	// Номер релиза

#define FREQ_MIN				1000000	// Минимальная частота перестройки
#define AUTO_SAVE_BAND_DATA		10000	// Период сохранения настреок диапазонов в мс

// Порог сдвига FreeTune — при превышении начинает двигаться VFO (Гц)
// Полоса водопада ±24 кГц, перестройка начинается у самого края
#define FREETUNE_EDGE_HZ		20000

// Перечисление частот диапазонов по умолчанию
typedef enum {
	BAND_160_DEF		= 1840000,
	BAND_80_DEF			= 3600000,
	BAND_60_DEF			= 5357000,
	BAND_40_DEF			= 7100000,
	BAND_30_DEF			= 10130000,
	BAND_20_DEF			= 14101000,
	BAND_17_DEF			= 18111000,
	BAND_15_DEF			= 21151000,
	BAND_12_DEF			= 24931000,
	BAND_10_DEF			= 28225000
} BANDS_FREQ_DEF;

// Перечисление границ диапазонов
typedef enum {
	BAND_160_MAX		= 2499999,
	BAND_80_MAX			= 4499999,
	BAND_60_MIN_FREQ	= 5330500,
	BAND_60_MAX			= 5406500,
	BAND_40_MAX			= 7999999,
	BAND_30_MAX			= 11999999,
	BAND_20_MAX			= 15999999,
	BAND_17_MAX			= 19999999,
	BAND_15_MAX			= 23999999,
	BAND_12_MAX			= 25999999,
	BAND_10_MAX			= 29999999
} BANDS_RANGE;

// Перечисление режимов программы
typedef enum {
	PROG_STATE_WORK		= 0,	// Рабочий режим
	PROG_STATE_SETUP	= 1,	// Режим настроек
	PROG_STATE_EXTFLASH = 2		// Режим вывода содержимого внешней флешпамяти
} PROG_STATE;

// Перечисление режимов RX/TX
typedef enum {
	RX					= 0,	// Режим RX
	TX					= 1		// Режим TX
} OPERATIONG_MODE;

// Перечисление мод
typedef enum {
	LSB					= 0,	// Нижняя боковая SSB
	USB					= 1,	// Верхняя боковая SSB
	CW					= 2,	// Телеграф
	FM					= 3,	// Частотная модуляция (NFM)
	AM					= 4		// Амплитудная модуляция
} MODE;

// Шаги перестройки частоты
typedef enum {
	STP1HZ				= 0,	// 1Гц
	STP10HZ				= 1,	// 10Гц
	STP100HZ			= 2,	// 100Гц
	STP500HZ			= 3,	// 500Гц
	STP1KHZ				= 4,	// 1кГц
	STP5KHZ				= 5,	// 5кГц
	STP10KHZ			= 6,	// 10кГц
	STP100KHZ			= 7,	// 100кГц
	STP1MHZ				= 8		// 1МГц
} ENC_STEP;

//Перечисление поддиапазонов
typedef enum {
	BAND_160			= 0,	// 160m
	BAND_80				= 1,	// 80m
	BAND_60				= 2,	// 60m
	BAND_40				= 3,	// 40m
	BAND_30				= 4,	// 30m
	BAND_20				= 5,	// 20m
	BAND_17				= 6,	// 17m
	BAND_15				= 7,	// 15m
	BAND_12				= 8,	// 12m
	BAND_10				= 9		// 10m
} BANDS;

//Перечисление режимов кнопок
typedef enum {
	BUT_M0				= 0,	// Первый режим кнопок
	BUT_M1				= 1,	// Второй режим кнопок
	BUT_M2				= 2,	// Третий режим кнопок
	BUT_M3				= 3		// Четвертый режим кнопок
} BUT_MODE;

//Структура хранения значений диапазона
typedef struct {
	uint8_t  bandNum;			// Номер диапазона
	uint32_t bandFreqVFORX;		// Текушая частота VFO режима RX
	uint32_t bandFreqVFOTX;		// Текушая частота VFO режима TX
	uint8_t  bandMode;			// Текущая мода
	uint32_t ampCoeff;			// Коэффициент амплитудной коррекции
	uint32_t phaseCoeff;		// Коэффициент фазовой коррекции
} BAND_Data;

extern volatile bool flagTX;
extern const uint32_t StepValue[9];
extern const uint32_t BANDS_RANGE_VALUES[10];
extern const uint32_t BANDS_FREQ_DEF_VALUES[10];
extern volatile PROG_STATE ProgState;
extern BAND_Data BandsArray[10];
extern volatile OPERATIONG_MODE OperatingMode;
extern volatile BANDS BandIndex;
extern volatile BUT_MODE ButMode;
extern volatile uint32_t oldBandFreqVFORX;
extern volatile uint32_t oldBandFreqVFOTX;
extern volatile uint8_t oldBbandMode;
extern volatile ENC_STEP set_step;
extern volatile bool startSmetr;

// FreeTune: сдвиг демодуляции от центра VFO
extern volatile bool    freetune_enabled;   // Флаг режима FreeTune
extern volatile int32_t freetune_offset_hz; // Текущий сдвиг демодуляции (Гц)
extern volatile bool    spectrum_area_dirty; // Перерисовать область водопада/спектра

uint32_t BAND_GetKey_VFORX(BANDS band);uint32_t BAND_GetKey_VFOTX(BANDS band);
uint32_t BAND_GetKey_Mode(BANDS band);
uint32_t BAND_GetKey_AmpCoeff(BANDS band);
uint32_t BAND_GetKey_PhaseCoeff(BANDS band);

void BAND_ApplyCorrections(void);
void BAND_LoadSettingsFromFlash(void);
void BAND_SaveAllToFlash(void);
void USER_SaveCurrentBandToFlash(void);
void USER_MarkActivity(void);
void USER_AutoSave_Check(void);

BANDS BAND_GetByFreq(uint32_t freq);
bool BAND_IsHamFreq(BANDS band, uint32_t freq);
int8_t BAND_GetHamByFreq(uint32_t freq);
void BAND_StoreFreq(BANDS band, uint32_t freq);
void BAND_StoreMode(uint8_t mode);
void BAND_ApplyMemory(BANDS band);
void FREQ_OnDisplay(uint32_t freq);
void STEP_OnDisplay(void);
void RX_TX_OnDisplay(void);
void MODE_OnDisplay(MODE mode);
void VOL_Label_Update(void);
void AGC_Label_Update(void);
void NOTCH_Label_Update(void);
void FTUNE_Label_Update(void);
void S_Meter_Update(void);
void S_SWR_PWR_OnDisplay(void);
void SPECTRUM_Border_OnDisplay(void);
void BUT_MODE_OnDisplay(void);
void TX_ON(void);
void TX_OFF(void);
void PROGRAMM_Start(void);
void PROGRAMM_PrepareWork(void);
void PROGRAMM_DrawWorkScreen(void);
void FREQ_OnDisplayForce(uint32_t freq);

#endif /* SRC_PROGRAMM_H_ */
