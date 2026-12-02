/*
 * i2c.c
 *
 * Created:		11.03.2025
 * Author:		HTTPS://R9OFG.RU
 *
 * Modified:	01.03.2026
 *
 */

#include "i2c.h"

extern I2C_HandleTypeDef hi2c1;

char str[100] = "";

//Функция сканирования шины I2C
void I2C_Scan(void)
{
    uint8_t i;
    uint8_t y = 1;
    HAL_StatusTypeDef result;
    uint8_t deviceCount = 0;

    if (monitorScan)
    {
    	BLK_ON();
    	ST7789_DrawStringOneByteFonts(0, 0, "Scanning I2C bus...", WHITE, BLACK, X1);
    }

    //Проверяем все возможные адреса (0x01 - 0x7F)
    for (i = 1; i < 128; i++)
    {
        //Попытка отправить сигнал по адресу
        result = HAL_I2C_IsDeviceReady(&hi2c1, (uint16_t)(i << 1), 1, 100);

        if (result == HAL_OK)
        {
            //Проверяем найдено ли устройство SI5351A
			if(i == SI_I2C_ADDR)
			{
				flagSI5351A = 1;
				if (monitorScan)
				{
					//Если устройство отвечает, выводим его адрес
					sprintf(str, "Device SI5351A found at address: 0x%02X", i);
					ST7789_DrawStringOneByteFonts(0, 10 * y + 10, str, WHITE, BLACK, X1);
				}
			}

            deviceCount++;
            y++;
        }
    }

    if (deviceCount == 0)
    {
    	if (monitorScan) {ST7789_DrawStringOneByteFonts(0, 20, "No I2C devices found.", WHITE, BLACK, X1);}
        //Останавливаем
        //Error_Handler();
    }
    else
    {
        if (flagSI5351A != 1)
        {
        	if (monitorScan) {ST7789_DrawStringOneByteFonts(0, 20, "I2C error!", WHITE, BLACK, X1);}
        	//Останавливаем
        	//Error_Handler();
        }
        else
    	{
        	if (monitorScan)
        	{
        		sprintf(str, "Total devices found: %d", deviceCount);
        		ST7789_DrawStringOneByteFonts(0, 10 * y + 20, str, WHITE, BLACK, X1);
        	}
    	}
    }

    if (monitorScan) {HAL_Delay(2000); BLK_OFF();}
}
