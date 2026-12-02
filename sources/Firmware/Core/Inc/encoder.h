/*
 * encoder.h
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 02-04-2026
 *
 */

#ifndef INC_ENCODER_H_
#define INC_ENCODER_H_

#include "main.h"

void ENC_Update(void);
void BAND_Range_Change_Check(int32_t newFreq);
void ENC_Rotation(void);
void ENC_TIM3_Start(void);

#endif /* INC_ENCODER_H_ */
