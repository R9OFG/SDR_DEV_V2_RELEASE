/* USER CODE BEGIN Header */
/**
  ******************************************************************************
  * @file           : main.h
  * @brief          : Header for main.c file.
  *                   This file contains the common defines of the application.
  ******************************************************************************
  * @attention
  *
  * Copyright (c) 2025 STMicroelectronics.
  * All rights reserved.
  *
  * This software is licensed under terms that can be found in the LICENSE file
  * in the root directory of this software component.
  * If no LICENSE file comes with this software, it is provided AS-IS.
  *
  ******************************************************************************
  */
/* USER CODE END Header */

/* Define to prevent recursive inclusion -------------------------------------*/
#ifndef __MAIN_H
#define __MAIN_H

#ifdef __cplusplus
extern "C" {
#endif

/* Includes ------------------------------------------------------------------*/
#include "stm32h7xx_hal.h"

/* Private includes ----------------------------------------------------------*/
/* USER CODE BEGIN Includes */

#include "stdio.h"
#include "stdlib.h"

#include "st7789.h"
#include "programm.h"
#include "setup_process.h"
#include "button.h"
#include "encoder.h"
#include "i2c.h"
#include "w25q64_ospi.h"

/* USER CODE END Includes */

/* Exported types ------------------------------------------------------------*/
/* USER CODE BEGIN ET */

/* USER CODE END ET */

/* Exported constants --------------------------------------------------------*/
/* USER CODE BEGIN EC */

/* USER CODE END EC */

/* Exported macro ------------------------------------------------------------*/
/* USER CODE BEGIN EM */

/* USER CODE END EM */

void HAL_TIM_MspPostInit(TIM_HandleTypeDef *htim);

/* Exported functions prototypes ---------------------------------------------*/
void Error_Handler(void);

/* USER CODE BEGIN EFP */

/* USER CODE END EFP */

/* Private defines -----------------------------------------------------------*/
#define TIM15_FS_DAC_Control_Pin GPIO_PIN_5
#define TIM15_FS_DAC_Control_GPIO_Port GPIOE
#define ADC3_MIC_Pin GPIO_PIN_3
#define ADC3_MIC_GPIO_Port GPIOF
#define BUT_1_Pin GPIO_PIN_0
#define BUT_1_GPIO_Port GPIOC
#define BUT_1_EXTI_IRQn EXTI0_IRQn
#define BUT_2_Pin GPIO_PIN_1
#define BUT_2_GPIO_Port GPIOC
#define BUT_2_EXTI_IRQn EXTI1_IRQn
#define BUT_3_Pin GPIO_PIN_2
#define BUT_3_GPIO_Port GPIOC
#define BUT_3_EXTI_IRQn EXTI2_IRQn
#define BUT_4_Pin GPIO_PIN_3
#define BUT_4_GPIO_Port GPIOC
#define BUT_4_EXTI_IRQn EXTI3_IRQn
#define ENC_A_Pin GPIO_PIN_0
#define ENC_A_GPIO_Port GPIOA
#define ENC_B_Pin GPIO_PIN_1
#define ENC_B_GPIO_Port GPIOA
#define RST_PIN_Pin GPIO_PIN_2
#define RST_PIN_GPIO_Port GPIOA
#define DC_PIN_Pin GPIO_PIN_3
#define DC_PIN_GPIO_Port GPIOA
#define CS_PIN_Pin GPIO_PIN_4
#define CS_PIN_GPIO_Port GPIOA
#define BLK_PIN_Pin GPIO_PIN_6
#define BLK_PIN_GPIO_Port GPIOA
#define PTT_ON_Pin GPIO_PIN_5
#define PTT_ON_GPIO_Port GPIOC
#define PTT_ON_EXTI_IRQn EXTI9_5_IRQn
#define ADC1_I_Pin GPIO_PIN_11
#define ADC1_I_GPIO_Port GPIOF
#define ADC2_Q_Pin GPIO_PIN_13
#define ADC2_Q_GPIO_Port GPIOF
#define POLAR_PWM_Pin GPIO_PIN_9
#define POLAR_PWM_GPIO_Port GPIOE
#define LED_PCB_Pin GPIO_PIN_7
#define LED_PCB_GPIO_Port GPIOG
#define TIM8_FS_ADC_Control_Pin GPIO_PIN_7
#define TIM8_FS_ADC_Control_GPIO_Port GPIOC

/* USER CODE BEGIN Private defines */

/* USER CODE END Private defines */

#ifdef __cplusplus
}
#endif

#endif /* __MAIN_H */
