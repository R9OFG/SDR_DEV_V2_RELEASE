/*
 * led_pcb.h
 *
 * Created on: Oct 27, 2025
 * Author: R9OFG.RU
 *
 * Modified:	10.01.2026
 *
 */

#ifndef INC_LED_PCB_H_
#define INC_LED_PCB_H_

#include "main.h"

#define LED_OFF()		(GPIOG->BSRR = GPIO_BSRR_BS7)	//Выключаем светик на плате PG7
#define LED_ON()		(GPIOG->BSRR = GPIO_BSRR_BR7)	//Включаем светик на плате PG7
#define LED_TOGGLE()	(GPIOG->ODR ^= LED_PCB_Pin)		//Меняем состояние светика на плате PG7

void Toggle_LED(void);

#endif /* INC_LED_PCB_H_ */
