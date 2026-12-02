/*
 * setup_process.h
 *
 * Created:		12.09.2025
 * Author:		HTTPS://R9OFG.RU
 *
 * Modified:	21.03.2026
 *
 */

#include "setup_process.h"
#include "dac_dma.h"
#include "dsp.h"
#include "programm.h"

const uint8_t heightFont			= 20;					// Высота шрифта
const uint8_t yStrParam[4]			= {30, 56, 82, 108};	// Положение строки параметра по вертикали
const uint8_t cursor[4]				= {53, 79, 105, 131};	// Положение курсора по вертикали

SETUP_Data SetupData				= {SI_XTALL_FREQ_DEF,	// Массив настроек
									   SI_CLK_DRV_DEF,
									   false,			// swapIQ_UAC1
									   false,			// swapRotate_ENC
									   true,			// DC_Corr
									   false,			// AMP_Corr
									   false,			// PH_Corr
									   false,			// AGC
									   SMETR_CORR_DEF,	// SMetr_corr
									   PLOT_TOP_DEF,	// plotTop
									   PLOT_RANGE_DEF,	// plotRange
									   false};			// audioOutDemod

volatile PAGES SetupPageIndex		= Page_1;				// Текущая страница настроек
volatile PAGES OldPagesIndex		= Page_1;				// Предыдущая страница настроек
volatile PARAMS SetupParamIndex		= Param_1;				// Текущий параметр
volatile bool ChangeSetParam		= false;				// Флаг смены параметра настроек

// Преобразования значения текущего индекса тока драйвера  SI5351 в строку
 const char* SiCLKDrvToString(uint8_t value)
{
    switch(value)
    {
        case 0:  return "2mA";
        case 1:  return "4mA";
        case 2:  return "6mA";
        case 3:  return "8mA";
        default: return "err";
    }
}

// Чтение настроек из EEPROM
void SETUP_ReadFromExtFlash(void)
{
	// Значение частоты опорника SI5351
	// Если данные не прочитаны или невалидны — применяем значение по умолчанию
	if (WL_ReadLatestActive(PARAM_1, &SetupData.freqSiXtall) != HAL_OK ||
	    SetupData.freqSiXtall < FREQ_MIN ||
	    SetupData.freqSiXtall > BAND_10_MAX)
	{
	    SetupData.freqSiXtall = SI_XTALL_FREQ_DEF;
	}

	// Значение тока драйвера SI5351
	// сли данные не прочитаны или невалидны — применяем значение по умолчанию
	if (WL_ReadLatestActive(PARAM_2, &SetupData.siCLKDrv) != HAL_OK ||
		(SetupData.siCLKDrv != SI_DRV_2MA &&
		 SetupData.siCLKDrv != SI_DRV_4MA &&
		 SetupData.siCLKDrv != SI_DRV_6MA &&
		 SetupData.siCLKDrv != SI_DRV_8MA))
	{
		SetupData.siCLKDrv = SI_CLK_DRV_DEF;
	}
	// Индекс значения
	switch(SetupData.siCLKDrv)
	{
		case SI_DRV_2MA:  currentSiDrvIdx = 0; break;
		case SI_DRV_4MA:  currentSiDrvIdx = 1; break;
		case SI_DRV_6MA:  currentSiDrvIdx = 2; break;
		case SI_DRV_8MA:  currentSiDrvIdx = 3; break;
		default: currentSiDrvIdx = 3; break;
	}

	// Инверсия каналов I и Q для передачи в UAC1
	// Если данные не прочитаны или невалидны — применяем значение по умолчанию
	if (WL_ReadLatestActive(PARAM_3, &SetupData.swapIQ_UAC1) != HAL_OK ||
	    (SetupData.swapIQ_UAC1 != false && SetupData.swapIQ_UAC1 != true))
	{
	    SetupData.swapIQ_UAC1 = false;
	}

	// Инверсия вращения энкодера
	// Если данные не прочитаны или невалидны — применяем значение по умолчанию
	if (WL_ReadLatestActive(PARAM_4, &SetupData.swapRotate_ENC) != HAL_OK ||
		(SetupData.swapRotate_ENC != false && SetupData.swapRotate_ENC != true))
	{
		SetupData.swapRotate_ENC = false;
	}

	// DC коррекция
	// Если данные не прочитаны или невалидны — применяем значение по умолчанию
	if (WL_ReadLatestActive(PARAM_5, &SetupData.DC_Corr) != HAL_OK ||
		(SetupData.DC_Corr != false && SetupData.DC_Corr != true))
	{
		SetupData.DC_Corr = true;
	}

	// AMP коррекция
	// Если данные не прочитаны или невалидны — применяем значение по умолчанию
	if (WL_ReadLatestActive(PARAM_6, &SetupData.AMP_Corr) != HAL_OK ||
		(SetupData.AMP_Corr != false && SetupData.AMP_Corr != true))
	{
		SetupData.AMP_Corr = false;
	}

	// PH коррекция
	// Если данные не прочитаны или невалидны — применяем значение по умолчанию
	if (WL_ReadLatestActive(PARAM_7, &SetupData.PH_Corr) != HAL_OK ||
		(SetupData.PH_Corr != false && SetupData.PH_Corr != true))
	{
		SetupData.PH_Corr = false;
	}

	// AGC
	// Если данные не прочитаны или невалидны — применяем значение по умолчанию
	if (WL_ReadLatestActive(PARAM_8, &SetupData.AGC) != HAL_OK ||
		(SetupData.AGC != false && SetupData.AGC != true))
	{
		SetupData.AGC = false;
	}

	// S-metr коррекция
	// Если данные не прочитаны или невалидны — применяем значение по умолчанию
	if (WL_ReadLatestActive(PARAM_9, &SetupData.SMetr_corr) != HAL_OK ||
		    SetupData.SMetr_corr < SMETR_CORR_MIN ||
		    SetupData.SMetr_corr > SMETR_CORR_MAX)
	{
		SetupData.SMetr_corr = SMETR_CORR_DEF;
	}

	// Настройка верхней границы спектра водопада
	// Если данные не прочитаны или невалидны — применяем значение по умолчанию
	if (WL_ReadLatestActive(PARAM_10, &SetupData.plotTop) != HAL_OK ||
			SetupData.plotTop < PLOT_TOP_MIN ||
			SetupData.plotTop > PLOT_TOP_MAX)
	{
		SetupData.plotTop = PLOT_TOP_DEF;
	}

	// Настройка диапазона спектра водопада
	// Если данные не прочитаны или невалидны — применяем значение по умолчанию
	if (WL_ReadLatestActive(PARAM_11, &SetupData.plotRange) != HAL_OK ||
			SetupData.plotRange < PLOT_RANGE_MIN ||
			SetupData.plotRange > PLOT_RANGE_MAX)
	{
		SetupData.plotRange = PLOT_RANGE_DEF;
	}

	// Режим вывода UAC1: 0=I/Q, 1=демодулированное аудио
	if (WL_ReadLatestActive(PARAM_12, &SetupData.audioOutDemod) != HAL_OK ||
		(SetupData.audioOutDemod != false && SetupData.audioOutDemod != true))
	{
		SetupData.audioOutDemod = false;
	}

	// Уровень громкости DAC
	{
	    uint32_t temp_vol = 0;  // Временная переменная (тип хранения параметра)

	    // Читаем в temp_vol (передаём указатель на uint32_t)
	    if (WL_ReadLatestActive(PARAM_23, &temp_vol) != HAL_OK)
	    {
	        dac_volume = DAC_VOLUME_DEF;
	    }
	    else
	    {
	        // Приводим к int8_t (знаковое)
	        dac_volume = (int8_t)temp_vol;

	        // Проверяем диапазон уже для int8_t
	        if (dac_volume < DAC_VOLUME_MIN || dac_volume > DAC_VOLUME_MAX)
	        {
	            dac_volume = DAC_VOLUME_DEF;
	        }
	    }
	}

	// FreeTune: включён/выключен (FTUN). По умолчанию — включён, как раньше.
	{
		uint32_t ft = 0;
		if (WL_ReadLatestActive(PARAM_13, &ft) != HAL_OK || (ft != 0 && ft != 1))
			ft = 1;
		freetune_enabled = (ft != 0);
	}

	// DSP Notch: включён/выключен (NOTCH). По умолчанию — выключен.
	{
		uint32_t nt = 0;
		if (WL_ReadLatestActive(PARAM_14, &nt) != HAL_OK || (nt != 0 && nt != 1))
			nt = 0;
		dsp_notch_enabled = (nt != 0);
	}
}

// Запись одного параметра в Flash
void SETUP_WriteParam(uint32_t param_id, uint32_t value)
{
	if (WL_WriteParam(param_id, value) != HAL_OK)
	{
		BLK_ON();
		ST7789_FillScreen_DMA(BLACK, ST7789_FULL_PIXEL);
		char err_msg[64];
		snprintf(err_msg, sizeof(err_msg), "Write param #%lu error ", param_id);
		ST7789_DrawStringOneByteFonts(0, 0, err_msg, WHITE, BLACK, X1);
		Error_Handler();
	}
}

// Запись всех параметров в Flash
void SETUP_WriteToExtFlash(void)
{
	ST7789_FillScreen_DMA(BLACK, ST7789_FULL_PIXEL);
	ST7789_DrawStringOneByteFonts(0, 0, "Write settings...", WHITE, BLACK, X1);

	const struct
	{
		uint32_t  id;
		uint32_t val;
	} params[] =
	{
		{ PARAM_1,  SetupData.freqSiXtall   },
		{ PARAM_2,  SetupData.siCLKDrv      },
		{ PARAM_3,  SetupData.swapIQ_UAC1   },
		{ PARAM_4,  SetupData.swapRotate_ENC},
		{ PARAM_5,  SetupData.DC_Corr       },
		{ PARAM_6,  SetupData.AMP_Corr      },
		{ PARAM_7,  SetupData.PH_Corr       },
		{ PARAM_8,  SetupData.AGC           },
		{ PARAM_9,  SetupData.SMetr_corr    },
		{ PARAM_10, SetupData.plotTop       },
		{ PARAM_11, SetupData.plotRange     },
		{ PARAM_12, SetupData.audioOutDemod },
		{ PARAM_13, freetune_enabled ? 1u : 0u },
		{ PARAM_14, dsp_notch_enabled ? 1u : 0u }
	};

	for (uint8_t i = 0; i < sizeof(params)/sizeof(params[0]); i++)
	{
		SETUP_WriteParam(params[i].id, params[i].val);
	}
}

// Вывод значений параметров
void VALUE_ParamOnDisplay(void)
{
	char strParam[10];
	
	if (SetupPageIndex == Page_1)
	{
		switch (SetupParamIndex)
		{
			case Param_1:
			sprintf(strParam, "%lu", SetupData.freqSiXtall); STEP_OnDisplay();
			break;
			case Param_2:
			sprintf(strParam, "%s\n", SiCLKDrvToString(currentSiDrvIdx));
			break;
			case Param_3:
			if (!SetupData.swapIQ_UAC1)
				sprintf(strParam, "No");
			else
				sprintf(strParam, "Yes");
			break;
			case Param_4:
			if (!SetupData.swapRotate_ENC)
				sprintf(strParam, "No");
			else
				sprintf(strParam, "Yes");
			break;				
		}
	}
	else if (SetupPageIndex == Page_2)
	{
		switch (SetupParamIndex)
		{
			case Param_1:
			if (!SetupData.DC_Corr)
				sprintf(strParam, "No");
			else
				sprintf(strParam, "Yes");
			break;
			case Param_2:
			if (!SetupData.AMP_Corr)
				sprintf(strParam, "No");
			else
				sprintf(strParam, "Yes");
			break;
			case Param_3:
			if (!SetupData.PH_Corr)
				sprintf(strParam, "No");
			else
				sprintf(strParam, "Yes");
			break;
			case Param_4:
			if (!SetupData.AGC)
				sprintf(strParam, "No");
			else
				sprintf(strParam, "Yes");
			break;
		}
	}
	else if (SetupPageIndex == Page_3)
	{
		switch (SetupParamIndex)
		{
			case Param_1:
			sprintf(strParam, "%lu", SetupData.SMetr_corr);
			break;
			case Param_2:
			sprintf(strParam, "%lu", SetupData.plotTop);
			break;
			case Param_3:
			sprintf(strParam, "%lu", SetupData.plotRange);
			break;
			case Param_4:
			if (!SetupData.audioOutDemod)
				sprintf(strParam, "I/Q");
			else
				sprintf(strParam, "Demod");
			break;
		}
	}
	
	// Очищаем поле
	ST7789_DrawFillRectangle_DMA(200, yStrParam[SetupParamIndex], CurrentWidth - 1, yStrParam[SetupParamIndex] + heightFont, BLACK);
	// Выводим значение
	ST7789_DrawStringOneByteFonts(200, yStrParam[SetupParamIndex], strParam, WHITE, BLACK, X2);
}

// Перемещение по параметрам на текущей странице настроек
void SET_ParamOnDisplay(void)
{
	if (SetupParamIndex == Param_1) {ST7789_DrawLine(0, cursor[3], CurrentWidth - 1, cursor[3], BLACK);}
	else {ST7789_DrawLine(0, cursor[SetupParamIndex - 1], CurrentWidth - 1, cursor[SetupParamIndex - 1], BLACK);}
	ST7789_DrawLine(0, cursor[SetupParamIndex], CurrentWidth - 1, cursor[SetupParamIndex], YELLOW);
	
	// Назначение левой кнопки для изменения шага, если выбран параметр смены частоты опорника SI5351
	if (SetupPageIndex == Page_1 && SetupParamIndex == Param_1) {ST7789_DrawStringOneByteFonts(28, CurrentHeight - 23, "STEP", WHITE, GREY, X2); STEP_OnDisplay();}
	else
	{
		if (SetupPageIndex == Page_1) {ST7789_DrawFillRectangle_DMA(1, CurrentHeight - 25, 105, CurrentHeight - 2, GREY); STEP_OnDisplay();}
	}
}

// Вывод параметров
void PARAMS_OnDisplay(void)
{
	if (SetupPageIndex == Page_1)
	{
		//Параметры первой страницы настроек
		ST7789_DrawStringOneByteFonts(0, yStrParam[Param_1], "SI Xtall freq", WHITE, BLACK, X2);
		ST7789_DrawStringOneByteFonts(0, yStrParam[Param_2], "SI Clk drv", WHITE, BLACK, X2);
		ST7789_DrawStringOneByteFonts(0, yStrParam[Param_3], "Swap IQ UAC1", WHITE, BLACK, X2);
		ST7789_DrawStringOneByteFonts(0, yStrParam[Param_4], "Swap ENC", WHITE, BLACK, X2);
	}
	else if (SetupPageIndex == Page_2)
	{
		//Параметры второй страницы настроек
		ST7789_DrawStringOneByteFonts(0, yStrParam[Param_1], "DC corr", WHITE, BLACK, X2);
		ST7789_DrawStringOneByteFonts(0, yStrParam[Param_2], "AMP corr", WHITE, BLACK, X2);
		ST7789_DrawStringOneByteFonts(0, yStrParam[Param_3], "PH corr", WHITE, BLACK, X2);
		ST7789_DrawStringOneByteFonts(0, yStrParam[Param_4], "AGC", WHITE, BLACK, X2);
	}
	else if (SetupPageIndex == Page_3)
	{
		//Параметры второй страницы настроек
		ST7789_DrawStringOneByteFonts(0, yStrParam[Param_1], "S-metr corr", WHITE, BLACK, X2);
		ST7789_DrawStringOneByteFonts(0, yStrParam[Param_2], "Plot top", WHITE, BLACK, X2);
		ST7789_DrawStringOneByteFonts(0, yStrParam[Param_3], "Plot range", WHITE, BLACK, X2);
		ST7789_DrawStringOneByteFonts(0, yStrParam[Param_4], "Audio UAC1", WHITE, BLACK, X2);
	}
	
	//Выводим параметры
	for (PARAMS i = Param_1; i <= Param_4; i++) {SetupParamIndex = i; VALUE_ParamOnDisplay();}
	SetupParamIndex = Param_1;
	
	//Выделение первого параметра
	SET_ParamOnDisplay();
}	

// Вывод страниц настроек
void PAGE_OnDisplay(void)
{
	//Подготовка дисплея
	ST7789_FillScreen_DMA(BLACK, ST7789_FULL_PIXEL);
	ST7789_DrawLine(0, 24, 180, 24,WHITE);
	ST7789_DrawFillRectangle_DMA(1, CurrentHeight - 25, CurrentWidth - 1, CurrentHeight - 1, GREY);
	ST7789_DrawRectangle(0, CurrentHeight - 26, 106, CurrentHeight - 1, WHITE);
	ST7789_DrawRectangle(106, CurrentHeight - 26, 212, CurrentHeight-1, WHITE);
	ST7789_DrawRectangle(212, CurrentHeight -26, CurrentWidth - 1, CurrentHeight - 1, WHITE);
	
	
	if (SetupPageIndex == Page_1)
	{
		//Заголовок страницы
		ST7789_DrawStringOneByteFonts(0, 0, "SETUP page 1:", WHITE, BLACK, X2);
		//Описания кнопок
		ST7789_DrawStringOneByteFonts(132, CurrentHeight - 23, "NEXT", WHITE, GREY, X2);
		ST7789_DrawStringOneByteFonts(234, CurrentHeight - 23, "EXIT", WHITE, GREY, X2);
		OldPagesIndex = Page_1; 
	}
	else if (SetupPageIndex == Page_2)
		{
			//Заголовок страницы
			ST7789_DrawStringOneByteFonts(0, 0, "SETUP page 2:", WHITE, BLACK, X2);
			//Описания кнопок
			ST7789_DrawStringOneByteFonts(28, CurrentHeight - 23, "PREV", WHITE, GREY, X2);
			ST7789_DrawStringOneByteFonts(132, CurrentHeight - 23, "NEXT", WHITE, GREY, X2);
			ST7789_DrawStringOneByteFonts(234, CurrentHeight - 23, "EXIT", WHITE, GREY, X2);
			OldPagesIndex = Page_2;
		}
	else if (SetupPageIndex == Page_3)
	{
		//Заголовок страницы
		ST7789_DrawStringOneByteFonts(0, 0, "SETUP page 3:", WHITE, BLACK, X2);
		//Описания кнопок
		ST7789_DrawStringOneByteFonts(28, CurrentHeight - 23, "PREV", WHITE, GREY, X2);
		ST7789_DrawStringOneByteFonts(234, CurrentHeight - 23, "EXIT", WHITE, GREY, X2);
		OldPagesIndex = Page_3;
	}
	
	//Вывод параметров настроек
	PARAMS_OnDisplay();

	//Включение подсветки дисплея
	BLK_ON();
}
