/*
 * led_pcb.c
 *
 * Created on: Oct 27, 2025
 * Author: R9OFG.RU
 *
 * Modified:	10.01.2026
 *
 * MCU: STM32H723ZGT6
 * LED: Configure pin PG7 as GPIO_Output, GPIO level - High, GPIO Mode - Output, No pull-up and no pull-down, User Label - LED_PCB
 * Add: in main.c or other module - #include "led_pcb.h" //Led pcb
 */

#include "led_pcb.h"

//Функция смены состояния светика с неблокирующей задержкой
void Toggle_LED(void)
{
	// Неблокирующая задержка: 100 мс между переключениями
	static uint32_t last_toggle_time = 0;

	if (HAL_GetTick() - last_toggle_time >= 100)
	{
		// Меняем состояние PG7 через BSRR для атомарности (опционально)
		// XOR через ODR тоже работает, но BSRR надёжнее в многозадачности
		GPIOG->ODR ^= GPIO_ODR_OD7;

		// Обновляем таймер
		last_toggle_time = HAL_GetTick();
	}
}
