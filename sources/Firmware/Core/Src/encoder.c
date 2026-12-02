/*
 * encoder.c
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 07-04-2026
 *
 */

#include "encoder.h"
#include "usb_audio.h"
#include "usb_cdc.h"
#include "adc_dma.h"
#include "dac_dma.h"
#include "dsp.h"
#include "si5351a.h"

extern TIM_HandleTypeDef htim3;

#define ENC_HIST_FILTER        0xFF  // Маска истории (8 бит = 4 состояния)
#define ENC_STATE_STABLE_MASK  0x0F  // Проверка на совпадение последних 2

static uint8_t encPrevState     = 0;
static uint8_t encHistory       = 0xFF;

volatile int32_t encCounter     = 0;
volatile int32_t encLastCounter = 0;

// Таблица переходов (Gray-code)
static const int8_t encTable[16] = {
    0,  0, -1,  0,
    0,  0,  0,  1,
    1,  0,  0,  0,
    0, -1,  0,  0
};

// Обновление состояния энкодера (вызывается из таймера)
void ENC_Update(void)
{
    uint8_t stateA = (GPIOA->IDR & ENC_A_Pin) ? 1 : 0;
    uint8_t stateB = (GPIOA->IDR & ENC_B_Pin) ? 1 : 0;
    uint8_t currState = 0;

    // Направление вращения берем из настроек
    if (!SetupData.swapRotate_ENC)
    	currState = (stateA << 1) | stateB;	// Направление вращения по часовой стрелке
    else
    	currState = (stateB << 1) | stateA;	// Направление вращения против часовой стрелке

    // Обновляем историю: сдвигаем и добавляем новое состояние
    encHistory = ((encHistory << 2) | currState) & ENC_HIST_FILTER;

    // Проверяем, что последние два состояния совпадают (стабильность)
    uint8_t lastState  = encHistory & 0x03;        // Самое новое
    uint8_t prevStable = (encHistory >> 2) & 0x03; // Предыдущее

    if (lastState == prevStable && lastState != encPrevState)
    {
        uint8_t index = (encPrevState << 2) | lastState;
        int8_t delta = encTable[index];

        if (delta == 1) {encCounter++;}
        else if (delta == -1) {encCounter--;}

        encPrevState = lastState;
    }
}

// Проверка на смену диапазона и смена частоты LO
void BAND_Range_Change_Check(int32_t newFreq)
{
	// Переключаем диапазон только по любительским участкам;
	// вне них (вещательные, общий обзор) остаёмся на текущем диапазоне.
	int8_t ham = BAND_GetHamByFreq((uint32_t)newFreq);
	BANDS newBand = (ham >= 0) ? (BANDS)ham : BandIndex;

	// Переключение диапазона при необходимости
	if (newBand != BandIndex)
	{
		BandIndex = newBand;

		// Применяем настройки нового диапазона

		// Мода
		if (BandsArray[BandIndex].bandMode != oldBbandMode)
		{
			MODE_OnDisplay(BandsArray[BandIndex].bandMode);
			oldBbandMode = BandsArray[BandIndex].bandMode;
		}

		// Применение коэффициентов коррекций из настроек активного диапазона
		BAND_ApplyCorrections();
	}

	// Обновляем частоту в структуре и на дисплее
	BandsArray[BandIndex].bandFreqVFORX = (uint32_t)newFreq;
	BAND_StoreFreq(BandIndex, (uint32_t)newFreq);
	if (newFreq != (int32_t)oldBandFreqVFORX)
	{
		FREQ_OnDisplay(BandsArray[BandIndex].bandFreqVFORX);
		oldBandFreqVFORX = (uint32_t)newFreq;
	}

	// Перестройка синтезатора
	if (flagSI5351A)
	{
		//--------------------------------------------+
		// Блок плавной перестройки частоты без щелчков
		//--------------------------------------------+
		// 1. Включаем mute
		flagLOTuneActive = true;

		// 2. Меняем частоту LO
		SI5351A_SetFreq(SI_CLK0_CTRL, SetupData.freqSiXtall, BandsArray[BandIndex].bandFreqVFORX);

		// 3. Важно!!! Даём SI5351 стабилизироваться
		HAL_Delay(3);

		// 4. Выключаем mute
		flagLOTuneActive = false;
		//--------------------------------------------+
	}

	// Отмечаем активность пользователя
	USER_MarkActivity();
}

// Обработчик перестройки частоты энкодером с авто-переключением активного диапазона
void ENC_Handler_Tune(int8_t direction)
{
    if (freetune_enabled)
    {
        // Режим FreeTune: двигаем точку демодуляции внутри полосы водопада
        int32_t new_offset = freetune_offset_hz + (int32_t)StepValue[set_step] * direction;

        if (new_offset >= -(int32_t)FREETUNE_EDGE_HZ && new_offset <= (int32_t)FREETUNE_EDGE_HZ)
        {
            // В пределах водопада — просто сдвигаем демодуляцию
            freetune_offset_hz = new_offset;
            DSP_FreqShift_SetFreq(freetune_offset_hz);

            // Дисплей: показываем VFO + freetune_offset
            uint32_t disp_freq = (uint32_t)((int32_t)BandsArray[BandIndex].bandFreqVFORX + freetune_offset_hz);
            FREQ_OnDisplay(disp_freq);
        }
        else
        {
            // Достигли края водопада — двигаем VFO (как в Quisk)
            int32_t newFreq = (int32_t)BandsArray[BandIndex].bandFreqVFORX + (int32_t)StepValue[set_step] * direction;
            if (newFreq < (int32_t)FREQ_MIN || newFreq > (int32_t)BAND_10_MAX) return;

            BAND_Range_Change_Check(newFreq);

            // Обновляем дисплей с учётом смещения freetune
            uint32_t disp_freq = (uint32_t)((int32_t)BandsArray[BandIndex].bandFreqVFORX + freetune_offset_hz);
            FREQ_OnDisplay(disp_freq);
        }

        // Отмечаем активность пользователя
        USER_MarkActivity();
        return;
    }

    // Обычный режим: двигаем VFO
    int32_t newFreq = (int32_t)BandsArray[BandIndex].bandFreqVFORX + (int32_t)StepValue[set_step] * direction;

    // Проверка границ диапазонов
    if (newFreq < (int32_t)FREQ_MIN || newFreq > (int32_t)BAND_10_MAX) return;

    // Проверяем на смену диапазона и переключаем LO
    BAND_Range_Change_Check(newFreq);

    // Отмечаем активность пользователя
    USER_MarkActivity();
}

// Обработка поворота энкодера
void ENC_Rotation(void)
{
    if (encCounter != encLastCounter)
    {
    	int32_t delta = encCounter - encLastCounter;

    	if (delta < 0) // Прямое направление вращения энкодера
        {
            if (ProgState == PROG_STATE_WORK)
        	{
            	if (dac_set_volume)
            	{
            		// Установка уровня громкости ЦАП
            		if (dac_volume < DAC_VOLUME_MAX)
            			dac_volume += DAC_VOLUME_STEP;
            		else
            			dac_volume = DAC_VOLUME_MAX;

            		// Обновляем метку на дисплее
					VOL_Label_Update();
					// Активность - сохраняем значение во внешнюю флеш-память
					USER_MarkActivity();
            	}
            	else
            	{
            		// Смена частоты с проверкой диапазона
            		ENC_Handler_Tune(+1);
            	}
			}
            else if (ProgState == PROG_STATE_SETUP)
            {

            	if (SetupPageIndex == Page_1) // Первая страница настроек
				{
					if (SetupParamIndex == Param_1)
					{
						//Первый параметр - частота опорника SI5351
						if (SetupData.freqSiXtall + StepValue[set_step] <= BAND_10_MAX)
						{
							SetupData.freqSiXtall += StepValue[set_step];

							if (flagSI5351A) // Если SI5351 найдена на шине I2C
							{
								// Установка новой частоты на выходе CLK0 SI5351
								SI5351A_SetFreq(SI_CLK0_CTRL, SetupData.freqSiXtall, RX_FREQ_TUNE);
							}
						}
					}
					else if (SetupParamIndex == Param_2)
					{
						// Второй параметр - значение тока драйвера выходов SI5351
						currentSiDrvIdx += 1;
						if (currentSiDrvIdx > 3) {currentSiDrvIdx = 3;}
						// Устанавливаем новое значение тока драйвера SI5351
						SetupData.siCLKDrv = SiCLKDrv_Array[currentSiDrvIdx];
						if (flagSI5351A) //Если SI5351 найдена на шине I2C
						{
							// Применяем новое значение тока драйвера SI5351
							SI5351A_SetDrvClk(SI_CLK0_CTRL, SetupData.siCLKDrv);
							SI5351A_SetDrvClk(SI_CLK1_CTRL, SetupData.siCLKDrv);
						}
					}
					else if (SetupParamIndex == Param_3)
					{
						// Третий параметр - инверсия каналов I и Q для UAC1
						SetupData.swapIQ_UAC1 = true;
					}
					else if (SetupParamIndex == Param_4)
					{
						// Четвертый параметр - инверсия вращения энкодера
						SetupData.swapRotate_ENC = true;
					}

					VALUE_ParamOnDisplay();
				}
				else if (SetupPageIndex == Page_2) // Вторая страница настроек
				{
					if (SetupParamIndex == Param_1)
					{
						// Первый параметр - DC коррекция
						SetupData.DC_Corr = true;
					}
					else if (SetupParamIndex == Param_2)
					{
						// Второй параметр - AMP коррекция
						SetupData.AMP_Corr = true;
					}
					else if (SetupParamIndex == Param_3)
					{
						// Третий параметр - PH коррекция
						SetupData.PH_Corr = true;
					}
					else if (SetupParamIndex == Param_4)
					{
						// Четвертый параметр - AGC
						SetupData.AGC = true;

					}

					VALUE_ParamOnDisplay();
				}
				else if (SetupPageIndex == Page_3) // Третья страница настроек
				{
					if (SetupParamIndex == Param_1)
					{
						// Первый параметр - SM_corr
						if (SetupData.SMetr_corr + SMETR_CORR_STEP <= SMETR_CORR_MAX)
						{
							SetupData.SMetr_corr += SMETR_CORR_STEP;
						}

					}
					else if (SetupParamIndex == Param_2)
					{
						// Второй параметр - plotTop
						if (SetupData.plotTop + PLOT_TOP_STEP <= PLOT_TOP_MAX)
						{
							SetupData.plotTop += PLOT_TOP_STEP;
						}
					}
					else if (SetupParamIndex == Param_3)
					{
						// Третий параметр - plotRange
						if (SetupData.plotRange + PLOT_RANGE_STEP <= PLOT_RANGE_MAX)
						{
							SetupData.plotRange += PLOT_RANGE_STEP;
						}
					}
					else if (SetupParamIndex == Param_4)
					{
						// Четвертый параметр - Audio UAC1 (toggle)
						SetupData.audioOutDemod = !SetupData.audioOutDemod;
					}

					VALUE_ParamOnDisplay();
				}
            }
            else if (ProgState == PROG_STATE_EXTFLASH)
            {
            	// Листаем страницы содержимого внешней флеш памяти вперед
            	WL_Flash_Dump_NextPage();
            }
        }
        else if (delta > 0)  // Обратное направление вращения энкодера
        {
        	if (ProgState == PROG_STATE_WORK)
        	{
        		if (BandsArray[BandIndex].bandFreqVFORX - StepValue[set_step] >= FREQ_MIN)
        		{
        			if (dac_set_volume)
					{
						// Установка уровня громкости ЦАП
						if (dac_volume > DAC_VOLUME_MIN)
							dac_volume -= DAC_VOLUME_STEP;
						else
							dac_volume = DAC_VOLUME_MIN;

						// Обновляем метку на дисплее
						VOL_Label_Update();
						// Активность - сохраняем значение во внешнюю флеш-память
						USER_MarkActivity();
					}
					else
					{
						// Смена частоты с проверкой диапазона
						ENC_Handler_Tune(-1);
						// Активность - сохраняем значение во внешнюю флеш-память
						USER_MarkActivity();
					}
        		}
        	}
        	else if (ProgState == PROG_STATE_SETUP)
			{
        		if (SetupPageIndex == Page_1) // Первая страница настроек
				{
					if (SetupParamIndex == Param_1)
					{
						// Первый параметр - частота опорника SI5351
						if (SetupData.freqSiXtall - StepValue[set_step] <= BAND_10_MAX)
						{
							SetupData.freqSiXtall -= StepValue[set_step];

							if (flagSI5351A) // Если SI5351 найдена на шине I2C
							{
								// Установка новой частоты на выходе CLK0 SI5351
								SI5351A_SetFreq(SI_CLK0_CTRL, SetupData.freqSiXtall, RX_FREQ_TUNE);
							}
						}
					}
					else if (SetupParamIndex == Param_2)
					{
						// Второй параметр - значение тока драйвера выходов SI5351
						currentSiDrvIdx -= 1;
						if (currentSiDrvIdx < 0) {currentSiDrvIdx = 0;}
						// Устанавливаем новое значение тока драйвера SI5351
						SetupData.siCLKDrv = SiCLKDrv_Array[currentSiDrvIdx];
						if (flagSI5351A) // Если SI5351 найдена на шине I2C
						{
							// Применяем новое значение тока драйвера SI5351
							SI5351A_SetDrvClk(SI_CLK0_CTRL, SetupData.siCLKDrv);
							SI5351A_SetDrvClk(SI_CLK1_CTRL, SetupData.siCLKDrv);
						}
					}
					else if (SetupParamIndex == Param_3)
					{
						// Третий параметр - инверсия каналов I и Q для UAC1
						SetupData.swapIQ_UAC1 = false;
					}
					else if (SetupParamIndex == Param_4)
					{
						// Четвертый параметр - инверсия вращения энкодера
						SetupData.swapRotate_ENC = false;
					}

					VALUE_ParamOnDisplay();
				}
				else if (SetupPageIndex == Page_2) // Вторая страница настроек
				{
					if (SetupParamIndex == Param_1)
					{
						// Первый параметр - DC коррекция
						SetupData.DC_Corr = false;
					}
					else if (SetupParamIndex == Param_2)
					{
						// Второй параметр - AMP коррекция
						SetupData.AMP_Corr = false;
					}
					else if (SetupParamIndex == Param_3)
					{
						// Третий параметр - PH коррекция
						SetupData.PH_Corr = false;
					}
					else if (SetupParamIndex == Param_4)
					{
						// Четвертый параметр - AGC
						SetupData.AGC = false;
					}

					VALUE_ParamOnDisplay();
				}
				else if (SetupPageIndex == Page_3) // Третья страница настроек
				{
					if (SetupParamIndex == Param_1)
					{
						// Первый параметр - SM_corr
						if (SetupData.SMetr_corr - SMETR_CORR_STEP >= SMETR_CORR_MIN)
						{
							SetupData.SMetr_corr -= SMETR_CORR_STEP;
						}

					}
					else if (SetupParamIndex == Param_2)
					{
						// Второй параметр - plotTop
						if (SetupData.plotTop >= PLOT_TOP_STEP)
						{
							SetupData.plotTop -= PLOT_TOP_STEP;
						}
					}
					else if (SetupParamIndex == Param_3)
					{
						// Третий параметр - plotRange
						if (SetupData.plotRange - PLOT_RANGE_STEP >= PLOT_RANGE_MIN)
						{
							SetupData.plotRange -= PLOT_RANGE_STEP;
						}
					}
					else if (SetupParamIndex == Param_4)
					{
						// Четвертый параметр - Audio UAC1 (toggle)
						SetupData.audioOutDemod = !SetupData.audioOutDemod;
					}

					VALUE_ParamOnDisplay();
				}
			}
        	else if (ProgState == PROG_STATE_EXTFLASH)
			{
        		// Листаем страницы содержимого внешней флеш памяти назад
        		WL_Flash_Dump_PrevPage();
			}
        }

        encLastCounter = encCounter;
    }
}

// Старт TIM3
void ENC_TIM3_Start(void)
{
	// Запуск TIM3 для опроса энкодера
	HAL_TIM_Base_Start_IT(&htim3); //1 кГц, каждые 1 мс
}
