/*
 * si5351a.c
 *
 * Created:		11.03.2025
 * Author:		HTTPS://R9OFG.RU
 *
 * Modified:	06-04-2026
 *
 */

#include "si5351a.h"

extern I2C_HandleTypeDef hi2c1;

uint8_t SiCLKDrv_Array[4] 	= {SI_DRV_2MA,			//Массив допустимых значений тока драйвера
							   SI_DRV_4MA,
							   SI_DRV_6MA,
							   SI_DRV_8MA};

uint8_t flagSI5351A			= 0;					//Флаг наличия устройства на шине I2C
int8_t currentSiDrvIdx		= 3;					//Текущий индекс значения тока драйвера SI5351
volatile uint32_t si_fVCO	= 0;					//Текущая частота PLL

/*
 * Записываем 8-битное значение регистра в SI5351A по шине I2C
 * с защитой от зависания и перезапуском I2C
 */
HAL_StatusTypeDef SI5351A_WriteData(uint8_t reg, uint8_t value)
{
    HAL_StatusTypeDef status;
    uint8_t retries = 3;

    while (retries--)
    {
        status = HAL_I2C_IsDeviceReady(&hi2c1, (SI_I2C_ADDR << 1), 3, 10);
        if (status == HAL_OK)
        {
            status = HAL_I2C_Mem_Write(&hi2c1, SI_I2C_ADDR<<1,
                                       reg, I2C_MEMADD_SIZE_8BIT,
                                       &value, 1, 10);
            if (status == HAL_OK) return HAL_OK;
        }

        //Если ошибка, перезапускаем I2C
        __HAL_RCC_I2C2_FORCE_RESET();
        __HAL_RCC_I2C2_RELEASE_RESET();
        HAL_Delay(1);
    }

    return status; //Если все попытки неудачны
}

/*
 * Настройки для PLL_A/B с mult, num и denom
 * mult в диапазоне 15..90
 * num в диапазоне 0..1,048,575 (0xFFFFF)
 * denom в диапазоне 0..1,048,575 (0xFFFFF)
 */
void SI5351A_SetupPLL(uint8_t pll, uint8_t mult, uint32_t num, uint32_t denom)
{
	//Проверка диапазона mult
	if(mult < 15) mult = 15;
	if(mult > 90) mult = 90;

	uint32_t frac = (uint32_t)((((uint64_t)num) << 7) / denom); //Замена floor(128*num/denom)

	uint32_t P1 = 128 * mult + frac - 512;
	uint32_t P2 = ((uint64_t)num << 7) - (uint64_t)denom * frac;
	uint32_t P3 = denom;

	//Запись в регистры SI5351A
	SI5351A_WriteData(pll + 0, (P3 & 0x0000FF00) >> 8);
	SI5351A_WriteData(pll + 1, (P3 & 0x000000FF));
	SI5351A_WriteData(pll + 2, (P1 & 0x00030000) >> 16);
	SI5351A_WriteData(pll + 3, (P1 & 0x0000FF00) >> 8);
	SI5351A_WriteData(pll + 4, (P1 & 0x000000FF));
	SI5351A_WriteData(pll + 5, ((P3 & 0x000F0000) >> 12) | ((P2 & 0x000F0000) >> 16));
	SI5351A_WriteData(pll + 6, (P2 & 0x0000FF00) >> 8);
	SI5351A_WriteData(pll + 7, (P2 & 0x000000FF));
}

/*
 * Установка MultiSynth с целочисленным делителем и R-делителем
 * R-делитель - это битовое значение, которое помещается в соответствующий регистр, см. #define в si5351a.h
 */
void SI5351A_SetupMultisynth(uint8_t synth, uint32_t divider, uint8_t rDiv)
{
	uint32_t P1 = 128 * divider - 512;
	uint32_t P2 = 0;
	uint32_t P3 = 1;

	//Запись в регистры SI5351A
	SI5351A_WriteData(synth + 0, (P3 & 0x0000FF00) >> 8);
	SI5351A_WriteData(synth + 1, (P3 & 0x000000FF));
	SI5351A_WriteData(synth + 2, ((P1 & 0x00030000) >> 16) | rDiv);
	SI5351A_WriteData(synth + 3, (P1 & 0x0000FF00) >> 8);
	SI5351A_WriteData(synth + 4, (P1 & 0x000000FF));
	SI5351A_WriteData(synth + 5, ((P3 & 0x000F0000) >> 12) | ((P2 & 0x000F0000) >> 16));
	SI5351A_WriteData(synth + 6, (P2 & 0x0000FF00) >> 8);
	SI5351A_WriteData(synth + 7, (P2 & 0x000000FF));
}

/*
 * Выключение указанного выхода, параметр - выход CLK0/CLK1/CLK2
 */
void SI5351A_OutOff(uint8_t clk)
{
	SI5351A_WriteData(clk, SI_CLKX_OFF);
}

/*
 * Включение указанного выхода, параметры - выход CLK0/CLK1/CLK2 и выбор силы тока драйвера и PLL_A/B
 */
void SI5351A_SetDrvClk(uint8_t clk, uint8_t drv)
{
	if (clk == SI_CLK0_CTRL)
	{
		//CLK0 от PLLA
		SI5351A_WriteData(clk, drv | SI_CLK_SRC_PLL_A);
	}
	else if (clk == SI_CLK1_CTRL)
	{
		//CLK1 от PLLB
		SI5351A_WriteData(clk, drv | SI_CLK_SRC_PLL_B);
	}
	else if (clk == SI_CLK2_CTRL)
	{
		//CLK2 от PLLB
		SI5351A_WriteData(clk, drv | SI_CLK_SRC_PLL_B);
	}
}

/*
 * Сброс указанного PLL_A/B, параметр - PLL_A/B
 */
void SI5351A_ResetPLLx(uint8_t pll)
{
	if (pll == SI_SYNTH_PLL_A) {SI5351A_WriteData(SI_PLL_RST, SI_PLL_A_RST);}		//Сброс PLLA
	else if (pll == SI_SYNTH_PLL_B) {SI5351A_WriteData(SI_PLL_RST, SI_PLL_B_RST);}	//Сброс PLLB
}

/*
 * Инициализация генератора
 */
void SI5351_Init(void)
{
	/*
	 * Запрещаем все выходы, значения:
	 * 0xFF - все запрещены
	 * 0xFE - разрешен только CLK0
	 * 0xFC - разрешены только CLK0/CLK1
	 * 0xF8 - разрешены только CLK0/CLK1/CLK2
	 */
	SI5351A_WriteData(SI_CLKX_DISABLE, 0xFF);

	//Отключаем все три выхода
	SI5351A_OutOff(SI_CLK0_CTRL);
	SI5351A_OutOff(SI_CLK1_CTRL);
	SI5351A_OutOff(SI_CLK2_CTRL);

	//Источник опорной частоты — кварц для обеих PLL_A/B, для SI5351A (10-MSOP) не актуально
	SI5351A_WriteData(SI_XTL_SRC_PLL, SI_XTL_SRC_PLL_AB);

	/*
	 * Нагрузка кварцевого резонатора внутренними конденсаторами,
	 * чем точнее выбрана суммарная емкость внутренних и внешних конденсаторов,
	 * тем точнее генерация частоты, либо корректируем выходную частоту,
	 * значением кварцевого резонатора - SI_XTALL_FREQ_DEF
	 */
	SI5351A_WriteData(SI_CRYSTAL_LOAD, SI_CRYSTAL_LOAD_10PF);

	//Сбрасываем оба PLL
	SI5351A_WriteData(SI_PLL_RST, SI_PLL_ALL_RST);

	//Разрешаем выходы, CLK0/CLK1
	SI5351A_WriteData(SI_CLKX_DISABLE, 0xFC);
}

/*
 * Генерация заданной частоты,
 * задаваемая частота должна находится в диапазоне от 1 МГц до 150 МГц
 *
 * Особенности:
 * - Для CLK0 входная частота умножается на 4 (внешний делитель на 4 для I/Q)
 * - Используется целочисленный режим Multisynth (требуется чётный делитель R >= 4)
 * - PLL настраивается точно под нужную частоту, чтобы избежать ошибок округления
 * - Частота VCO (PLL) всегда остаётся в допустимом диапазоне 600–900 МГц
 */
void SI5351A_SetFreq(uint8_t clk, uint32_t siXtallFeq, uint32_t freq)
{
	//Для CLK0 — умножаем на 4, так как сигнал идёт на внешний триггер
	//для формирования квадратурных сигналов (0°/90°), который делит на 4
	if (clk == SI_CLK0_CTRL)
	{
		freq *= 4;
	}

	//ШАГ 1: Подбор оптимального чётного делителя R и частоты VCO
	//Условия:
	//- R должно быть чётным и >= 4 (требование SI5351 для integer mode)
	//- f_VCO = freq * R должно быть в диапазоне [600 МГц; 900 МГц]

	uint32_t R = 0;
	si_fVCO = 0;

	//Перебираем возможные чётные делители, начиная с минимального (лучшая точность)
	for (uint32_t r = 4; r <= 255; r += 2)
	{
		//Используем 64-битное умножение, чтобы избежать переполнения
		uint64_t vco = (uint64_t)freq * r;

		//Проверяем, попадает ли VCO в допустимый диапазон
		if (vco >= SI_PLL_VCO_MIN && vco <= SI_PLL_VCO_MAX)
		{
			R = r;
			si_fVCO = (uint32_t)vco;
			break; //Берём наименьший R — выше частота VCO → лучше стабильность и точность
		}
	}

	//Если не найдено подходящего R — частота вне поддерживаемого диапазона
	if (R == 0)
	{
		//Можно добавить обработку ошибки (например, отключить выход)
		return;
	}

	//ШАГ 2: Расчёт параметров PLL для получения fVCO
	//PLL частота: fVCO = siXtallFeq * (mult + num / denom)
	//Используем максимальный знаменатель для точности (20 бит)

	uint32_t mult = si_fVCO / siXtallFeq;
	uint32_t remainder = si_fVCO % siXtallFeq;

	//Вычисляем числитель дробной части: num = (remainder * SI_MULTIPLIER) / siXtallFeq
	//Используем 64-битную арифметику для точности
	uint32_t num = (uint32_t)(((uint64_t)remainder * SI_MULTIPLIER) / siXtallFeq);
	uint32_t denom = SI_MULTIPLIER; //= 1048575 (максимум для 20 бит)

	//Настройка соответствующего PLL (A для CLK0, B для CLK1)
	if (clk == SI_CLK0_CTRL)
	{
		SI5351A_SetupPLL(SI_SYNTH_PLL_A, mult, num, denom);
		SI5351A_ResetPLLx(SI_SYNTH_PLL_A);
	}
	else if (clk == SI_CLK1_CTRL)
	{
		SI5351A_SetupPLL(SI_SYNTH_PLL_B, mult, num, denom);
		SI5351A_ResetPLLx(SI_SYNTH_PLL_B);
	}

	//ШАГ 3: Настройка Multisynth с целым чётным делителем R
	//В целочисленном режиме Multisynth использует только R (дробная часть = 0)
	//R уже гарантированно чётное и в допустимом диапазоне

	if (clk == SI_CLK0_CTRL)
	{
		//Предполагается, что SI5351A_SetupMultisynth принимает делитель и R-делитель
		//и настраивает Multisynth в целочисленном режиме
		SI5351A_SetupMultisynth(SI_SYNTH_MS_0, R, SI_R_DIV_1);
	}
	else if (clk == SI_CLK1_CTRL)
	{
		SI5351A_SetupMultisynth(SI_SYNTH_MS_1, R, SI_R_DIV_1);
	}

	//Выходная частота будет: fVCO / R = freq (с очень высокой точностью)
	//Пример:
	//Запрашиваем 28225 кГц → для CLK0: freq = 112900 кГц
	//Подбираем R = 6 → fVCO = 112900 * 6 = 677400 кГц = 677.4 МГц
	//PLL настраивается на 677.4 МГц, Multisynth делит на 6 → выход = 112.9 МГц
}
