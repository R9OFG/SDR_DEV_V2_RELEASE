/*
 * button.h
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 28-03-2026
 *
 */

#ifndef INC_BUTTON_H_
#define INC_BUTTON_H_

#include "main.h"
#include "stdbool.h"

#define DEBOUNCE_DELAY_MS	25			// Антидребезг в мс

typedef void (*ButtonHandler_t)(void);	// Тип — функция-обработчик

typedef enum {
    BUTTON_WAIT_FALLING,  // Ждём нажатие
    BUTTON_WAIT_RISING    // Ждём отпускание
} ButtonState;

extern volatile bool StartSetup;

void Process_Button(void);

#endif /* INC_BUTTON_H_ */
