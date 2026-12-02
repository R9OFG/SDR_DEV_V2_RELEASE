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
                "DeviceNotRecognized" => ru ? "Устройство не опознано, отключено"
                                            : "Device not recognized, disconnected",

                "AudioDevices" => ru ? "АУДИО УСТРОЙСТВА" : "AUDIO DEVICES",
                "CaptureDevice" => ru ? "Устройство захвата" : "Capture device",
                "OutputDevice" => ru ? "Устройство вывода" : "Output device",
                "Start" => ru ? "Старт" : "Start",
                "Stop" => ru ? "Стоп" : "Stop",
                "SoundPanel" => ru ? "Параметры звука" : "Sound settings",

                "Rx" => ru ? "ПРИЁМ" : "RECEIVE",
                "PttHold" => ru ? "PTT (удерживать)" : "PTT (hold)",
                "Ptt" => "PTT",
                "DigitColor" => ru ? "Цвет цифр…" : "Digit color…",
                "BackColor" => ru ? "Цвет фона…" : "Background color…",
                "GraphColor" => ru ? "Цвет графика…" : "Graph color…",
                "ScopeTraceI" => ru ? "Цвет луча I…" : "Trace I color…",
                "ScopeTraceQ" => ru ? "Цвет луча Q…" : "Trace Q color…",
                "IqTitle" => "I / Q",
                "Oscilloscope" => ru ? "ОСЦИЛЛОГРАФ" : "OSCILLOSCOPE",
                "BottomPanel" => ru ? "ИНСТРУМЕНТЫ" : "TOOLS",
                "BottomIq" => "I/Q",
                "BottomAudio" => ru ? "Аудио" : "Audio",
                "BottomScope" => ru ? "Осциллограф" : "Oscilloscope",
                "BottomNone" => ru ? "Ничего" : "Nothing",
                "AudioTitle" => ru ? "АУДИО" : "AUDIO",
                "AudioSpectrum" => ru ? "СПЕКТР АУДИО" : "AUDIO SPECTRUM",
                "AudioScope" => ru ? "ОСЦИЛЛОГРАММА АУДИО" : "AUDIO WAVEFORM",
                "AudioSpan" => ru ? "Диапазон" : "Span",
                "Hold" => ru ? "Удержание пиков" : "Peak hold",
                "ScopeTime" => ru ? "Развёртка" : "Time/div",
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
                "SkinDark" => ru ? "Тёмный" : "Dark",
                "SkinLight" => ru ? "Светлый" : "Light",
                "SkinBlue" => ru ? "Синий" : "Blue",
                "SkinGreen" => ru ? "Зелёный" : "Green",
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
                "FmHint" => ru ? "Двойной клик по строке — настроить приёмник" : "Double-click a row to tune",
                "FmNoCat" => ru ? "CAT не подключён — настройка недоступна." : "CAT is not connected.",
                "FmNeedFreq" => ru ? "Укажите частоту в кГц." : "Enter a frequency in kHz.",
                "FmNeedComment" => ru ? "Введите комментарий." : "Enter a comment.",
                "FmDeleteAsk" => ru ? "Удалить выбранную строку?" : "Delete the selected row?",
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
                "Spectrum" => ru ? "СПЕКТР" : "SPECTRUM",
                "Level" => ru ? "Уровень" : "Level",
                "Range" => ru ? "Диапазон" : "Range",
                "Db" => ru ? "дБ" : "dB",
                "Hz" => ru ? "Гц" : "Hz",

                "Connect" => ru ? "Подключить" : "Connect",
                "Port" => ru ? "Порт" : "Port",
                "Disconnect" => ru ? "Отключить" : "Disconnect",

                "TabMain" => ru ? "ОСНОВНОЕ" : "MAIN",
                "TabDevices" => ru ? "НАСТРОЙКИ" : "SETTINGS",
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
                "Copy" => ru ? "Копировать" : "Copy",
                "Send" => ru ? "Отправить" : "Send",
                "NotConnected" => ru ? "CAT не подключён" : "CAT is not connected",
                "PointInfo" => ru ? "Точка курсора" : "Mouse Point Info",
                "CatTerminalTitle" => ru ? "SDR-DEV — терминал CAT" : "SDR-DEV — CAT terminal",

                "Parameters" => ru ? "ПАРАМЕТРЫ" : "PARAMETERS",
                "SdrParams" => ru ? "ПАРАМЕТРЫ Travel-SDR" : "TRAVEL-SDR PARAMETERS",
                "SdrParamsTitle" => ru ? "SDR-DEV — параметры Travel-SDR" : "SDR-DEV — Travel-SDR parameters",
                "OpenParams" => ru ? "Параметры и коррекции…" : "Parameters and corrections…",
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
                "Xtall" => ru ? "Частота опорника, Гц" : "Reference frequency, Hz",
                "SiDriver" => ru ? "Ток драйвера Si5351" : "Si5351 drive current",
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
                "Nnr" => "NNR",
                "NnrStrength" => ru ? "Сила NNR" : "NNR strength",
                "Peak" => ru ? "Пик" : "Peak",
                "GoTo9995" => ru ? "Перейти на 9995 кГц (USB)" : "Go to 9995 kHz (USB)",
                "Settings" => ru ? "НАСТРОЙКИ" : "SETTINGS",
                "Corrections" => ru ? "КОРРЕКЦИИ" : "CORRECTIONS",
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
