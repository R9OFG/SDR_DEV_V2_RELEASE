/*
 * w25q64_ospi.c
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 25-03-2026
 *
 */

#include "string.h"
#include "w25q64_ospi.h"

extern OSPI_HandleTypeDef hospi1;

uint32_t current_wl_dump_offset		= 0;				// Текущая позиция дампа флешпамяти
static uint32_t current_sector_addr = WL_SECTOR_A_ADDR; // Текущий адрес сектора

// Вывод дампа первых двух секторов W25Q64 на дисплей (по 8 байт, 11 строк)
void WL_Flash_Dump_To_Display(void)
{
    ST7789_FillScreen_DMA(BLACK, ST7789_FULL_PIXEL);

    uint8_t buffer[8];
    uint16_t y = 0;
    uint32_t bytes_displayed = 0;
    const uint32_t BYTES_PER_PAGE = 88; // 11 строк × 8 байт

    // Границы области дампа (только два сектора)
    const uint32_t DUMP_START_ADDR = WL_SECTOR_A_ADDR;
    const uint32_t DUMP_END_ADDR   = WL_SECTOR_A_ADDR + (2 * W25Q64_SECTOR_SIZE);

    while (bytes_displayed < BYTES_PER_PAGE)
    {
        uint32_t addr = DUMP_START_ADDR + current_wl_dump_offset + bytes_displayed;

        // Проверка выхода за пределы области двух секторов
        if (addr >= DUMP_END_ADDR)
            break;

        uint32_t remaining = DUMP_END_ADDR - addr;
        uint32_t read_len = (remaining >= 8) ? 8 : remaining;

        W25Q_Read(addr, buffer, read_len);

        char line[40];
        sprintf(line, "%06lX:", addr);

        for (int i = 0; i < 8; i++)
        {
            if (i < (int)read_len)
            {
                char hex[4];
                sprintf(hex, " %02X", buffer[i]);
                strcat(line, hex);
            }
            else
            {
                strcat(line, "   ");
            }
        }

        ST7789_DrawStringOneByteFonts(0, y, line, WHITE, BLACK, X1);
        y += 16;
        if (y > 220) break;

        bytes_displayed += 8;
    }
}

// Показать следующую страницу дампа (в пределах двух секторов)
void WL_Flash_Dump_NextPage(void)
{
    const uint32_t DUMP_SIZE = 2 * W25Q64_SECTOR_SIZE;

    if (current_wl_dump_offset + 88 < DUMP_SIZE)
    {
        current_wl_dump_offset += 88;
    }
    else
    {
        current_wl_dump_offset = 0; // Зациклить на начало двух секторов
    }

    WL_Flash_Dump_To_Display();
}

// Показать предыдущую страницу дампа (в пределах двух секторов)
void WL_Flash_Dump_PrevPage(void)
{
    const uint32_t DUMP_SIZE = 2 * W25Q64_SECTOR_SIZE;

    if (current_wl_dump_offset >= 88)
    {
        current_wl_dump_offset -= 88;
    }
    else
    {
        // Зациклить на конец диапазона двух секторов
        if (DUMP_SIZE >= 88)
            current_wl_dump_offset = DUMP_SIZE - 88;
        else
            current_wl_dump_offset = 0;
    }

    WL_Flash_Dump_To_Display();
}

// Колбек процесса стирания внешней флешпамяти
void ChipErase_ProgressCallback(uint8_t percent)
{
	char strPercent[30];
	ST7789_FillScreen_DMA(BLACK, ST7789_FULL_PIXEL);
	sprintf(strPercent, "ERASING EXTERNAL FLASH: %d%%\n", percent);
	ST7789_DrawStringOneByteFonts(0, 0, strPercent, WHITE, BLACK, X1);
}

// Низкоуровневые функции работы с флеш-памятью W25Q64 через OSPI

/**
 * @brief Инициализация микросхемы W25Q64.
 * Проверяет подключение, считывает и сверяет идентификатор производителя и устройства.
 * @retval HAL_OK при успешной инициализации, HAL_ERROR при ошибке.
 */
HAL_StatusTypeDef W25Q_Init(void)
{
    uint8_t id[3];
    if (W25Q_ReadID(id) != HAL_OK) return HAL_ERROR;
    if (id[0] != 0xEF || id[1] != 0x40 || id[2] != 0x17) return HAL_ERROR;
    return HAL_OK;
}

/**
 * @brief Считывает идентификатор флеш-памяти (Manufacturer ID + Device ID).
 * Отправляет команду 0x9F и читает 3 байта.
 * @param id — указатель на массив из 3 байт для хранения ID.
 * @retval HAL_OK при успехе, HAL_ERROR при ошибке передачи или приема.
 */
HAL_StatusTypeDef W25Q_ReadID(uint8_t *id)
{
    OSPI_RegularCmdTypeDef cmd = {0};
    cmd.OperationType = HAL_OSPI_OPTYPE_COMMON_CFG;
    cmd.FlashId = HAL_OSPI_FLASH_ID_1;
    cmd.Instruction = 0x9F;
    cmd.InstructionMode = HAL_OSPI_INSTRUCTION_1_LINE;
    cmd.AddressMode = HAL_OSPI_ADDRESS_NONE;
    cmd.AlternateBytesMode = HAL_OSPI_ALTERNATE_BYTES_NONE;
    cmd.DataMode = HAL_OSPI_DATA_1_LINE;
    cmd.NbData = 3;
    cmd.DummyCycles = 0;
    cmd.SIOOMode = HAL_OSPI_SIOO_INST_EVERY_CMD;

    if (HAL_OSPI_Command(&hospi1, &cmd, HAL_OSPI_TIMEOUT_DEFAULT_VALUE) != HAL_OK)
        return HAL_ERROR;
    if (HAL_OSPI_Receive(&hospi1, id, HAL_OSPI_TIMEOUT_DEFAULT_VALUE) != HAL_OK)
        return HAL_ERROR;
    return HAL_OK;
}

/**
 * @brief Разрешает запись в микросхему W25Q (Write Enable).
 * Отправляет команду 0x06.
 * @retval HAL_OK при успехе, HAL_ERROR при ошибке.
 */
HAL_StatusTypeDef W25Q_WriteEnable(void)
{
    OSPI_RegularCmdTypeDef cmd = {0};
    cmd.OperationType = HAL_OSPI_OPTYPE_COMMON_CFG;
    cmd.FlashId = HAL_OSPI_FLASH_ID_1;
    cmd.Instruction = 0x06;
    cmd.InstructionMode = HAL_OSPI_INSTRUCTION_1_LINE;
    cmd.AddressMode = HAL_OSPI_ADDRESS_NONE;
    cmd.AlternateBytesMode = HAL_OSPI_ALTERNATE_BYTES_NONE;
    cmd.DataMode = HAL_OSPI_DATA_NONE;
    cmd.NbData = 0;
    cmd.DummyCycles = 0;
    cmd.SIOOMode = HAL_OSPI_SIOO_INST_EVERY_CMD;
    return HAL_OSPI_Command(&hospi1, &cmd, HAL_OSPI_TIMEOUT_DEFAULT_VALUE);
}

/**
 * @brief Ожидает, пока флеш-память освободится (бит BUSY=0 в регистре статуса).
 * Читает регистр статуса командой 0x05 до сброса бита занятости.
 * @retval HAL_OK при завершении, HAL_ERROR при ошибке OSPI-команд.
 */
HAL_StatusTypeDef W25Q_WaitBusy(void)
{
    uint8_t reg;
    do {
        OSPI_RegularCmdTypeDef cmd = {0};
        cmd.OperationType = HAL_OSPI_OPTYPE_COMMON_CFG;
        cmd.FlashId = HAL_OSPI_FLASH_ID_1;
        cmd.Instruction = 0x05;
        cmd.InstructionMode = HAL_OSPI_INSTRUCTION_1_LINE;
        cmd.AddressMode = HAL_OSPI_ADDRESS_NONE;
        cmd.AlternateBytesMode = HAL_OSPI_ALTERNATE_BYTES_NONE;
        cmd.DataMode = HAL_OSPI_DATA_1_LINE;
        cmd.NbData = 1;
        cmd.DummyCycles = 0;
        cmd.SIOOMode = HAL_OSPI_SIOO_INST_EVERY_CMD;

        if (HAL_OSPI_Command(&hospi1, &cmd, HAL_OSPI_TIMEOUT_DEFAULT_VALUE) != HAL_OK)
            return HAL_ERROR;
        if (HAL_OSPI_Receive(&hospi1, &reg, HAL_OSPI_TIMEOUT_DEFAULT_VALUE) != HAL_OK)
            return HAL_ERROR;
    } while (reg & 0x01);
    return HAL_OK;
}

/**
 * @brief Стирает один сектор флеш-памяти (4 КБ) по адресу.
 * Отправляет команду 0x20, затем ждёт окончания операции.
 * @param addr — адрес начала сектора.
 * @retval HAL_OK при успехе, HAL_ERROR при ошибке.
 */
HAL_StatusTypeDef W25Q_SectorErase(uint32_t addr)
{
    if (W25Q_WriteEnable() != HAL_OK) return HAL_ERROR;
    OSPI_RegularCmdTypeDef cmd = {0};
    cmd.OperationType = HAL_OSPI_OPTYPE_COMMON_CFG;
    cmd.FlashId = HAL_OSPI_FLASH_ID_1;
    cmd.Instruction = 0x20;
    cmd.InstructionMode = HAL_OSPI_INSTRUCTION_1_LINE;
    cmd.Address = addr;
    cmd.AddressSize = HAL_OSPI_ADDRESS_24_BITS;
    cmd.AddressMode = HAL_OSPI_ADDRESS_1_LINE;
    cmd.AlternateBytesMode = HAL_OSPI_ALTERNATE_BYTES_NONE;
    cmd.DataMode = HAL_OSPI_DATA_NONE;
    cmd.NbData = 0;
    cmd.DummyCycles = 0;
    cmd.SIOOMode = HAL_OSPI_SIOO_INST_EVERY_CMD;

    if (HAL_OSPI_Command(&hospi1, &cmd, HAL_OSPI_TIMEOUT_DEFAULT_VALUE) != HAL_OK)
        return HAL_ERROR;
    return W25Q_WaitBusy();
}

/**
 * @brief Полное стирание микросхемы (Chip Erase).
 * Отправляет команду 0xC7 и периодически проверяет статус с отображением прогресса.
 * Используется длительная операция (~10–20 секунд).
 * @retval HAL_OK при завершении, HAL_ERROR при ошибке.
 */
HAL_StatusTypeDef W25Q_ChipErase(void)
{
    if (W25Q_WriteEnable() != HAL_OK) return HAL_ERROR;

    OSPI_RegularCmdTypeDef cmd = {0};
    cmd.OperationType = HAL_OSPI_OPTYPE_COMMON_CFG;
    cmd.FlashId = HAL_OSPI_FLASH_ID_1;
    cmd.Instruction = 0xC7; // Chip Erase
    cmd.InstructionMode = HAL_OSPI_INSTRUCTION_1_LINE;
    cmd.AddressMode = HAL_OSPI_ADDRESS_NONE;
    cmd.AlternateBytesMode = HAL_OSPI_ALTERNATE_BYTES_NONE;
    cmd.DataMode = HAL_OSPI_DATA_NONE;
    cmd.NbData = 0;
    cmd.DummyCycles = 0;
    cmd.SIOOMode = HAL_OSPI_SIOO_INST_EVERY_CMD;

    if (HAL_OSPI_Command(&hospi1, &cmd, HAL_OSPI_TIMEOUT_DEFAULT_VALUE) != HAL_OK)
        return HAL_ERROR;

    // Ожидание с прогрессом
    uint32_t start_tick = HAL_GetTick();
    const uint32_t MAX_ERASE_TIME_MS = MAX_ERASE_TIME_MS_DEF;

    while (1)
    {
        // Читаем статус
        uint8_t status;
        OSPI_RegularCmdTypeDef read_cmd = {0};
        read_cmd.OperationType = HAL_OSPI_OPTYPE_COMMON_CFG;
        read_cmd.FlashId = HAL_OSPI_FLASH_ID_1;
        read_cmd.Instruction = 0x05; //Read Status Register
        read_cmd.InstructionMode = HAL_OSPI_INSTRUCTION_1_LINE;
        read_cmd.AddressMode = HAL_OSPI_ADDRESS_NONE;
        read_cmd.AlternateBytesMode = HAL_OSPI_ALTERNATE_BYTES_NONE;
        read_cmd.DataMode = HAL_OSPI_DATA_1_LINE;
        read_cmd.NbData = 1;
        read_cmd.DummyCycles = 0;
        read_cmd.SIOOMode = HAL_OSPI_SIOO_INST_EVERY_CMD;

        if (HAL_OSPI_Command(&hospi1, &read_cmd, 100) != HAL_OK)
        {
            return HAL_ERROR;
        }
        if (HAL_OSPI_Receive(&hospi1, &status, 100) != HAL_OK)
        {
            return HAL_ERROR;
        }

        if ((status & 0x01) == 0)
        {
            // Стирание завершено
            ChipErase_ProgressCallback(100);
            return HAL_OK;
        }

        // Вычисляем прогресс по времени
        uint32_t elapsed = HAL_GetTick() - start_tick;
        uint8_t percent = (uint8_t)((elapsed * 100) / MAX_ERASE_TIME_MS);
        if (percent > 99) percent = 99;

        ChipErase_ProgressCallback(percent);

        // Ждём 1 секунду перед следующей проверкой
        HAL_Delay(1000);
    }
}

/**
 * @brief Записывает данные в одну страницу (до 256 байт).
 * Команда 0x02 (Page Program).
 * Перед записью обязательно включается разрешение записи (WEL).
 * @param addr — адрес начала страницы.
 * @param data — указатель на буфер данных.
 * @param len — количество байт (≤256).
 * @retval HAL_OK при успехе, HAL_ERROR при ошибке.
 */
HAL_StatusTypeDef W25Q_PageProgram(uint32_t addr, uint8_t *data, uint32_t len)
{
    if (len == 0 || len > W25Q64_PAGE_SIZE) return HAL_ERROR;
    if (W25Q_WriteEnable() != HAL_OK) return HAL_ERROR;

    OSPI_RegularCmdTypeDef cmd = {0};
    cmd.OperationType = HAL_OSPI_OPTYPE_COMMON_CFG;
    cmd.FlashId = HAL_OSPI_FLASH_ID_1;
    cmd.Instruction = 0x02;
    cmd.InstructionMode = HAL_OSPI_INSTRUCTION_1_LINE;
    cmd.Address = addr;
    cmd.AddressSize = HAL_OSPI_ADDRESS_24_BITS;
    cmd.AddressMode = HAL_OSPI_ADDRESS_1_LINE;
    cmd.AlternateBytesMode = HAL_OSPI_ALTERNATE_BYTES_NONE;
    cmd.DataMode = HAL_OSPI_DATA_1_LINE;
    cmd.NbData = len;
    cmd.DummyCycles = 0;
    cmd.SIOOMode = HAL_OSPI_SIOO_INST_EVERY_CMD;

    if (HAL_OSPI_Command(&hospi1, &cmd, HAL_OSPI_TIMEOUT_DEFAULT_VALUE) != HAL_OK)
        return HAL_ERROR;
    if (HAL_OSPI_Transmit(&hospi1, data, HAL_OSPI_TIMEOUT_DEFAULT_VALUE) != HAL_OK)
        return HAL_ERROR;
    return W25Q_WaitBusy();
}

/**
 * @brief Записывает произвольное количество байт во флеш-память.
 * Делит данные на страницы по 256 байт и вызывает PageProgram.
 * @param addr — стартовый адрес.
 * @param data — буфер данных.
 * @param len — длина данных.
 * @retval HAL_OK при успехе, HAL_ERROR при ошибке.
 */
HAL_StatusTypeDef W25Q_WriteBytes(uint32_t addr, uint8_t *data, uint32_t len)
{
    if (len == 0) return HAL_OK;
    while (len > 0)
    {
        uint32_t page_offset = addr & (W25Q64_PAGE_SIZE - 1);
        uint32_t space_in_page = W25Q64_PAGE_SIZE - page_offset;
        uint32_t write_len = (len < space_in_page) ? len : space_in_page;

        // Page program должен быть вызван с write_len <= page remaining
        if (W25Q_PageProgram(addr, data, write_len) != HAL_OK)
            return HAL_ERROR;

        addr += write_len;
        data += write_len;
        len -= write_len;
    }
    return HAL_OK;
}

/**
 * @brief Считывает произвольное количество байт из флеш-памяти.
 * Отправляет команду 0x03 (Read Data).
 * @param addr — адрес чтения.
 * @param data — указатель на буфер приёма.
 * @param len — количество байт для чтения.
 * @retval HAL_OK при успехе, HAL_ERROR при ошибке.
 */
HAL_StatusTypeDef W25Q_Read(uint32_t addr, uint8_t *data, uint32_t len)
{
    OSPI_RegularCmdTypeDef cmd = {0};
    cmd.OperationType = HAL_OSPI_OPTYPE_COMMON_CFG;
    cmd.FlashId = HAL_OSPI_FLASH_ID_1;
    cmd.Instruction = 0x03;
    cmd.InstructionMode = HAL_OSPI_INSTRUCTION_1_LINE;
    cmd.Address = addr;
    cmd.AddressSize = HAL_OSPI_ADDRESS_24_BITS;
    cmd.AddressMode = HAL_OSPI_ADDRESS_1_LINE;
    cmd.AlternateBytesMode = HAL_OSPI_ALTERNATE_BYTES_NONE;
    cmd.DataMode = HAL_OSPI_DATA_1_LINE;
    cmd.NbData = len;
    cmd.DummyCycles = 0;
    cmd.SIOOMode = HAL_OSPI_SIOO_INST_EVERY_CMD;

    if (HAL_OSPI_Command(&hospi1, &cmd, HAL_OSPI_TIMEOUT_DEFAULT_VALUE) != HAL_OK)
        return HAL_ERROR;
    return HAL_OSPI_Receive(&hospi1, data, HAL_OSPI_TIMEOUT_DEFAULT_VALUE);
}

// Wear Leveling, алгоритм записи параметров для снижения износа флешпамяти

/**
 * @brief Проверка, пуст ли сектор.
 * @param sector_addr — адрес сектора.
 * @retval HAL_OK при успехе, HAL_ERROR при ошибке.
 */
HAL_StatusTypeDef WL_SectorIsEmpty(uint32_t sector_addr)
{
	uint8_t buf[WL_SLOT_SIZE];
	W25Q_Read(sector_addr, buf, WL_SLOT_SIZE);
	for (uint8_t i = 0; i < WL_SLOT_SIZE; i++)
	{
		if (buf[i] != 0xFF) return HAL_ERROR; // Слот не пустой
	}
	return HAL_OK; // Слот пустой
}

/**
 * @brief Инициализация Wear Leveling.
 * Определяем какой сектор активен.
 * Если оба сектора пустые, запись все равно начнется в сектор B.
 */
void WL_Init(void)
{
	// Устанавливаем последний адрес сектора B
	uint32_t last_addr = WL_SECTOR_B_ADDR + (WL_SLOT_COUNT - 1) * WL_SLOT_SIZE;
	// Проверяем пустой ли последний слот сектора B
	if (WL_SectorIsEmpty(last_addr) != HAL_OK)
		current_sector_addr = WL_SECTOR_A_ADDR; // Последний слот сектора B не пустой, активный сектор А
	else
		current_sector_addr = WL_SECTOR_B_ADDR; // Последний слот сектора B пустой, активный сектор B
}

/**
 * @brief Поиск следующего свободного адреса в активном секторе.
 * @param sector_addr — адрес сектора.
 * @retval текущий адрес пустого сектора, WL_SECTOR_OVER при переполнении сектора, WL_SLOTREAD_ERR при ошибке.
 */
uint32_t WL_FindNextFreeAddr(uint32_t sector_addr)
{
    WL_Record_t rec;

    // Проходим по всем слотам от первого в секторе
    for (uint16_t i = 0; i < WL_SLOT_COUNT; i++)
    {
        if (i != 0) sector_addr += WL_SLOT_SIZE;
        //Читаем слот
        if(W25Q_Read(sector_addr, (uint8_t*)&rec, WL_SLOT_SIZE) != HAL_OK) return WL_SLOT_READ_ERR; // Возвращаем признак ошибки
        //Проверяем слот на отсутствие записи
        if (rec.key == FREE_KEY && rec.value == FREE_KEY)
            return sector_addr; // Возвращаем адрес пустого слота
    }
    return WL_SECTOR_OVER; // Если сектор переполнен
}

/**
 * @brief Копирование последних записей всех параметров в новый сектор.
 * @param src_sector — начальный адрес сектора где ищем.
 * @param dst_sector — начальный адрес сектора куда переносим.
 * @retval HAL_OK при успехе, HAL_ERROR при ошибке.
 */
HAL_StatusTypeDef WL_CopyLatestRecords(uint32_t src_sector, uint32_t dst_sector)
{
    // === Полный список всех 75 параметров ===
    const uint32_t PARAM_KEYS[PARAM_COUNT] = {
        // Параметры 1..24 (системные настройки)
        PARAM_1, PARAM_2, PARAM_3, PARAM_4, PARAM_5, PARAM_6, PARAM_7, PARAM_8,
        PARAM_9, PARAM_10, PARAM_11, PARAM_12, PARAM_13, PARAM_14, PARAM_15, PARAM_16,
        PARAM_17, PARAM_18, PARAM_19, PARAM_20, PARAM_21, PARAM_22, PARAM_23, PARAM_24,

        // Параметры 25..74 (настройки диапазонов: 10 диапазонов × 5 параметров)
        // Порядок: 160, 80, 60, 40, 30, 20, 17, 15, 12, 10
        // Формат для каждого диапазона: [VFORX, VFOTX, Mode, ampCoeff, phaseCoeff]

        // BAND_160 (base=25)
        PARAM_25, PARAM_26, PARAM_27, PARAM_28, PARAM_29,
        // BAND_80  (base=30)
        PARAM_30, PARAM_31, PARAM_32, PARAM_33, PARAM_34,
        // BAND_60  (base=35)
        PARAM_35, PARAM_36, PARAM_37, PARAM_38, PARAM_39,
        // BAND_40  (base=40)
        PARAM_40, PARAM_41, PARAM_42, PARAM_43, PARAM_44,
        // BAND_30  (base=45)
        PARAM_45, PARAM_46, PARAM_47, PARAM_48, PARAM_49,
        // BAND_20  (base=50)
        PARAM_50, PARAM_51, PARAM_52, PARAM_53, PARAM_54,
        // BAND_17  (base=55)
        PARAM_55, PARAM_56, PARAM_57, PARAM_58, PARAM_59,
        // BAND_15  (base=60)
        PARAM_60, PARAM_61, PARAM_62, PARAM_63, PARAM_64,
        // BAND_12  (base=65)
        PARAM_65, PARAM_66, PARAM_67, PARAM_68, PARAM_69,
        // BAND_10  (base=70)
        PARAM_70, PARAM_71, PARAM_72, PARAM_73, PARAM_74,

        // Версия раскладки ключей диапазонов
        PARAM_75
    };

    WL_Record_t latest[PARAM_COUNT];
    uint8_t found[PARAM_COUNT] = {0};
    uint8_t found_count = 0;
    WL_Record_t rec;

    // Сканируем источник с конца (чтобы взять самые свежие записи)
    for (int32_t i = (int32_t)WL_SLOT_COUNT - 1; i >= 0 && found_count < PARAM_COUNT; --i)
    {
        uint32_t addr = src_sector + (uint32_t)i * WL_SLOT_SIZE;

        // Читаем слот
        if (W25Q_Read(addr, (uint8_t*)&rec, WL_SLOT_SIZE) != HAL_OK)
            return HAL_ERROR;

        // Пустая запись?
        if (rec.key == FREE_KEY && rec.value == FREE_KEY)
            continue;

        // Ищем индекс в списке ключей
        for (uint8_t k = 0; k < PARAM_COUNT; ++k)
        {
            if (!found[k] && rec.key == PARAM_KEYS[k])
            {
                latest[k] = rec;  // Сохраняем последнюю найденную запись
                found[k] = 1;
                found_count++;
                break;
            }
        }
    }

    // Всегда стираем сектор назначения
    if (W25Q_SectorErase(dst_sector) != HAL_OK)
        return HAL_ERROR;

    // Запись параметров в dst_sector в фиксированном порядке
    uint32_t dst_addr = dst_sector;
    for (uint8_t k = 0; k < PARAM_COUNT; ++k)
    {
        if (found[k])
        {
            // Записываем найденный слот
            if (W25Q_WriteBytes(dst_addr, (uint8_t*)&latest[k], WL_SLOT_SIZE) != HAL_OK)
                return HAL_ERROR;
        }
        // Если параметр не найден — слот остаётся 0xFF (пустой)
        dst_addr += WL_SLOT_SIZE;
    }

    return HAL_OK;
}

/**
 * @brief Запись параметра во флешпамять.
 * @param key — уникальный ключ параметра.
 * @param value — значение параметра.
 * @retval HAL_OK при успехе, HAL_ERROR при ошибке.
 */
HAL_StatusTypeDef WL_WriteParam(uint32_t key, uint32_t value)
{
    // Запоминаем параметр для записи
	WL_Record_t rec = {key, value};

    // Пустой слот начинаем искать с начала активного сектора
    uint32_t addr = WL_FindNextFreeAddr(current_sector_addr);

    if (addr == WL_SLOT_READ_ERR) return HAL_ERROR; //Поиск пустого слота завершен ошибкой

    // Проверка переполнения сектора
    if (addr == WL_SECTOR_OVER)
    {
        // Смена сектора
        uint32_t next_sector = (current_sector_addr == WL_SECTOR_A_ADDR)
                               ? WL_SECTOR_B_ADDR
                               : WL_SECTOR_A_ADDR;

        // Копируем последние значения всех параметров
        if (WL_CopyLatestRecords(current_sector_addr, next_sector) != HAL_OK) return HAL_ERROR; //Копирование с ошибкой

        // Устанвливаем текущий сектор
        current_sector_addr = next_sector;

        // Ищем пустой слот в новом секторе
        addr = WL_FindNextFreeAddr(current_sector_addr);
    }

    // Запись параметра
    if (W25Q_WriteBytes(addr, (uint8_t*)&rec, WL_RECORD_SIZE) != HAL_OK) return HAL_ERROR;

    return HAL_OK;
}

/**
 * @brief Чтение параметра из флешпамяти.
 * Ищет последнюю запись параметра по ключу параметра.
 * @param key — уникальный ключ параметра.
 * @param value — значение параметра, забрать значение через указатель.
 * @retval HAL_OK при успехе, HAL_ERROR при ошибке.
 */
HAL_StatusTypeDef WL_ReadLatestActive(uint32_t key, uint32_t *value)
{
    WL_Record_t rec;

    // Сканируем активный сектор с конца к началу
    for (int32_t i = WL_SLOT_COUNT - 1; i >= 0; i--)
    {
        uint32_t addr = current_sector_addr + i * WL_SLOT_SIZE;
        W25Q_Read(addr, (uint8_t*)&rec, WL_SLOT_SIZE);

        if (rec.key == key)
        {
            *value = rec.value;
            return HAL_OK; // Искомый параметр найден.
        }
    }

    return HAL_ERROR; // Искомый параметр не найден
}

/**
 * @brief Старт.
 * Запуск работы с W25Q.
 */
void W25Q_Start(void)
{
	//Инициализация внешней флешпамяти
	if (W25Q_Init() != HAL_OK)
	{
		// Если нет связи с внешней флеш памятью W25Q64
		BLK_ON();
		ST7789_FillScreen_DMA(BLACK, ST7789_FULL_PIXEL);
		ST7789_DrawStringOneByteFonts(0, 0, "Error connect to W25Q64...", WHITE, BLACK, X1);
		Error_Handler();
	}

	// Опрос кнопки стирания внешней памяти
	if (HAL_GPIO_ReadPin(GPIOC, BUT_3_Pin) == GPIO_PIN_RESET)
	{
		// Кнопка нажата, стираем все...
		BLK_ON();
		W25Q_ChipErase();
		ST7789_FillScreen_DMA(BLACK, ST7789_FULL_PIXEL);
		BLK_OFF();

		// Стирание сектора А
		if (W25Q_SectorErase(WL_SECTOR_A_ADDR) != HAL_OK)
		{
			BLK_ON();
			ST7789_FillScreen_DMA(BLACK, ST7789_FULL_PIXEL);
			ST7789_DrawStringOneByteFonts(0, 0, "Error erase sector A.", WHITE, BLACK, X1);
			Error_Handler();
		}

		// Стирание сектора B
		if (W25Q_SectorErase(WL_SECTOR_B_ADDR) != HAL_OK)
		{
			BLK_ON();
			ST7789_FillScreen_DMA(BLACK, ST7789_FULL_PIXEL);
			ST7789_DrawStringOneByteFonts(0, 0, "Error erase sector B.", WHITE, BLACK, X1);
			Error_Handler();
		}
	}

	// Инициализация WL
	WL_Init();

	// Опрос кнопки вывода содержимого страницы внешней флешпамяти на дисплей
	if (HAL_GPIO_ReadPin(GPIOC, BUT_2_Pin) == GPIO_PIN_RESET)
	{
		//Кнопка нажата, ввод содержимого страницы внешней флешпамяти на дисплей
		ProgState = PROG_STATE_EXTFLASH;
		//Включаем подсветку дисплея
		BLK_ON();
		//Очистка дисплея
		ST7789_FillScreen_DMA(BLACK, ST7789_FULL_PIXEL);
		//Вывести дамп первой страницы
		current_wl_dump_offset = 0;
		WL_Flash_Dump_To_Display();
	}
	else
	{
		//Чтение настроек из EEPROM
		SETUP_ReadFromExtFlash();

		//Сканирование I2C
		I2C_Scan();

		//Опрос кнопки запуска режима настроек при включении
		if (HAL_GPIO_ReadPin(GPIOC, BUT_4_Pin) == GPIO_PIN_RESET)
		{
			//Кнопка нажата, запускаем настройки...
			StartSetup = true;
		}

		if (StartSetup)
		{
			// Сервисный режим: сразу его экран, без заставки
			PROGRAMM_Start();
		}
		else
		{
			// Рабочий режим: только инициализация,
			// экран нарисуется в main после заставки
			PROGRAMM_PrepareWork();
		}
	}
}
