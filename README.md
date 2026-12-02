# SDR-DEV V2

Проект SDR трансивера на STM32H723ZGT6: приём I/Q с двумя 16-битными АЦП, цифровая демодуляция LSB/USB/CW/FM/AM, синтезатор Si5351A, дисплей ST7789 170×320, внешняя флеш-память W25Q64, USB-аудио UAC1 и один виртуальный COM-порт для CAT и сервисного протокола приложения.

Приложение для анализа I/Q сигналов и управление платой Travel-SDR. В настоящий момент реализована только приемная часть.

<p align="center">
  <img src="DOCS/images/board-assembled.png" width="760" alt="Плата SDR-DEV v2.0">
</p>

---

## Приложение SDR-DEV

WPF-клиент на .NET 8 с графикой SkiaSharp: водопад, спектр, осциллограф I/Q, S-метр, аудио-анализ после демодуляции, менеджер частот, CAT-терминал, настройки параметров Travel-SDR.

### Возможности

- Панорама/водопад, комплексный спектр, раздельные спектры I и Q.
- Осциллограф I/Q с авто-масштабом, развёрткой и триггером.
- **Аудио-анализ после демодуляции:** слева спектр аудио, справа осциллограмма.
  - диапазон спектра 1…20 кГц;
  - FFT 512…8192;
  - подсветка полосы пропускания;
  - `Ref`/`Range`/`Fill`/`Hold`;
  - авто-масштаб и ручные `Time/div` и `Sensitivity`.
- Демодуляция LSB/USB/CW/FM/AM, FREETUNE, регулировка полосы.
- AGC, шумоподавитель, Notch, NNR, цифровой FIR LPF.
- Коррекции DC, амплитуды и фазы I/Q.
- Менеджер частот: свои частоты и расписание EiBi.
- CAT-терминал и настройка COM-порта.
- Скины, русский/английский интерфейс, шрифты DSEG7/Segment7.
- Воспроизведение WAV/IQ-файлов, выбор аудиоустройств, PTT.
- Настройки сохраняются в INI.

### Скриншоты

<p align="center">
  <img src="DOCS/images/app-00.png" width="100%" alt="SDR_DEV_WPF: аудио-спектр и осциллограмма">
</p>

<p align="center">
  <img src="DOCS/images/app-01.png" width="100%" alt="SDR_DEV_WPF: осциллограф I/Q">
</p>

<p align="center">
  <img src="DOCS/images/app-02.png" width="100%" alt="SDR_DEV_WPF: I/Q и настройки">
</p>

<p align="center">
  <img src="DOCS/images/app-03.png" width="100%" alt="SDR_DEV_WPF: осциллограф и настройки">
</p>

<p align="center">
  <img src="DOCS/images/app-04.png" width="100%" alt="SDR_DEV_WPF: аудио-анализ и настройки">
</p>

<p align="center">
  <img src="DOCS/images/app-05.png" width="100%" alt="SDR_DEV_WPF: аудио-анализ и настройки">
</p>

### Сборка

```powershell
cd sources
dotnet build SDR_DEV_WPF.sln -c Release
```

Публикация одним exe:

```powershell
dotnet publish App.Wpf\App.Wpf.csproj -c Release -r win-x64 `
  --self-contained false -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -o ..\release\App.Wpf
```

---

## Прошивка

- STM32H723ZGT6, два АЦП I/Q 16 бит, 96 кГц.
- Si5351A — CLK0 RX, CLK1 TX.
- ST7789 170×320, энкодер, 4 кнопки, PTT на PC5.
- W25Q64 — настройки, коэффициенты коррекций и память диапазонов.
- USB: **UAC1 + один CDC**.
- На одном COM-порту:
  - CAT Kenwood TS-2000 (WSJT-X, JTDX, fldigi, HRD, Log4OM, N1MM+);
  - сервисный протокол приложения `@...;`.
- CAT: `FA`, `FB`, `MD`, `IF`, `TX`, `RX`, `SP`, `SM` и др.
- Сервисные команды: `@STAT`, `@GET`, `@SET` — уровень, коррекции, диапазон, настройки Si5351, PTT.
- Защита PTT: надзор за PTT приложения, авто-RX при USB unmount/suspend, ограничение непрерывной CAT-передачи.

> Полярная модуляция TX вынесена в отдельный проект и в этой прошивке не используется.

<p align="center">
  <img src="DOCS/images/pcb.png" width="760" alt="Печатные платы SDR-DEV v2.0">
</p>

### Сборка прошивки

Требуются CMake ≥ 3.20, Ninja и GNU Arm Embedded GCC.

```powershell
cd sources\Firmware
.\build.ps1
```

Результат — в `sources\Firmware\build\`: `.elf`, `.hex`, `.bin`, `.map`.

Можно открыть проект и в STM32CubeIDE (`.cproject` сохранён).

---

## Релизы

- [Прошивка 2.0.0 beta (HEX)](release/Firmware/SDR_DEV_V2_2.0.0_beta.hex)
- [Прошивка 2.0.0 beta (BIN)](release/Firmware/SDR_DEV_V2_2.0.0_beta.bin) — адрес `0x08000000`
- [SDR_DEV_WPF одним exe](release/App.Wpf/SDR_DEV_WPF.exe)

Для запуска WPF-приложения нужен **.NET 8 Desktop Runtime (x64)**.

---

## Документация и железо

- [Текущая схема SDR-DEV v2.2 (PDF)](DOCS/SDR_DEV_STM32H723ZGT6_v2.2.pdf)
- [Gerber-архив](DOCS/Gerber/SDR_DEV_Board_STM32H723ZGT6_1_gerber.zip)
- [BOM](DOCS/BOM_SDR_DEV_Board_STM32H723ZGT6_1.xls)
- [Сервисный протокол](DOCS/SERVICE_PROTOCOL.md)
- [CAT TS-2000](DOCS/CAT_TS2000.txt)
- [Руководство пользователя](DOCS/SDR_DEV_USER.txt)
- [История изменений](DOCS/update_info.txt)
- [Картинки](DOCS/images)

---

## Состав репозитория

```
sources/
  App.Wpf/       WPF-приложение
  Sdr.Core/      общая логика: DSP, CAT, аудио, настройки
  Firmware/      прошивка STM32H723: Core, Drivers, TinyUSB, CMake
release/
  Firmware/      готовые HEX/BIN
  App.Wpf/       SDR_DEV_WPF.exe одним файлом
DOCS/
  images/        скриншоты приложения и фотографии платы
  Gerber/        Gerber-архив
  схема, BOM, документация
```

---

## Лицензия

Проект распространяется по лицензии [MIT](LICENSE), Copyright (c) 2026 R9OFG.  
Сторонние библиотеки (STM32 HAL, CMSIS, TinyUSB, NAudio, MathNet, SkiaSharp) сохраняют свои лицензии.

---

**Сайт автора:** [r9ofg.ru](https://r9ofg.ru/)
