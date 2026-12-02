/*
 * programm.c
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 10-04-2026
 *
 */

#include "programm.h"
#include "adc_dma.h"
#include "usb_cdc.h"
#include "led_pcb.h"
#include "dac_dma.h"
#include "dsp.h"

extern TIM_HandleTypeDef htim3;
extern TIM_HandleTypeDef htim15;

// ============================================================================
// Переменные для авто-сохранения данных диапазонов после бездействия пользователя
// ============================================================================
static uint32_t last_user_activity = 0;			// Время последнего действия (энкодер или кнопки)
static bool user_save_pending = false;			// Флаг ожидания сохранения
static uint8_t s_prev = 0;

// Массив значений шагов перестройки частоты
const uint32_t StepValue[9] = {
	1,				// Индекс 0
	10,				// Индекс 1
	100,			// Индекс 2
	500,			// Индекс 3
	1000,			// Индекс 4
	5000,			// Индекс 5
	10000,			// Индекс 6
	100000,			// Индекс 7
	1000000			// Индекс 8
};

// Массив значений границ диапазонов
const uint32_t BANDS_RANGE_VALUES[10] = {
	BAND_160_MAX,	// Индекс 0
	BAND_80_MAX,	// Индекс 1
	BAND_60_MAX,	// Индекс 2
	BAND_40_MAX,	// Индекс 3
	BAND_30_MAX,	// Индекс 4
	BAND_20_MAX,	// Индекс 5
	BAND_17_MAX,	// Индекс 6
	BAND_15_MAX,	// Индекс 7
	BAND_12_MAX,	// Индекс 8
	BAND_10_MAX		// Индекс 9
};

// Массив значений частот диапазонов по умолчанию
const uint32_t BANDS_FREQ_DEF_VALUES[10] = {
	BAND_160_DEF,	// Индекс 0
	BAND_80_DEF,	// Индекс 1
	BAND_60_DEF,	// Индекс 2
	BAND_40_DEF,	// Индекс 3
	BAND_30_DEF,	// Индекс 4
	BAND_20_DEF,	// Индекс 5
	BAND_17_DEF,	// Индекс 6
	BAND_15_DEF,	// Индекс 7
	BAND_12_DEF,	// Индекс 8
	BAND_10_DEF		// Индекс 9
};

// Массив данных диапазонов
BAND_Data BandsArray[10] = {
    {BAND_160, BAND_160_DEF, BAND_160_DEF, LSB, 1000, 100000},	// 1000 = amp:1.0, 100000 = phase:0.0 (значения коррекции по умолчанию)
    {BAND_80,  BAND_80_DEF,  BAND_80_DEF,  LSB, 1000, 100},
    {BAND_60,  BAND_60_DEF,  BAND_60_DEF,  USB, 1000, 100},
    {BAND_40,  BAND_40_DEF,  BAND_40_DEF,  LSB, 1000, 100},
    {BAND_30,  BAND_30_DEF,  BAND_30_DEF,  USB, 1000, 100},
    {BAND_20,  BAND_20_DEF,  BAND_20_DEF,  USB, 1000, 100},
    {BAND_17,  BAND_17_DEF,  BAND_17_DEF,  USB, 1000, 100},
    {BAND_15,  BAND_15_DEF,  BAND_15_DEF,  USB, 1000, 100},
    {BAND_12,  BAND_12_DEF,  BAND_12_DEF,  USB, 1000, 100},
    {BAND_10,  BAND_10_DEF,  BAND_10_DEF,  USB, 1000, 100}
};

// Границы любительских участков (для запоминания частоты/моды диапазона)
static const uint32_t bandHamMin[10] = {
	1800000, 3500000, 5351500, 7000000, 10100000,
	14000000, 18068000, 21000000, 24890000, 28000000
};

static const uint32_t bandHamMax[10] = {
	2000000, 3800000, 5366500, 7200000, 10150000,
	14350000, 18168000, 21450000, 24990000, 29700000
};

// Последние любительские частота/мода диапазона (именно это пишем во флеш)
static uint32_t bandMemFreq[10];
static uint8_t  bandMemMode[10];

volatile bool flagTX					= false;			// Флаг включенной передачи
volatile PROG_STATE ProgState			= PROG_STATE_WORK;	// Текущий режим
volatile OPERATIONG_MODE OperatingMode	= RX;				// Режим RX/TX
volatile BANDS BandIndex				= BAND_40;			// Текущий поддиапазон
volatile BUT_MODE ButMode				= BUT_M0;			// Текущий режим кнопок
volatile uint8_t oldButMode				= BUT_M1;			//
volatile uint32_t oldBandFreqVFORX;							// Частота VFO режима RX на момент последнего изменения
volatile uint32_t oldBandFreqVFOTX;							// Частота VFO режима TX на момент последнего изменения
volatile uint8_t oldBbandMode;								// Мода на момент последнего изменения
volatile ENC_STEP set_step				= STP1KHZ;			// Шаг перестройки частоты
volatile bool startSmetr				= true;				// Флаг отрисовки индикатора S-метра от нуля

// FreeTune
volatile bool    freetune_enabled    = true;				// Флаг режима FreeTune
volatile int32_t freetune_offset_hz  = 0;					// Текущий сдвиг демодуляции от VFO (Гц)

// Расчёт ключей PARAM для хранения данных диапазона (5 ключей на диапазон)
// Начинаем с PARAM_25, формула: base + band * 5 + offset
// offset: 0=VFORX, 1=VFOTX, 2=Mode, 3=ampCoeff, 4=phaseCoeff
// ============================================================================
uint32_t BAND_GetKey_VFORX(BANDS band)      { return PARAM_25 + (uint32_t)band * 5 + 0; }
uint32_t BAND_GetKey_VFOTX(BANDS band)      { return PARAM_25 + (uint32_t)band * 5 + 1; }
uint32_t BAND_GetKey_Mode(BANDS band)       { return PARAM_25 + (uint32_t)band * 5 + 2; }
uint32_t BAND_GetKey_AmpCoeff(BANDS band)   { return PARAM_25 + (uint32_t)band * 5 + 3; }
uint32_t BAND_GetKey_PhaseCoeff(BANDS band) { return PARAM_25 + (uint32_t)band * 5 + 4; }

// Колбэк таймеров
void HAL_TIM_PeriodElapsedCallback(TIM_HandleTypeDef *htim)
{
	if (htim == &htim3)
    {
		ENC_Update();
    }
}

//=======================================================================================//

// Применение коэффициентов коррекций из настроек активного диапазона
void BAND_ApplyCorrections(void)
{
	// Конвертация из фиксированной точки в float

    // Амплитудная коррекция: коэффициент 1000 = 1.0
    iq_amp_bal_coeff = (float)BandsArray[BandIndex].ampCoeff / 1000.0f;

    // Фазовая коррекция: коэффициент 100000 = 0.0000°, шаг 0.0001°
    // Формула: (raw - 100000) / 10000.0f → диапазон -10.0000...+10.0000°
    iq_phase_corr_deg = ((float)BandsArray[BandIndex].phaseCoeff - 100000.0f) / 10000.0f;
}

// Версия раскладки ключей диапазонов во флеше
// 1 (неявно): 160,80,40,30,20,17,15,12,10,60
// 2:          160,80,60,40,30,20,17,15,12,10 (ключи по порядку)
#define BAND_LAYOUT_VERSION 2U

// Однократный перенос сохранённых частот/мод со старой раскладки на новую.
static void BAND_MigrateLayout(void)
{
    uint32_t ver = 0;
    if (WL_ReadLatestActive(PARAM_75, &ver) == HAL_OK && ver == BAND_LAYOUT_VERSION) return;

    // Физические базы старой раскладки по старым индексам
    static const uint8_t oldBase[10] = { 25, 30, 35, 40, 45, 50, 55, 60, 65, 70 };
    // Новый индекс -> старый индекс: 160,80,60,40,30,20,17,15,12,10
    static const uint8_t oldIndexForNew[10] = { 0, 1, 9, 2, 3, 4, 5, 6, 7, 8 };

    uint32_t values[10][5];
    uint8_t have[10][5];

    // Сначала читаем всё старое, чтобы не затереть при записи
    for (uint8_t nb = 0; nb < 10; nb++)
    {
        uint8_t ob = oldIndexForNew[nb];

        for (uint8_t k = 0; k < 5; k++)
        {
            uint32_t v = 0;
            have[nb][k] = (WL_ReadLatestActive((uint32_t)oldBase[ob] + k, &v) == HAL_OK) ? 1U : 0U;
            values[nb][k] = v;
        }
    }

    // Записываем в новую последовательную раскладку
    for (uint8_t nb = 0; nb < 10; nb++)
    {
        for (uint8_t k = 0; k < 5; k++)
        {
            if (have[nb][k])
                WL_WriteParam(BAND_GetKey_VFORX((BANDS)nb) + k, values[nb][k]);
        }
    }

    // Активный диапазон: старый индекс -> новый
    uint32_t oldActive = 0;
    if (WL_ReadLatestActive(PARAM_24, &oldActive) == HAL_OK && oldActive < 10)
    {
        uint8_t newActive = 0;

        for (uint8_t nb = 0; nb < 10; nb++)
        {
            if (oldIndexForNew[nb] == (uint8_t)oldActive) { newActive = nb; break; }
        }

        WL_WriteParam(PARAM_24, newActive);
    }

    WL_WriteParam(PARAM_75, BAND_LAYOUT_VERSION);
}

// Загрузка настроек диапазонов из флеш при старте
void BAND_LoadSettingsFromFlash(void)
{
    BAND_MigrateLayout();

    for (uint8_t i = 0; i < 10; i++)
    {
        BANDS band = (BANDS)i;
        uint32_t value;

        // Частота RX
        if (WL_ReadLatestActive(BAND_GetKey_VFORX(band), &value) == HAL_OK)
        {
            // Храним только любительские частоты; иначе — значение по умолчанию
            if (BAND_IsHamFreq(band, value))
                BandsArray[band].bandFreqVFORX = value;
            else
                BandsArray[band].bandFreqVFORX = BANDS_FREQ_DEF_VALUES[i];
        }

        // Частота TX
        if (WL_ReadLatestActive(BAND_GetKey_VFOTX(band), &value) == HAL_OK)
        {
            if (value >= FREQ_MIN && value <= BANDS_RANGE_VALUES[band])
                BandsArray[band].bandFreqVFOTX = value;
            else
                BandsArray[band].bandFreqVFOTX = BANDS_FREQ_DEF_VALUES[band];
        }

        // Мода
        if (WL_ReadLatestActive(BAND_GetKey_Mode(band), &value) == HAL_OK)
        {
            if (value < 8)
                BandsArray[band].bandMode = (uint8_t)value;
            else
                BandsArray[band].bandMode = (band < BAND_30) ? LSB : USB;
        }

        // Коэффициент амплитудной коррекции
        if (WL_ReadLatestActive(BAND_GetKey_AmpCoeff(band), &value) == HAL_OK)
        {
            // Ограничиваем разумным диапазоном (например, 500...1500 для коэффициента ×1000)
            if (value >= 500 && value <= 1500)
                BandsArray[band].ampCoeff = value;
            else
                BandsArray[band].ampCoeff = 1000;  // Дефолт: коэффициент 1.0
        }

        // Коэффициент фазовой коррекции
        if (WL_ReadLatestActive(BAND_GetKey_PhaseCoeff(band), &value) == HAL_OK)
        {
            if (value > 200 && value <= 200000)
                BandsArray[band].phaseCoeff = value;
            else
                BandsArray[band].phaseCoeff = 100000; // Дефолт
        }
        else
        {
            // Flash erased or key not found = новый дефолт
            BandsArray[band].phaseCoeff = 100000;
        }

        // Запоминаем любительские частоту и моду диапазона
        bandMemFreq[i] = BandsArray[band].bandFreqVFORX;
        bandMemMode[i] = BandsArray[band].bandMode;
    }
}

// Запись одного параметра диапазона: только если значение отличается от сохранённого
static void BAND_SaveParamIfChanged(uint32_t key, uint32_t current_value)
{
	uint32_t saved_value;

	// Пытаемся прочитать последнее сохранённое значение
	if (WL_ReadLatestActive(key, &saved_value) == HAL_OK)
	{
		// Если не изменилось — выходим, запись не требуется
		if (saved_value == current_value) return;
	}
	// Если не читается (первый запуск/ошибка) или значение изменилось — пишем
	WL_WriteParam(key, current_value);
}

// Сохранение всех 9 диапазонов: проверяем каждый параметр отдельно
void BAND_SaveAllToFlash(void)
{
	for (uint8_t i = 0; i < 10; i++)
	{
		BANDS band = (BANDS)i;

		// Частота RX — пишем только если изменилась (любительская)
		BAND_SaveParamIfChanged(BAND_GetKey_VFORX(band), bandMemFreq[i]);

		// Частота TX — пишем только если изменилась
		BAND_SaveParamIfChanged(BAND_GetKey_VFOTX(band), BandsArray[band].bandFreqVFOTX);

		// Мода — пишем только если изменилась (любительская)
		BAND_SaveParamIfChanged(BAND_GetKey_Mode(band), (uint32_t)bandMemMode[i]);
	}
}

// Сохранение параметров текущего диапазона во флеш (только изменённые значения)
void USER_SaveCurrentBandToFlash(void)
{
	// Частота RX — пишем только если изменилась (любительская)
	BAND_SaveParamIfChanged(BAND_GetKey_VFORX(BandIndex), bandMemFreq[(uint8_t)BandIndex]);

	// Частота TX — пишем только если изменилась
	BAND_SaveParamIfChanged(BAND_GetKey_VFOTX(BandIndex), BandsArray[BandIndex].bandFreqVFOTX);

	// Мода — пишем только если изменилась (любительская)
	BAND_SaveParamIfChanged(BAND_GetKey_Mode(BandIndex), (uint32_t)bandMemMode[(uint8_t)BandIndex]);

	// Кэффициент амплитудной коррекции
	BAND_SaveParamIfChanged(BAND_GetKey_AmpCoeff(BandIndex), BandsArray[BandIndex].ampCoeff);

	// Коэффициент фазовой коррекции
	BAND_SaveParamIfChanged(BAND_GetKey_PhaseCoeff(BandIndex), BandsArray[BandIndex].phaseCoeff);

	// Индекс активного диапазона — пишем только если изменился
	{
		uint32_t saved_index;
		bool need_save_index = true;

		if (WL_ReadLatestActive(PARAM_24, &saved_index) == HAL_OK)
		{
			if (saved_index == (uint32_t)BandIndex)
			{
				need_save_index = false;
			}
		}

		if (need_save_index)
		{
			WL_WriteParam(PARAM_24, (uint32_t)BandIndex);
		}
	}

	// Сбрасываем флаг
	user_save_pending = false;
}

// ============================================================================
// Отметить активность пользователя и запланировать сохранение через 10 секунд
// Вызывать из ENC_Handler_Tune для энкодера или из обработчиков кнопок
// ============================================================================
void USER_MarkActivity(void)
{
	last_user_activity = HAL_GetTick();
	user_save_pending = true;
}

// ============================================================================
// Проверка авто-сохранения
// Вызывать из главного цикла программы (~раз в 10 секунд)
// Если флаг user_save_pending установлен — значит, 10 секунд не было активности то сохраняем
// ============================================================================
void USER_AutoSave_Check(void)
{
	// Если сохранение не запланировано — выходим
	if (!user_save_pending) return;

	// Если флаг всё ещё установлен — активности не было то сохраняем текущий диапазон.
	USER_SaveCurrentBandToFlash();

	// Сохраняем уровень громкости DAC
	SETUP_WriteParam(PARAM_23, (uint32_t)dac_volume);
}

//=======================================================================================//

// Определение диапазона по частоте
BANDS BAND_GetByFreq(uint32_t freq)
{
	// Проверка на минимальную частоту
	if (freq < FREQ_MIN)
	{
		return BAND_160;
	}

	if (freq <= BAND_160_MAX) return BAND_160;
	if (freq <= BAND_80_MAX)  return BAND_80;

	// 60 м — отдельное окно внутри общего диапазона
	if (freq >= BAND_60_MIN_FREQ && freq <= BAND_60_MAX) return BAND_60;

	if (freq <= BAND_40_MAX) return BAND_40;
	if (freq <= BAND_30_MAX) return BAND_30;
	if (freq <= BAND_20_MAX) return BAND_20;
	if (freq <= BAND_17_MAX) return BAND_17;
	if (freq <= BAND_15_MAX) return BAND_15;
	if (freq <= BAND_12_MAX) return BAND_12;

	return BAND_10;
}

// Частота в любительском участке диапазона
bool BAND_IsHamFreq(BANDS band, uint32_t freq)
{
	uint8_t i = (uint8_t)band;
	if (i >= 10) return false;

	return freq >= bandHamMin[i] && freq < bandHamMax[i];
}

// Любительский диапазон по частоте (-1, если частота вне любительских участков)
int8_t BAND_GetHamByFreq(uint32_t freq)
{
	for (uint8_t i = 0; i < 10; i++)
	{
		if (freq >= bandHamMin[i] && freq <= bandHamMax[i]) return (int8_t)i;
	}

	return -1;
}

// Запомнить частоту диапазона (только если это любительский участок)
void BAND_StoreFreq(BANDS band, uint32_t freq)
{
	uint8_t i = (uint8_t)band;
	if (i >= 10) return;

	if (BAND_IsHamFreq(band, freq)) bandMemFreq[i] = freq;
}

// Запомнить моду текущего диапазона (только на любительском участке)
void BAND_StoreMode(uint8_t mode)
{
	if (mode > AM) return;

	if (BAND_IsHamFreq(BandIndex, BandsArray[BandIndex].bandFreqVFORX))
		bandMemMode[(uint8_t)BandIndex] = mode;
}

// Применить сохранённые частоту и моду диапазона (при явном переключении)
void BAND_ApplyMemory(BANDS band)
{
	uint8_t i = (uint8_t)band;
	if (i >= 10) return;

	BandsArray[band].bandFreqVFORX = bandMemFreq[i];
	BandsArray[band].bandMode = bandMemMode[i];
}

// Кэш последних выведенных групп частоты (для FREQ_OnDisplay)
static volatile int   freq_old_num1 = -1;
static volatile int16_t freq_old_num2 = -1;
static volatile int16_t freq_old_num3 = -1;

// Вывод текущей частоты
void FREQ_OnDisplay(uint32_t freq)
{
	int num1 = freq / 1000000;
	int32_t num2 = (freq / 1000) % 1000;
	int32_t num3 = freq % 1000;
	char str[10] = "";

	// МГц
	if (freq_old_num1 != num1)
	{
		sprintf(str, "%d", num1);
		if (num1 > 9)
		{
			ST7789_DrawStringTwoByteFonts(144, 5, str, WHITE, BLACK, X2);
		}
		else
		{
			ST7789_DrawFillRectangle_DMA(144, 5, 164, 35, BLACK);
			ST7789_DrawStringTwoByteFonts(164, 5, str, WHITE, BLACK, X2);
		}
		freq_old_num1 = num1;
	}

	// кГц
	if (freq_old_num2 != num2)
	{
		sprintf(str, "%03lu", num2);
		ST7789_DrawStringTwoByteFonts(184, 5, str, WHITE, BLACK, X2);
		freq_old_num2 = num2;
	}

	// Точка
	ST7789_DrawFillRectangle_DMA(245, 28, 249, 33, WHITE);

	// Гц
	if (freq_old_num3 != num3)
	{
		sprintf(str, "%03lu", num3);
		ST7789_DrawStringTwoByteFonts(250, 5, str, WHITE, BLACK, X2);
		freq_old_num3 = num3;
	}
}

// Вывод частоты с принудительной перерисовкой всех групп
// (нужно после очистки экрана, например после заставки)
void FREQ_OnDisplayForce(uint32_t freq)
{
	freq_old_num1 = -1;
	freq_old_num2 = -1;
	freq_old_num3 = -1;
	FREQ_OnDisplay(freq);
}

// Вывод метки шага смены частоты
void STEP_OnDisplay(void)
{
	if (ProgState == PROG_STATE_WORK)
	{
		// В рабочем режиме выводим метку под разрядом
		// Затираем старую метку
		ST7789_DrawFillRectangle_DMA(164, 36, 310, 38, BLACK);

		if (set_step == STP1HZ) ST7789_DrawFillRectangle_DMA(290, 36, 310, 38, WHITE);
		else if (set_step == STP10HZ) ST7789_DrawFillRectangle_DMA(270, 36, 290, 38, WHITE);
		else if (set_step == STP100HZ) ST7789_DrawFillRectangle_DMA(250, 36, 270, 38, WHITE);
		else if (set_step == STP500HZ) ST7789_DrawFillRectangle_DMA(250, 36, 270, 38, RED);
		else if (set_step == STP1KHZ) ST7789_DrawFillRectangle_DMA(224, 36, 244, 38, WHITE);
		else if (set_step == STP5KHZ) ST7789_DrawFillRectangle_DMA(224, 36, 244, 38, RED);
		else if (set_step == STP10KHZ) ST7789_DrawFillRectangle_DMA(204, 36, 224, 38, WHITE);
		else if (set_step == STP100KHZ) ST7789_DrawFillRectangle_DMA(184, 36, 204, 38, WHITE);
		else if (set_step == STP1MHZ) ST7789_DrawFillRectangle_DMA(164, 36, 184, 38, WHITE);
	}
	else if (ProgState == PROG_STATE_SETUP)
	{
		// В режиме настроек выводим значение шага перестройки в правом верхнем углу дисплея
		// Затираем старую метку
		ST7789_DrawFillRectangle_DMA(240, 5, CurrentWidth - 1, 15, BLACK);

		if (SetupPageIndex == Page_1 && SetupParamIndex == Param_1)
		{
			if (set_step == STP1HZ) ST7789_DrawStringOneByteFonts(240, 5, "Step: 1Hz", WHITE, BLACK, X1);
			else if (set_step == STP10HZ) ST7789_DrawStringOneByteFonts(240, 5, "Step: 10Hz", WHITE, BLACK, X1);
			else if (set_step == STP100HZ) ST7789_DrawStringOneByteFonts(240, 5, "Step: 100Hz", WHITE, BLACK, X1);
			else if (set_step == STP1KHZ) ST7789_DrawStringOneByteFonts(240, 5, "Step: 1kHz", WHITE, BLACK, X1);
			else if (set_step == STP5KHZ) ST7789_DrawStringOneByteFonts(240, 5, "Step: 5kHz", WHITE, BLACK, X1);
			else if (set_step == STP10KHZ) ST7789_DrawStringOneByteFonts(240, 5, "Step: 10kHz", WHITE, BLACK, X1);
			else if (set_step == STP100KHZ) ST7789_DrawStringOneByteFonts(240, 5, "Step: 100kHz", WHITE, BLACK, X1);
			else if (set_step == STP1MHZ) ST7789_DrawStringOneByteFonts(240, 5, "Step: 1MHz", WHITE, BLACK, X1);
		}
	}
}

// Вывод режимов RX/TX
void RX_TX_OnDisplay(void)
{
	if (OperatingMode == RX)
	{
		// Рамка с фоном
		ST7789_DrawFillRectangle_DMA(0, 7, 38, 30, GREEN);
		ST7789_DrawRectangle(0, 7, 38, 30, WHITE);
		ST7789_DrawStringOneByteFonts(4, 10, "RX", BLACK, GREEN, X2);
	}
	else if (OperatingMode == TX)
	{
		// Рамка с фоном
		ST7789_DrawFillRectangle_DMA(0, 7, 38, 30, RED);
		ST7789_DrawRectangle(0, 7, 38, 30, WHITE);
		ST7789_DrawStringOneByteFonts(5, 10, "TX", WHITE, RED, X2);
	}

	// Выводим соответствующую информацию
	S_SWR_PWR_OnDisplay();
}

// Вывод моды
void MODE_OnDisplay(MODE mode)
{
	ST7789_DrawFillRectangle_DMA(65, 7, 120, 37, BLACK);

	switch(mode)
	{
		case LSB:
		ST7789_DrawStringOneByteFonts(70, 7, "LSB", WHITE, BLACK, X2);
		break;
		case USB:
		ST7789_DrawStringOneByteFonts(70, 7, "USB", WHITE, BLACK, X2);
		break;
		case CW:
		ST7789_DrawStringOneByteFonts(70, 7, "CW", WHITE, BLACK, X2);
		break;
		case FM:
		ST7789_DrawStringOneByteFonts(70, 7, "FM", WHITE, BLACK, X2);
		break;
		case AM:
		ST7789_DrawStringOneByteFonts(70, 7, "AM", WHITE, BLACK, X2);
		break;
	}
}

// Обновление метки FTUN
void FTUNE_Label_Update(void)
{
	uint16_t color = freetune_enabled ? GREEN : GREY;
	ST7789_DrawStringOneByteFonts(0, 36, "FTUN", color, BLACK, X1);
}

// Вывод метки установки громкости
void VOL_Label_Update(void)
{
	//Установка уровня громкости аудио
	DAC_DMA_SetGain(dac_volume);

    char vol_str[12];  // "VOL 100" + \0 = 8 байт
    // Формируем строку "VOL XX"
    sprintf(vol_str, "VOL %d  ", dac_volume);

    uint16_t color = dac_set_volume ? GREEN : GREY;
    ST7789_DrawStringOneByteFonts(0, 48, vol_str, color, BLACK, X1);
}

// Вывод метки АРУ
void AGC_Label_Update(void)
{
	uint16_t color = SetupData.AGC ? GREEN : GREY;
	ST7789_DrawStringOneByteFonts(0, 60, "AGC", color, BLACK, X1);
}

// Вывод метки Notch фильтра
void NOTCH_Label_Update(void)
{
	uint16_t color = dsp_notch_enabled ? GREEN : GREY;
	ST7789_DrawStringOneByteFonts(0, 72, "NOTCH", color, BLACK, X1);
}

// Обновление индикатора S-метра
void S_Meter_Update(void)
{
    if (startSmetr)
    {
        s_prev = 0;
        startSmetr = false;
    }

    // Автономно (без ПК) — показываем текущий уровень.
    // При подключении к ПК по USB — S-метр на дисплее не показываем,
    // независимо от того, идёт поток или стоит на паузе.
    uint8_t s = usb_mounted ? 0 : current_s_level;

    if (s == s_prev) return;

    int x0 = 78, y0 = 70, y1 = 73;
    int step = 15;

    // Зелёно-жёлтый (S0-S8): R=127, G=255, B=0  → 0x7FE0
    // Красно-оранжевый (S9+): R=255, G=128, B=0  → 0xF980
    const uint16_t COLOR_LOW  = 0x7FE0;  // Зелёный с красным
    const uint16_t COLOR_HIGH = 0xF980;  // Красный с зелёным
    // ============================================================

    if (s > s_prev)
    {
        if (s_prev < 9 && s >= 9)
        {
            // До S8: зелёно-жёлтый
            ST7789_DrawFillRectangle_DMA(x0 + s_prev * step, y0, x0 + 9 * step - 1, y1, COLOR_LOW);
            // От S9: красно-оранжевый
            ST7789_DrawFillRectangle_DMA(x0 + 9 * step, y0, x0 + s * step + step - 1, y1, COLOR_HIGH);
        }
        else
        {
            uint16_t color = (s >= 9) ? COLOR_HIGH : COLOR_LOW;
            ST7789_DrawFillRectangle_DMA(x0 + s_prev * step, y0, x0 + s * step + step - 1, y1, color);
        }
    }
    else
    {
        // Стираем чёрным
        ST7789_DrawFillRectangle_DMA(x0 + s * step, y0, x0 + s_prev * step + step - 1, y1, BLACK);
    }

    s_prev = s;
}

// Отрисовка шкалы S-метра
void S_SWR_PWR_OnDisplay(void)
{
	char str[5] = "";

	if (OperatingMode == RX)
	{
		// Режим RX

		// Сброс S-metra
		s_prev = 0;

		// Закрашиваем
		ST7789_DrawFillRectangle_DMA(77, 40, CurrentWidth - 1, 80, BLACK);

		// Горизонтальная линия шкалы
		ST7789_DrawLine(78, 65, CurrentWidth - 17, 65, WHITE);

		// Риски шкалы и нумерация баллов
		uint8_t point = 0;
		for (uint8_t i = 0; i < 241; i++)
		{
			if (i % 15 == 0)
			{
				// Число кратно 15

				if (point < 16)
				{
					// Риска
					ST7789_DrawLine(i + 78, 60, i + 78, 65, WHITE);

					if ((point & 1) != 0)
					{
						// Метки баллов

						if (point == 1)
						{
							sprintf(str, "%d", point);
							ST7789_DrawStringOneByteFonts(i + 76, 48, str, WHITE, BLACK, X1);
						}
						else
						{
							if (point < 10)
							{
								sprintf(str, "%d", point);
								ST7789_DrawStringOneByteFonts(i + 75, 48, str, WHITE, BLACK, X1);
							}
							else if (point == 11)
								ST7789_DrawStringOneByteFonts(i + 68, 48, "+20", RED, BLACK, X1);
							else if (point == 13)
								ST7789_DrawStringOneByteFonts(i + 68, 48, "+40", RED, BLACK, X1);
							else if (point == 15)
								ST7789_DrawStringOneByteFonts(i + 68, 48, "+60", RED, BLACK, X1);

						}
					}

					point++;
				}
			}
		}
	}
	else if (OperatingMode == TX)
	{
		// Режим TX

		// Закрашиваем
		ST7789_DrawFillRectangle_DMA(77, 40, CurrentWidth - 1, 80, BLACK);
	}
}

// Вывод рамки окна спектра
void SPECTRUM_Border_OnDisplay(void)
{
	// Рамка
	ST7789_DrawRectangle(0, CurrentHeight - 85, CurrentWidth - 1, CurrentHeight - 30, WHITE);
}

// Вывод строки информации
void BUT_MODE_OnDisplay(void)
{
	if (oldButMode != ButMode)
	{
		// Рамки с фоном
		ST7789_DrawFillRectangle_DMA(1, CurrentHeight - 25, CurrentWidth - 1, CurrentHeight - 1, GREY);
		ST7789_DrawRectangle(0, CurrentHeight - 26, 106, CurrentHeight - 1, WHITE);
		ST7789_DrawRectangle(106, CurrentHeight - 26, 212, CurrentHeight-1, WHITE);
		ST7789_DrawRectangle(212, CurrentHeight -26, CurrentWidth - 1, CurrentHeight - 1, WHITE);

		if (ButMode == BUT_M0)
		{
			// Режим строки информации - 0
			ST7789_DrawStringOneByteFonts(14, CurrentHeight - 22, "<BAND", WHITE, GREY, X2);
			ST7789_DrawStringOneByteFonts(122, CurrentHeight - 22, "BAND>", WHITE, GREY, X2);
			ST7789_DrawStringOneByteFonts(236, CurrentHeight - 22, "STEP", WHITE, GREY, X2);
		}
		else if (ButMode == BUT_M1)
		{
			// Режим строки информации - 1
			ST7789_DrawStringOneByteFonts(7, CurrentHeight - 22, "VOLUME", WHITE, GREY, X2);
			ST7789_DrawStringOneByteFonts(135, CurrentHeight - 22, "AGC", WHITE, GREY, X2);
			ST7789_DrawStringOneByteFonts(233, CurrentHeight - 22, "MODE", WHITE, GREY, X2);
		}
		else if (ButMode == BUT_M2)
		{
			// Режим строки информации - 2
			ST7789_DrawStringOneByteFonts(12, CurrentHeight - 22, "NOTCH", WHITE, GREY, X2);
			ST7789_DrawStringOneByteFonts(122, CurrentHeight - 22, "FTUNE", WHITE, GREY, X2);
		}
		else if (ButMode == BUT_M3)
		{
			// Режим строки информации - 3

		}

		oldButMode = ButMode;
	}
}

// Включение TX
void TX_ON(void)
{
	// Выходим, если уже включено
	if (flagTX) return;

	// Поднимаем флаг передачи
	flagTX = true;

	// Глушим вывод на ЦАП, если автономная работа
	if (!usb_mounted) DAC_DMA_Stop();

	// Метка на дисплее
	RX_TX_OnDisplay();

	// Светик на плате
	LED_ON();

	// Сброс FIFO
	FIFO_Reset();
}

// Выключение TX
void TX_OFF(void)
{
	// Выходим, если уже выключено
	if (!flagTX) return;

	// Опускаем флаг передачи
	flagTX = false;

	// Сбрасываем накопленное состояние приёма (FIR/АРУ/нотч),
	// иначе на старте звука после передачи слышны артефакты.
	FIFO_Reset();
	DSP_ResetState();

	// Включаем вывод на ЦАП, если автономная работа
	if (!usb_mounted) DAC_DMA_Start();

	// Метка на дисплее
	RX_TX_OnDisplay();

	// Светик на плате
	LED_OFF();
}

// Инициализация рабочего режима без отрисовки экрана.
// Нужна до заставки, чтобы @STAT уже отдавал реальную частоту и режим;
// сам экран рисуется после заставки.
void PROGRAMM_PrepareWork(void)
{
	ProgState = PROG_STATE_WORK;
	set_step = STP500HZ;
	BandIndex = BAND_40;

	BAND_LoadSettingsFromFlash();

	{
		uint32_t saved_index;
		if (WL_ReadLatestActive(PARAM_24, &saved_index) == HAL_OK && saved_index < 10)
		{
			BandIndex = (BANDS)saved_index;
		}
	}

	BAND_Range_Change_Check(BandsArray[BandIndex].bandFreqVFORX);
	BAND_ApplyCorrections();

	if (BandsArray[BandIndex].bandMode == CW) DSP_CW_SetPitchSign(BandIndex);

	OperatingMode = RX;

	if (flagSI5351A)
	{
		SI5351_Init();
		SI5351A_SetFreq(SI_CLK0_CTRL, SetupData.freqSiXtall, BandsArray[BandIndex].bandFreqVFORX);
		SI5351A_SetDrvClk(SI_CLK0_CTRL, SetupData.siCLKDrv);
	}

	oldBandFreqVFORX = BandsArray[BandIndex].bandFreqVFORX;
	oldBandFreqVFOTX = BandsArray[BandIndex].bandFreqVFOTX;
	oldBbandMode = BandsArray[BandIndex].bandMode;
}

// Отрисовка рабочего экрана: после заставки или при выходе из настроек
void PROGRAMM_DrawWorkScreen(void)
{
	if (ProgState != PROG_STATE_WORK) return;

	ST7789_FillScreen_DMA(BLACK, ST7789_FULL_PIXEL);
	spectrum_area_dirty = true;		// область водопада перерисовать заново

	RX_TX_OnDisplay();
	FTUNE_Label_Update();
	VOL_Label_Update();
	AGC_Label_Update();
	NOTCH_Label_Update();

	int32_t disp = (int32_t)BandsArray[BandIndex].bandFreqVFORX;
	if (freetune_enabled) disp += freetune_offset_hz;
	if (disp < 0) disp = 0;

	// После очистки экрана все разряды нужно нарисовать заново
	FREQ_OnDisplayForce((uint32_t)disp);

	STEP_OnDisplay();
	MODE_OnDisplay(BandsArray[BandIndex].bandMode);
	SPECTRUM_Border_OnDisplay();
	BUT_MODE_OnDisplay();
}

// Старт режимов
 void PROGRAMM_Start(void)
{
	// Выключение подсветки дисплея
	BLK_OFF();

	// Очистка дисплея
	ST7789_FillScreen_DMA(BLACK, ST7789_FULL_PIXEL);

	if (!StartSetup)
	{
		PROGRAMM_PrepareWork();
		PROGRAMM_DrawWorkScreen();
	}
	else
	{
		// Режим настроек
		StartSetup = 0;
		ProgState = PROG_STATE_SETUP;
		// Шаг перестройки частоты
		set_step = STP1MHZ;
		// Устанавливаем режим RX
		OperatingMode = RX;

		// Загружаем сохранённые настройки диапазонов из флеш
		BAND_LoadSettingsFromFlash();

		// Диапазон - на этом диапазоне частота определнная в RX_FREQ_TUNE
		BandIndex = BAND_30;

		// Проверяем на смену диапазона и переключаем LO
		BAND_Range_Change_Check(BandsArray[BandIndex].bandFreqVFORX);

		// Применение коэффициентов коррекций из настроек активного диапазона
		BAND_ApplyCorrections();


		// Включаем SI5351A, если она найдена на шине I2C
		if(flagSI5351A)
		{
			// Инициализация SI5351
			SI5351_Init();
			// Устанавливаем частоту RX на выбранном диапазоне выхода CLK0
			// Частота RX 9995 USB
			SI5351A_SetFreq(SI_CLK0_CTRL, SetupData.freqSiXtall, RX_FREQ_TUNE);
			// Включаем выход CLK0 с заданным током драйвера
			SI5351A_SetDrvClk(SI_CLK0_CTRL, SetupData.siCLKDrv);
		}

		// Выводим страницу настроек
		PAGE_OnDisplay();
	}

	// Включение подсветки дисплея
	BLK_ON();
}

// (перерисовка рабочего экрана после заставки — см. PROGRAMM_DrawWorkScreen)
