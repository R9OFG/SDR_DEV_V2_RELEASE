/*
 * button.c
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 07-04-2026
 *
 */

#include "button.h"
#include "programm.h"
#include "adc_dma.h"
#include "dac_dma.h"
#include "usb_audio.h"
#include "usb_cdc.h"
#include "dsp.h"
#include "si5351a.h"
#include "setup_process.h"
#include "w25q64_ospi.h"

uint8_t button_locked[4]		= {0};		// Флаг: кнопка была нажата, ждем отпускания
volatile int8_t btn_index		= -1;
volatile bool button_ready		= 0;		// Флаг готовности
volatile bool StartSetup		= false;	// Флаг старта: false - рабочий режим, true - настройки

ButtonState button_state[4]		= {BUTTON_WAIT_FALLING, BUTTON_WAIT_FALLING, BUTTON_WAIT_FALLING, BUTTON_WAIT_FALLING};
uint32_t last_button_time[4]	= {0};

// Функция обработчик кнопки энкодера
void BUT_1_ButtonHandler(void)
{
	if (ProgState == PROG_STATE_WORK && OperatingMode == RX)
	{
		// Меняем режимы кнопок
		ButMode++;
		if (ButMode > BUT_M2) {ButMode = BUT_M0;}
		BUT_MODE_OnDisplay();
	}
	else if (ProgState == PROG_STATE_SETUP)
	{
		// Смена выбранного параметра настроек
		SetupParamIndex++;
		if (SetupParamIndex > Param_4) {SetupParamIndex = Param_1;}
		ChangeSetParam = true;
	}
}

// Функция обработчик правой кнопки
void BUT_2_ButtonHandler(void)
{
	if (ProgState == PROG_STATE_WORK && OperatingMode == RX)
	{
		if (ButMode == BUT_M0)
		{
			// Первый режим кнопок
			// Смена шага перестройки
			set_step++;
			if (set_step > STP1MHZ) {set_step = STP1HZ;}
			STEP_OnDisplay();
		}
		else if (ButMode == BUT_M1)
		{
			// Второй режим кнопок
			// Смена моды
			BandsArray[BandIndex].bandMode++;
			if (BandsArray[BandIndex].bandMode > AM) {BandsArray[BandIndex].bandMode = LSB;}
			MODE_OnDisplay(BandsArray[BandIndex].bandMode);

			// Автоматическая установка знака сдвига для CW
			if (BandsArray[BandIndex].bandMode == CW) DSP_CW_SetPitchSign(BandIndex);

			// Отметить активность для отложенного сохранения текущего диапазона
			USER_MarkActivity();
		}
	}
	else if (ProgState == PROG_STATE_SETUP)
	{
		// Сохраняем текущие настройки в W24Q64 и выходим в рабочий режим
		SETUP_WriteToExtFlash();
		BLK_OFF();
		ProgState = PROG_STATE_WORK;
		PROGRAMM_Start();
	}
	else if (ProgState == PROG_STATE_EXTFLASH)
	{
		// Листаем страницы содержимого внешней флеш памяти вперед
		WL_Flash_Dump_NextPage();
	}
}

// Функция обработчик средней кнопки
void BUT_3_ButtonHandler(void)
{
	if (ProgState == PROG_STATE_WORK && OperatingMode == RX)
	{
		if (ButMode == BUT_M0)
		{
			// Первый режим кнопок
			// Диапазон ++
			BandIndex++;
			if (BandIndex > BAND_10) {BandIndex = BAND_160;}

			// Частота и мода — из сохранённых любительских значений
			BAND_ApplyMemory(BandIndex);

			// При смене диапазона сбрасываем FreeTune
			if (freetune_enabled)
			{
				freetune_offset_hz = 0;
				DSP_FreqShift_SetFreq(0);
			}

			// Выводим на дисплей вид модуляции и частоту из нового диапазона
			MODE_OnDisplay(BandsArray[BandIndex].bandMode);
			FREQ_OnDisplay(BandsArray[BandIndex].bandFreqVFORX);

			// Применение коэффициентов коррекций из настроек активного диапазона
			BAND_ApplyCorrections();

			// Установка новой частоты на выходе CLK0 SI5351, если она найдена на шине I2C
			if(flagSI5351A) {SI5351A_SetFreq(SI_CLK0_CTRL, SetupData.freqSiXtall, BandsArray[BandIndex].bandFreqVFORX);}

			// Запоминаем параметры диапазона
			oldBandFreqVFORX = BandsArray[BandIndex].bandFreqVFORX;
			oldBandFreqVFOTX = BandsArray[BandIndex].bandFreqVFOTX;
			oldBbandMode = BandsArray[BandIndex].bandMode;

			// Автоматическая установка знака сдвига для CW
			if (BandsArray[BandIndex].bandMode == CW) DSP_CW_SetPitchSign(BandIndex);

			// Сохранить настройки всех диапазонов во флеш (только изменённые)
			BAND_SaveAllToFlash();

			// Сохраняем активный диапазон
			USER_SaveCurrentBandToFlash();
		}
		else if (ButMode == BUT_M1)
		{
			// Второй режим кнопок

			// Включение/выключение АРУ
			if(SetupData.AGC) SetupData.AGC = false;
			else if(!SetupData.AGC) SetupData.AGC = true;

			// Обновляем метку на дисплее
			AGC_Label_Update();

			// Сохраняем состояние AGC во флеш
			SETUP_WriteParam(PARAM_8, SetupData.AGC ? 1u : 0u);
		}
		else if (ButMode == BUT_M2)
		{
			// Третий режим кнопок — включение/выключение FreeTune
			freetune_enabled = !freetune_enabled;

			if (!freetune_enabled)
			{
				// Выключаем FreeTune: сброс сдвига и возврат к VFO-частоте
				freetune_offset_hz = 0;
				DSP_FreqShift_SetFreq(0);
				FREQ_OnDisplay(BandsArray[BandIndex].bandFreqVFORX);
			}

			// Обновляем метку FreeTune (серый / красный)
			FTUNE_Label_Update();

			// Сохраняем состояние FTUN во флеш
			SETUP_WriteParam(PARAM_13, freetune_enabled ? 1u : 0u);
		}
	}
	else if (ProgState == PROG_STATE_SETUP)
	{
		if (SetupPageIndex == Page_1) {SetupParamIndex = 0; SetupPageIndex = Page_2;}
		else if (SetupPageIndex == Page_2) {SetupParamIndex = 0; SetupPageIndex = Page_3;}
		//else if (SetupPageIndex == Page_3) {SetupParamIndex = 0; SetupPageIndex = Page_4;}
	}
}

// Функция обработчик левой кнопки
void BUT_4_ButtonHandler(void)
{
	if (ProgState == PROG_STATE_WORK && OperatingMode == RX)
	{
		if (ButMode == BUT_M0)
		{
			// Первый режим кнопок
			// Диапазон --
			if (BandIndex == BAND_160) {BandIndex = BAND_10;} else BandIndex--;

			// Частота и мода — из сохранённых любительских значений
			BAND_ApplyMemory(BandIndex);

			// При смене диапазона сбрасываем FreeTune
			if (freetune_enabled)
			{
				freetune_offset_hz = 0;
				DSP_FreqShift_SetFreq(0);
			}

			// Выводим на дисплей вид модуляции и частоту из нового диапазона
			MODE_OnDisplay(BandsArray[BandIndex].bandMode);
			FREQ_OnDisplay(BandsArray[BandIndex].bandFreqVFORX);

			// Применение коэффициентов коррекций из настроек активного диапазона
			BAND_ApplyCorrections();

			// Установка новой частоты на выходе CLK0 SI5351, если она найдена на шине I2C
			if(flagSI5351A) {SI5351A_SetFreq(SI_CLK0_CTRL, SetupData.freqSiXtall, BandsArray[BandIndex].bandFreqVFORX);}

			// Запоминаем параметры диапазона
			oldBandFreqVFORX = BandsArray[BandIndex].bandFreqVFORX;
			oldBandFreqVFOTX = BandsArray[BandIndex].bandFreqVFOTX;
			oldBbandMode = BandsArray[BandIndex].bandMode;

			// Автоматическая установка знака сдвига для CW
			if (BandsArray[BandIndex].bandMode == CW) DSP_CW_SetPitchSign(BandIndex);

			// Сохранить настройки всех диапазонов во флеш (только изменённые)
			BAND_SaveAllToFlash();

			// Сохраняем активный диапазон
			USER_SaveCurrentBandToFlash();
		}
		else if (ButMode == BUT_M1)
		{
			// Второй режим кнопок

			// Включение/выключение установки уровня громкости
			if(dac_set_volume)
			{
				dac_set_volume = false;
			}
			else if(!dac_set_volume)
			{
				dac_set_volume = true;
			}

			// Обновляем метку на дисплее
			VOL_Label_Update();
		}
		else if (ButMode == BUT_M2)
		{
			// Третий режим кнопок

			// Включение/выключение Notch фильтра
			if(dsp_notch_enabled)
			{
				dsp_notch_enabled = false;
			}
			else if(!dsp_notch_enabled && (BandsArray[BandIndex].bandMode == LSB || BandsArray[BandIndex].bandMode == USB))
			{
				// Только в моде SSB
				dsp_notch_enabled = true;
			}

			// Обновляем метку на дисплее
			NOTCH_Label_Update();

			// Сохраняем состояние NOTCH во флеш
			SETUP_WriteParam(PARAM_14, dsp_notch_enabled ? 1u : 0u);
		}
	}
	else if (ProgState == PROG_STATE_SETUP)
	{
		if (SetupPageIndex == Page_3)
		{
			SetupParamIndex = 0;
			SetupPageIndex = Page_2;
		}
		else if (SetupPageIndex == Page_2)
		{
			SetupParamIndex = 0;
			SetupPageIndex = Page_1;
		}
		else if (SetupPageIndex == Page_1 && SetupParamIndex == Param_1)
		{
			//Смена шага перестройки
			set_step++;
			if (set_step == STP500HZ) {set_step++;}			//Здесь шаг 500Гц пропускаем
			if (set_step > STP1MHZ) {set_step = STP1HZ;}
			STEP_OnDisplay();
		}
	}
	else if (ProgState == PROG_STATE_EXTFLASH)
	{
		// Листаем страницы содержимого внешней флеш памяти назад
		WL_Flash_Dump_PrevPage();
	}
}

// Cопоставление: пин -> обработчик
static const struct {
    uint16_t pin;
    ButtonHandler_t handler;
} buttonMap[] = {
    {BUT_1_Pin, BUT_1_ButtonHandler},
    {BUT_2_Pin, BUT_2_ButtonHandler},
    {BUT_3_Pin, BUT_3_ButtonHandler},
    {BUT_4_Pin, BUT_4_ButtonHandler}
};

// Функция обработки кнопок
void Process_Button(void)
{
	if (!button_ready) return;

	buttonMap[btn_index].handler();  // Вызов обработчика
	button_ready = false;
}

// Колбэк EXTI
void HAL_GPIO_EXTI_Callback(uint16_t GPIO_Pin)
{
	uint32_t now = HAL_GetTick();

	// Обработка PTT (PC5)
	if (GPIO_Pin == PTT_ON_Pin && ProgState == PROG_STATE_WORK)
	{
		// Моментальное переключение
		// Активный уровень - низкий (нажали = земля)
		if (HAL_GPIO_ReadPin(GPIOC, PTT_ON_Pin) == GPIO_PIN_RESET)
		{
			// Нажатие: переход в TX
			OperatingMode = TX;
		}
		else
		{
			// Отпускание: возврат в RX
			OperatingMode = RX;
		}
		__HAL_GPIO_EXTI_CLEAR_FLAG(PTT_ON_Pin);
		return;
	}

	uint16_t pins[4] = {BUT_1_Pin, BUT_2_Pin, BUT_3_Pin, BUT_4_Pin};

	for (int i = 0; i < 4; ++i)
	{
		if (GPIO_Pin == pins[i])
		{
			btn_index = i;
			break;
		}
	}

	if (btn_index < 0) {__HAL_GPIO_EXTI_CLEAR_FLAG(GPIO_Pin); return;}

	GPIO_TypeDef* port = GPIOC;
	uint16_t pin = pins[btn_index];

	if (button_state[btn_index] == BUTTON_WAIT_FALLING)
	{
		if (HAL_GPIO_ReadPin(port, pin) == GPIO_PIN_RESET && (now - last_button_time[btn_index]) >= DEBOUNCE_DELAY_MS)
		{
			last_button_time[btn_index] = now;
			button_state[btn_index] = BUTTON_WAIT_RISING;

			// Обработка нажатия

			// Переключаем EXTI на RISING
			EXTI->FTSR1 &= ~pin;
			EXTI->RTSR1 |= pin;

			// Говорим main(), что можно обработать кнопки:
			button_ready = true;
		}
	}
	else if (button_state[btn_index] == BUTTON_WAIT_RISING)
	{
		if (HAL_GPIO_ReadPin(port, pin) == GPIO_PIN_SET && (now - last_button_time[btn_index]) >= DEBOUNCE_DELAY_MS)
		{
			last_button_time[btn_index] = now;
			button_state[btn_index] = BUTTON_WAIT_FALLING;

			// Обработка отпускания (если нужно)

			// Переключаем EXTI обратно на FALLING
			EXTI->RTSR1 &= ~pin;
			EXTI->FTSR1 |= pin;
		}
	}

	__HAL_GPIO_EXTI_CLEAR_FLAG(GPIO_Pin); // Сброс флага
}
