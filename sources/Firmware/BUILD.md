# Сборка прошивки без STM32CubeIDE

Проект собирается через **CMake + Ninja + GNU Arm Embedded GCC**.
STM32CubeIDE для сборки не нужен (`.cproject` остаётся для отладки/работы в IDE).

## Требования

- CMake >= 3.20
- Ninja
- GNU Arm Embedded Toolchain (`arm-none-eabi-gcc`)

Текущая конфигурация проверена на:

- CMake 4.4.4
- Ninja 1.13.2
- xPack GNU Arm Embedded GCC 12.2.1

`arm-none-eabi-gcc` ищется в таком порядке:

1. `-DTOOLCHAIN_DIR=<путь к bin>`
2. переменная окружения `ARM_TOOLCHAIN_DIR`
3. `arm-none-eabi-gcc` в `PATH`
4. типовые каталоги xPack / PlatformIO / GNU Arm Embedded Toolchain

## Быстрая сборка

```powershell
.\build.ps1
```

Результат:

```
build/SDR_DEV_V2.elf
build/SDR_DEV_V2.hex
build/SDR_DEV_V2.bin
build/SDR_DEV_V2.map
```

## Варианты

```powershell
.\build.ps1 -Config Debug          # -Og -g3
.\build.ps1 -Config Release        # -Ofast (по умолчанию)
.\build.ps1 -Clean                 # удалить build/ и собрать заново
.\build.ps1 -Jobs 8                # ограничить параллельную сборку
.\build.ps1 -ToolchainDir "C:\tools\arm-none-eabi\bin"
```

`-ToolchainDir` применяется только при первой конфигурации.
Чтобы сменить toolchain, запусти с `-Clean`.

## Вручную через CMake

```powershell
cmake -S . -B build -G Ninja `
      -DCMAKE_BUILD_TYPE=Release `
      -DCMAKE_TOOLCHAIN_FILE=cmake/arm-none-eabi.cmake

cmake --build build --parallel
```

## Что собирается

- `Core/Src/*.c`
- `Core/Startup/startup_stm32h723zgtx.s`
- `Drivers/STM32H7xx_HAL_Driver/Src/*.c`
- `Drivers/CMSIS_DSP/Source/**/*.c`
- `TinyUSB/src/**/*.c` + `TinyUSB/usb_descriptors.c`

Определения: `DEBUG`, `USE_PWR_LDO_SUPPLY`, `USE_HAL_DRIVER`, `STM32H723xx`.
Линковка: `STM32H723ZGTX_FLASH.ld`, `--gc-sections`, `nano.specs`,
`nosys.specs`. Float-printf не подключается: `@STAT` и сервисные ответы
форматируются целочисленно (`fmt_fixed`).

## Прошивка

- STM32CubeProgrammer или ST-LINK Utility: `build/SDR_DEV_V2.hex`
  (или `.bin` по адресу `0x08000000`).
- Каталог `build/` исключён из Git.

## Релизная сборка

```powershell
.\release.ps1
```

Скрипт:

1. собирает прошивку через `build.ps1`;
2. публикует приложение (`dotnet publish`, win-x64, framework-dependent);
3. складывает результаты в `Release/Firmware/` и `Release/App/`;
4. обновляет `Release/SHA256SUMS.txt`.

Каталог `Release/` хранится в Git, чтобы готовая сборка была доступна
без установки STM32CubeIDE и сборки из исходников.
Для запуска приложения нужен **.NET 8 Desktop Runtime (x64)**.

## Примечание

Сборка компилирует те же группы исходников, что и CubeIDE (HAL, CMSIS-DSP,
TinyUSB целиком). Это немного дольше, но не требует ручного сопровождения
списка файлов: CMake сам подхватывает новые `.c` через `GLOB_RECURSE`.
