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

- Панорама/водопад: время истории 5–60 с (ползунок) и плавная прокрутка, комплексный спектр, раздельные спектры I и Q.
- Осциллограф I/Q с авто-масштабом, развёрткой и триггером.
- Аудио-анализ после демодуляции: слева спектр с удержанием пиков отдельной кривой (свой цвет), справа осциллограмма.
- Демодуляция LSB/USB/CW/FM/AM, FREETUNE, регулировка полосы.
- AGC, шумоподавитель, Notch, NR, цифровой FIR LPF.
- S-метр: настраиваемые цвета зон (до S5, S5…S9, от S9/ +10/ +20/ +30), цвет незасвеченных сегментов, отдельные риски уровня и пика, горизонтальная шкала, подписи над/под шкалой, цифровой отсчёт в mV, dBm, S.
- Графики: средний/крупный шрифт меток статистики и точки курсора, частота под курсором с учётом выбранного спана, минимальные размеры панелей при перетаскивании.
- TCI-сервер (WebSocket): обмен частотой и модой с клиентами и журнал обмена (логи).
- TCI-клиент (WebSocket): приём IQ-потока от внешнего TCI-сервера (трансивера).
- В режиме TCI-клиента демодулированный звук выводится на выбранное аудиоустройство с полной обработкой: AGC, шумодав, Notch, NR, громкость.
- Параметры и настройки EER передатчика Travel-SDR.
- Менеджер частот: свои частоты и расписание EiBi.
- CAT-терминал и настройка COM-порта (Travel-SDR).
- Скины, русский/английский интерфейс, шрифты DSEG7/Segment7.
- Воспроизведение WAV/IQ-файлов, выбор аудиоустройств, PTT (Travel-SDR).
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

---

## Релизы

- [Прошивка 2.0.2 beta (HEX)](release/Firmware/Travel-SDR_V2_2.0.2_beta.hex)
- [Прошивка 2.0.2 beta (BIN)](release/Firmware/Travel-SDR_V2_2.0.2_beta.bin) — адрес `0x08000000`
- [Приложение SDR_DEV_WPF — одним exe (14.12.2026)](release/App.Wpf/SDR_DEV_WPF.exe)

Для запуска WPF-приложения нужен **.NET 8 Desktop Runtime (x64)**.

---

## Документация и железо

- [Текущая схема SDR-DEV v2.2 (PDF)](DOCS/SDR_DEV_STM32H723ZGT6_v2.2.pdf)
- [Gerber-архив](DOCS/Gerber/SDR_DEV_Board_STM32H723ZGT6_1_gerber.zip)
- [BOM](DOCS/BOM_SDR_DEV_Board_STM32H723ZGT6_1.xls)
- [Сервисный протокол](DOCS/SERVICE_PROTOCOL.md)
- [Руководство пользователя](DOCS/SDR_DEV_USER.txt)

---

## Состав репозитория

```
sources/
  App.Wpf/       WPF-приложение
  Sdr.Core/      общая логика: DSP, CAT, аудио, настройки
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
Сторонние библиотеки (STM32 HAL, CMSIS, CMSIS-DSP, TinyUSB, NAudio, MathNet, SkiaSharp) сохраняют свои лицензии. Ссылка на первоисточник обязательна.

---

**Сайт автора:** [r9ofg.ru](https://r9ofg.ru/)
