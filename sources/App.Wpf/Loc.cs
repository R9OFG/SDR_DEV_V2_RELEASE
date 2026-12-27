/*
 * Loc.cs
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 14-12-2026
 *
 * Локализация интерфейса (RUS/ENG).
 */

using System.ComponentModel;
using System.Globalization;

namespace SdrWpf
{
    /// <summary>
    /// Мини-локализация интерфейса: RUS/ENG.
    /// В XAML: Text="{Binding [Key], Source={x:Static loc:Loc.Instance}}"
    /// </summary>
    public sealed class Loc : INotifyPropertyChanged
    {
        public static Loc Instance { get; } = new Loc();

        private string _lang = "RUS";

        public string Language
        {
            get => _lang;
            set
            {
                if (_lang == value) return;
                _lang = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
            }
        }

        public string this[string key] => Text(key);

        public event PropertyChangedEventHandler? PropertyChanged;

        public string Text(string key)
        {
            bool ru = _lang == "RUS";

            return key switch
            {
                "AppTitle" => "SDR-DEV",
                "Tagline" => "Travel-SDR WPF",
                "AboutTooltip" => ru ? "О программе" : "About",
                "AboutTitle" => ru ? "О программе" : "About",
                "AboutAuthor" => ru ? "Автор:" : "Author:",
                "AboutSite" => ru ? "Сайт:" : "Website:",
                "AboutRelease" => ru ? "Релиз:" : "Release:",
                "AboutDescription" => ru
                    ? "Приложение для анализа I/Q сигналов SDR-устройств, управление и настройка SDR трансивера Travel-SDR."
                    : "Application for I/Q signal analysis of SDR devices, control and setup of the SDR transceiver Travel-SDR.",
                "DeviceNotRecognized" => ru ? "Устройство не опознано, отключено"
                                            : "Device not recognized, disconnected",

                "AudioDevices" => ru ? "АУДИО УСТРОЙСТВА" : "AUDIO DEVICES",
                "CaptureDevice" => ru ? "Устройство захвата" : "Capture device",
                "OutputDevice" => ru ? "Устройство вывода" : "Output device",
                "Start" => ru ? "Старт" : "Start",
                "Stop" => ru ? "Стоп" : "Stop",
                "SoundPanel" => ru ? "Параметры звука" : "Sound settings",

                "Rx" => ru ? "ПРИЕМ" : "RECEIVE",
                "PttHold" => ru ? "PTT (удерживать)" : "PTT (hold)",
                "Ptt" => "PTT",
                "DigitColor" => ru ? "Цвет цифр…" : "Digit color…",
                "BackColor" => ru ? "Цвет фона…" : "Background color…",
                "GraphColor" => ru ? "Цвет графика…" : "Graph color…",
                "ScopeTraceI" => ru ? "Цвет луча I…" : "Trace I color…",
                "ScopeTraceQ" => ru ? "Цвет луча Q…" : "Trace Q color…",
                "SMeterLow5" => ru ? "Цвет до S5…" : "Color up to S5…",
                "SMeterLow" => ru ? "Цвет S5…S9…" : "Color S5…S9…",
                "SMeterHigh1" => ru ? "Цвет от S9…" : "Color from S9…",
                "SMeterHigh2" => ru ? "Цвет от S9+10…" : "Color from S9+10…",
                "SMeterHigh3" => ru ? "Цвет от S9+20…" : "Color from S9+20…",
                "SMeterHigh4" => ru ? "Цвет от S9+30…" : "Color from S9+30…",
                "SMeterDim" => ru ? "Цвет незасвеченных…" : "Unlit segments color…",
                "SMeterNeedle" => ru ? "Цвет риски уровня…" : "Level marker color…",
                "SMeterArrow" => ru ? "Цвет стрелки…" : "Needle color…",
                "SMeterPeak" => ru ? "Цвет стрелки пика…" : "Peak needle color…",
                "SMeterPeakTick" => ru ? "Цвет риски пика…" : "Peak marker color…",
                "SMeterPeakArrow" => ru ? "Стрелка пика" : "Peak needle",
                "SMeterCalApply" => ru ? "Применить калибровку" : "Apply calibration",
                "SMeterLevels" => ru ? "Таблица уровней S-метра" : "S-meter level table",
                "SMeterLevelsTitle" => ru ? "Таблица уровней S-метра для КВ (входное сопротивление 50 Ом)" : "S-meter level table for HF (50 Ω input impedance)",
                "SMeterColS" => ru ? "Показание S-метра" : "S-meter reading",
                "SMeterColDbm" => ru ? "Уровень мощности (дБм)" : "Power level (dBm)",
                "SMeterColUv" => ru ? "Напряжение на входе (мкВ)" : "Input voltage (µV)",
                "UnitUv" => ru ? "мкВ" : "µV",
                "UnitMv" => ru ? "мВ" : "mV",
                "SMeterDigitsColor" => ru ? "Цвет цифр шкалы…" : "Scale digits color…",
                "SMeterLabelsAbove" => ru ? "Цифры над шкалой" : "Labels above scale",
                "SMeterHorizontal" => ru ? "Горизонтальная шкала" : "Horizontal scale",
                "LargeGraphFont" => ru ? "Крупный шрифт" : "Large font",
                "WfHistory" => ru ? "Скорость водопада" : "Waterfall speed",
                "WfTimeGrid" => ru ? "Временная сетка" : "Time grid",
                "WfGridOff" => ru ? "Без сетки" : "No grid",
                "SecLong" => ru ? "сек." : "sec.",
                "WfCursorColor" => ru ? "Цвет линии частоты…" : "Frequency line color…",
                "Sec" => ru ? "с" : "s",
                "LocalTime" => ru ? "локальное" : "local",
                "TimeLabel" => ru ? "ВРЕМЯ" : "TIME",
                "IqTitle" => "I / Q",
                "Oscilloscope" => ru ? "ОСЦИЛЛОГРАФ" : "OSCILLOSCOPE",
                "BottomPanel" => ru ? "ИНСТРУМЕНТЫ" : "TOOLS",
                "BottomIq" => "I/Q",
                "BottomAudio" => ru ? "Аудио" : "Audio",
                "BottomScope" => ru ? "Осциллограф" : "Oscilloscope",
                "BottomNone" => ru ? "Отключено" : "Off",
                "AudioTitle" => ru ? "АУДИО" : "AUDIO",
                "AudioSpectrum" => ru ? "СПЕКТР АУДИО" : "AUDIO SPECTRUM",
                "AudioScope" => ru ? "ОСЦИЛЛОГРАММА АУДИО" : "AUDIO WAVEFORM",
                "AudioSpan" => ru ? "Обзор" : "Span",
                "Hold" => ru ? "Удержание пиков" : "Peak hold",
                "HoldColor" => ru ? "Цвет удержания пиков…" : "Peak hold color…",
                "CwPitchLineColor" => ru ? "Цвет линии CW питча…" : "CW pitch line color…",
                "PassLow" => ru ? "Нижняя граница" : "Low cut",
                "PassHigh" => ru ? "Верхняя граница" : "High cut",
                "LowShort" => ru ? "Н" : "L",
                "HighShort" => ru ? "В" : "H",
                "CwPitch" => ru ? "CW питч" : "CW pitch",
                "SMeterCal" => ru ? "Калибровка S-метра" : "S-meter calibration",
                "BandEdges" => ru ? "Границы полосы" : "Band edges",
                "BwPresetTitle" => ru ? "Настройка кнопки полосы" : "Band preset setup",
                "TuneStepTitle" => ru ? "Шаг перестройки" : "Tuning step",
                "TuneStep" => ru ? "Шаг перестройки на панораме, Гц" : "Panorama tuning step, Hz",
                "TuneStepCtrlMul" => ru ? "При удержании CTRL шаг ×10 от значения" : "Hold CTRL: step ×10",
                "TuneStepCtrlDiv" => ru ? "При удержании CTRL шаг ÷10 от значения" : "Hold CTRL: step ÷10",
                "ScopeTime" => ru ? "Развертка" : "Time/div",
                "ScopeSens" => ru ? "Усиление" : "Sensitivity",
                "AutoScale" => ru ? "Автомасштаб" : "Auto scale",
                "ZeroMode" => ru ? "Сигналы на нуле (настройка I/Q)" : "Zero (I/Q alignment)",
                "Trigger" => ru ? "Триггер" : "Trigger",
                "TrigNone" => ru ? "Нет" : "None",
                "TriggerLevel" => ru ? "Уровень триггера" : "Trigger level",
                "Filtering" => ru ? "ФИЛЬТРАЦИЯ" : "FILTERING",
                "DigitalLpf" => "Digital FIR LPF",
                "SkinSection" => ru ? "ИНТЕРФЕЙС" : "INTERFACE",
                "LoopWav" => ru ? "Зациклить воспроизведение" : "Loop playback",
                "WavRemaining" => ru ? "осталось" : "left",
                "WavTitle" => ru ? "Выбор WAV/IQ файла" : "Select WAV/IQ file",
                "Skin" => ru ? "Скин" : "Skin",
                "SkinDark" => ru ? "Темный" : "Dark",
                "SkinLight" => ru ? "Светлый" : "Light",
                "SkinBlue" => ru ? "Синий" : "Blue",
                "SkinGreen" => ru ? "Зеленый" : "Green",
                "FillDown" => ru ? "Заливка графика вниз" : "Fill graph down",
                "FreqManagerShort" => ru ? "Частоты" : "Frequencies",
                "FreqManager" => ru ? "Менеджер частот" : "Frequency manager",
                "TabMyFreq" => ru ? "Свои частоты" : "My frequencies",
                "TabEiBi" => ru ? "Расписание вещания" : "Broadcast schedule",
                "ScheduleSource" => ru ? "Источник: eibispace.de" : "Source: eibispace.de",
                "FreqKhz" => ru ? "Частота, кГц" : "Freq, kHz",
                "Meters" => ru ? "м" : "m",
                "BandBc" => ru ? "вещ." : "BC",
                "BandMw" => ru ? "СВ 1.0–1.6" : "MW 1.0–1.6",
                "BandCb" => ru ? "CB 27 МГц" : "CB 27 MHz",
                "Mode" => ru ? "Мода" : "Mode",
                "Comment" => ru ? "Комментарий" : "Comment",
                "TimeUtc" => ru ? "Время (UTC)" : "Time (UTC)",
                "Days" => ru ? "Дни" : "Days",
                "Itu" => ru ? "Зона" : "ITU",
                "Station" => ru ? "Станция" : "Station",
                "Language" => ru ? "Язык" : "Language",
                "AllLanguages" => ru ? "Все языки" : "All languages",
                "Add" => ru ? "Добавить" : "Add",
                "Delete" => ru ? "Удалить" : "Delete",
                "Search" => ru ? "Поиск" : "Search",
                "Download" => ru ? "Загрузить с сервера" : "Download",
                "LoadLocal" => ru ? "Локальный файл" : "Local file",
                "NowPlusMinus" => ru ? "Сейчас ±" : "Now ±",
                "HoursShort" => ru ? "ч" : "h",
                "Close" => ru ? "Закрыть" : "Close",
                "FmHint" => ru ? "Двойной клик по строке — настроить приемник" : "Double-click a row to tune",
                "FmNoCat" => ru ? "CAT не подключен — настройка недоступна." : "CAT is not connected.",
                "FmNeedFreq" => ru ? "Укажите частоту в кГц." : "Enter a frequency in kHz.",
                "FmNeedComment" => ru ? "Введите комментарий." : "Enter a comment.",
                "FmDeleteAsk" => ru ? "Удалить выбранную строку?" : "Delete the selected row?",
                "FmMoveUp" => ru ? "Выше" : "Move up",
                "FmMoveDown" => ru ? "Ниже" : "Move down",
                "FmOutOfRange" => ru ? "Частота вне диапазона 1000…29999.999 кГц." : "Frequency is out of range 1000...29999.999 kHz.",
                "FmDownloading" => ru ? "Загрузка…" : "Downloading...",
                "FmNoServer" => ru ? "Файл EiBi недоступен на сервере." : "EiBi file is not available.",
                "FmNoFile" => ru ? "Файл eibi.csv не найден." : "eibi.csv not found.",
                "FmErrors" => ru ? "Ошибка" : "Error",

                "Demod" => ru ? "ДЕМОДУЛЯЦИЯ" : "DEMODULATION",
                "Bandwidth" => ru ? "Полоса" : "Bandwidth",
                "Center" => ru ? "Центр" : "Center",
                "ResetCenter" => ru ? "В центр спектра" : "To spectrum center",
                "Minus10k" => ru ? "−10 кГц" : "-10 kHz",
                "Plus10k" => ru ? "+10 кГц" : "+10 kHz",
                "Agc" => ru ? "АРУ" : "AGC",
                "AgcAttack" => ru ? "АРУ: атака" : "AGC attack",
                "AgcDecay" => ru ? "АРУ: время спада" : "AGC decay time",
                "Ms" => ru ? "мс" : "ms",
                "Volume" => ru ? "Громкость" : "Volume",
                "Squelch" => ru ? "Шумоподавитель" : "Squelch",
                "SquelchThreshold" => ru ? "Порог шумоподавителя" : "Squelch threshold",
                "Mute" => ru ? "Тишина" : "Mute",
                "ClickHint" => ru ? "Клик по спектру — выбор частоты демодуляции."
                                  : "Click the spectrum to set the demodulation frequency.",

                "Waterfall" => ru ? "ВОДОПАД" : "WATERFALL",
                "Spectrum" => ru ? "КОМПЛЕКСНЫЙ СПЕКТР" : "COMPLEX SPECTRUM",
                "Level" => ru ? "Уровень" : "Level",
                "Range" => ru ? "Диапазон" : "Range",
                "SpecSmooth" => ru ? "Сглаживание" : "Smoothing",
                "Db" => ru ? "дБ" : "dB",
                "Hz" => ru ? "Гц" : "Hz",

                "Connect" => ru ? "Подключить" : "Connect",
                "Port" => ru ? "Порт" : "Port",
                "Disconnect" => ru ? "Отключить" : "Disconnect",

                "TabMain" => ru ? "ОСНОВНОЕ" : "MAIN",
                "TabDevices" => ru ? "НАСТРОЙКИ" : "SETTINGS",
                "TabTci" => "TCI",
                "TciSection" => "TCI",
                "TciMode" => ru ? "Режим TCI" : "TCI mode",
                "TciModeServer" => ru ? "Сервер" : "Server",
                "TciModeClient" => ru ? "Клиент" : "Client",
                "TciClientSection" => ru ? "TCI-КЛИЕНТ (IQ)" : "TCI CLIENT (IQ)",
                "TciClientHost" => ru ? "Адрес сервера" : "Server address",
                "TciClientPort" => ru ? "Порт сервера" : "Server port",
                "TciConnected" => ru ? "Подключён" : "Connected",
                "TciNotConnected" => ru ? "Не подключён" : "Not connected",
                "TciConnecting" => ru ? "Подключаюсь…" : "Connecting…",
                "TciCancel" => ru ? "Отмена" : "Cancel",
                "TciError" => ru ? "Ошибка" : "Error",
                "TciClientHostInvalid" => ru
                    ? "Адрес сервера: IP-адрес или имя хоста (например, 127.0.0.1)."
                    : "Server address: IP address or host name (e.g., 127.0.0.1).",
                "TciClientConnectFailed" => ru
                    ? "Не удалось подключиться к TCI-серверу {0}:{1}.\n\n{2}"
                    : "Failed to connect to TCI server {0}:{1}.\n\n{2}",
                "TciConnectedTo" => ru ? "подключён к {0}:{1}" : "connected to {0}:{1}",
                "TciDisconnected" => ru ? "отключён" : "disconnected",
                "TciConnectFailedShort" => ru
                    ? "не удалось подключиться к {0}:{1}: {2}"
                    : "failed to connect to {0}:{1}: {2}",
                "TciListening" => ru ? "слушаю {0}:{1}" : "listening on {0}:{1}",
                "TciClientConnected" => ru ? "клиент подключён: {0}" : "client connected: {0}",
                "TciClientDisconnected" => ru ? "клиент отключён" : "client disconnected",
                "TciClientLog" => ru ? "TCI-клиент" : "TCI client",
                "TciEnable" => ru ? "TCI-сервер" : "TCI server",
                "TciBind" => ru ? "Привязка к сети" : "Network binding",
                "TciBindLocal" => ru ? "этот ПК" : "this PC",
                "TciBindAll" => ru ? "все интерфейсы" : "all interfaces",
                "TciPort" => ru ? "Порт сервера" : "Server port",
                "TciTrxCount" => ru ? "Трансиверов TCI (TRX_COUNT)" : "TCI transceivers (TRX_COUNT)",
                "TciTrxInvalid" => ru ? "Число трансиверов TCI: 1…8." : "TCI transceiver count: 1…8.",
                "TciApply" => ru ? "Применить" : "Apply",
                "TciListens" => ru ? "Слушает" : "Listening",
                "TciClients" => ru ? "клиентов" : "clients",
                "TciOff" => ru ? "Сервер выключен" : "Server is off",
                "TciPortInvalid" => ru ? "Порт должен быть целым числом 1…65535." : "Port must be an integer 1…65535.",
                "TciTooltip" => ru ? "TCI-сервер (F5)" : "TCI server (F5)",
                "FreqFont" => ru ? "Шрифт частоты" : "Frequency font",
                "FreqFontSegment7" => "Segment7",
                "FreqFontThin" => ru ? "Тонкий" : "Thin",
                "FreqFontDsegClassic" => "DSEG7 Classic",
                "FreqFontDsegModern" => "DSEG7 Modern",
                "BaudRate" => ru ? "Скорость" : "Baud rate",
                "AutoConnect" => ru ? "Автоподключение при запуске" : "Auto-connect on startup",
                "AutoStart" => ru ? "Авто старт при запуске" : "Auto-start on launch",
                "Terminal" => ru ? "Терминал" : "Terminal",
                "Command" => ru ? "Команда:" : "Command:",
                "Clear" => ru ? "Очистить" : "Clear",
                "SelectAll" => ru ? "Выделить все" : "Select all",
                "Copy" => ru ? "Копировать" : "Copy",
                "Send" => ru ? "Отправить" : "Send",
                "NotConnected" => ru ? "CAT не подключен" : "CAT is not connected",
                "PointInfo" => ru ? "Точка курсора" : "Mouse Point Info",
                "GraphStats" => ru ? "Информация о сигнале" : "Signal info",
                "CatTerminalTitle" => ru ? "SDR-DEV — терминал CAT" : "SDR-DEV — CAT terminal",

                "Parameters" => ru ? "ПАРАМЕТРЫ" : "PARAMETERS",
                "SdrParams" => ru ? "ПАРАМЕТРЫ Travel-SDR" : "TRAVEL-SDR PARAMETERS",
                "DisplayLight" => ru ? "Подсветка дисплея" : "Display backlight",
                "BacklightOn" => ru ? "Всегда включена" : "Always on",
                "BacklightAuto" => ru ? "Автоотключение 30 с" : "Auto off 30 s",
                "SetupMode" => ru ? "Режим настройки" : "Setup mode",
                "SetupModeHint" => ru ? "Водопад и S-метр на дисплее SDR" : "Waterfall and S-meter on the SDR display",
                "SetupModeCaptureStopped" => ru ? "Режим настройки: захват остановлен." : "Setup mode: capture stopped.",
                "SMetrCorr" => ru ? "Коррекция S-метра" : "S-metr correction",
                "PlotTop" => ru ? "Верхняя граница водопада, дБ" : "Waterfall top, dB",
                "PlotRange" => ru ? "Диапазон водопада, дБ" : "Waterfall range, dB",
                "SdrParamsTitle" => ru ? "SDR-DEV — параметры Travel-SDR" : "SDR-DEV — Travel-SDR parameters",
                "OpenParams" => ru ? "Параметры и коррекции…" : "Parameters and corrections…",
                "SaveSdrSettings" => ru ? "Сохранить настройки" : "Save settings",
                "LoadSdrSettings" => ru ? "Загрузить настройки" : "Load settings",
                "BackupTitle" => ru ? "Резервная копия флеша SDR" : "SDR flash backup",
                "BackupNoDevice" => ru ? "Нужен подключённый и опознанный SDR." : "Connect and identify an SDR.",
                "BackupNotTx" => ru ? "Нельзя записывать дамп во флеш во время передачи (TX)." : "Cannot write the flash dump while transmitting (TX).",
                "BackupSaved" => ru ? "Дамп флеша сохранён:\n{0}" : "Flash dump saved:\n{0}",
                "BackupSaveFailed" => ru ? "Не удалось сохранить дамп флеша:\n{0}" : "Failed to save the flash dump:\n{0}",
                "BackupLoadAsk" => ru ? "Записать дамп во флеш SDR?\n{0}\n\nНастройки SDR, передатчика, коррекции всех диапазонов и частоты диапазонов будут заменены содержимым файла." : "Write the dump to the SDR flash?\n{0}\n\nSDR settings, transmitter settings, all band corrections and band frequencies will be replaced with the file contents.",
                "BackupLoaded" => ru ? "Дамп записан во флеш, настройки SDR перечитаны:\n{0}" : "Flash dump written, SDR settings reloaded:\n{0}",
                "BackupLoadFailed" => ru ? "Не удалось записать дамп во флеш:\n{0}" : "Failed to write the flash dump:\n{0}",
                "BackupBadFormat" => ru ? "Файл не является корректным дампом флеша параметров (ожидается 8192 байта)." : "File is not a valid parameter flash dump (8192 bytes expected).",
                "BackupFileFilter" => ru ? "Дамп флеша Travel-SDR (*.bin)|*.bin|Все файлы (*.*)|*.*" : "Travel-SDR flash dump (*.bin)|*.bin|All files (*.*)|*.*",
                "BackupFlashReadFailed" => ru ? "Не удалось прочитать флеш параметров SDR." : "Failed to read the SDR parameter flash.",
                "BackupFlashWriteFailed" => ru ? "Не удалось записать флеш параметров SDR." : "Failed to write the SDR parameter flash.",
                "BackupNeedFw" => ru ? "Для работы с дампом флеша нужна прошивка SDR 2.0.200 beta или новее (сейчас: {0})." : "SDR firmware 2.0.200 beta or newer is required for flash dumps (current: {0}).",
                "BackupFailDetail" => ru ? "Этап: {0}; ответ МК: {1}; прошивка SDR: {2}" : "Stage: {0}; device reply: {1}; SDR firmware: {2}",
                "BackupStageBegin" => ru ? "начало" : "begin",
                "BackupStageBlock" => ru ? "блок {0}" : "block {0}",
                "BackupStageCommit" => ru ? "запись во флеш" : "flash commit",
                "BackupTimeout" => ru ? "нет ответа" : "timeout",
                "BackupWriting" => ru ? "Запись дампа во флеш SDR..." : "Writing dump to SDR flash...",
                "BackupWritingDevice" => ru ? "Не отключайте SDR. Приложение заблокировано до завершения записи." : "Do not disconnect the SDR. The app is locked until writing finishes.",
                "BackupWritingBlock" => ru ? "Блок {0} из {1}" : "Block {0} of {1}",
                "BackupWritingCommit" => ru ? "Запись во флеш и перечитывание настроек..." : "Writing flash and reloading settings...",
                "TxSetup" => ru ? "НАСТРОЙКА ПЕРЕДАТЧИКА Travel-SDR" : "TRAVEL-SDR TRANSMITTER SETUP",
                "TxSetupTitle" => ru ? "SDR-DEV — настройка передатчика Travel-SDR" : "SDR-DEV — Travel-SDR transmitter setup",
                "OpenTxSetup" => ru ? "Настройка передатчика…" : "Transmitter setup…",
                "Tests" => ru ? "ТЕСТЫ" : "TESTS",
                "UacRedirect" => ru ? "Направить аудио с ПК во внутренний ЦАП" : "Route PC audio to internal DAC",
                "UacRedirectHint" => ru ? "Вход «Радиопередатчик» (UAC1) → внутренний ЦАП SDR" : "“Radio Transmitter” input (UAC1) → SDR internal DAC",
                "PwmAmpTest" => ru ? "PWM AMP (PE9)" : "PWM AMP (PE9)",
                "PwmAmpTestHint" => ru ? "Меандр 100 кГц, 50 %" : "100 kHz square wave, 50%",
                "PhasePathTest" => ru ? "PHASE PATH (CLK1)" : "PHASE PATH (CLK1)",
                "PhasePathTestHint" => ru ? "Тон 1 кГц в SSB, боковая полоса по USB/LSB" : "1 kHz SSB tone, sideband follows USB/LSB",
                "RelayTest" => ru ? "Проверка ключа антенного реле" : "Antenna relay key test",
                "RelayTestHint" => "PG5",
                "UacInput" => ru ? "Вход UAC" : "UAC input",
                "TxSignals" => ru ? "ТЕСТОВЫЕ СИГНАЛЫ" : "TEST SIGNALS",
                "Tone" => ru ? "SSB-тон" : "SSB tone",
                "Tremolo" => ru ? "Тремоло 3 Гц" : "Tremolo 3 Hz",
                "TremoloHint" => ru ? "Только для одного тона" : "Single tone only",
                "Noise" => ru ? "Шум" : "Noise",
                "Tone1Freq" => ru ? "Частота 1-го тона, Гц" : "Tone 1 frequency, Hz",
                "Tone1Level" => ru ? "Уровень 1-го тона" : "Tone 1 level",
                "Tone2" => ru ? "Второй тон" : "Second tone",
                "Tone2Freq" => ru ? "Частота 2-го тона, Гц" : "Tone 2 frequency, Hz",
                "Tone2Level" => ru ? "Уровень 2-го тона" : "Tone 2 level",
                "BandSync" => ru ? "ПОЛОСА И СИНХРОНИЗАЦИЯ" : "BANDWIDTH AND SYNC",
                "Hilbert" => ru ? "Гильберт" : "Hilbert",
                "BwLow" => ru ? "Полоса низ" : "Band low",
                "BwHigh" => ru ? "Полоса верх, Гц" : "Band high, Hz",
                "Sync" => ru ? "Синхронизация EER" : "EER sync",
                "EnvStat" => ru ? "Огибающая" : "Envelope",
                "EnvOver" => ru ? "ПЕРЕБОР" : "OVER",
                "PcAudio" => ru ? "АУДИО С ПК" : "PC AUDIO",
                "UacSsb" => ru ? "Поток с ПК в SSB" : "PC stream to SSB",
                "MicDevice" => ru ? "Микрофон ПК" : "PC microphone",
                "MicVolume" => ru ? "Громкость микрофона" : "Microphone volume",
                "MicLevel" => ru ? "Уровень микрофона" : "Microphone level",
                "MicBridge" => ru ? "Мостик: микрофон → SDR" : "Bridge: microphone → SDR",
                "MicBridgeHint" => ru ? "Выбранный микрофон подаётся на вход SDR (UAC OUT). При запуске приложения мостик выключен."
                                      : "Selected microphone is fed to the SDR input (UAC OUT). The bridge is off at app start.",
                "VoiceVol" => ru ? "Громкость" : "Volume",
                "EqLow" => ru ? "Низкие" : "Low",
                "EqMid" => ru ? "Средние" : "Mid",
                "EqHigh" => ru ? "Высокие" : "High",
                "AmpValue" => ru ? "Коэффициент амплитуды" : "Amplitude factor",
                "PhValue" => ru ? "Фаза, °" : "Phase, °",
                "FftSize" => ru ? "Размер БПФ" : "FFT size",
                "AmpCorr" => ru ? "Амплитудная коррекция" : "Amplitude correction",
                "PhCorr" => ru ? "Фазовая коррекция" : "Phase correction",
                "DcCorr" => ru ? "DC коррекция" : "DC correction",
                "SwapIq" => ru ? "Инверсия I/Q (UAC1)" : "I/Q swap (UAC1)",
                "SwapEnc" => ru ? "Инверсия энкодера" : "Encoder reverse",
                "AudioIq" => ru ? "USB аудио I/Q" : "USB audio I/Q",
                "Apply" => ru ? "Задать" : "Apply",
            "CatPortBusyHint" => ru
                ? "Порт занят другой программой (OmniRig, LogHX, WSJT-X и т.п.). Закройте её или освободите порт."
                : "The port is occupied by another program (OmniRig, LogHX, WSJT-X, etc.). Close it or free the port.",
                "Xtall" => ru ? "Частота опорника Si5351, Гц" : "Si5351 reference frequency, Hz",
                "SiDriver" => ru ? "Ток драйвера Si5351" : "Si5351 drive current",
                "SiXtalLoad" => ru ? "Конденсаторы опорника Si5351" : "Si5351 crystal load caps",
                "Tim8" => ru ? "PWM TIM8 (PC7) — тактирование АЦП, ≈96 кГц (тест)"
                              : "TIM8 PWM (PC7) — ADC clock, ~96 kHz (test)",
                "Tim15" => ru ? "PWM TIM15 (PE5) — тактирование ЦАП, 48 кГц (тест)"
                               : "TIM15 PWM (PE5) — DAC clock, 48 kHz (test)",
                "FreeTune" => ru ? "FreeTune" : "FreeTune",
                "Notch" => ru ? "Режекторный фильтр (Notch)" : "Notch filter",
                "Processing" => ru ? "ОБРАБОТКА" : "PROCESSING",
                "AppNotch" => ru ? "Нотч" : "Notch",
                "AppNotchFreq" => ru ? "Частота нотча" : "Notch frequency",
                "AppNotchQ" => ru ? "Добротность" : "Q factor",
                "Nnr" => "NR",
                "NnrStrength" => ru ? "Сила NR" : "NR strength",
                "Peak" => ru ? "Пик" : "Peak",
                "GoTo9995" => ru ? "Перейти на 9995 кГц (USB)" : "Go to 9995 kHz (USB)",
                "Settings" => ru ? "НАСТРОЙКИ" : "SETTINGS",
                "Corrections" => ru ? "КОРРЕКЦИИ I/Q" : "I/Q CORRECTIONS",
                "ResetCorr" => ru ? "Сброс коррекций" : "Reset corrections",
                "ResetCorrAsk" => ru ? "Сбросить коррекции I/Q на всех диапазонах?" : "Reset I/Q corrections on all bands?",
                "ComingSoon" => ru ? "Будет добавлено в следующих итерациях." : "Coming in the next iterations.",

                "Remaining" => ru ? "Демодуляция, коррекции, настройки, осциллограф — в следующих итерациях."
                                  : "Demodulation, corrections, settings, oscilloscope — in the next iterations.",

                _ => key
            };
        }

        public static string SystemDefault()
            => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName
                .Equals("ru", StringComparison.OrdinalIgnoreCase) ? "RUS" : "ENG";
    }
}
