/*
 * w25q64_ospi.h
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 21-03-2026
 *
 */

#ifndef W25Q64_OSPI_H
#define W25Q64_OSPI_H

#include "main.h"

//Параметры памяти W24Q64
#define W25Q64_SECTOR_SIZE		4096U					// Размер сектора
#define W25Q64_PAGE_SIZE		256U					// Размер страницы флешпамяти

#define WL_SECTOR_A_ADDR		0x000000U				// Адрес начала сектора A
#define WL_SECTOR_B_ADDR		0x001000U				// Адрес начала сектора B
#define WL_SECTOR_SIZE			W25Q64_SECTOR_SIZE		// Размер сектора - 4096
#define WL_SECTOR_OVER			513						// Признак переполнения сектора
#define WL_RECORD_SIZE     		sizeof(WL_Record_t)		// Размер одной записи(слота) - 8 байт
#define WL_SLOT_SIZE			WL_RECORD_SIZE			// Размер одного слота
#define WL_SLOT_COUNT			(WL_SECTOR_SIZE / 8)	// Кол-во слотов в секторе - 512
#define WL_SLOT_READ_ERR		555						// Признак ошибки чтения слота


#define MAX_ERASE_TIME_MS_DEF	18000					// 15 секунд стирания внешней флешпамяти, можно построить!

#define FREE_KEY				0xFFFFFFFF				// Ключ свободного слота

// ============================================================================
// Ключи для хранения настроек
// Формат ключа: 0xXXABCDEF, где XX = номер параметра (01..24)
// ============================================================================
#define PARAM_1   				0x01ABCDEFU				// Частота опорника SI5351
#define PARAM_2   				0x02ABCDEFU				// Ток драйвера SI5351
#define PARAM_3   				0x03ABCDEFU				// Инверсия каналов I и Q для передачи в UAC1
#define PARAM_4   				0x04ABCDEFU				// Инверсия вращения энкодера
#define PARAM_5   				0x05ABCDEFU				// DC коррекция
#define PARAM_6   				0x06ABCDEFU				// Амплитудная коррекция
#define PARAM_7   				0x07ABCDEFU				// Фазовая коррекция
#define PARAM_8   				0x08ABCDEFU				// Автоматическая регулировка усиления по аудио
#define PARAM_9   				0x09ABCDEFU
#define PARAM_10  				0x10ABCDEFU
#define PARAM_11  				0x11ABCDEFU
#define PARAM_12  				0x12ABCDEFU
#define PARAM_13  				0x13ABCDEFU				// FreeTune включён (FTUN)
#define PARAM_14  				0x14ABCDEFU				// DSP Notch включён (NOTCH)
#define PARAM_13  				0x13ABCDEFU
#define PARAM_14  				0x14ABCDEFU
#define PARAM_15  				0x15ABCDEFU
#define PARAM_16  				0x16ABCDEFU
#define PARAM_17  				0x17ABCDEFU
#define PARAM_18  				0x18ABCDEFU
#define PARAM_19  				0x19ABCDEFU
#define PARAM_20  				0x20ABCDEFU
#define PARAM_21  				0x21ABCDEFU
#define PARAM_22  				0x22ABCDEFU
#define PARAM_23  				0x23ABCDEFU				// Уровень громкости DAC
#define PARAM_24  				0x24ABCDEFU				// Индекс активного диапазона (0..9)

// ============================================================================
// Ключи для хранения настроек диапазонов (10 диапазонов × 5 параметров = 50 ключей)
// Порядок: 160, 80, 60, 40, 30, 20, 17, 15, 12, 10
// Формат ключа: 0x2XABCDEF, где X = номер параметра (25..74)
// Для каждого диапазона: 0=VFORX, 1=VFOTX, 2=Mode, 3=ampCoeff, 4=phaseCoeff
// ============================================================================

// BAND_160 (band=0): base = 25
#define PARAM_25   0x25ABCDEFU  // BAND_160: bandFreqVFORX
#define PARAM_26   0x26ABCDEFU  // BAND_160: bandFreqVFOTX
#define PARAM_27   0x27ABCDEFU  // BAND_160: bandMode
#define PARAM_28   0x28ABCDEFU  // BAND_160: ampCoeff      ← NEW
#define PARAM_29   0x29ABCDEFU  // BAND_160: phaseCoeff    ← NEW

// BAND_80 (band=1): base = 30
#define PARAM_30   0x30ABCDEFU  // BAND_80:  bandFreqVFORX
#define PARAM_31   0x31ABCDEFU  // BAND_80:  bandFreqVFOTX
#define PARAM_32   0x32ABCDEFU  // BAND_80:  bandMode
#define PARAM_33   0x33ABCDEFU  // BAND_80:  ampCoeff
#define PARAM_34   0x34ABCDEFU  // BAND_80:  phaseCoeff

// BAND_60 (band=2): base = 35
#define PARAM_35   0x35ABCDEFU  // BAND_60:  bandFreqVFORX
#define PARAM_36   0x36ABCDEFU  // BAND_60:  bandFreqVFOTX
#define PARAM_37   0x37ABCDEFU  // BAND_60:  bandMode
#define PARAM_38   0x38ABCDEFU  // BAND_60:  ampCoeff
#define PARAM_39   0x39ABCDEFU  // BAND_60:  phaseCoeff

// BAND_40 (band=3): base = 40
#define PARAM_40   0x40ABCDEFU  // BAND_40:  bandFreqVFORX
#define PARAM_41   0x41ABCDEFU  // BAND_40:  bandFreqVFOTX
#define PARAM_42   0x42ABCDEFU  // BAND_40:  bandMode
#define PARAM_43   0x43ABCDEFU  // BAND_40:  ampCoeff
#define PARAM_44   0x44ABCDEFU  // BAND_40:  phaseCoeff

// BAND_30 (band=4): base = 45
#define PARAM_45   0x45ABCDEFU  // BAND_30:  bandFreqVFORX
#define PARAM_46   0x46ABCDEFU  // BAND_30:  bandFreqVFOTX
#define PARAM_47   0x47ABCDEFU  // BAND_30:  bandMode
#define PARAM_48   0x48ABCDEFU  // BAND_30:  ampCoeff
#define PARAM_49   0x49ABCDEFU  // BAND_30:  phaseCoeff

// BAND_20 (band=5): base = 50
#define PARAM_50   0x50ABCDEFU  // BAND_20:  bandFreqVFORX
#define PARAM_51   0x51ABCDEFU  // BAND_20:  bandFreqVFOTX
#define PARAM_52   0x52ABCDEFU  // BAND_20:  bandMode
#define PARAM_53   0x53ABCDEFU  // BAND_20:  ampCoeff
#define PARAM_54   0x54ABCDEFU  // BAND_20:  phaseCoeff

// BAND_17 (band=6): base = 55
#define PARAM_55   0x55ABCDEFU  // BAND_17:  bandFreqVFORX
#define PARAM_56   0x56ABCDEFU  // BAND_17:  bandFreqVFOTX
#define PARAM_57   0x57ABCDEFU  // BAND_17:  bandMode
#define PARAM_58   0x58ABCDEFU  // BAND_17:  ampCoeff
#define PARAM_59   0x59ABCDEFU  // BAND_17:  phaseCoeff

// BAND_15 (band=7): base = 60
#define PARAM_60   0x60ABCDEFU  // BAND_15:  bandFreqVFORX
#define PARAM_61   0x61ABCDEFU  // BAND_15:  bandFreqVFOTX
#define PARAM_62   0x62ABCDEFU  // BAND_15:  bandMode
#define PARAM_63   0x63ABCDEFU  // BAND_15:  ampCoeff
#define PARAM_64   0x64ABCDEFU  // BAND_15:  phaseCoeff

// BAND_12 (band=8): base = 65
#define PARAM_65   0x65ABCDEFU  // BAND_12:  bandFreqVFORX
#define PARAM_66   0x66ABCDEFU  // BAND_12:  bandFreqVFOTX
#define PARAM_67   0x67ABCDEFU  // BAND_12:  bandMode
#define PARAM_68   0x68ABCDEFU  // BAND_12:  ampCoeff
#define PARAM_69   0x69ABCDEFU  // BAND_12:  phaseCoeff

// BAND_10 (band=9): base = 70
#define PARAM_70   0x70ABCDEFU  // BAND_10:  bandFreqVFORX
#define PARAM_71   0x71ABCDEFU  // BAND_10:  bandFreqVFOTX
#define PARAM_72   0x72ABCDEFU  // BAND_10:  bandMode
#define PARAM_73   0x73ABCDEFU  // BAND_10:  ampCoeff
#define PARAM_74   0x74ABCDEFU  // BAND_10:  phaseCoeff

#define PARAM_75   0x75ABCDEFU  // Версия раскладки ключей диапазонов

#define PARAM_COUNT  75  // Общее количество параметров для хранения во внешней флеш

//Структура записи
typedef struct {
    uint32_t key;     	// PARAM_1, PARAM_2, ...
    uint32_t value;   	// сохраняемое значение
} WL_Record_t;

extern uint32_t current_wl_dump_offset;

void WL_Flash_Dump_NextPage(void);
void WL_Flash_Dump_PrevPage(void);
void WL_Flash_Dump_To_Display(void);
void ChipErase_ProgressCallback(uint8_t percent);

HAL_StatusTypeDef W25Q_Init(void);
HAL_StatusTypeDef W25Q_ReadID(uint8_t *id);
HAL_StatusTypeDef W25Q_WriteEnable(void);
HAL_StatusTypeDef W25Q_WaitBusy(void);
HAL_StatusTypeDef W25Q_SectorErase(uint32_t sector_addr);
HAL_StatusTypeDef W25Q_ChipErase(void);
HAL_StatusTypeDef W25Q_PageProgram(uint32_t addr, uint8_t *data, uint32_t len);
HAL_StatusTypeDef W25Q_WriteBytes(uint32_t addr, uint8_t *data, uint32_t len);
HAL_StatusTypeDef W25Q_Read(uint32_t addr, uint8_t *data, uint32_t len);

void WL_Init(void);
HAL_StatusTypeDef WL_WriteParam(uint32_t key, uint32_t value);
HAL_StatusTypeDef WL_ReadLatestActive(uint32_t key, uint32_t *value);

void W25Q_Start(void);

#endif /* W25Q64_OSPI_H */
