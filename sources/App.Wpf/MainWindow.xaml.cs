/*
 * MainWindow.xaml.cs
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 14-12-2026
 *
 * Главное окно: спектры, водопад, аудио, CAT/TCI и настройки.
 */

using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Reflection;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using SkiaSharp;
using SdrWpf.Controls;
using SDR_DEV_APP;

namespace SdrWpf
{
    public partial class MainWindow : Window
    {
        private const int MaxFft = 16384;

        private readonly object _sync = new();
        private readonly float[] _iBuf = new float[MaxFft];
        private readonly float[] _qBuf = new float[MaxFft];
        private int _writePos;

        private List<MMDevice> _devices = new();
        private List<MMDevice> _renderDevices = new();
        private MMDeviceEnumerator? _mmEnum;
        private ISignalSource? _source;

        private int _fftSize = 4096;
        private float _specRef = -60f, _specRange = 100f;
        private float _iqRef = -60f, _iqRange = 100f;
        private float _wfRef = -70f, _wfRange = 60f;

        // ---- Аудио-анализ после демодуляции ----
        private const int AudioFftDefault = 1024;
        private const int AudioFftMax = 16384;
        private const int AudioRingSize = 16384;
        private readonly float[] _audioRing = new float[AudioRingSize];
        private readonly float[] _audioFft = new float[AudioFftMax];
        private float[] _audioHold = new float[AudioFftDefault / 2 + 1];
        private readonly object _audioSync = new();
        private int _audioWritePos;
        private int _audioFftSize = AudioFftDefault;
        private double _audioSpanKhz = 8.0;
        private int _audioSmooth;
        private double _wfHistorySec = 10.0;   // глубина истории водопада, с
        private float _audioRef = -80f, _audioRange = 80f;
        // Уровни и ширина окна аудио-спектра хранятся отдельно для каждой моды.
        private readonly float[] _audioRefByMode = new float[5];
        private readonly float[] _audioRangeByMode = new float[5];
        private readonly double[] _audioSpanByMode = new double[5];
        private bool _audioFill = true;
        private bool _audioHoldEnabled;
        private bool _audioScopeAuto = true;
        private double _audioScopeTime = 30.0;
        private double _audioScopeSens = 50.0;
        private bool _audioInit = true;
        private DateTime _lastWaterfall = DateTime.MinValue;

        // Полоса пропускания: нижняя граница (НЧ-срез) и назначения кнопок-пресетов
        private float _passLowHz;
        private bool _passInit = true;
        private bool _bwDragging;
        private bool _bwLowDragging;
        private bool _audioScopeTimeDragging;
        private bool _audioScopeSensDragging;
        private bool _specSmoothDragging;
        private bool _audioSmoothDragging;
        private bool _audioSpanDragging;
        private bool _audioRangeDragging;
        private bool _audioRefDragging;
        private bool _wfRefDragging, _wfRangeDragging;
        private bool _specRefDragging, _specRangeDragging;
        private bool _iqRefDragging, _iqRangeDragging;
        private static readonly DemodMode[] BwPresetModes =
            { DemodMode.LSB, DemodMode.USB, DemodMode.CW, DemodMode.FM, DemodMode.AM };
        // Номиналы (ширина полосы, Гц) кнопок-предустановок по умолчанию для каждой моды:
        // LSB/USB/CW — по 6, FM — широкая/узкая (2), AM — 3.
        private static readonly double[][] BwPresetDefaults =
        {
            new double[] { 1800, 2400, 2700, 3000, 3200, 3400 }, // LSB
            new double[] { 1800, 2400, 2700, 3000, 3200, 3400 }, // USB
            new double[] { 50, 100, 250, 300, 400, 500 },        // CW
            new double[] { 6000, 12500 },                         // FM: узкая / широкая
            new double[] { 6000, 8000, 10000 }                    // AM
        };
        private readonly double[][] _bwPresetLow = CreateBwPresetBounds(false);
        private readonly double[][] _bwPresetHigh = CreateBwPresetBounds(true);

        // Шаг перестройки по панораме — свой для каждой моды (LSB/USB/CW/FM/AM), Гц
        private static readonly DemodMode[] TuneStepModes =
            { DemodMode.LSB, DemodMode.USB, DemodMode.CW, DemodMode.FM, DemodMode.AM };
        private readonly int[] _modeTuneStepHz = { 100, 100, 100, 100, 100 };
        private bool _tuneStepCtrlMul;
        private const int MinTuneStepHz = 1;
        private const int MaxTuneStepHz = 1_000_000;
        private long _lastSamplesTicks;
        private long _samplesDiag;
        private DateTime _lastDiag = DateTime.MinValue;
        private int _diagCount;

        private string _savedCaptureId = "";
        private string _savedRenderId = "";

        // Воспроизведение WAV/IQ-файла
        private const string WavEntry = "WAV_IQ_FILE";
        private readonly DcBlocker _dcBlocker = new();
        private WavSignalSource? _wavSource;
        private string _wavPath = "";
        private bool _wavLoop;
        private bool _wavSelected;
        private bool _wavInit;
        private bool _deviceInit;

        // Быстрый выбор диапазона в шапке: любительские (CatBand) и вещательные/CB (частота).
        // Low/High — границы для обратной синхронизации списка при ручной перестройке.
        private sealed record BandItem(string Prefix, bool IsBroadcast, int CatBand, ulong FreqHz, string Mode, ulong Low, ulong High)
        {
            public override string ToString()
            {
                if (Prefix == "MW") return Loc.Instance.Text("BandMw");
                if (Prefix == "CB") return Loc.Instance.Text("BandCb");

                string name = $"{Prefix} {Loc.Instance.Text("Meters")}";
                if (IsBroadcast) name += " " + Loc.Instance.Text("BandBc");
                return name;
            }
        }

        private static readonly BandItem[] BandList =
        {
            new("MW",  false,  0,  1_000_000, "AM",  1_000_000,  1_610_000),
            new("160", false,  1,  1_840_000, "LSB", 1_800_000,  2_000_000),
            new("120", true,   0,  2_300_000, "AM",  2_300_000,  2_495_000),
            new("90",  true,   0,  3_200_000, "AM",  3_200_000,  3_400_000),
            new("80",  false,  2,  3_600_000, "LSB", 3_500_000,  3_800_000),
            new("75",  true,   0,  3_900_000, "AM",  3_900_000,  4_000_000),
            new("60",  true,   0,  4_750_000, "AM",  4_750_000,  5_060_000),
            new("60",  false,  3,  5_351_500, "USB", 5_351_500,  5_366_500),
            new("49",  true,   0,  5_900_000, "AM",  5_900_000,  6_200_000),
            new("40",  false,  4,  7_060_000, "LSB", 7_000_000,  7_200_000),
            new("41",  true,   0,  7_250_000, "AM",  7_200_000,  7_450_000),
            new("31",  true,   0,  9_400_000, "AM",  9_400_000,  9_900_000),
            new("30",  false,  5, 10_130_000, "USB", 10_100_000, 10_150_000),
            new("25",  true,   0, 11_600_000, "AM",  11_600_000, 12_100_000),
            new("22",  true,   0, 13_570_000, "AM",  13_570_000, 13_870_000),
            new("20",  false,  6, 14_101_000, "USB", 14_000_000, 14_350_000),
            new("19",  true,   0, 15_100_000, "AM",  15_100_000, 15_800_000),
            new("16",  true,   0, 17_480_000, "AM",  17_480_000, 17_900_000),
            new("17",  false,  7, 18_110_000, "USB", 18_068_000, 18_168_000),
            new("15",  false,  8, 21_151_000, "USB", 21_000_000, 21_450_000),
            new("13",  true,   0, 21_500_000, "AM",  21_450_000, 21_850_000),
            new("12",  false,  9, 24_931_000, "USB", 24_890_000, 24_990_000),
            new("11",  true,   0, 25_600_000, "AM",  25_600_000, 26_100_000),
            new("CB",  false,  0, 26_965_000, "AM",  26_965_000, 27_405_000),
            new("10",  false, 10, 28_300_000, "USB", 28_000_000, 30_000_000),
        };

        private bool _bandInit;

        // После выбора любительского диапазона ждем VFO именно из его участка
        private BandItem? _bandExpect;
        private DateTime _bandExpectUntil;

        private DispatcherTimer? _timer;
        private DispatcherTimer? _catPollTimer;
        private DispatcherTimer? _txStatPollTimer;
        private DispatcherTimer? _tciStateTimer;
        private TciServer? _tci;
        private bool _tciUiUpdating;
        private int _tciPort = 50001;
        private int _tciTrx = 2;
        private string _tciBind = "127.0.0.1";

        // Режим TCI: сервер (наш SDR) или клиент (внешний TCI, IQ).
        private TciClient? _tciClient;
        private bool _tciClientMode;
        private int _tciIqRate;
        private string _tciClientHost = "127.0.0.1";
        private int _tciClientPort = 50001;
        private string _tciClientError = "";
        private bool _tciClientConnecting;
        private bool _tciIconPulsing;
        private bool _tciModeUiUpdating;

        // Ошибки CAT: показываем окно, но не спамим одинаковыми сообщениями.
        private string _lastCatError = "";
        private DateTime _lastCatErrorAt;
        private bool _uacSsbWarned;
        private ParamsWindow? _paramsWindow;
        private TxSetupWindow? _txSetupWindow;
        private TaskCompletionSource<string>? _flashCmdTcs;
        private string _flashCmdExpect = "";
        private bool _backupBusy;
        private DateTime _lastFreqEdit = DateTime.MinValue;
        private DateTime _lastFreeOffsetSync = DateTime.MinValue;
        private ulong? _pendingLo;
        private DateTime _pendingSince = DateTime.MinValue;
        private CAT? _cat;
        private volatile bool _txState;

        // Фильтр монитора TX (только показ): срез по BWH, чтобы убрать
        // шумовую полку до 4 кГц и показать реальную полосу передачи.
        private const int TxMonFilterTaps = 511;
        private float[] _txMonCoeffs = Array.Empty<float>();
        private readonly float[] _txMonState = new float[TxMonFilterTaps];
        private int _txMonPos;
        private int _txMonFc = -1;
        private bool _txMonActive;

        // ФВЧ 200 Гц (как в SSB-тракте): монитор микрофона показывает
        // полосу 200…BWH, без НЧ-гула исходника.
        private float _txMonHpB0, _txMonHpB1, _txMonHpB2, _txMonHpA1, _txMonHpA2;
        private float _txMonHpX1, _txMonHpX2, _txMonHpY1, _txMonHpY2;
        private bool _txMonHpReady;

        // Параметры со страниц настроек МК (для сводки в окне параметров)
        private int _sdrSMetr = 55;
        private int _sdrSMeterMode = 1;
        private int _sdrSMeterPeakHold = 1;
        private DateTime _smeterModeHoldUntil = DateTime.MinValue;
        private DateTime _smeterHoldHoldUntil = DateTime.MinValue;
        private int _sdrPlotTop = 5;
        private int _sdrPlotRange = 70;
        private int _sdrBacklight;
        private bool _backlightInit = true;
        private int _sdrWfSpeed = 1;
        private bool _wfSpeedInit = true;
        private DateTime _wfSpeedHoldUntil = DateTime.MinValue;
        private static readonly int[] WfFftSizes = { 512, 1024, 2048, 4096 };
        private int _sdrWfFft = 1024;
        private bool _wfFftInit = true;
        private DateTime _wfFftHoldUntil = DateTime.MinValue;

        // Подавление устаревших @STAT сразу после записи значения пользователем
        private DateTime _ampHoldUntil = DateTime.MinValue;
        private DateTime _phHoldUntil = DateTime.MinValue;
        private DateTime _smetrHoldUntil = DateTime.MinValue;
        private DateTime _plotTopHoldUntil = DateTime.MinValue;
        private DateTime _plotRangeHoldUntil = DateTime.MinValue;

        // Пользователь редактирует поле: не перетираем ввод ответом @STAT
        private DateTime _ampEditUntil = DateTime.MinValue;
        private DateTime _phEditUntil = DateTime.MinValue;
        private DateTime _smetrEditUntil = DateTime.MinValue;
        private DateTime _plotTopEditUntil = DateTime.MinValue;
        private DateTime _plotRangeEditUntil = DateTime.MinValue;

        // Опорная частота: защита от устаревшего @STAT
        private DateTime _xtalHoldUntil = DateTime.MinValue;
        private DateTime _xtalEditUntil = DateTime.MinValue;
        private DispatcherTimer? _xtalWheelTimer;
        private ulong _xtalWheelPending;

        // Режим настройки: защита переключателя от устаревшего @STAT
        private DateTime _setupModeHoldUntil = DateTime.MinValue;
        private bool _setupModeWasCapturing;

        // Живое применение коррекций I/Q при вводе (без записи во флеш)
        private DispatcherTimer? _corrLiveTimer;
        private bool _corrLiveAmpPending;
        private bool _corrLivePhPending;
        private bool _corrLiveSMetrPending;
        private bool _corrLivePlotTopPending;
        private bool _corrLivePlotRangePending;
        private FreqDisplayStyle _freqStyle = FreqDisplayStyle.Segment7;
        private bool _modeSeen;

        // Идентификация устройства и его версия (для строки под заголовком)
        private bool _deviceIdentified;
        private bool _deviceUnknown;
        private string _deviceFw = "";
        private static readonly string AppVersion = GetAppVersion();

        private static string GetAppVersion()
        {
            var attr = typeof(MainWindow).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>();
            string v = attr?.InformationalVersion ?? "2.0.0 beta";

            // отрезаем возможный суффикс "+<commit>"
            int plus = v.IndexOf('+');
            if (plus > 0) v = v[..plus];

            return v;
        }

        private static readonly int[] BaudRates = { 9600, 19200, 38400, 57600, 115200 };
        private int _baudRate = 115200;
        private bool _autoConnect;
        private string _savedPort = "";
        private bool _autoStart;
        private bool _xtalGoTo9995;
        private ulong? _freqBefore9995;
        private bool _xtalCheckInit;
        private bool _uiUpdating;

        // LO устройства (без сдвига демодуляции) и состояние DC-коррекции
        private ulong _deviceLo;

        // Кнопки «В центр / -10 / +10»: базовая частота настройки (дисплея),
        // текущий сдвиг якоря и нажатая кнопка (взаимоисключающие)
        private enum ShiftMode { None = 0, Center = 1, Plus10 = 2, Minus10 = 3 }

        private ulong _baseLo;
        private int _tuneShift;
        private ShiftMode _shiftMode;

        private enum BottomView { Iq, Audio, Scope, None }

        private BottomView _bottomView = BottomView.Iq;
        private bool _bottomInit = true;

        private const int LpfOrder = 127;
        private const float LpfCutoffRatio = 0.48f;
        private readonly object _lpfSync = new();
        private bool _lpfEnabled;
        private bool _lpfInit;
        private float[] _lpfCoeffs = Array.Empty<float>();
        private float[] _lpfBufI = Array.Empty<float>();
        private float[] _lpfBufQ = Array.Empty<float>();
        private int _lpfIndex;

        private readonly List<string> _logLines = new();
        private CatTerminalWindow? _terminal;
        private FrequencyManagerWindow? _freqManager;

        private readonly DemodEngine _demod = new();
        private WasapiAudioOutput? _audioOut;
        private bool _outputListUpdating;

        // Мостик «микрофон ПК → SDR» (UAC OUT). При старте всегда выключен.
        private MicBridge? _micBridge;
        private string _micDeviceId = "";

        // Цвета как в WinForms-версии (ChangedParams) — меняются по двойному клику
        private SKColor _spectrumColor = new SKColor(0x20, 0xB2, 0xAA); // LightSeaGreen
        private SKColor _audioSpectrumColor = new SKColor(0x20, 0xB2, 0xAA);
        private SKColor _audioHoldColor = new SKColor(0xFF, 0xB0, 0x40);
        private SKColor _audioCwPitchColor = new SKColor(0xFF, 0xD2, 0x3F);
        private SKColor _wfCursorColor = new SKColor(0x35, 0xD0, 0xA5);
        private SKColor _audioScopeColor = new SKColor(0x00, 0xE5, 0xFF);
        private SKColor _iColor = new SKColor(0x00, 0xFF, 0x00);        // Lime
        private SKColor _qColor = new SKColor(0x00, 0xFF, 0x00);        // Lime
        private SKColor _freqDigitColor = new SKColor(0x35, 0xD0, 0xA5);
        private SKColor _freqBackColor = new SKColor(0x08, 0x0A, 0x0E);

        // Фон графиков (кроме водопада)
        private SKColor _spectrumBackColor = new SKColor(0x00, 0x00, 0x00);
        private SKColor _iBackColor = new SKColor(0x00, 0x00, 0x00);
        private SKColor _qBackColor = new SKColor(0x00, 0x00, 0x00);
        private SKColor _audioSpectrumBackColor = new SKColor(0x00, 0x00, 0x00);
        private SKColor _audioScopeBackColor = new SKColor(0x08, 0x0A, 0x0E);
        private SKColor _scopeBackColor = new SKColor(0x08, 0x0A, 0x0E);

        // Лучи осциллографа I/Q
        private SKColor _scopeIColor = new SKColor(0xFF, 0xD2, 0x3F);
        private SKColor _scopeQColor = new SKColor(0x00, 0xE5, 0xFF);

        // Цвета S-метра (меняются из меню ПКМ)
        private SKColor _smBackColor = new SKColor(0x08, 0x0A, 0x0E);
        private SKColor _smLow5Color = new SKColor(0x5C, 0xEA, 0x46); // S1…S5
        private SKColor _smLowColor = new SKColor(0x5C, 0xEA, 0x46);   // S5…S9
        private SKColor _smHigh1Color = new SKColor(0xFF, 0x3B, 0x30); // от S9
        private SKColor _smHigh2Color = new SKColor(0xFF, 0x3B, 0x30); // от S9+10
        private SKColor _smHigh3Color = new SKColor(0xFF, 0x3B, 0x30); // от S9+20
        private SKColor _smHigh4Color = new SKColor(0xFF, 0x3B, 0x30); // от S9+30
        private SKColor _smDimColor = new SKColor(0x18, 0x1E, 0x26);   // незажжённые сегменты
        private SKColor _smNeedleColor = new SKColor(0xFF, 0x6B, 0x5A); // риска/стрелка уровня
        private SKColor _smArrowColor = new SKColor(0xFF, 0x6B, 0x5A);  // стрелка дугового S-метра
        private SKColor _smPeakColor = new SKColor(0xFF, 0xC1, 0x3A);  // риска пика
        private SKColor _smDigitsColor = new SKColor(0xC8, 0xD0, 0xDD); // цифры шкалы
        private bool _smLabelsAbove;                                    // цифры над шкалой
        private bool _smHorizontal;                                     // горизонтальная шкала
        private bool _smModeRms;                                        // S-метр: PEAK/RMS
        private bool _smPeakArrow;
        private bool _specFill = true;
        private int _specSmooth;
        private bool _iqFill = true;
        private bool _pointInfo;
        private bool _spectrumStats = true;
        private bool _audioSpectrumStats = true;
        private bool _bandEdges = true;
        private int _wfTimeGridSec = 5;

        // USB-аудио SDR: false = I/Q, true = Demod (уже демодулированный звук)
        private bool _sdrAudioDemod;
        private int _txBwHigh = 2800;   // верхняя граница TX-полосы из @TXSTAT
        private int _txAmp, _txPeak;    // огибающая TX из @TXSTAT
        private int _txTick;            // фактический такт TX, отсчётов/с
        private bool _txTone, _txUac;   // активный источник TX
        private bool _audioIqInit = true;
        private bool _agcInit = true;

        // Осциллограф: управление (как в WinForms)
        private bool _scopeInit = true;
        private double _scopeTime = 13;
        private double _scopeSens = 50;
        private bool _scopeAuto = true;
        private bool _scopeZero;
        private OscTriggerMode _scopeTrig = OscTriggerMode.None;
        private float _scopeTrigLevel;
        private double _scopeTimeFs = -1;

        // Свой нотч/NNR приложения и S-метр
        private bool _processingInit = true;
        private double _appNotchFreq;
        private double _nnrStrength = 70;
        private float _smPeakDb = -127f;
        private float _smRmsPeakDb = -127f;
        private long _smPeakLastTicks;
        private long _smPeakHoldTicks;
        private long _smRmsPeakLastTicks;
        private long _smRmsPeakHoldTicks;
        // mV/dBm под S-метром: усреднение за 0,5 с и обновление подписей раз в 0,5 с
        private double _smAvgPowerSum;
        private int _smAvgSamples;
        private long _smAvgWindowTicks;
        private bool _smAvgSync = true;
        private double _smCalDb;
        private bool _smCalApplied = true;
        private DateTime _lastAutoNotch = DateTime.MinValue;

        public MainWindow()
        {
            InitializeComponent();
        }

        // ==================================================================
        // Инициализация
        // ==================================================================
        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            // Режим TCI читаем ДО инициализации CAT/захвата: в режиме клиента
            // не подключаемся к нашему SDR и не запускаем захват.
            _tciClientMode = string.Equals(IniFile.Get("TCI", "Mode", "Server"), "Client",
                                           StringComparison.OrdinalIgnoreCase);

            UpdateDeviceInfo();

            Spectrum.SetStyle(_spectrumColor, centerZero: !_sdrAudioDemod);
            SpectrumI.SetStyle(_iColor, centerZero: false, logAxis: true);
            SpectrumQ.SetStyle(_qColor, centerZero: false, logAxis: true);
            AudioSpectrum.SetStyle(_audioSpectrumColor, centerZero: false);

            Spectrum.FrequencyPicked += OnFrequencyPicked;
            Spectrum.TuneStepRequested += OnPanoramaTuneStep;
            Waterfall.FrequencyPicked += OnFrequencyPicked;
            Waterfall.TuneStepRequested += OnPanoramaTuneStep;
            AudioSpectrum.AudioPassbandDragged += OnAudioPassbandDragged;

            // Центр водопада должен совпадать с центром комплексного спектра:
            // водопад использует тот же левый отступ, что и спектр.
            Spectrum.PaintSurface += (_, __) =>
            {
                float inset = Spectrum.PlotLeft;
                if (inset >= 8f && Math.Abs(Waterfall.LeftInset - inset) >= 0.5f)
                {
                    Waterfall.LeftInset = inset;
                    Waterfall.InvalidateVisual();
                }
            };

            FreqDisplay.ValueChanged += OnFrequencyWheel;

            // Колесо мыши не должно менять частоту во время передачи.
            FreqDisplay.PreviewMouseWheel += BlockTuningWheel;
            Spectrum.PreviewMouseWheel += BlockTuningWheel;
            Waterfall.PreviewMouseWheel += BlockTuningWheel;

            // Цвет спектра меняется двойным кликом, как в WinForms
            Spectrum.MouseLeftButtonDown += Spectrum_DoubleClick;
            SpectrumI.MouseLeftButtonDown += SpectrumI_DoubleClick;
            SpectrumQ.MouseLeftButtonDown += SpectrumQ_DoubleClick;

            // Все слайдеры: колесо ±1, клик по дорожке ±10 (полоса — ±100)
            foreach (var slider in new[] { SldBw, SldBwLow, SldVolume, SldSquelch, SldWfRef, SldWfRange, SldSpecRef, SldSpecRange, SldSpecSmooth, SldIqRef, SldIqRange, SldAudioSpan, SldAudioRef, SldAudioRange, SldAudioSmooth, SldAudioScopeTime, SldAudioScopeSens, SldWfHistory, SldScopeTime, SldScopeSens, SldTrigLevel, SldAgcAttack, SldAgcDecay, SldNnr })
            {
                slider.PreviewMouseWheel += Slider_PreviewMouseWheel;
                slider.PreviewMouseLeftButtonDown += Slider_PreviewMouseLeftButtonDown;
            }

            // Числовые поля коррекций: фильтр ввода и изменение колесом
            foreach (var box in new[] { TxtAmp, TxtPh, TxtSMetr, TxtPlotTop, TxtPlotRange, TxtXtall })
            {
                box.PreviewMouseWheel += CorrectionBox_PreviewMouseWheel;
                box.PreviewTextInput += NumericBox_PreviewTextInput;
                box.TextChanged += CorrectionBox_TextChanged;
                DataObject.AddPastingHandler(box, NumericBox_Pasting);
            }

            LoadSettings();
            ApplySpectrumColors();
            AttachCwPitchDragSnap();
            AudioSpectrum.SetStyle(_audioSpectrumColor, centerZero: false);
            ApplyAudioSettings();
            InitBwPresetButtons();
            InitModeButtons();

            _bandInit = true;
            CmbBand.ItemsSource = BandList;
            CmbBand.SelectedIndex = -1;
            _bandInit = false;

            FreqDisplay.DigitColor = _freqDigitColor;
            FreqDisplay.BackgroundColor = _freqBackColor;

            ChkSpecFill.IsChecked = _specFill;
            ChkIqFill.IsChecked = _iqFill;

            // явно применяем заливку (если чекбокс уже был в нужном состоянии,
            // событие не сработает, и останется значение по умолчанию)
            Spectrum.FillEnabled = _specFill;
            SpectrumI.FillEnabled = _iqFill;
            SpectrumQ.FillEnabled = _iqFill;

            BuildGraphMenus();
            ApplyPointInfo();
            ApplyGraphStats();

            CmbLang.ItemsSource = new[] { "RUS", "ENG" };
            CmbLang.SelectedItem = Loc.Instance.Language;

            InitSkins();

            CmbFft.ItemsSource = new[] { 512, 1024, 2048, 4096, 8192, 16384 };
            CmbFft.SelectedItem = _fftSize;

            BuildFreqMenu();

            _mmEnum = new MMDeviceEnumerator();
            LoadDevices(_savedCaptureId);
            LoadOutputDevices(_savedRenderId);
            UpdateWavLoopVisibility();
            LoadPorts();
            InitCatSettings();
            ChkAutoStart.IsChecked = _autoStart;

            CmbDrv.ItemsSource = new[] { "2 mA", "4 mA", "6 mA", "8 mA" };
            CmbDrv.SelectedIndex = 3;   // по умолчанию 8 мА (0x4F), как в WinForms

            CmbXtalLoad.ItemsSource = new[] { "6 pF", "8 pF", "10 pF" };
            CmbXtalLoad.SelectedIndex = 2; // по умолчанию 10 пФ (0xC0)

            _backlightInit = true;
            CmbBacklight.ItemsSource = BacklightItems();
            CmbBacklight.SelectedIndex = 0;
            _backlightInit = false;

            _wfSpeedInit = true;
            CmbSdrWfSpeed.ItemsSource = WfSpeedItems();
            CmbSdrWfSpeed.SelectedIndex = _sdrWfSpeed;
            _wfSpeedInit = false;

            _wfFftInit = true;
            CmbSdrWfFft.ItemsSource = WfFftSizes;
            CmbSdrWfFft.SelectedIndex = WfFftIndex(_sdrWfFft);
            _wfFftInit = false;

            _uiUpdating = true;
            CmbSdrSMeterMode.ItemsSource = SMeterModeItems();
            CmbSdrSMeterMode.SelectedIndex = _sdrSMeterMode;
            ChkSdrSMeterPeakHold.IsChecked = _sdrSMeterPeakHold != 0;
            _uiUpdating = false;

            TxtAmp.Text = "1.000";
            TxtPh.Text = "0.0000";
            TxtXtall.Text = "";

            _xtalCheckInit = true;
            ChkXtal9995.IsChecked = _xtalGoTo9995;
            _xtalCheckInit = false;

            _audioIqInit = true;
            ChkAudioIq.IsChecked = !_sdrAudioDemod;
            _audioIqInit = false;

            _bottomInit = true;
            RbBottomIq.IsChecked = _bottomView == BottomView.Iq;
            RbBottomAudio.IsChecked = _bottomView == BottomView.Audio;
            RbBottomScope.IsChecked = _bottomView == BottomView.Scope;
            RbBottomNone.IsChecked = _bottomView == BottomView.None;
            _bottomInit = false;
            ApplyBottomView();
            RestoreLayoutForCurrentView();

            _lpfInit = true;
            ChkDigitalLpf.IsChecked = _lpfEnabled;
            _lpfInit = false;

            UpdateDisplayLabels();
            UpdateDemodLabels();
            UpdateDemodBand();
            HighlightMode(_demod.Mode);
            UpdateButtons();
            UpdateShiftButtons();

            UpdateSMeterModeButton();
            UpdateSMeter(-127f, -127f);

            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            _timer.Tick += Timer_Tick;
            _timer.Start();

            // Опрос состояния устройства (частота, мода, TX) — как в WinForms.
            // Реже, чем раньше: каждый @STAT — это длинный ответ по USB CDC,
            // который на ВЧ ловится как периодическая помеха на панораме.
            _catPollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            _catPollTimer.Tick += (s, e) =>
            {
                if (_cat?.IsConnected == true) _cat.CmdStat();
            };
            _catPollTimer.Start();

            // Редкий опрос TXSTAT: нужен, чтобы заметить автопуск маршрута
            // PC -> SSB от WSJT-X/JTDX и один раз показать предупреждение.
            // 1.5 с — компромисс: AMP/PEAK обновляются, но USB CDC не сыпет
            // длинными ответами каждые 0.5 с.
            _txStatPollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            _txStatPollTimer.Tick += (s, e) =>
            {
                if (_cat?.IsConnected == true && _deviceIdentified)
                    _cat.SendCommand("@GET TXSTAT");
            };
            _txStatPollTimer.Start();

            // TCI-сервер: лог/скиммер берёт частоту и моду с SDR по TCP.
            InitTciSettings();
            _tciStateTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _tciStateTimer.Tick += (s, e) => PushTciState();
            _tciStateTimer.Start();

            Log("Готово. Выберите устройство захвата и нажмите «Старт».");

            // Автостарт захвата: только если запомненный источник реально
            // существует. Иначе не запускаем захват на случайном fallback-
            // устройстве, которое выбрал LoadDevices().
            bool savedSourceAvailable;
            if (_wavSelected)
            {
                savedSourceAvailable = !string.IsNullOrEmpty(_wavPath) && File.Exists(_wavPath);
            }
            else
            {
                savedSourceAvailable = string.IsNullOrEmpty(_savedCaptureId) ||
                                       _devices.Any(d => d.ID == _savedCaptureId);
            }

            if (_autoStart && !_tciClientMode)
            {
                if (savedSourceAvailable)
                {
                    Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(StartCapture));
                }
                else
                {
                    Log("Запомненный источник захвата не найден — автозапуск пропущен.");
                }
            }
        }

        private void LoadDevices(string? preferId = null)
        {
            _deviceInit = true;

            try
            {
                if (_mmEnum == null) _mmEnum = new MMDeviceEnumerator();

                // Запоминаем текущий выбор (0 — WAV)
                bool prevWav = CmbDevice.SelectedIndex == 0;
                string? prevId = null;
                int idx = CmbDevice.SelectedIndex;
                if (idx >= 1 && idx - 1 < _devices.Count)
                    prevId = _devices[idx - 1].ID;

                _devices = _mmEnum.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).ToList();

                var items = new List<string> { WavEntry };
                items.AddRange(_devices.Select((d, i) => $"{i + 1}: {d.FriendlyName}"));
                CmbDevice.ItemsSource = items;

                int sel = -1;

                if (prevId != null)
                    sel = _devices.FindIndex(d => d.ID == prevId);

                if (sel < 0 && !string.IsNullOrEmpty(preferId))
                    sel = _devices.FindIndex(d => d.ID == preferId);

                if (sel < 0)
                    sel = _devices.FindIndex(d =>
                        d.FriendlyName.Contains("SDR", StringComparison.OrdinalIgnoreCase) ||
                        d.FriendlyName.Contains("USB Audio", StringComparison.OrdinalIgnoreCase) ||
                        d.FriendlyName.Contains("UAC", StringComparison.OrdinalIgnoreCase));

                bool wantWav = prevWav || (idx < 0 && _wavSelected);

                if (wantWav) CmbDevice.SelectedIndex = 0;
                else if (_devices.Count > 0) CmbDevice.SelectedIndex = (sel >= 0 ? sel : 0) + 1;
                else CmbDevice.SelectedIndex = 0;

                if (_devices.Count == 0) Log("Не найдено ни одного устройства захвата.");

                // Галка «Зациклить» зависит от выбранного источника
                UpdateWavLoopVisibility();
            }
            catch (Exception ex)
            {
                Log("audio: " + ex.Message);
            }
            finally
            {
                _deviceInit = false;
            }
        }

        private void CmbOutput_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // Перезаполнение списка устройств (открытие выпадающего списка)
            // не должно перезапускать вывод само по себе.
            if (_outputListUpdating) return;

            if (_tciClientMode)
            {
                // В режиме TCI-клиента смена устройства вывода сразу перезапускает звук
                int rate = Volatile.Read(ref _tciIqRate);
                if (rate > 0) StartAudioOutput(rate);
                return;
            }

            // Обычный режим: если захват уже идёт, сразу переключаем вывод
            // на выбранное устройство, не дожидаясь остановки/старта потока.
            var src = _source;
            if (src != null && src.IsRunning)
            {
                int rate = (int)Math.Round(src.SampleRate);
                if (rate > 0) StartAudioOutput(rate);
            }
        }

        private void LoadOutputDevices(string? preferId = null)
        {
            try
            {
                if (_mmEnum == null) _mmEnum = new MMDeviceEnumerator();

                string? prevId = null;
                if (CmbOutput.SelectedIndex >= 0 && CmbOutput.SelectedIndex < _renderDevices.Count)
                    prevId = _renderDevices[CmbOutput.SelectedIndex].ID;

                _outputListUpdating = true;
                try
                {
                    _renderDevices = _mmEnum.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).ToList();
                    CmbOutput.ItemsSource = _renderDevices
                        .Select((d, i) => $"{i + 1}: {d.FriendlyName}")
                        .ToList();

                    int sel = -1;

                    if (prevId != null)
                        sel = _renderDevices.FindIndex(d => d.ID == prevId);

                    if (sel < 0 && !string.IsNullOrEmpty(preferId))
                        sel = _renderDevices.FindIndex(d => d.ID == preferId);

                    if (sel < 0)
                    {
                        try
                        {
                            var def = _mmEnum.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                            sel = _renderDevices.FindIndex(d => d.ID == def.ID);
                        }
                        catch { }
                    }

                    if (_renderDevices.Count > 0) CmbOutput.SelectedIndex = sel >= 0 ? sel : 0;
                    else Log("Не найдено ни одного устройства вывода звука.");
                }
                finally
                {
                    _outputListUpdating = false;
                }
            }
            catch (Exception ex)
            {
                Log("audio out: " + ex.Message);
            }
        }

        // Списки обновляются при раскрытии
        private void CmbDevice_DropDownOpened(object? sender, EventArgs e)
        {
            LoadDevices();
        }

        private void CmbOutput_DropDownOpened(object? sender, EventArgs e)
        {
            LoadOutputDevices();
        }

        private void CmbPort_DropDownOpened(object? sender, EventArgs e)
        {
            string? cur = CmbPort.SelectedItem as string;

            var ports = SerialPort.GetPortNames().OrderBy(p => p).ToList();
            CmbPort.ItemsSource = ports;

            if (cur != null && ports.Contains(cur)) CmbPort.SelectedItem = cur;
            else if (ports.Count > 0) CmbPort.SelectedIndex = 0;
        }

        private void LoadPorts()
        {
            var ports = SerialPort.GetPortNames().OrderBy(p => p).ToList();
            CmbPort.ItemsSource = ports;
            if (ports.Count > 0) CmbPort.SelectedIndex = 0;
        }

        // ==================================================================
        // Аудио
        // ==================================================================
        private void BtnStartStop_Click(object sender, RoutedEventArgs e)
        {
            if (_tciClientMode) return;
            if (_source != null && _source.IsRunning)
            {
                StopSource();
                return;
            }

            StartCapture();
        }

        private void StartCapture()
        {
            if (CmbDevice.SelectedIndex < 0)
            {
                Log("Устройство захвата не выбрано.");
                return;
            }

            // WAV: файл выбираем ДО остановки текущего источника,
            // чтобы отмена диалога не прерывала захват.
            if (CmbDevice.SelectedIndex == 0 && !PickWavFile())
            {
                UpdateButtons();
                return;
            }

            StopSource();

            try
            {
                ISignalSource src;
                string startText;

                if (CmbDevice.SelectedIndex == 0)
                {
                    // WAV/IQ-файл (путь уже выбран выше)
                    var wav = new WavSignalSource(_wavPath) { Loop = _wavLoop };
                    _dcBlocker.SetSampleRate(wav.SampleRate);
                    wav.SamplesAvailable += OnSamples;
                    wav.PositionChanged += p => Dispatcher.BeginInvoke(() => UpdateWavProgress(p));
                    wav.PlaybackCompleted += () => Dispatcher.BeginInvoke(() =>
                    {
                        if (ReferenceEquals(_source, wav)) StopSource();
                    });
                    wav.CaptureError += msg => Dispatcher.BeginInvoke(() =>
                    {
                        Log("wav: " + msg);
                        if (ReferenceEquals(_source, wav)) StopSource();
                    });
                    wav.Start();

                    _wavSource = wav;
                    src = wav;
                    startText = $"WAV: {Path.GetFileName(_wavPath)}, {wav.SampleRate:0} Гц";
                }
                else
                {
                    var dev = _devices[CmbDevice.SelectedIndex - 1];
                    var wasapi = new WasapiSignalSource(dev);
                    _dcBlocker.SetSampleRate(wasapi.SampleRate);
                    wasapi.SamplesAvailable += OnSamples;
                    wasapi.CaptureError += msg => Dispatcher.BeginInvoke(() =>
                    {
                        Log("audio: " + msg);
                        if (ReferenceEquals(_source, wasapi)) StopSource();
                    });
                    wasapi.Start();

                    src = wasapi;
                    startText = $"Старт: {dev.FriendlyName}, {wasapi.SampleRate:0} Гц";
                }

                _source = src;
                Interlocked.Exchange(ref _lastSamplesTicks, DateTime.UtcNow.Ticks);

                if (_lpfEnabled) RecalcDigitalLpf(src.SampleRate);
                Scope.Clear();
                ClearAudioAnalysis();

                lock (_sync)
                {
                    Array.Clear(_iBuf);
                    Array.Clear(_qBuf);
                    _writePos = 0;
                }
                Waterfall.Clear();

                _demod.Reset();
                _demod.SetSampleRate(src.SampleRate);
                StartAudioOutput((int)src.SampleRate);

                SetWavUi(_wavSource != null);
                Log(startText);
            }
            catch (Exception ex)
            {
                Log("Старт не удался: " + ex.Message);
                _wavSource = null;
                SetWavUi(false);
            }

            UpdateButtons();
        }

        // Выбор WAV/IQ-файла
        private bool PickWavFile()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = Loc.Instance.Text("WavTitle"),
                Filter = "WAV (*.wav)|*.wav|All files (*.*)|*.*",
                CheckFileExists = true
            };

            try
            {
                if (File.Exists(_wavPath)) dlg.FileName = _wavPath;
                if (dlg.ShowDialog(this) != true) return false;
            }
            catch (Exception ex)
            {
                Log("wav: " + ex.Message);
                return false;
            }

            _wavPath = dlg.FileName;
            IniFile.Set("Audio", "WavFile", _wavPath);
            return true;
        }

        private void CmbDevice_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_deviceInit) return;

            // Галка «Зациклить» видна, как только выбран источник WAV
            UpdateWavLoopVisibility();

            // WAV_IQ_FILE: при выборе источника останавливаем захват
            // и отключаем CAT — дальше работаем только с файлом.
            if (CmbDevice.SelectedIndex == 0)
            {
                StopSource();
                if (_cat?.IsConnected == true) _cat.Disconnect();
                return;
            }

            // Смена аудиоустройства на лету: если захват уже идет —
            // автоматически перезапускаем его на вновь выбранном устройстве.
            if (_source != null && _source.IsRunning)
                Dispatcher.BeginInvoke(new Action(StartCapture));
        }

        private void ChkLoopWav_Changed(object sender, RoutedEventArgs e)
        {
            if (_wavInit) return;

            _wavLoop = ChkLoopWav.IsChecked == true;
            if (_wavSource != null) _wavSource.Loop = _wavLoop;

            IniFile.Set("Audio", "WavLoop", _wavLoop ? 1 : 0);
        }

        private void UpdateWavProgress(double percent)
        {
            if (PrgWav == null) return;

            double p = Math.Clamp(percent, 0.0, 1.0);
            PrgWav.Value = p;

            if (LblWavInfo == null) return;

            string name = Path.GetFileName(_wavPath);
            double total = _wavSource?.TotalDurationSeconds ?? 0.0;
            double left = Math.Max(0.0, total * (1.0 - p));

            LblWavInfo.Text = $"{name}  ·  {Loc.Instance.Text("WavRemaining")} {FormatWavTime(left)}";
        }

        // mm:ss (или h:mm:ss для длинных файлов)
        private static string FormatWavTime(double seconds)
        {
            if (seconds < 0 || double.IsNaN(seconds) || double.IsInfinity(seconds)) seconds = 0;

            var t = TimeSpan.FromSeconds(seconds);
            return t.TotalHours >= 1
                ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}"
                : $"{t.Minutes:00}:{t.Seconds:00}";
        }

        private void SetWavUi(bool active)
        {
            if (PrgWav != null)
            {
                PrgWav.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                if (!active) PrgWav.Value = 0;
            }

            if (LblWavInfo != null)
            {
                LblWavInfo.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                if (active)
                {
                    string name = Path.GetFileName(_wavPath);
                    double total = _wavSource?.TotalDurationSeconds ?? 0.0;
                    LblWavInfo.Text = $"{name}  ·  {Loc.Instance.Text("WavRemaining")} {FormatWavTime(total)}";
                }
                else
                {
                    LblWavInfo.Text = "";
                }
            }

            // Видимость галки «Зациклить» определяется выбранным источником
            // (UpdateWavLoopVisibility), а не фактом воспроизведения.
        }

        // Галка «Зациклить воспроизведение» — видна сразу, как только в списке
        // выбран источник WAV, независимо от того, идет воспроизведение или нет.
        private void UpdateWavLoopVisibility()
        {
            if (ChkLoopWav == null || CmbDevice == null) return;
            ChkLoopWav.Visibility = CmbDevice.SelectedIndex == 0
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        // Открыть системную панель «Звук»
        private void BtnSound_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo("control.exe", "mmsys.cpl")
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                Log("Не удалось открыть панель «Звук»: " + ex.Message);
            }
        }

        private void StopSource()
        {
            // При остановке захвата снимаем PTT
            if (_txState && _cat?.IsConnected == true)
            {
                _cat.CmdPtt(false);
                _txState = false;
            }

            StopAudioOutput();
            _dcBlocker.Reset();
            Waterfall.Pause();

            Scope.Clear();
            ClearAudioAnalysis();

            var src = _source;
            _source = null;
            _wavSource = null;
            SetWavUi(false);

            if (src == null)
            {
                UpdateButtons();
                return;
            }

            try
            {
                src.SamplesAvailable -= OnSamples;
                src.Stop();
                src.Dispose();
            }
            catch { }

            Log("Стоп.");
            UpdateButtons();
        }

        private void StartAudioOutput(int sampleRate)
        {
            StopAudioOutput();

            if (_renderDevices.Count == 0)
            {
                Log("Нет устройства вывода звука.");
                return;
            }

            try
            {
                int idx = CmbOutput.SelectedIndex;
                if (idx < 0 || idx >= _renderDevices.Count) idx = 0;

                var render = _renderDevices[idx];
                var output = new WasapiAudioOutput(render);
                output.Start(sampleRate);
                _audioOut = output;

                Log($"Аудиовыход: {render.FriendlyName}");
            }
            catch (Exception ex)
            {
                _audioOut = null;
                Log("Аудиовыход недоступен: " + ex.Message);
            }
        }

        private void StopAudioOutput()
        {
            var output = _audioOut;
            _audioOut = null;
            if (output == null) return;

            try
            {
                output.Stop();
                output.Dispose();
            }
            catch { }
        }

        // ==================================================================
        // Мостик «микрофон ПК → SDR» (UAC OUT)
        // ==================================================================
        private (bool Enabled, string DeviceId) GetMicBridgeState()
            => (_micBridge != null, _micDeviceId);

        private void SetMicBridge(bool enabled, string? deviceId)
        {
            if (!string.IsNullOrEmpty(deviceId))
            {
                _micDeviceId = deviceId;
                IniFile.Set("Mic", "DeviceId", deviceId);
            }

            if (enabled) StartMicBridge();
            else StopMicBridge();

            // Состояние храним для повторного открытия окна, но при старте
            // приложения оно всё равно принудительно сбрасывается.
            IniFile.Set("Mic", "Enabled", _micBridge != null ? 1 : 0);
            UpdateMicBridgeIcon();
            _txSetupWindow?.RefreshMicBridgeState();
        }

        private void UpdateMicBridgeIcon()
        {
            if (IcoMic == null) return;
            IcoMic.Fill = _micBridge != null ? Brushes.Red : Brushes.Gray;
        }

        private void ToggleMicBridge()
        {
            if (_tciClientMode) return;
            SetMicBridge(_micBridge == null, _micDeviceId);
        }

        private void BtnMicBridge_Click(object sender, RoutedEventArgs e)
        {
            ToggleMicBridge();
        }

        private void StartMicBridge()
        {
            StopMicBridge();

            try
            {
                if (_mmEnum == null) _mmEnum = new MMDeviceEnumerator();

                // Цель мостика — именно SDR (UAC1 OUT), а не выбранный
                // пользователем выход для прослушивания.
                var render = _mmEnum.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)
                    .FirstOrDefault(d => d.FriendlyName.Contains("SDR", StringComparison.OrdinalIgnoreCase));

                if (render == null)
                {
                    Log("Мостик: устройство SDR для вывода не найдено.");
                    return;
                }

                MMDevice? mic = null;
                if (!string.IsNullOrEmpty(_micDeviceId))
                {
                    mic = _mmEnum.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)
                        .FirstOrDefault(d => d.ID == _micDeviceId);
                }

                if (mic == null)
                {
                    try { mic = _mmEnum.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia); }
                    catch { }

                    // Микрофоном не должен оказаться сам SDR (иначе петля).
                    if (mic != null &&
                        mic.FriendlyName.Contains("SDR", StringComparison.OrdinalIgnoreCase))
                        mic = null;
                }

                if (mic == null)
                {
                    mic = _mmEnum.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)
                        .FirstOrDefault(d => !d.FriendlyName.Contains("SDR", StringComparison.OrdinalIgnoreCase));
                }

                if (mic == null)
                {
                    Log("Мостик: микрофон не найден.");
                    return;
                }

                _micBridge = new MicBridge(mic, render);
                _micBridge.SamplesAvailable += OnMicSamples;
                _micBridge.Start();

                _micDeviceId = mic.ID;
                IniFile.Set("Mic", "DeviceId", _micDeviceId);

                Log($"Мостик микрофона: {mic.FriendlyName} → {render.FriendlyName}");
            }
            catch (Exception ex)
            {
                try { _micBridge?.Dispose(); } catch { }
                _micBridge = null;
                Log("Мостик микрофона недоступен: " + ex.Message);
            }
        }

        private void StopMicBridge()
        {
            var bridge = _micBridge;
            _micBridge = null;
            if (bridge == null) return;

            try { bridge.SamplesAvailable -= OnMicSamples; } catch { }
            try { bridge.Dispose(); } catch { }
            Log("Мостик микрофона выключен.");
        }

        /// <summary>
        /// Микрофонный мост: тот же поток, что уходит в SDR, показываем в
        /// блоке АУДИО на TX. Фильтр по BWH применяем тут же (приложение
        /// знает полосу передачи и не грузит МК монитором).
        /// </summary>
        private void OnMicSamples(float[] samples, int count)
        {
            if (!_txState || _micBridge == null || count <= 0) return;

            if (!_txMonActive)
            {
                ResetTxMonitorFilter();
                _txMonActive = true;
            }

            var span = samples.AsSpan(0, count);
            ApplyTxMonitorFilter(span);
            PushAudio(span);
            if (_bottomView == BottomView.Audio) AudioScope.Append(samples, count);
        }

        // Наш SDR подключён и опознан (через CAT); иначе DC убираем в приложении.
        private bool IsOwnSdrConnected =>
            !_tciClientMode && _cat?.IsConnected == true && _deviceIdentified;

        private void OnSamples(float[] i, float[] q)
        {
            int n = Math.Min(i.Length, q.Length);
            if (n <= 0) return;

            Interlocked.Exchange(ref _lastSamplesTicks, DateTime.UtcNow.Ticks);

            // В TX монитор аудио теперь берётся из микрофонного моста
            // (OnMicSamples): МК больше не гоняет монитор в UAC1 IN.
            // Комплексный спектр/водопад/Scope на TX не трогаем.
            if (_txState)
                return;

            _txMonActive = false;

            // Без подключения к нашему SDR (WAV, TCI-клиент, чужой источник)
            // непрерывно убираем постоянную составляющую I/Q медленным DC-блокером
            // (без вычитания среднего по каждому блоку — иначе на границах блоков
            // появляются ступеньки и комбинационные пики около нуля).
            if (!IsOwnSdrConnected)
                _dcBlocker.Process(i.AsSpan(0, n), q.AsSpan(0, n));
            else
                _dcBlocker.Reset();

            // Цифровой КИХ-фильтр по входу (как "Digital FIR LPF" в WinForms)
            if (_lpfEnabled)
            {
                lock (_lpfSync)
                {
                    if (_lpfCoeffs.Length > 0)
                        DSP.ApplyFlatTopLpf(i.AsSpan(0, n), q.AsSpan(0, n),
                                            _lpfCoeffs, _lpfBufI, _lpfBufQ, ref _lpfIndex);
                }
            }

            if (_bottomView == BottomView.Scope) Scope.Append(i, q);

            lock (_sync)
            {
                for (int k = 0; k < n; k++)
                {
                    _iBuf[_writePos] = i[k];
                    _qBuf[_writePos] = q[k];
                    if (++_writePos >= MaxFft) _writePos = 0;
                }
            }

            // В TX устройство отдаёт в UAC1 IN монитор TX-аудио: I = звук, Q = 0.
            // Показываем его в блоке АУДИО (спектр + осциллограмма).
            // (Обработка TX уже сделана выше, до комплексных буферов.)
            // Демодуляция и вывод звука (в потоке захвата).
            // Демодуляция выполняется всегда: аудио-анализ должен работать
            // и при выключенном/замьюченном аудиовыходе.
            Interlocked.Add(ref _samplesDiag, n);

            var output = _audioOut;
            float[] buf = ArrayPool<float>.Shared.Rent(n);
            float[] raw = ArrayPool<float>.Shared.Rent(n);
            try
            {
                if (_sdrAudioDemod)
                {
                    // Устройство уже отдает демодулированный звук — не демодулируем повторно,
                    // но применяем свой нотч/NNR и громкость
                    for (int k = 0; k < n; k++) buf[k] = i[k];
                    _demod.ProcessExternalAudio(buf.AsSpan(0, n), raw.AsSpan(0, n));
                }
                else
                {
                    _demod.Process(i.AsSpan(0, n), q.AsSpan(0, n), buf.AsSpan(0, n), raw.AsSpan(0, n));
                }

                // Сырое аудио: после BaseGain, до AGC/notch/NNR/squelch/volume
                PushAudio(raw.AsSpan(0, n));

                if (output != null && output.IsRunning)
                    output.WriteSamples(buf.AsSpan(0, n), buf.AsSpan(0, n));

                if (_bottomView == BottomView.Audio)
                    AudioScope.Append(raw, n);
            }
            catch
            {
                // не рвем захват из-за ошибки вывода
            }
            finally
            {
                ArrayPool<float>.Shared.Return(buf);
                ArrayPool<float>.Shared.Return(raw);
            }
        }

        // ==================================================================
        // Фильтр монитора TX (только отображение)
        // ==================================================================
        private void ResetTxMonitorFilter()
        {
            Array.Clear(_txMonState);
            _txMonPos = 0;
            _txMonHpX1 = _txMonHpX2 = _txMonHpY1 = _txMonHpY2 = 0f;
        }

        private void EnsureTxMonitorHighPass()
        {
            if (_txMonHpReady) return;

            const double fs = 48000.0;
            const double f0 = 200.0;
            double w0 = 2.0 * Math.PI * f0 / fs;
            double cw = Math.Cos(w0);
            double sw = Math.Sin(w0);
            double alpha = sw / (2.0 * 0.7071067811865476);
            double a0 = 1.0 + alpha;

            _txMonHpB0 = (float)((1.0 + cw) * 0.5 / a0);
            _txMonHpB1 = (float)(-(1.0 + cw) / a0);
            _txMonHpB2 = _txMonHpB0;
            _txMonHpA1 = (float)(-2.0 * cw / a0);
            _txMonHpA2 = (float)((1.0 - alpha) / a0);
            _txMonHpReady = true;
        }

        private void EnsureTxMonitorFilter(int bwHigh)
        {
            // Срез чуть выше BWH: сам сигнал не подрезаем, а шумовую полку
            // выше полосы передачи убираем. 48 кГц — частота монитора UAC.
            int fc = Math.Clamp(bwHigh + 300, 500, 4000);
            if (_txMonCoeffs.Length == TxMonFilterTaps && _txMonFc == fc) return;

            const int N = TxMonFilterTaps;
            var h = new float[N];
            double center = (N - 1) * 0.5;
            double fcn = fc / 48000.0;
            double sum = 0.0;

            for (int n = 0; n < N; n++)
            {
                double k = n - center;
                double v = (k == 0.0) ? 2.0 * fcn
                                      : Math.Sin(2.0 * Math.PI * fcn * k) / (Math.PI * k);
                double w = 0.54 - 0.46 * Math.Cos(2.0 * Math.PI * n / (N - 1)); // Хэмминг
                h[n] = (float)(v * w);
                sum += v * w;
            }

            for (int n = 0; n < N; n++) h[n] = (float)(h[n] / sum);

            _txMonCoeffs = h;
            _txMonFc = fc;
        }

        private void ApplyTxMonitorFilter(Span<float> samples)
        {
            EnsureTxMonitorFilter(_txBwHigh);
            EnsureTxMonitorHighPass();

            float[] coeffs = _txMonCoeffs;
            float[] state = _txMonState;
            int taps = coeffs.Length;
            int pos = _txMonPos;

            float hb0 = _txMonHpB0, hb1 = _txMonHpB1, hb2 = _txMonHpB2;
            float ha1 = _txMonHpA1, ha2 = _txMonHpA2;
            float x1 = _txMonHpX1, x2 = _txMonHpX2;
            float y1 = _txMonHpY1, y2 = _txMonHpY2;

            for (int s = 0; s < samples.Length; s++)
            {
                // ФВЧ 200 Гц, затем КИХ-ФНЧ по BWH.
                float x = samples[s];
                float y = hb0 * x + hb1 * x1 + hb2 * x2 - ha1 * y1 - ha2 * y2;
                x2 = x1; x1 = x;
                y2 = y1; y1 = y;

                state[pos] = y;

                float acc = 0f;
                int idx = pos;
                for (int k = 0; k < taps; k++)
                {
                    acc += state[idx] * coeffs[k];
                    if (--idx < 0) idx = taps - 1;
                }

                samples[s] = acc;
                if (++pos >= taps) pos = 0;
            }

            _txMonHpX1 = x1; _txMonHpX2 = x2;
            _txMonHpY1 = y1; _txMonHpY2 = y2;
            _txMonPos = pos;
        }

        // ==================================================================
        // Аудио-анализ после демодуляции
        // ==================================================================
        private void PushAudio(ReadOnlySpan<float> samples)
        {
            if (samples.Length == 0) return;

            lock (_audioSync)
            {
                for (int i = 0; i < samples.Length; i++)
                {
                    _audioRing[_audioWritePos] = samples[i];
                    _audioWritePos = (_audioWritePos + 1) % AudioRingSize;
                }
            }
        }

        private void ClearAudioAnalysis()
        {
            lock (_audioSync)
            {
                Array.Clear(_audioRing, 0, _audioRing.Length);
                _audioWritePos = 0;
            }

            Array.Fill(_audioHold, -200f);
            AudioScope.Clear();
        }

        private void ResetAudioHold()
        {
            int need = _audioFftSize / 2 + 1;
            if (_audioHold.Length != need)
                _audioHold = new float[need];

            Array.Fill(_audioHold, -200f);
        }

        private void UpdateAudioAnalysis(double fs)
        {
            int fft = _audioFftSize;

            lock (_audioSync)
            {
                int start = _audioWritePos - fft;
                if (start < 0) start += AudioRingSize;

                for (int i = 0; i < fft; i++)
                {
                    _audioFft[i] = _audioRing[(start + i) % AudioRingSize];
                }
            }

            float[] spectrum = DSP.ComputeRealSpectrum(_audioFft.AsSpan(0, fft), fft);

            // Удержание пиков — отдельный график поверх живого спектра.
            // Живой спектр не подменяется, поэтому видны оба графика.
            if (_audioHoldEnabled)
            {
                for (int i = 0; i < _audioHold.Length && i < spectrum.Length; i++)
                {
                    if (spectrum[i] > _audioHold[i]) _audioHold[i] = spectrum[i];
                }
            }

            AudioScope.SampleRate = fs;

            AudioSpectrum.SetFrequencySpan(_audioSpanKhz * 1000.0);
            AudioSpectrum.SetData(spectrum, fs, _audioRef, _audioRange);
            AudioSpectrum.SetHold(_audioHoldEnabled ? _audioHold : null, _audioHoldEnabled);

            var (peak, peakFreq, _) = DSP.AnalyzeRealSpectrum(
                _audioHoldEnabled ? _audioHold : spectrum, fs);
            string src = _txState
                ? (_micBridge != null ? "TX MIC"
                    : (_txUac ? "TX PC" : _txTone ? "TX TONE" : "TX"))
                : "RX";
            string extra = "";
            if (_txState)
            {
                extra = $"  AMP {_txAmp,3}/{_txPeak,3}";
                // Такт TX должен быть 8000; заметное отклонение — причина
                // искажений монитора, показываем его прямо в строке.
                if (_txTick > 0 && Math.Abs(_txTick - 8000) > 200)
                    extra += $"  TICK {_txTick,5}";
            }
            AudioSpectrum.SetInfo($"{src} | Peak {NumText.Format(peak, "F1", 1).PadLeft(6)} dBFS  {NumText.Format(peakFreq, "F0", 0).PadLeft(7)} Hz{extra}");

            UpdateAudioPassband();
            AudioScope.InvalidateVisual();
        }

        private void UpdateAudioPassband()
        {
            if (AudioSpectrum == null) return;

            if (_txState)
            {
                // В TX подсвечиваем реальную полосу передатчика: 200 Гц … BWH.
                AudioSpectrum.CenterSymmetric = false;
                AudioSpectrum.AudioPassbandInteractive = false;
                AudioSpectrum.AudioPassbandMovable = false;
                AudioSpectrum.SetAudioPassband(true, 200.0,
                    Math.Min(Math.Max(200.0, _txBwHigh), 20000.0));
                AudioSpectrum.SetCwPitchLine(false, 0);
                return;
            }

            double bw = Math.Max(50.0, _demod.BandwidthHz);
            double lo = 0.0;
            double hi = Math.Min(bw, 20000.0);

            switch (_demod.Mode)
            {
                case DemodMode.CW:
                {
                    double center = Math.Clamp(_demod.CwPitchHz, 200.0, 1200.0);
                    double width = Math.Clamp(bw, 50.0, 1000.0);
                    lo = Math.Max(0.0, center - width * 0.5);
                    hi = center + width * 0.5;
                    break;
                }

                case DemodMode.AM:
                    // AM: верхняя граница аудио = половина полосы ПЧ (BandwidthHz)
                    lo = 0.0;
                    hi = Math.Clamp(bw * 0.5, 100.0, 20000.0);
                    break;

                case DemodMode.FM:
                    // FM: канал ±Bandwidth/2 (как у AM — полоса симметрична).
                    lo = 0.0;
                    hi = Math.Clamp(bw * 0.5, 100.0, 20000.0);
                    break;

                default:
                    hi = Math.Min(bw, 20000.0);
                    lo = Math.Clamp(_passLowHz, 0.0, Math.Max(0.0, hi - 50.0));
                    break;
            }

            bool isAm = _demod.Mode == DemodMode.AM;
            bool isFm = _demod.Mode == DemodMode.FM;
            bool isSsbCw = _demod.Mode == DemodMode.LSB ||
                           _demod.Mode == DemodMode.USB ||
                           _demod.Mode == DemodMode.CW;

            // Спектр симметричный ± с нулём по центру для AM/FM.
            // Перетаскивание: SSB/CW — края и вся полоса; AM/FM — только края
            // (меняют ширину полосы BandwidthHz).
            AudioSpectrum.CenterSymmetric = isAm || isFm;
            AudioSpectrum.AudioPassbandInteractive = isSsbCw || isAm || isFm;
            AudioSpectrum.AudioPassbandMovable = isSsbCw;
            AudioSpectrum.SetAudioPassband(true, lo, hi);
            AudioSpectrum.SetCwPitchLine(_demod.Mode == DemodMode.CW, _demod.CwPitchHz);
        }

        private static double AudioTimePerDivMs(double slider)
        {
            // 0.1 мс/дел … 1 с/дел (10 делений = до 10 с)
            return 0.1 * Math.Pow(10000.0, Math.Clamp(slider, 0, 100) / 100.0);
        }

        private static double AudioSensitivity(double slider)
        {
            return 0.1 * Math.Pow(1000.0, Math.Clamp(slider, 0, 100) / 100.0);
        }

        private void ApplyAudioSettings()
        {
            _audioInit = true;
            try
            {
                SldAudioSpan.Value = _audioSpanKhz;
                if (CmbAudioFft != null)
                {
                    if (CmbAudioFft.Items.Count == 0)
                        CmbAudioFft.ItemsSource = new[] { 512, 1024, 2048, 4096, 8192, 16384 };
                    CmbAudioFft.SelectedItem = _audioFftSize;
                }
                SldAudioRef.Value = _audioRef;
                SldAudioRange.Value = _audioRange;
                ChkAudioFill.IsChecked = _audioFill;
                ChkAudioHold.IsChecked = _audioHoldEnabled;
                ChkAudioScopeAuto.IsChecked = _audioScopeAuto;
                SldAudioScopeTime.Value = _audioScopeTime;
                SldAudioScopeSens.Value = _audioScopeSens;
                SldAudioSmooth.Value = _audioSmooth;
                AudioSpectrum.Smoothing = _audioSmooth / 100f;
                SldWfHistory.Value = (_wfHistorySec - 5.0) / 0.55;

                AudioSpectrum.FillEnabled = _audioFill;
                AudioSpectrum.SetFrequencySpan(_audioSpanKhz * 1000.0);
                AudioScope.AutoScale = _audioScopeAuto;
                AudioScope.TimePerDivMs = AudioTimePerDivMs(_audioScopeTime);
                AudioScope.Sensitivity = AudioSensitivity(_audioScopeSens);
                SldAudioScopeSens.IsEnabled = !_audioScopeAuto;
                Waterfall.HistorySeconds = _wfHistorySec;
                if (_audioHoldEnabled) ResetAudioHold();
                AudioSpectrum.SetHold(_audioHoldEnabled ? _audioHold : null, _audioHoldEnabled);
            }
            finally
            {
                _audioInit = false;
            }

            UpdateAudioLabels();
        }

        private void UpdateAudioLabels()
        {
            if (LblAudioSpan == null || LblAudioRef == null || LblAudioRange == null ||
                LblAudioSmooth == null || LblAudioScopeTime == null || LblAudioScopeSens == null)
                return;

            LblAudioSpan.Text = $"{Loc.Instance.Text("AudioSpan")}: {NumText.Format(_audioSpanKhz, "F1", 1)} kHz";
            LblAudioRef.Text = $"{Loc.Instance.Text("Level")}: {NumText.Format(_audioRef, "F0", 0)} dB";
            LblAudioRange.Text = $"{Loc.Instance.Text("Range")}: {NumText.Format(_audioRange, "F0", 0)} dB";
            LblAudioSmooth.Text = $"{Loc.Instance.Text("SpecSmooth")}: {_audioSmooth}%";

            double t = AudioTimePerDivMs(_audioScopeTime);
            string time = t < 1.0
                ? $"{t * 1000.0:F0} µs/div"
                : t < 1000.0
                    ? $"{t:F2} ms/div"
                    : $"{t / 1000.0:F2} s/div";
            LblAudioScopeTime.Text = $"{Loc.Instance.Text("ScopeTime")}: {time}";

            double s = AudioSensitivity(_audioScopeSens);
            LblAudioScopeSens.Text = $"{Loc.Instance.Text("ScopeSens")}: x{s:F1}";

            if (LblWfHistory != null)
                LblWfHistory.Text = $"{Loc.Instance.Text("WfHistory")}: {_wfHistorySec:F0} {Loc.Instance.Text("Sec")}";
        }

        private void SldWfHistory_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_audioInit) return;

            // 0…100 → 5…60 с истории
            _wfHistorySec = Math.Clamp(5.0 + e.NewValue * 0.55, 5.0, 60.0);
            Waterfall.HistorySeconds = _wfHistorySec;
            IniFile.Set("Display", "WfHistorySec", _wfHistorySec);
            UpdateAudioLabels();
        }

        private void SldAudioSpan_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_audioInit) return;

            // При перетаскивании бегунка — шаг 1 кГц.
            if (_audioSpanDragging)
            {
                double snapped = Math.Clamp(Math.Round(e.NewValue),
                                            SldAudioSpan.Minimum, SldAudioSpan.Maximum);
                if (Math.Abs(snapped - e.NewValue) > 0.001)
                {
                    SldAudioSpan.Value = snapped;
                    return;
                }
            }

            _audioSpanKhz = Math.Clamp(e.NewValue, 1.0, 20.0);
            _audioSpanByMode[(int)_demod.Mode] = _audioSpanKhz;
            AudioSpectrum.SetFrequencySpan(_audioSpanKhz * 1000.0);
            UpdateAudioLabels();
            IniFile.Set("UI", "AudioSpanKHz", _audioSpanKhz);
            IniFile.Set("UI", "AudioSpanKHz_" + _demod.Mode, _audioSpanKhz);
        }

        private void CmbAudioFft_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_audioInit || CmbAudioFft.SelectedItem is not int size) return;

            if (size is not (512 or 1024 or 2048 or 4096 or 8192 or 16384)) return;
            if (size == _audioFftSize) return;

            _audioFftSize = size;
            ResetAudioHold();
            IniFile.Set("UI", "AudioFft", size);
        }

        private void SldAudioRef_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_audioInit) return;
            if (SnapWhileDragging(SldAudioRef, _audioRefDragging, e.NewValue, 10.0)) return;
            _audioRef = (float)e.NewValue;
            _audioRefByMode[(int)_demod.Mode] = _audioRef;
            UpdateAudioLabels();
            IniFile.Set("UI", "AudioRef", _audioRef);
            IniFile.Set("UI", "AudioRef_" + _demod.Mode, _audioRef);
        }

        private void SldAudioRange_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_audioInit) return;
            if (SnapWhileDragging(SldAudioRange, _audioRangeDragging, e.NewValue, 10.0)) return;
            _audioRange = (float)e.NewValue;
            _audioRangeByMode[(int)_demod.Mode] = _audioRange;
            UpdateAudioLabels();
            IniFile.Set("UI", "AudioRange", _audioRange);
            IniFile.Set("UI", "AudioRange_" + _demod.Mode, _audioRange);
        }

        private void ApplyAudioLevelsForMode()
        {
            int mi = (int)_demod.Mode;
            if (mi < 0 || mi >= _audioRefByMode.Length) return;

            _audioRef = _audioRefByMode[mi];
            _audioRange = _audioRangeByMode[mi];
            _audioSpanKhz = _audioSpanByMode[mi];

            bool old = _audioInit;
            _audioInit = true;
            try
            {
                if (SldAudioRef != null) SldAudioRef.Value = _audioRef;
                if (SldAudioRange != null) SldAudioRange.Value = _audioRange;
                if (SldAudioSpan != null) SldAudioSpan.Value = _audioSpanKhz;
            }
            finally
            {
                _audioInit = old;
            }
            if (AudioSpectrum != null)
                AudioSpectrum.SetFrequencySpan(_audioSpanKhz * 1000.0);
            UpdateAudioLabels();
        }

        private void SldAudioSmooth_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_audioInit) return;

            if (_audioSmoothDragging)
            {
                double snapped = Math.Clamp(Math.Round(e.NewValue / 10.0) * 10.0,
                                            SldAudioSmooth.Minimum, SldAudioSmooth.Maximum);
                if (Math.Abs(snapped - e.NewValue) > 0.001)
                {
                    SldAudioSmooth.Value = snapped;
                    return;
                }
            }

            _audioSmooth = (int)Math.Round(e.NewValue);
            if (AudioSpectrum != null) AudioSpectrum.Smoothing = _audioSmooth / 100f;
            UpdateAudioLabels();
            IniFile.Set("UI", "AudioSmooth", _audioSmooth);
        }

        private void ChkAudioFill_Changed(object sender, RoutedEventArgs e)
        {
            if (_audioInit) return;
            _audioFill = ChkAudioFill.IsChecked == true;
            AudioSpectrum.FillEnabled = _audioFill;
            IniFile.Set("UI", "AudioFill", _audioFill ? 1 : 0);
        }

        private void ChkAudioHold_Changed(object sender, RoutedEventArgs e)
        {
            if (_audioInit) return;
            _audioHoldEnabled = ChkAudioHold.IsChecked == true;
            if (_audioHoldEnabled) ResetAudioHold();
            AudioSpectrum.SetHold(_audioHoldEnabled ? _audioHold : null, _audioHoldEnabled);
            IniFile.Set("UI", "AudioHold", _audioHoldEnabled ? 1 : 0);
        }

        private void ChkAudioScopeAuto_Changed(object sender, RoutedEventArgs e)
        {
            if (_audioInit) return;
            _audioScopeAuto = ChkAudioScopeAuto.IsChecked == true;
            AudioScope.AutoScale = _audioScopeAuto;
            SldAudioScopeSens.IsEnabled = !_audioScopeAuto;
            IniFile.Set("UI", "AudioScopeAuto", _audioScopeAuto ? 1 : 0);
        }

        private void SldAudioScopeTime_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_audioInit) return;

            if (_audioScopeTimeDragging)
            {
                double snapped = Math.Clamp(Math.Round(e.NewValue), SldAudioScopeTime.Minimum, SldAudioScopeTime.Maximum);
                if (Math.Abs(snapped - e.NewValue) > 0.001)
                {
                    SldAudioScopeTime.Value = snapped;
                    return;
                }
            }

            _audioScopeTime = e.NewValue;
            AudioScope.TimePerDivMs = AudioTimePerDivMs(_audioScopeTime);
            UpdateAudioLabels();
            IniFile.Set("UI", "AudioScopeTime", _audioScopeTime);
        }

        private void SldAudioScopeSens_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_audioInit) return;

            if (_audioScopeSensDragging)
            {
                double snapped = Math.Clamp(Math.Round(e.NewValue),
                                            SldAudioScopeSens.Minimum, SldAudioScopeSens.Maximum);
                if (Math.Abs(snapped - e.NewValue) > 0.001)
                {
                    SldAudioScopeSens.Value = snapped;
                    return;
                }
            }

            _audioScopeSens = e.NewValue;
            AudioScope.Sensitivity = AudioSensitivity(_audioScopeSens);
            UpdateAudioLabels();
            IniFile.Set("UI", "AudioScopeSens", _audioScopeSens);
        }

        // ==================================================================
        // FFT и отрисовка
        // ==================================================================
        private void Timer_Tick(object? sender, EventArgs e)
        {
            UpdateWaterfallTitle();

            if (_bottomView == BottomView.Scope) Scope.InvalidateVisual();

            bool tci = _tciClientMode;
            var src = _source;

            if (src == null && !tci) return;

            if (src != null && !src.IsRunning)
            {
                // Источник остановился сам (ошибка/пропажа устройства),
                // но объект ещё не убран — доводим остановку до конца.
                StopSource();
                return;
            }

            // В TX комплексный спектр/водопад не обновляем: UAC1 IN несёт
            // монитор TX-аудио, а не I/Q. Блок АУДИО обновляем отдельно.
            if (_txState)
            {
                if (_bottomView == BottomView.Audio)
                    UpdateAudioAnalysis(tci ? SpectrumRate : (src?.SampleRate ?? 48000));
                return;
            }

            // Источник мог исчезнуть без события ошибки (USB-аудио выдернули,
            // драйвер замолчал). Не крутим водопад по старым данным — гасим
            // захват, если новых отсчётов нет дольше 1,5 с.
            // В режиме TCI-клиента источник — IQ-поток; StopSource не вызываем,
            // просто ждём новые данные.
            long lastTicks = Interlocked.Read(ref _lastSamplesTicks);
            bool stale = lastTicks != 0 &&
                DateTime.UtcNow.Ticks - lastTicks > TimeSpan.FromMilliseconds(1500).Ticks;

            if (tci)
            {
                if (lastTicks == 0 || stale) return;
            }
            else if (stale)
            {
                Log("Источник захвата пропал — захват остановлен.");
                StopSource();
                return;
            }

            int fft = _fftSize;
            var i = new float[fft];
            var q = new float[fft];

            lock (_sync)
            {
                int start = _writePos - fft;
                if (start < 0) start += MaxFft;

                for (int k = 0; k < fft; k++)
                {
                    int idx = start + k;
                    if (idx >= MaxFft) idx -= MaxFft;
                    i[k] = _iBuf[idx];
                    q[k] = _qBuf[idx];
                }
            }

            try
            {
                float[] complex = DSP.ComputeComplexSpectrum(i, q, fft);
                float[] iSpec = DSP.ComputeRealSpectrum(i, fft);
                float[] qSpec = DSP.ComputeRealSpectrum(q, fft);

                // Demod: USB-аудио уже звук — главный спектр и водопад по нему
                float[] full = _sdrAudioDemod ? iSpec : complex;

                // Пик спектра — для диагностики
                float peak = float.MinValue;
                for (int k = 0; k < full.Length; k++)
                    if (full[k] > peak) peak = full[k];

                double fs = tci ? SpectrumRate : (src?.SampleRate ?? 48000);

                if (_bottomView == BottomView.Audio)
                    UpdateAudioAnalysis(fs);

                Waterfall.SampleRate = fs;
                Scope.SampleRate = fs;

                if (Math.Abs(_scopeTimeFs - fs) > 0.5)
                {
                    _scopeTimeFs = fs;
                    UpdateScopeTimebase();
                }

                Spectrum.SetData(full, fs, _specRef, _specRange);
                SpectrumI.SetData(iSpec, fs, _iqRef, _iqRange);
                SpectrumQ.SetData(qSpec, fs, _iqRef, _iqRange);

                float smLevel = -127f;
                float smPeak = -127f;

                if (_sdrAudioDemod)
                {
                    var (aPeak, aFreq, _) = DSP.AnalyzeRealSpectrum(iSpec, fs);
                    smLevel = aPeak;
                    smPeak = aPeak;
                    string aPeakText = NumText.Format(aPeak, "F1", 1).PadLeft(6);
                    string aFreqText = NumText.Format(aFreq, "F0", 0).PadLeft(7);
                    Spectrum.SetInfo($"USB audio | Peak {aPeakText} dB | {aFreqText} Hz");
                    SpectrumI.SetInfo($"Audio Peak {aPeakText} dB  {aFreqText} Hz");
                    SpectrumQ.SetInfo($"Audio Peak {aPeakText} dB  {aFreqText} Hz");
                }
                else
                {
                    // Метки в углах графиков (как в WinForms)
                    var (iPeak, iFreq, iSnr) = DSP.AnalyzeRealSpectrum(iSpec, fs);
                    var (qPeak, qFreq, qSnr) = DSP.AnalyzeRealSpectrum(qSpec, fs);

                    float peakInBand = PeakInDemodBand(full, fs, out _, out _);
                    smPeak = peakInBand;
                    smLevel = _smModeRms ? RmsInDemodBand(full, fs) : peakInBand;

                    string bwText = NumText.Format(_demod.BandwidthHz, "0", 0).PadLeft(5);
                    string centerText = NumText.Format(_demod.CenterHz, "+0;-0;0", 0).PadLeft(6);
                    Spectrum.SetInfo(
                        $"Mode: {_demod.Mode,-3} | BW: {bwText} Hz | Freq: {centerText} Hz\n" +
                        $"Peak in BW: {NumText.Format(peakInBand, "F1", 1).PadLeft(6)} dB | {ConvertToSMeter(peakInBand).PadRight(6)}");

                    SpectrumI.SetInfo($"I  Peak {NumText.Format(iPeak, "F1", 1).PadLeft(6)} dB  {NumText.Format(iFreq, "F0", 0).PadLeft(7)} Hz  SNR {NumText.Format(iSnr, "F1", 1).PadLeft(5)} dB");
                    SpectrumQ.SetInfo($"Q  Peak {NumText.Format(qPeak, "F1", 1).PadLeft(6)} dB  {NumText.Format(qFreq, "F0", 0).PadLeft(7)} Hz  SNR {NumText.Format(qSnr, "F1", 1).PadLeft(5)} dB");
                }

                UpdateSMeter(smLevel, smPeak);
                UpdateAutoNotch(full, fs, _sdrAudioDemod);

                // На передаче водопад замирает: не подмешиваем спектр своего
                // сигнала и не крутим историю, пока идёт TX.
                if (!_txState && (DateTime.Now - _lastWaterfall).TotalMilliseconds >= 40)
                {
                    _lastWaterfall = DateTime.Now;
                    Waterfall.AddSpectrum(full, _wfRef - _wfRange, _wfRef);
                }

                // Диагностика: первые несколько отчетов
                if ((DateTime.Now - _lastDiag).TotalSeconds >= 2)
                {
                    _lastDiag = DateTime.Now;
                    long got = Interlocked.Exchange(ref _samplesDiag, 0);

                    if (got == 0 && _diagCount < 3)
                    {
                        _diagCount++;
                        Log("нет данных от устройства захвата — проверьте выбранное устройство");
                    }
                    else if (got > 0 && _diagCount < 3)
                    {
                        _diagCount++;
                        Log($"данные: {got} отсч./2с, пик {NumText.Format(peak, "0.0", 1)} дБ, fs {NumText.Format(fs, "0", 0)}");
                    }
                }
            }
            catch (Exception ex)
            {
                Log("dsp: " + ex.Message);
                StopSource();
            }
        }

        private void CmbFft_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CmbFft.SelectedItem is int size) _fftSize = size;
        }

        private void SldWfRef_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (SnapWhileDragging(SldWfRef, _wfRefDragging, e.NewValue, 10.0)) return;
            _wfRef = (float)e.NewValue;
            UpdateDisplayLabels();
        }

        private void SldWfRange_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (SnapWhileDragging(SldWfRange, _wfRangeDragging, e.NewValue, 10.0)) return;
            _wfRange = (float)e.NewValue;
            UpdateDisplayLabels();
        }

        private void SldSpecRef_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (SnapWhileDragging(SldSpecRef, _specRefDragging, e.NewValue, 10.0)) return;
            _specRef = (float)e.NewValue;
            UpdateDisplayLabels();
        }

        private void SldSpecRange_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (SnapWhileDragging(SldSpecRange, _specRangeDragging, e.NewValue, 10.0)) return;
            _specRange = (float)e.NewValue;
            UpdateDisplayLabels();
        }

        private void SldSpecSmooth_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_specSmoothDragging)
            {
                double snapped = Math.Clamp(Math.Round(e.NewValue / 10.0) * 10.0,
                                            SldSpecSmooth.Minimum, SldSpecSmooth.Maximum);
                if (Math.Abs(snapped - e.NewValue) > 0.001)
                {
                    SldSpecSmooth.Value = snapped;
                    return;
                }
            }

            _specSmooth = (int)Math.Round(e.NewValue);
            if (Spectrum != null) Spectrum.Smoothing = _specSmooth / 100f;
            UpdateDisplayLabels();
        }

        private void SldIqRef_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (SnapWhileDragging(SldIqRef, _iqRefDragging, e.NewValue, 10.0)) return;
            _iqRef = (float)e.NewValue;
            UpdateDisplayLabels();
        }

        private void SldIqRange_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (SnapWhileDragging(SldIqRange, _iqRangeDragging, e.NewValue, 10.0)) return;
            _iqRange = (float)e.NewValue;
            UpdateDisplayLabels();
        }

        // Шаг при перетаскивании бегунка (например, ±10 дБ для уровней/диапазонов).
        private static bool SnapWhileDragging(Slider slider, bool dragging, double value, double step)
        {
            if (!dragging) return false;
            double snapped = Math.Clamp(Math.Round(value / step) * step, slider.Minimum, slider.Maximum);
            if (Math.Abs(snapped - value) > 0.001)
            {
                slider.Value = snapped;
                return true;
            }
            return false;
        }

        private void UpdateDisplayLabels()
        {
            // Контролы создаются по мере разбора XAML — проверяем все
            if (LblWfRef == null || LblWfRange == null ||
                LblSpecRef == null || LblSpecRange == null ||
                LblIqRef == null || LblIqRange == null)
                return;

            string level = Loc.Instance.Text("Level");
            string range = Loc.Instance.Text("Range");
            string db = Loc.Instance.Text("Db");

            LblWfRef.Text = $"{level}: {NumText.Format(_wfRef, "0", 0)} {db}";
            LblWfRange.Text = $"{range}: {NumText.Format(_wfRange, "0", 0)} {db}";

            LblSpecRef.Text = $"{level}: {NumText.Format(_specRef, "0", 0)} {db}";
            LblSpecRange.Text = $"{range}: {NumText.Format(_specRange, "0", 0)} {db}";
            LblSpecSmooth.Text = $"{Loc.Instance.Text("SpecSmooth")}: {_specSmooth}%";

            LblIqRef.Text = $"{level}: {NumText.Format(_iqRef, "0", 0)} {db}";
            LblIqRange.Text = $"{range}: {NumText.Format(_iqRange, "0", 0)} {db}";
        }

        // ==================================================================
        // Локализация и состояние кнопок
        // ==================================================================
        private void CmbLang_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CmbLang.SelectedItem is not string lang) return;
            if (Loc.Instance.Language == lang) return;

            Loc.Instance.Language = lang;
            UpdateAllTexts();
        }

        // ==================================================================
        // Скины интерфейса
        // ==================================================================
        private sealed record SkinItem(string Id, string Name)
        {
            public override string ToString() => Name;
        }

        private bool _skinInit = true;

        private void InitSkins()
        {
            _skinInit = true;

            try
            {
                string current = Skins.CurrentId;

                // порядок важен: пути отображения задаются до ItemsSource
                CmbSkin.DisplayMemberPath = nameof(SkinItem.Name);
                CmbSkin.SelectedValuePath = nameof(SkinItem.Id);

                CmbSkin.ItemsSource = Skins.All
                    .Select(s => new SkinItem(s.Id, Loc.Instance.Text(s.NameKey)))
                    .ToList();

                CmbSkin.SelectedValue = current;
            }
            finally
            {
                _skinInit = false;
            }
        }

        private void CmbSkin_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_skinInit) return;
            if (CmbSkin.SelectedValue is not string id) return;

            Skins.Apply(id);
            IniFile.Set("UI", "Skin", id);

            // У каждого скина свои цвета и фоны графиков
            LoadGraphColors();
            ApplySpectrumColors();
            BuildGraphMenus();

            // Локально выставленные кисти (кнопки мод) перекрашиваем под новую тему
            HighlightMode(_demod.Mode);
        }

        // Слева «ВОДОПАД», справа на той же строке «ВРЕМЯ: UTC/локальное».
        // Если часовой пояс нулевой — показываем только UTC.
        private void UpdateWaterfallTitle()
        {
            if (LblWaterfallTitle != null)
            {
                string title = Loc.Instance.Text("Waterfall");
                if (LblWaterfallTitle.Text != title)
                    LblWaterfallTitle.Text = title;
            }

            if (LblWaterfallTime == null) return;

            DateTime utc = DateTime.UtcNow;
            DateTime local = DateTime.Now;

            string time = DateTimeOffset.Now.Offset == TimeSpan.Zero
                ? $"{Loc.Instance.Text("TimeLabel")}: {utc:HH:mm:ss} UTC"
                : $"{Loc.Instance.Text("TimeLabel")}: {utc:HH:mm:ss} UTC / {local:HH:mm:ss} {Loc.Instance.Text("LocalTime")}";

            if (LblWaterfallTime.Text != time)
                LblWaterfallTime.Text = time;
        }

        private void UpdateAllTexts()
        {
            UpdateDisplayLabels();
            UpdateDemodLabels();
            UpdateBwPresetButtons();
            UpdateButtons();
            UpdateScopeLabels();
            UpdateDeviceInfo();
            UpdateWaterfallTitle();
            RefreshBandNames();
            BuildFreqMenu();
            BuildGraphMenus();
            ApplyBottomView();
            InitSkins();

            // Подсветка дисплея и сводка параметров МК — пересобираем подписи
            if (CmbBacklight != null)
            {
                _backlightInit = true;
                int sel = CmbBacklight.SelectedIndex;
                CmbBacklight.ItemsSource = BacklightItems();
                CmbBacklight.SelectedIndex = sel;
                _backlightInit = false;
            }

            if (CmbSdrWfSpeed != null)
            {
                _wfSpeedInit = true;
                int sel = CmbSdrWfSpeed.SelectedIndex;
                CmbSdrWfSpeed.ItemsSource = WfSpeedItems();
                CmbSdrWfSpeed.SelectedIndex = sel >= 0 ? sel : _sdrWfSpeed;
                _wfSpeedInit = false;
            }

            if (CmbSdrSMeterMode != null)
            {
                _uiUpdating = true;
                int sel = CmbSdrSMeterMode.SelectedIndex;
                CmbSdrSMeterMode.ItemsSource = SMeterModeItems();
                CmbSdrSMeterMode.SelectedIndex = sel >= 0 ? sel : _sdrSMeterMode;
                _uiUpdating = false;
            }

            UpdateSdrParamFields();
        }

        // Пересобрать подписи диапазонов при смене языка
        private void RefreshBandNames()
        {
            if (CmbBand == null) return;

            int sel = CmbBand.SelectedIndex;

            _bandInit = true;
            CmbBand.ItemsSource = null;
            CmbBand.ItemsSource = BandList;
            CmbBand.SelectedIndex = sel;
            _bandInit = false;
        }

        /// <summary>Заголовок приложения и строка состояния устройства.</summary>
        private void UpdateDeviceInfo()
        {
            if (LblAppTitle == null || LblTagline == null) return;

            // В шапке приложения — только имя, полное название с версией в заголовке окна
            LblAppTitle.Text = "SDR-DEV";
            Title = $"SDR-DEV, by R9OFG, rev. {AppVersion}";

            if (_deviceUnknown)
                LblTagline.Text = Loc.Instance.Text("DeviceNotRecognized");
            else if (_deviceIdentified && _deviceFw.Length > 0)
                LblTagline.Text = $"Travel-SDR fw:{_deviceFw}";
            else if (_deviceIdentified)
                LblTagline.Text = "Travel-SDR";
            else
                LblTagline.Text = "Travel-SDR WPF";
        }

        private void UpdateButtons()
        {
            if (BtnStartStop == null) return;

            bool running = _source != null && _source.IsRunning;
            BtnStartStop.Content = Loc.Instance.Text(running ? "Stop" : "Start");

            bool cat = _cat?.IsConnected == true;
            BtnConnect.Content = Loc.Instance.Text(cat ? "Disconnect" : "Connect");

            // PTT доступен только при связи с устройством, работающем захвате,
            // в передающей моде (LSB/USB) и на 80/40/20/15/10 м.
            BtnPtt.IsEnabled = cat && running && TxModeAllowed;
            BtnPtt.Content = _txState ? "TX" : Loc.Instance.Text("Ptt");
            BtnPtt.Tag = _txState ? "tx" : null;
        }

        // ==================================================================
        // Цвета спектров (двойной клик, как в WinForms)
        // ==================================================================
        private void ApplySpectrumColors()
        {
            // Demod: главный спектр — реальный спектр звука (0..Fs/2), не комплексный
            Spectrum.SetStyle(_spectrumColor, centerZero: !_sdrAudioDemod);
            SpectrumI.SetStyle(_iColor, centerZero: false, logAxis: true);
            SpectrumQ.SetStyle(_qColor, centerZero: false, logAxis: true);
            AudioSpectrum.SetStyle(_audioSpectrumColor, centerZero: false);
            AudioSpectrum.HoldColor = _audioHoldColor;
            AudioSpectrum.CwPitchLineColor = _audioCwPitchColor;
            if (Waterfall != null) Waterfall.CursorColor = _wfCursorColor;
            AudioScope.WaveColor = _audioScopeColor;

            // Фоны графиков (кроме водопада)
            Spectrum.BackgroundColor = _spectrumBackColor;
            SpectrumI.BackgroundColor = _iBackColor;
            SpectrumQ.BackgroundColor = _qBackColor;
            AudioSpectrum.BackgroundColor = _audioSpectrumBackColor;
            AudioScope.BackgroundColor = _audioScopeBackColor;
            Scope.BackgroundColor = _scopeBackColor;
            Scope.ITraceColor = _scopeIColor;
            Scope.QTraceColor = _scopeQColor;

            // S-метр
            if (SMeter != null)
            {
                SMeter.BackgroundColor = _smBackColor;
                SMeter.Low5Color = _smLow5Color;
                SMeter.LowColor = _smLowColor;
                SMeter.High1Color = _smHigh1Color;
                SMeter.High2Color = _smHigh2Color;
                SMeter.High3Color = _smHigh3Color;
                SMeter.High4Color = _smHigh4Color;
                SMeter.DimColor = _smDimColor;
                SMeter.NeedleColor = _smNeedleColor;
                SMeter.ArrowColor = _smArrowColor;
                SMeter.PeakColor = _smPeakColor;
                SMeter.PeakArrow = _smPeakArrow;
                SMeter.DigitsColor = _smDigitsColor;
                ApplySMeterLayout();
            }
        }

        // Раскладка S-метра: дуга/полоса, цифры сверху/снизу, высота контрола
        private void ApplySMeterLayout()
        {
            if (SMeter == null) return;
            SMeter.Horizontal = _smHorizontal;
            SMeter.LabelsAbove = _smLabelsAbove;
            SMeter.Height = _smHorizontal ? 56 : 98;

            // Подписи mV/dBm/Peak под S-метром — тем же размером, что и цифры шкалы S-метра
            // (формулы совпадают с SMeterControl: DrawHorizontal / OnPaint).
            double digitsSize = _smHorizontal
                ? Math.Clamp(SMeter.Height * 0.29, 9.5, 13.0)
                : Math.Clamp(SMeter.Height * 0.145, 10.5, 16.0);
            if (LblSMeterS != null) LblSMeterS.FontSize = digitsSize;
            if (LblSMeterDb != null) LblSMeterDb.FontSize = digitsSize;
            if (LblSMeterPeak != null) LblSMeterPeak.FontSize = digitsSize;
        }

        private void LoadGraphColors()
        {
            // Линии графиков: ключ своего скина, иначе старый общий ключ (как было)
            _spectrumColor = ParseSkColor(IniFile.Get("Spectrum", SkinKey("FullSpectrumColor"),
                IniFile.Get("Spectrum", "FullSpectrumColor", "")), _spectrumColor);
            _audioSpectrumColor = ParseSkColor(IniFile.Get("Spectrum", SkinKey("AudioSpectrumColor"),
                IniFile.Get("Spectrum", "AudioSpectrumColor", "")), _audioSpectrumColor);
            _audioHoldColor = ParseSkColor(IniFile.Get("Spectrum", SkinKey("AudioHoldColor"),
                IniFile.Get("Spectrum", "AudioHoldColor", "")), _audioHoldColor);
            _audioCwPitchColor = ParseSkColor(IniFile.Get("Spectrum", SkinKey("AudioCwPitchColor"),
                IniFile.Get("Spectrum", "AudioCwPitchColor", "")), _audioCwPitchColor);
            _wfCursorColor = ParseSkColor(IniFile.Get("Spectrum", SkinKey("WaterfallCursorColor"),
                IniFile.Get("Spectrum", "WaterfallCursorColor", "")), _wfCursorColor);
            _audioScopeColor = ParseSkColor(IniFile.Get("Spectrum", SkinKey("AudioScopeColor"),
                IniFile.Get("Spectrum", "AudioScopeColor", "")), _audioScopeColor);
            _iColor = ParseSkColor(IniFile.Get("Spectrum", SkinKey("IChannelColor"),
                IniFile.Get("Spectrum", "IChannelColor", "")), _iColor);
            _qColor = ParseSkColor(IniFile.Get("Spectrum", SkinKey("QChannelColor"),
                IniFile.Get("Spectrum", "QChannelColor", "")), _qColor);

            // Лучи осциллографа
            _scopeIColor = ParseSkColor(IniFile.Get("Spectrum", SkinKey("ScopeIColor"), ""), _scopeIColor);
            _scopeQColor = ParseSkColor(IniFile.Get("Spectrum", SkinKey("ScopeQColor"), ""), _scopeQColor);

            LoadGraphBackgrounds();
            LoadSMeterColors();
        }

        private void LoadSMeterColors()
        {
            _smBackColor = ParseSkColor(IniFile.Get("Spectrum", SkinKey("SMeterBackColor"), ""), _smBackColor);
            _smLow5Color = ParseSkColor(IniFile.Get("Spectrum", SkinKey("SMeterLow5Color"), ""), _smLow5Color);
            _smLowColor = ParseSkColor(IniFile.Get("Spectrum", SkinKey("SMeterLowColor"), ""), _smLowColor);
            _smHigh1Color = ParseSkColor(IniFile.Get("Spectrum", SkinKey("SMeterHigh1Color"), ""), _smHigh1Color);
            _smHigh2Color = ParseSkColor(IniFile.Get("Spectrum", SkinKey("SMeterHigh2Color"), ""), _smHigh2Color);
            _smHigh3Color = ParseSkColor(IniFile.Get("Spectrum", SkinKey("SMeterHigh3Color"), ""), _smHigh3Color);
            _smHigh4Color = ParseSkColor(IniFile.Get("Spectrum", SkinKey("SMeterHigh4Color"), ""), _smHigh4Color);
            _smDimColor = ParseSkColor(IniFile.Get("Spectrum", SkinKey("SMeterDimColor"), ""), _smDimColor);
            _smNeedleColor = ParseSkColor(IniFile.Get("Spectrum", SkinKey("SMeterNeedleColor"), ""), _smNeedleColor);
            _smArrowColor = ParseSkColor(IniFile.Get("Spectrum", SkinKey("SMeterArrowColor"), ""), _smArrowColor);
            _smPeakColor = ParseSkColor(IniFile.Get("Spectrum", SkinKey("SMeterPeakColor"), ""), _smPeakColor);
        _smDigitsColor = ParseSkColor(IniFile.Get("Spectrum", SkinKey("SMeterDigitsColor"), ""), _smDigitsColor);
        }

        private void SaveSMeterColors()
        {
            IniFile.Set("Spectrum", SkinKey("SMeterBackColor"), ColorToIni(_smBackColor));
            IniFile.Set("Spectrum", SkinKey("SMeterLow5Color"), ColorToIni(_smLow5Color));
            IniFile.Set("Spectrum", SkinKey("SMeterLowColor"), ColorToIni(_smLowColor));
            IniFile.Set("Spectrum", SkinKey("SMeterHigh1Color"), ColorToIni(_smHigh1Color));
            IniFile.Set("Spectrum", SkinKey("SMeterHigh2Color"), ColorToIni(_smHigh2Color));
            IniFile.Set("Spectrum", SkinKey("SMeterHigh3Color"), ColorToIni(_smHigh3Color));
            IniFile.Set("Spectrum", SkinKey("SMeterHigh4Color"), ColorToIni(_smHigh4Color));
            IniFile.Set("Spectrum", SkinKey("SMeterDimColor"), ColorToIni(_smDimColor));
            IniFile.Set("Spectrum", SkinKey("SMeterNeedleColor"), ColorToIni(_smNeedleColor));
            IniFile.Set("Spectrum", SkinKey("SMeterArrowColor"), ColorToIni(_smArrowColor));
            IniFile.Set("Spectrum", SkinKey("SMeterPeakColor"), ColorToIni(_smPeakColor));
        IniFile.Set("Spectrum", SkinKey("SMeterDigitsColor"), ColorToIni(_smDigitsColor));
        }

        private void SaveGraphColors()
        {
            IniFile.Set("Spectrum", SkinKey("FullSpectrumColor"), ColorToIni(_spectrumColor));
            IniFile.Set("Spectrum", SkinKey("AudioSpectrumColor"), ColorToIni(_audioSpectrumColor));
            IniFile.Set("Spectrum", SkinKey("AudioHoldColor"), ColorToIni(_audioHoldColor));
            IniFile.Set("Spectrum", SkinKey("AudioCwPitchColor"), ColorToIni(_audioCwPitchColor));
            IniFile.Set("Spectrum", SkinKey("WaterfallCursorColor"), ColorToIni(_wfCursorColor));
            IniFile.Set("Spectrum", SkinKey("AudioScopeColor"), ColorToIni(_audioScopeColor));
            IniFile.Set("Spectrum", SkinKey("IChannelColor"), ColorToIni(_iColor));
            IniFile.Set("Spectrum", SkinKey("QChannelColor"), ColorToIni(_qColor));
            IniFile.Set("Spectrum", SkinKey("ScopeIColor"), ColorToIni(_scopeIColor));
            IniFile.Set("Spectrum", SkinKey("ScopeQColor"), ColorToIni(_scopeQColor));

            SaveGraphBackgrounds();
            SaveSMeterColors();
        }

        private void LoadGraphBackgrounds()
        {
            var defSpectrum = new SKColor(0x00, 0x00, 0x00);
            var defScope = new SKColor(0x08, 0x0A, 0x0E);

            _spectrumBackColor = ParseSkColor(IniFile.Get("Spectrum", SkinKey("FullSpectrumBackColor"), ""), defSpectrum);
            _iBackColor = ParseSkColor(IniFile.Get("Spectrum", SkinKey("IChannelBackColor"), ""), defSpectrum);
            _qBackColor = ParseSkColor(IniFile.Get("Spectrum", SkinKey("QChannelBackColor"), ""), defSpectrum);
            _audioSpectrumBackColor = ParseSkColor(IniFile.Get("Spectrum", SkinKey("AudioSpectrumBackColor"), ""), defSpectrum);
            _audioScopeBackColor = ParseSkColor(IniFile.Get("Spectrum", SkinKey("AudioScopeBackColor"), ""), defScope);
            _scopeBackColor = ParseSkColor(IniFile.Get("Spectrum", SkinKey("ScopeBackColor"), ""), defScope);
        }

        private void SaveGraphBackgrounds()
        {
            IniFile.Set("Spectrum", SkinKey("FullSpectrumBackColor"), ColorToIni(_spectrumBackColor));
            IniFile.Set("Spectrum", SkinKey("IChannelBackColor"), ColorToIni(_iBackColor));
            IniFile.Set("Spectrum", SkinKey("QChannelBackColor"), ColorToIni(_qBackColor));
            IniFile.Set("Spectrum", SkinKey("AudioSpectrumBackColor"), ColorToIni(_audioSpectrumBackColor));
            IniFile.Set("Spectrum", SkinKey("AudioScopeBackColor"), ColorToIni(_audioScopeBackColor));
            IniFile.Set("Spectrum", SkinKey("ScopeBackColor"), ColorToIni(_scopeBackColor));
        }

        // Ключ фона привязан к текущему скину: FullSpectrumBackColor_Dark и т.п.
        private static string SkinKey(string baseKey) => $"{baseKey}_{Skins.CurrentId}";

        // Переключение режима USB-аудио SDR: I/Q <-> Demod
        private void SetSdrAudioMode(bool demod)
        {
            if (_sdrAudioDemod == demod) return;
            _sdrAudioDemod = demod;

            _demod.Reset();
            ApplySpectrumColors();
            UpdateDemodBand();
        }

        private void ChkAudioIq_Changed(object sender, RoutedEventArgs e)
        {
            if (_audioIqInit || _uiUpdating || ChkAudioIq == null) return;
            if (_tciClientMode) return;

            bool iq = ChkAudioIq.IsChecked == true;

            // 0 = I/Q, 1 = Demod — пишем в SDR (параметр сохраняется в его флеше)
            Cmd($"@SET AUDIO {(iq ? 0 : 1)}");
            SetSdrAudioMode(!iq);
            IniFile.Set("CAT", "AudioIq", iq ? 1 : 0);
        }

        private static SKColor ParseSkColor(string? text, SKColor fallback)
        {
            if (!string.IsNullOrWhiteSpace(text))
            {
                var parts = text.Split(',');
                if (parts.Length == 3 &&
                    byte.TryParse(parts[0], out byte r) &&
                    byte.TryParse(parts[1], out byte g) &&
                    byte.TryParse(parts[2], out byte b))
                {
                    return new SKColor(r, g, b);
                }
            }

            return fallback;
        }

        private void PickColor(string section, string key, SKColor current, Action<SKColor> apply)
        {
            using var dlg = new System.Windows.Forms.ColorDialog
            {
                FullOpen = true,
                Color = System.Drawing.Color.FromArgb(current.Red, current.Green, current.Blue)
            };

            if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;

            var color = new SKColor(dlg.Color.R, dlg.Color.G, dlg.Color.B);
            apply(color);
            IniFile.Set(section, key, $"{color.Red},{color.Green},{color.Blue}");
        }

        private static string ColorToIni(SKColor color) => $"{color.Red},{color.Green},{color.Blue}";

        // Пункт меню с квадратиком текущего цвета
        private static MenuItem ColorMenuItem(string text, SKColor color, RoutedEventHandler onClick)
        {
            var swatch = new Border
            {
                Width = 14,
                Height = 14,
                CornerRadius = new CornerRadius(2),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x50, 0x58, 0x66)),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(color.Red, color.Green, color.Blue)),
                Margin = new Thickness(0, 0, 8, 0)
            };

            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(swatch);
            panel.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });

            var item = new MenuItem { Header = panel, Tag = swatch };
            item.Click += onClick;
            return item;
        }

        private void Spectrum_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount != 2) return;

            PickColor("Spectrum", SkinKey("FullSpectrumColor"), _spectrumColor, c =>
            {
                _spectrumColor = c;
                Spectrum.SetStyle(c, centerZero: !_sdrAudioDemod);
            });
        }

        private void SpectrumI_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount != 2) return;

            PickColor("Spectrum", SkinKey("IChannelColor"), _iColor, c =>
            {
                _iColor = c;
                SpectrumI.SetStyle(c, centerZero: false, logAxis: true);
            });
        }

        private void SpectrumQ_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount != 2) return;

            PickColor("Spectrum", SkinKey("QChannelColor"), _qColor, c =>
            {
                _qColor = c;
                SpectrumQ.SetStyle(c, centerZero: false, logAxis: true);
            });
        }

        // ПКМ по графику: выбор цвета линии из контекстного меню
        private void BuildGraphMenus()
        {
            var spectrumMenu = MakeGraphMenu("FullSpectrumColor", () => _spectrumColor, c =>
            {
                _spectrumColor = c;
                Spectrum.SetStyle(c, centerZero: !_sdrAudioDemod);
            },
            "FullSpectrumBackColor", () => _spectrumBackColor, c =>
            {
                _spectrumBackColor = c;
                Spectrum.BackgroundColor = c;
            }, withStats: true);

            var bandEdgesItem = new MenuItem
            {
                Header = Loc.Instance.Text("BandEdges"),
                IsCheckable = true,
                IsChecked = _bandEdges
            };
            bandEdgesItem.Click += (_, _) =>
            {
                _bandEdges = bandEdgesItem.IsChecked;
                Spectrum.ShowDemodBandEdges = _bandEdges;
                IniFile.Set("UI", "SpectrumBandEdges", _bandEdges ? 1 : 0);
            };
            // Пункт доступен только при ПКМ по полосе демодуляции
            spectrumMenu.Items.Insert(2, bandEdgesItem);
            spectrumMenu.Opened += (_, _) =>
            {
                bandEdgesItem.IsChecked = _bandEdges;
                bandEdgesItem.Visibility = Spectrum.IsPointInDemodBand(Mouse.GetPosition(Spectrum))
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            };
            Spectrum.ContextMenu = spectrumMenu;

            SpectrumI.ContextMenu = MakeGraphMenu("IChannelColor", () => _iColor, c =>
            {
                _iColor = c;
                SpectrumI.SetStyle(c, centerZero: false, logAxis: true);
            },
            "IChannelBackColor", () => _iBackColor, c =>
            {
                _iBackColor = c;
                SpectrumI.BackgroundColor = c;
            });

            SpectrumQ.ContextMenu = MakeGraphMenu("QChannelColor", () => _qColor, c =>
            {
                _qColor = c;
                SpectrumQ.SetStyle(c, centerZero: false, logAxis: true);
            },
            "QChannelBackColor", () => _qBackColor, c =>
            {
                _qBackColor = c;
                SpectrumQ.BackgroundColor = c;
            });

            // Аудио-спектр: цвет живого графика, цвет удержания пиков, фон
            AudioSpectrum.ContextMenu = MakeAudioSpectrumMenu();

            AudioScope.ContextMenu = MakeGraphMenu("AudioScopeColor", () => _audioScopeColor, c =>
            {
                _audioScopeColor = c;
                AudioScope.WaveColor = c;
            },
            "AudioScopeBackColor", () => _audioScopeBackColor, c =>
            {
                _audioScopeBackColor = c;
                AudioScope.BackgroundColor = c;
            });

            // Водопад: только «Точка курсора» (фон не настраивается)
            Waterfall.ContextMenu = MakeWaterfallMenu();

            // Осциллограф: цвета лучей I/Q, фон + «Точка курсора»
            Scope.ContextMenu = MakeScopeMenu();

            // S-метр: фон, цвета зон и риска пика
            if (SMeter != null) SMeter.ContextMenu = MakeSMeterMenu();
        }

        // Меню аудио-спектра: цвет живого графика, цвет удержания пиков, фон
        private ContextMenu MakeAudioSpectrumMenu()
        {
            var menu = new ContextMenu();

            var lineItem = ColorMenuItem(Loc.Instance.Text("GraphColor"), _audioSpectrumColor,
                (s, e) => PickColor("Spectrum", SkinKey("AudioSpectrumColor"), _audioSpectrumColor, c =>
                {
                    _audioSpectrumColor = c;
                    AudioSpectrum.SetStyle(c, centerZero: false);
                }));

            var holdItem = ColorMenuItem(Loc.Instance.Text("HoldColor"), _audioHoldColor,
                (s, e) => PickColor("Spectrum", SkinKey("AudioHoldColor"), _audioHoldColor, c =>
                {
                    _audioHoldColor = c;
                    AudioSpectrum.HoldColor = c;
                }));

            var cwPitchItem = ColorMenuItem(Loc.Instance.Text("CwPitchLineColor"), _audioCwPitchColor,
                (s, e) => PickColor("Spectrum", SkinKey("AudioCwPitchColor"), _audioCwPitchColor, c =>
                {
                    _audioCwPitchColor = c;
                    AudioSpectrum.CwPitchLineColor = c;
                }));

            var backItem = ColorMenuItem(Loc.Instance.Text("BackColor"), _audioSpectrumBackColor,
                (s, e) => PickColor("Spectrum", SkinKey("AudioSpectrumBackColor"), _audioSpectrumBackColor, c =>
                {
                    _audioSpectrumBackColor = c;
                    AudioSpectrum.BackgroundColor = c;
                }));

            menu.Items.Add(lineItem);
            menu.Items.Add(holdItem);
            menu.Items.Add(cwPitchItem);
            menu.Items.Add(backItem);
            menu.Items.Add(new Separator());

            var pointItem = MakePointInfoItem();
            var statsItem = MakeGraphStatsItem(true);
            var largeItem = MakeLargeFontItem();
            menu.Items.Add(pointItem);
            menu.Items.Add(statsItem);
            menu.Items.Add(largeItem);

            menu.Opened += (s, e) =>
            {
                UpdateColorSwatch(lineItem, _audioSpectrumColor);
                UpdateColorSwatch(holdItem, _audioHoldColor);
                UpdateColorSwatch(cwPitchItem, _audioCwPitchColor);
                UpdateColorSwatch(backItem, _audioSpectrumBackColor);
                statsItem.IsChecked = _audioSpectrumStats;
                largeItem.IsChecked = GraphFonts.Large;
            };

            return menu;
        }

        // Меню S-метра: фон, цвет до S9, от S9/+10/+20/+30, риска пика
        private ContextMenu MakeSMeterMenu()
        {
            var menu = new ContextMenu();

            var backItem = ColorMenuItem(Loc.Instance.Text("BackColor"), _smBackColor,
                (s, e) => PickColor("Spectrum", SkinKey("SMeterBackColor"), _smBackColor, c =>
                {
                    _smBackColor = c;
                    if (SMeter != null) SMeter.BackgroundColor = c;
                }));

            var low5Item = ColorMenuItem(Loc.Instance.Text("SMeterLow5"), _smLow5Color,
                (s, e) => PickColor("Spectrum", SkinKey("SMeterLow5Color"), _smLow5Color, c =>
                {
                    _smLow5Color = c;
                    if (SMeter != null) SMeter.Low5Color = c;
                }));

            var lowItem = ColorMenuItem(Loc.Instance.Text("SMeterLow"), _smLowColor,
                (s, e) => PickColor("Spectrum", SkinKey("SMeterLowColor"), _smLowColor, c =>
                {
                    _smLowColor = c;
                    if (SMeter != null) SMeter.LowColor = c;
                }));

            var hi1Item = ColorMenuItem(Loc.Instance.Text("SMeterHigh1"), _smHigh1Color,
                (s, e) => PickColor("Spectrum", SkinKey("SMeterHigh1Color"), _smHigh1Color, c =>
                {
                    _smHigh1Color = c;
                    if (SMeter != null) SMeter.High1Color = c;
                }));

            var hi2Item = ColorMenuItem(Loc.Instance.Text("SMeterHigh2"), _smHigh2Color,
                (s, e) => PickColor("Spectrum", SkinKey("SMeterHigh2Color"), _smHigh2Color, c =>
                {
                    _smHigh2Color = c;
                    if (SMeter != null) SMeter.High2Color = c;
                }));

            var hi3Item = ColorMenuItem(Loc.Instance.Text("SMeterHigh3"), _smHigh3Color,
                (s, e) => PickColor("Spectrum", SkinKey("SMeterHigh3Color"), _smHigh3Color, c =>
                {
                    _smHigh3Color = c;
                    if (SMeter != null) SMeter.High3Color = c;
                }));

            var hi4Item = ColorMenuItem(Loc.Instance.Text("SMeterHigh4"), _smHigh4Color,
                (s, e) => PickColor("Spectrum", SkinKey("SMeterHigh4Color"), _smHigh4Color, c =>
                {
                    _smHigh4Color = c;
                    if (SMeter != null) SMeter.High4Color = c;
                }));

            var dimItem = ColorMenuItem(Loc.Instance.Text("SMeterDim"), _smDimColor,
                (s, e) => PickColor("Spectrum", SkinKey("SMeterDimColor"), _smDimColor, c =>
                {
                    _smDimColor = c;
                    if (SMeter != null) SMeter.DimColor = c;
                }));

            var needleItem = ColorMenuItem(Loc.Instance.Text("SMeterNeedle"), _smNeedleColor,
                (s, e) => PickColor("Spectrum", SkinKey("SMeterNeedleColor"), _smNeedleColor, c =>
                {
                    _smNeedleColor = c;
                    if (SMeter != null) SMeter.NeedleColor = c;
                }));

            var arrowItem = ColorMenuItem(Loc.Instance.Text("SMeterArrow"), _smArrowColor,
                (s, e) => PickColor("Spectrum", SkinKey("SMeterArrowColor"), _smArrowColor, c =>
                {
                    _smArrowColor = c;
                    if (SMeter != null) SMeter.ArrowColor = c;
                }));

            var peakItem = ColorMenuItem(
                Loc.Instance.Text(_smPeakArrow ? "SMeterPeak" : "SMeterPeakTick"), _smPeakColor,
                (s, e) => PickColor("Spectrum", SkinKey("SMeterPeakColor"), _smPeakColor, c =>
                {
                    _smPeakColor = c;
                    if (SMeter != null) SMeter.PeakColor = c;
                }));

            var digitsItem = ColorMenuItem(Loc.Instance.Text("SMeterDigitsColor"), _smDigitsColor,
                (s, e) => PickColor("Spectrum", SkinKey("SMeterDigitsColor"), _smDigitsColor, c =>
                {
                    _smDigitsColor = c;
                    if (SMeter != null) SMeter.DigitsColor = c;
                }));

            var peakArrowItem = new MenuItem
            {
                Header = Loc.Instance.Text("SMeterPeakArrow"),
                IsCheckable = true,
                IsChecked = _smPeakArrow
            };

            peakArrowItem.Click += (s, e) =>
            {
                _smPeakArrow = peakArrowItem.IsChecked;
                IniFile.Set("UI", "SMeterPeakArrow", _smPeakArrow ? 1 : 0);
                if (SMeter != null) SMeter.PeakArrow = _smPeakArrow;
                SetColorMenuItemText(peakItem, Loc.Instance.Text(_smPeakArrow ? "SMeterPeak" : "SMeterPeakTick"));
            };

            var labelsItem = new MenuItem
            {
                Header = Loc.Instance.Text("SMeterLabelsAbove"),
                IsCheckable = true,
                IsChecked = _smLabelsAbove
            };

            labelsItem.Click += (s, e) =>
            {
                _smLabelsAbove = labelsItem.IsChecked;
                IniFile.Set("UI", "SMeterLabelsAbove", _smLabelsAbove ? 1 : 0);
                ApplySMeterLayout();
            };

            var horizItem = new MenuItem
            {
                Header = Loc.Instance.Text("SMeterHorizontal"),
                IsCheckable = true,
                IsChecked = _smHorizontal
            };

            horizItem.Click += (s, e) =>
            {
                _smHorizontal = horizItem.IsChecked;
                IniFile.Set("UI", "SMeterHorizontal", _smHorizontal ? 1 : 0);
                ApplySMeterLayout();
            };

            var calItem = new MenuItem
            {
                Header = Loc.Instance.Text("SMeterCal") + "…",
            };
            calItem.Click += (_, _) => OpenSMeterCalWindow();

            menu.Items.Add(backItem);
            menu.Items.Add(new Separator());
            menu.Items.Add(low5Item);
            menu.Items.Add(lowItem);
            menu.Items.Add(hi1Item);
            menu.Items.Add(hi2Item);
            menu.Items.Add(hi3Item);
            menu.Items.Add(hi4Item);
            menu.Items.Add(new Separator());
            menu.Items.Add(dimItem);
            menu.Items.Add(needleItem);
            menu.Items.Add(arrowItem);
            menu.Items.Add(peakItem);
            menu.Items.Add(digitsItem);
            menu.Items.Add(new Separator());
            menu.Items.Add(calItem);
            menu.Items.Add(new Separator());
            menu.Items.Add(peakArrowItem);
            menu.Items.Add(labelsItem);
            menu.Items.Add(horizItem);

            menu.Opened += (s, e) =>
            {
                UpdateColorSwatch(backItem, _smBackColor);
                UpdateColorSwatch(low5Item, _smLow5Color);
                UpdateColorSwatch(lowItem, _smLowColor);
                UpdateColorSwatch(hi1Item, _smHigh1Color);
                UpdateColorSwatch(hi2Item, _smHigh2Color);
                UpdateColorSwatch(hi3Item, _smHigh3Color);
                UpdateColorSwatch(hi4Item, _smHigh4Color);
                UpdateColorSwatch(dimItem, _smDimColor);
                UpdateColorSwatch(needleItem, _smNeedleColor);
                UpdateColorSwatch(arrowItem, _smArrowColor);
                UpdateColorSwatch(peakItem, _smPeakColor);
                UpdateColorSwatch(digitsItem, _smDigitsColor);
                peakArrowItem.IsChecked = _smPeakArrow;
                SetColorMenuItemText(peakItem, Loc.Instance.Text(_smPeakArrow ? "SMeterPeak" : "SMeterPeakTick"));
                labelsItem.IsChecked = _smLabelsAbove;
                horizItem.IsChecked = _smHorizontal;
            };

            return menu;
        }

        // Меню осциллографа: два луча, фон, точка курсора
        private ContextMenu MakeScopeMenu()
        {
            var menu = new ContextMenu();

            var iItem = ColorMenuItem(Loc.Instance.Text("ScopeTraceI"), _scopeIColor,
                (s, e) => PickColor("Spectrum", SkinKey("ScopeIColor"), _scopeIColor, c =>
                {
                    _scopeIColor = c;
                    Scope.ITraceColor = c;
                }));

            var qItem = ColorMenuItem(Loc.Instance.Text("ScopeTraceQ"), _scopeQColor,
                (s, e) => PickColor("Spectrum", SkinKey("ScopeQColor"), _scopeQColor, c =>
                {
                    _scopeQColor = c;
                    Scope.QTraceColor = c;
                }));

            var bgItem = ColorMenuItem(Loc.Instance.Text("BackColor"), _scopeBackColor,
                (s, e) => PickColor("Spectrum", SkinKey("ScopeBackColor"), _scopeBackColor, c =>
                {
                    _scopeBackColor = c;
                    Scope.BackgroundColor = c;
                }));

            var largeItem = MakeLargeFontItem();

            menu.Items.Add(iItem);
            menu.Items.Add(qItem);
            menu.Items.Add(bgItem);
            menu.Items.Add(new Separator());
            menu.Items.Add(MakePointInfoItem());
            menu.Items.Add(largeItem);

            menu.Opened += (s, e) =>
            {
                UpdateColorSwatch(iItem, _scopeIColor);
                UpdateColorSwatch(qItem, _scopeQColor);
                UpdateColorSwatch(bgItem, _scopeBackColor);
                largeItem.IsChecked = GraphFonts.Large;
            };

            return menu;
        }

        private MenuItem MakePointInfoItem()
        {
            var item = new MenuItem
            {
                Header = Loc.Instance.Text("PointInfo"),
                IsCheckable = true,
                IsChecked = _pointInfo
            };

            item.Click += (s, e) => SetPointInfo(item.IsChecked);

            return item;
        }

        // Галка «Вывод статистики» (текст в правом верхнем углу графика)
        private MenuItem MakeGraphStatsItem(bool audio)
        {
            var item = new MenuItem
            {
                Header = Loc.Instance.Text("GraphStats"),
                IsCheckable = true,
                IsChecked = audio ? _audioSpectrumStats : _spectrumStats
            };

            item.Click += (s, e) =>
            {
                bool on = item.IsChecked;
                if (audio)
                {
                    _audioSpectrumStats = on;
                    AudioSpectrum.ShowInfo = on;
                    IniFile.Set("UI", "AudioSpectrumStats", on ? 1 : 0);
                }
                else
                {
                    _spectrumStats = on;
                    Spectrum.ShowInfo = on;
                    IniFile.Set("UI", "SpectrumStats", on ? 1 : 0);
                }
            };

            return item;
        }

        private void InvalidateGraphs()
        {
            Spectrum.InvalidateVisual();
            SpectrumI.InvalidateVisual();
            SpectrumQ.InvalidateVisual();
            Waterfall.InvalidateVisual();
            Scope.InvalidateVisual();
            AudioSpectrum.InvalidateVisual();
            AudioScope.InvalidateVisual();
        }

        // «Крупный шрифт» — метки статистики в углах и точка курсора
        private MenuItem MakeLargeFontItem()
        {
            var item = new MenuItem
            {
                Header = Loc.Instance.Text("LargeGraphFont"),
                IsCheckable = true,
                IsChecked = GraphFonts.Large
            };

            item.Click += (s, e) =>
            {
                GraphFonts.Large = item.IsChecked;
                IniFile.Set("UI", "GraphLargeFont", GraphFonts.Large ? 1 : 0);
                InvalidateGraphs();
            };

            return item;
        }

        private ContextMenu MakePointInfoMenu()
        {
            var menu = new ContextMenu();
            var largeItem = MakeLargeFontItem();

            menu.Items.Add(MakePointInfoItem());
            menu.Items.Add(largeItem);

            menu.Opened += (s, e) => largeItem.IsChecked = GraphFonts.Large;

            return menu;
        }

        private ContextMenu MakeWaterfallMenu()
        {
            var menu = new ContextMenu();
            var largeItem = MakeLargeFontItem();

            int[] gridSteps = { 0, 1, 5, 15, 30, 45, 60 };
            var timeGridMenu = new MenuItem
            {
                Header = Loc.Instance.Text("WfTimeGrid"),
            };
            var timeGridItems = new List<(MenuItem Item, int Sec)>();
            foreach (int stepSec in gridSteps)
            {
                int sec = stepSec;
                string header = sec == 0
                    ? Loc.Instance.Text("WfGridOff")
                    : $"{sec} {Loc.Instance.Text("SecLong")}";
                var optionItem = new MenuItem
                {
                    Header = header,
                    IsCheckable = true,
                };
                optionItem.Click += (s, e) =>
                {
                    _wfTimeGridSec = sec;
                    Waterfall.TimeGridSeconds = sec;
                    IniFile.Set("UI", "WaterfallTimeGridSec", sec);
                    foreach (var (item, itemSec) in timeGridItems)
                        item.IsChecked = itemSec == _wfTimeGridSec;
                };
                timeGridItems.Add((optionItem, sec));
                timeGridMenu.Items.Add(optionItem);
            }

            var cursorColorItem = ColorMenuItem(Loc.Instance.Text("WfCursorColor"), _wfCursorColor,
                (s, e) => PickColor("Spectrum", SkinKey("WaterfallCursorColor"), _wfCursorColor, c =>
                {
                    _wfCursorColor = c;
                    Waterfall.CursorColor = c;
                }));

            menu.Items.Add(MakePointInfoItem());
            menu.Items.Add(largeItem);
            menu.Items.Add(new Separator());
            menu.Items.Add(cursorColorItem);
            menu.Items.Add(new Separator());
            menu.Items.Add(timeGridMenu);

            menu.Opened += (s, e) =>
            {
                largeItem.IsChecked = GraphFonts.Large;
                UpdateColorSwatch(cursorColorItem, _wfCursorColor);
                foreach (var (item, itemSec) in timeGridItems)
                    item.IsChecked = itemSec == _wfTimeGridSec;
            };

            return menu;
        }

        private void SetPointInfo(bool enabled)
        {            _pointInfo = enabled;
            ApplyPointInfo();
            IniFile.Set("UI", "PointInfo", enabled ? 1 : 0);
            BuildGraphMenus();
        }

        private void ApplyGraphStats()
        {
            Spectrum.ShowInfo = _spectrumStats;
            AudioSpectrum.ShowInfo = _audioSpectrumStats;
        }

        private void ApplyPointInfo()
        {
            Spectrum.ShowPointInfo = _pointInfo;
            SpectrumI.ShowPointInfo = _pointInfo;
            SpectrumQ.ShowPointInfo = _pointInfo;
            Waterfall.ShowPointInfo = _pointInfo;
            Scope.ShowPointInfo = _pointInfo;
            AudioSpectrum.ShowPointInfo = _pointInfo;
            AudioScope.ShowPointInfo = _pointInfo;
        }

        private ContextMenu MakeGraphMenu(string key, Func<SKColor> current, Action<SKColor> apply,
                                          string? backKey = null, Func<SKColor>? currentBack = null,
                                          Action<SKColor>? applyBack = null, bool withStats = false)
        {
            var menu = new ContextMenu();
            var colorItem = ColorMenuItem(Loc.Instance.Text("GraphColor"), current(),
                (s, e) => PickColor("Spectrum", SkinKey(key), current(), apply));

            menu.Items.Add(colorItem);

            MenuItem? backItem = null;
            if (backKey != null && currentBack != null && applyBack != null)
            {
                backItem = ColorMenuItem(Loc.Instance.Text("BackColor"), currentBack(),
                    (s, e) => PickColor("Spectrum", SkinKey(backKey), currentBack(), applyBack));

                menu.Items.Add(backItem);
            }

            menu.Items.Add(new Separator());
            menu.Items.Add(MakePointInfoItem());
            MenuItem? statsItem = null;
            if (withStats)
            {
                statsItem = MakeGraphStatsItem(false);
                menu.Items.Add(statsItem);
            }
            var largeItem = MakeLargeFontItem();
            menu.Items.Add(largeItem);

            // При каждом открытии подставляем актуальные цвета
            menu.Opened += (s, e) =>
            {
                UpdateColorSwatch(colorItem, current());
                if (backItem != null && currentBack != null) UpdateColorSwatch(backItem, currentBack());
                if (statsItem != null) statsItem.IsChecked = _spectrumStats;
                largeItem.IsChecked = GraphFonts.Large;
            };

            return menu;
        }

        // Меню только с цветом фона (осциллограф и т.п.)
        private ContextMenu MakeBackgroundMenu(string key, Func<SKColor> current, Action<SKColor> apply)
        {
            var menu = new ContextMenu();
            var item = ColorMenuItem(Loc.Instance.Text("BackColor"), current(),
                (s, e) => PickColor("Spectrum", SkinKey(key), current(), apply));

            menu.Items.Add(item);
            menu.Items.Add(new Separator());
            menu.Items.Add(MakePointInfoItem());

            menu.Opened += (s, e) => UpdateColorSwatch(item, current());

            return menu;
        }

        private static void UpdateColorSwatch(MenuItem item, SKColor color)
        {
            if (item.Tag is not Border swatch) return;

            swatch.Background = new SolidColorBrush(
                System.Windows.Media.Color.FromRgb(color.Red, color.Green, color.Blue));
        }

        // Обновить подпись цветового пункта меню, сохранив кубик текущего цвета
        private static void SetColorMenuItemText(MenuItem item, string text)
        {
            if (item.Header is not StackPanel panel) return;
            foreach (var child in panel.Children)
            {
                if (child is TextBlock tb)
                {
                    tb.Text = text;
                    return;
                }
            }
        }

        // Колесо мыши по цифровому индикатору частоты
        // Колесо мыши не меняет частоту во время передачи.
        private void BlockTuningWheel(object sender, MouseWheelEventArgs e)
        {
            if (_txState) e.Handled = true;
        }

        private void OnFrequencyWheel(ulong hz)
        {
            if (_txState) return;

            _lastFreqEdit = DateTime.Now;
            _bandExpect = null;

            if (_cat?.IsConnected == true)
            {
                // ручная настройка снимает защелку ±10 кГц
                ClearTuneShift();
                UpdateShiftButtons();

                // hz — частота на дисплее (LO + сдвиг), в устройство отправляем LO
                long lo = (long)hz - (long)Math.Round(_demod.CenterHz);
                lo = Math.Clamp(lo, 1_000_000L, 29_999_999L);

                _pendingLo = (ulong)lo;
                _pendingSince = DateTime.Now;

                _cat.CmdLoFreqSet((uint)lo);
                SyncFreeOffset();
            }
        }

        // ==================================================================
        // CAT
        // ==================================================================
        private void BtnConnect_Click(object sender, RoutedEventArgs e)
        {
            if (_cat?.IsConnected == true)
            {
                _cat.Disconnect();
                return;
            }

            TryConnect();
        }

        private void InitCatSettings()
        {
            CmbBaud.ItemsSource = BaudRates;
            if (!BaudRates.Contains(_baudRate)) _baudRate = 115200;
            CmbBaud.SelectedItem = _baudRate;

            ChkAutoConnect.IsChecked = _autoConnect;

            if (!string.IsNullOrEmpty(_savedPort) && CmbPort.ItemsSource is IEnumerable<string> ports)
            {
                var list = ports.ToList();
                if (list.Contains(_savedPort)) CmbPort.SelectedItem = _savedPort;
            }

            if (_autoConnect && !_tciClientMode)
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(TryConnect));
        }

        private void TryConnect()
        {
            if (_tciClientMode) return;
            if (_cat?.IsConnected == true) return;

            if (CmbPort.SelectedItem is not string port)
            {
                Log("COM-порт не выбран.");
                return;
            }

            _savedPort = port;
            IniFile.Set("CAT", "Port", port);

            var cat = new CAT();
            _cat = cat;
            cat.MessageReceived += OnCatMessage;
            cat.ConnectionStateChanged += OnCatState;

            int baud = _baudRate;
            Log($"Подключение к {port} @ {baud}…");
            Task.Run(() => cat.Connect(port, baud));
        }

        private void CmbBaud_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CmbBaud.SelectedItem is int baud)
            {
                _baudRate = baud;
                IniFile.Set("CAT", "Baud", baud);
            }
        }

        // Быстрый выбор диапазона в шапке
        private void CmbBand_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_tciClientMode) return;
            if (_txState) return;
            if (_bandInit) return;
            if (CmbBand.SelectedItem is not BandItem band) return;

            bool cat = _cat?.IsConnected == true;

            // Любительский диапазон при подключенном SDR: МК восстановит
            // последние сохраненные во флеше частоту и моду этого диапазона.
            if (band.CatBand > 0 && cat)
            {
                _demod.CenterHz = 0;
                ClearTuneShift();
                UpdateShiftButtons();

                // Ждем VFO из этого участка; устаревшие @STAT игнорируем
                _bandExpect = band;
                _bandExpectUntil = DateTime.Now.AddSeconds(3);

                _cat!.CmdBandSet(band.CatBand);
                return;
            }

            // Вещательный/CB (или SDR не подключен) — настраиваемся локально
            ApplyBandLocally(band, cat);
        }

        private void ApplyBandLocally(BandItem band, bool cat)
        {
            _demod.CenterHz = 0;
            ClearTuneShift();

            if (cat)
            {
                TuneDevice(band.FreqHz);
                _cat!.CmdModeSet(band.Mode);
            }
            else
            {
                _deviceLo = band.FreqHz;
            }

            SetDemodMode(band.Mode);

            UpdateDemodLabels();
            UpdateDemodBand();
            UpdateDemodInfo();
            UpdateFrequencyDisplay();
            UpdateShiftButtons();
            SyncFreeOffset();
            SaveTuneShift();
        }

        // Синхронизация списка диапазонов по текущей частоте настройки
        private void SyncBandByFrequency(ulong hz)
        {
            int idx = -1;

            for (int i = 0; i < BandList.Length; i++)
            {
                if (hz >= BandList[i].Low && hz < BandList[i].High)
                {
                    idx = i;
                    break;
                }
            }

            if (CmbBand.SelectedIndex == idx) return;

            _bandInit = true;
            CmbBand.SelectedIndex = idx;
            _bandInit = false;
        }

        private void ChkAutoConnect_Changed(object sender, RoutedEventArgs e)
        {
            _autoConnect = ChkAutoConnect.IsChecked == true;
            IniFile.Set("CAT", "AutoConnect", _autoConnect ? 1 : 0);
        }

        private void ChkAutoStart_Changed(object sender, RoutedEventArgs e)
        {
            _autoStart = ChkAutoStart.IsChecked == true;
            IniFile.Set("Audio", "AutoStart", _autoStart ? 1 : 0);
        }

        private void CmbPort_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CmbPort.SelectedItem is string port)
            {
                _savedPort = port;
                IniFile.Set("CAT", "Port", port);
            }
        }

        private void OnCatMessage(string msg)
        {
            Dispatcher.BeginInvoke(() =>
            {
                // Служебные ответы не засоряют общий лог, но в открытом
                // терминале их видно — иначе @GET TXSTAT выглядит «без ответа».
                bool quiet = msg.StartsWith("@STAT ", StringComparison.Ordinal) ||
                             msg.StartsWith("@UACIN ", StringComparison.Ordinal) ||
                             msg.StartsWith("@TXSTAT ", StringComparison.Ordinal);
                if (!quiet || _terminal != null)
                    Log("← " + msg);

                if (_flashCmdTcs != null &&
                    (msg.StartsWith("@ERR ", StringComparison.Ordinal) ||
                     (_flashCmdExpect.Length > 0 &&
                      msg.StartsWith(_flashCmdExpect, StringComparison.Ordinal))))
                {
                    _flashCmdTcs.TrySetResult(msg);
                }

                if (msg.StartsWith("[CAT Error]", StringComparison.Ordinal))
                    ShowCatError(msg);

                if (msg.StartsWith("@ID SDR_DEV", StringComparison.Ordinal))
                {
                    _deviceIdentified = true;
                    _deviceUnknown = false;
                    if (!_tciClientMode && BtnSdrParams != null) BtnSdrParams.IsEnabled = true;
                    if (!_tciClientMode && BtnTxSetup != null) BtnTxSetup.IsEnabled = true;
                    if (CmbBand != null) CmbBand.IsEnabled = true;
                    _txSetupWindow?.SetConnected(true);
                    UpdateDeviceInfo();
                }
                else if (msg.StartsWith("@VER ", StringComparison.Ordinal))
                {
                    string ver = msg[5..].Trim();
                    if (ver.Length > 0)
                    {
                        _deviceFw = ver;
                        _deviceIdentified = true;
                        if (BtnSdrParams != null) BtnSdrParams.IsEnabled = true;
                        if (BtnTxSetup != null) BtnTxSetup.IsEnabled = true;
                        if (CmbBand != null) CmbBand.IsEnabled = true;
                        _txSetupWindow?.SetConnected(true);
                    }

                    UpdateDeviceInfo();
                }
                else if (msg.StartsWith("@TXSTAT ", StringComparison.Ordinal))
                {
                    ParseTxStat(msg);
                    HandleTxStatWarning(msg);
                }

                ParseServiceStatus(msg);
                _txSetupWindow?.HandleCatMessage(msg);
            });
        }

        /// <summary>Показать окно для ошибки CAT (порт занят, не отвечает и т.п.).</summary>
        private void ShowCatError(string msg)
        {
            if (msg == _lastCatError && (DateTime.Now - _lastCatErrorAt).TotalSeconds < 5)
                return;

            _lastCatError = msg;
            _lastCatErrorAt = DateTime.Now;

            string text = msg;
            if (msg.Contains("is busy", StringComparison.OrdinalIgnoreCase))
                text += "\n\n" + Loc.Instance.Text("CatPortBusyHint");

            if (IsLoaded)
                MessageBox.Show(this, text, "CAT", MessageBoxButton.OK, MessageBoxImage.Warning);
            else
                MessageBox.Show(text, "CAT", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        /// <summary>
        /// Предупреждение как на стенде: маршрут USB UAC1 → SSB включён
        /// (например, его поднял WSJT-X первым TX) — звук с ПК уйдёт в эфир.
        /// Один раз за запуск приложения.
        /// </summary>
        private void HandleTxStatWarning(string msg)
        {
            if (_uacSsbWarned) return;
            if (!TryGetTxStatInt(msg, "UACSB", out int on) || on != 1) return;

            _uacSsbWarned = true;
            // Опрос TXSTAT не останавливаем: по нему обновляются AMP/PEAK
            // и источник TX в блоке АУДИО.

            if (!ShowUacSsbWarning())
            {
                // Выключить маршрут, но оставить автопуск (как uac3 на стенде).
                Cmd("@SET UACAUTO 1");
            }
        }

        private static bool TryGetTxStatInt(string msg, string key, out int value)
        {
            value = 0;
            string needle = key + "=";
            int i = msg.IndexOf(needle, StringComparison.Ordinal);
            if (i < 0) return false;

            i += needle.Length;
            int j = i;
            if (j < msg.Length && (msg[j] == '-' || msg[j] == '+')) j++;
            while (j < msg.Length && char.IsDigit(msg[j])) j++;

            return j > i &&
                   int.TryParse(msg[i..j], NumberStyles.Integer,
                                CultureInfo.InvariantCulture, out value);
        }

        /// <summary>true = оставить маршрут, false = выключить.</summary>
        private bool ShowUacSsbWarning()
        {
            bool keep = true;

            Window dlg = new Window
            {
                Title = "Маршрут SSB включён",
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.WidthAndHeight,
                ShowInTaskbar = false,
            };

            StackPanel root = new StackPanel { Margin = new Thickness(18) };
            root.Children.Add(new TextBlock
            {
                Text = "Маршрут USB UAC1 → SSB включён.\n" +
                       "Звук с ПК будет передан в эфир при нажатии PTT.\n\n" +
                       "«Да» — оставить включённым.\n" +
                       "«Нет» — выключить маршрут (автопуск сохранится).",
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 460,
            });

            StackPanel buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 16, 0, 0),
            };

            Button MakeButton(string text, bool value, bool isDefault, bool isCancel)
            {
                Button b = new Button
                {
                    Content = text,
                    MinWidth = 96,
                    Margin = new Thickness(8, 0, 0, 0),
                    Padding = new Thickness(10, 4, 10, 4),
                    IsDefault = isDefault,
                    IsCancel = isCancel,
                };
                b.Click += (s, e) => { keep = value; dlg.Close(); };
                return b;
            }

            buttons.Children.Add(MakeButton("Да", true, true, false));
            buttons.Children.Add(MakeButton("Нет", false, false, true));
            root.Children.Add(buttons);

            dlg.Content = root;
            dlg.ShowDialog();
            return keep;
        }

        private void OnCatState(bool connected)
        {
            if (_tciClientMode) connected = false;

            Dispatcher.BeginInvoke(() =>
            {
                // «Не наше устройство» — только при неудачной идентификации
                _deviceUnknown = !connected && (_cat?.NotOurDevice == true);
                _deviceIdentified = false;
                _deviceFw = "";
                _bandExpect = null;
                if (BtnSdrParams != null) BtnSdrParams.IsEnabled = connected && _deviceIdentified;
                if (BtnTxSetup != null) BtnTxSetup.IsEnabled = connected && _deviceIdentified;
                _txSetupWindow?.SetConnected(connected && _deviceIdentified);
                UpdateDeviceInfo();
                // Без CAT частота затенена и недоступна для колеса
                FreqDisplay.IsEnabled = connected;
                FreqDisplay.Opacity = connected ? 1.0 : 0.35;
                CmbBand.IsEnabled = connected && _deviceIdentified;

                // Настройки/коррекции имеют смысл только при связи с устройством
                CardCorrections.IsEnabled = connected;
                CardParameters.IsEnabled = connected;

                if (!connected) _pendingLo = null;
                else
                {
                    SyncFreeOffset();

                    // Сохраненная галка «Перейти на 9995 кГц (USB)»:
                    // при подключении действительно уходим на 9995 в USB
                    if (_xtalGoTo9995)
                    {
                        SetDemodMode("USB");
                        _cat?.CmdModeSet("USB");

                        _demod.CenterHz = 0;
                        ClearTuneShift();
                        UpdateDemodLabels();
                        UpdateDemodBand();
                        UpdateDemodInfo();
                        UpdateShiftButtons();

                        TuneFrequency(9995000UL);
                    }
                }

                UpdateButtons();
            });
        }

        private void ParseTxStat(string msg)
        {
            foreach (var token in msg[8..].TrimEnd(';').Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = token.IndexOf('=');
                if (eq <= 0) continue;
                if (!int.TryParse(token[(eq + 1)..], out int v)) continue;

                switch (token[..eq])
                {
                    case "BWH":   _txBwHigh = Math.Clamp(v, 200, 20000); break;
                    case "AMP":   _txAmp = v; break;
                    case "PEAK":  _txPeak = v; break;
                    case "TICK":  _txTick = v; break;
                    case "TON":   _txTone = v != 0; break;
                    case "UACSB": _txUac = v != 0; break;
                }
            }
        }

        private void ParseServiceStatus(string msg)
        {
            if (!msg.StartsWith("@STAT ", StringComparison.Ordinal)) return;

            int? statFtoff = null;
            bool? statFt = null;

            foreach (var token in msg[6..].TrimEnd(';').Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = token.IndexOf('=');
                if (eq <= 0) continue;

                string name = token[..eq];
                string value = token[(eq + 1)..];

                switch (name)
                {
                    case "VFO":
                        // VFO — центр комплексного спектра (LO синтезатора).
                        // Не «откатываем» частоту, пока пользователь крутит колесо:
                        // ответ @STAT мог быть сформирован до нашей команды FA.
                        if (ulong.TryParse(value, out ulong lo))
                        {
                            // После выбора диапазона принимаем только VFO
                            // из его участка — иначе старый @STAT вернет список назад
                            if (_bandExpect != null)
                            {
                                if (DateTime.Now > _bandExpectUntil)
                                {
                                    _bandExpect = null;
                                }
                                else
                                {
                                    bool inBand = lo >= _bandExpect.Low && lo < _bandExpect.High;
                                    if (!inBand) break;

                                    _bandExpect = null;
                                    _pendingLo = null;
                                    _deviceLo = lo;

                                    if (_shiftMode == ShiftMode.Center) _baseLo = lo;
                                    UpdateFrequencyDisplay();
                                    break;
                                }
                            }

                            bool accept = false;

                            if (_pendingLo is ulong want)
                            {
                                bool confirmed = lo == want;
                                bool stale = (DateTime.Now - _pendingSince).TotalMilliseconds > 2000;

                                if (confirmed || stale)
                                {
                                    _pendingLo = null;
                                    accept = true;
                                }
                            }
                            else if ((DateTime.Now - _lastFreqEdit).TotalMilliseconds > 800)
                            {
                                accept = true;
                            }

                            if (accept)
                            {
                                _deviceLo = lo;

                                // В режиме «В центр» база — это сам VFO
                                if (_shiftMode == ShiftMode.Center) _baseLo = lo;

                                UpdateFrequencyDisplay();
                            }
                        }
                        break;
                    case "MODE":
                        SetDemodMode(value);
                        break;
                    case "FTOFF":
                        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ftoff))
                            statFtoff = ftoff;
                        break;
                    case "BAND":
                        // Список диапазонов синхронизируется по частоте (UpdateFrequencyDisplay)
                        break;
                    case "AUDIO":
                    {
                        bool demod = value == "1";
                        SetSdrAudioMode(demod);
                        SetCheckState(ChkAudioIq, demod ? "0" : "1");
                        break;
                    }
                    case "TX":
                    {
                        bool wasTx = _txState;
                        _txState = value == "1";

                        // Поток RX после передачи возобновляется не мгновенно:
                        // сбрасываем метку, чтобы watchdog не сработал по старой.
                        if (wasTx && !_txState)
                            Interlocked.Exchange(ref _lastSamplesTicks, DateTime.UtcNow.Ticks);

                        // После передачи — чистый старт приема (без хвостов фильтров)
                        if (wasTx && !_txState) _demod.Reset();

                        UpdateButtons();
                        break;
                    }

                    case "AMP":
                        if (DateTime.Now >= _ampHoldUntil && DateTime.Now >= _ampEditUntil &&
                            !TxtAmp.IsKeyboardFocusWithin &&
                            double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double amp))
                            TxtAmp.Text = NumText.Format(amp, "F3", 3);
                        break;

                    case "AMPC":
                        SetCheckState(ChkAmpCorr, value);
                        break;

                    case "PH":
                        if (DateTime.Now >= _phHoldUntil && DateTime.Now >= _phEditUntil &&
                            !TxtPh.IsKeyboardFocusWithin &&
                            double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double ph))
                            TxtPh.Text = NumText.Format(ph, "F4", 4);
                        break;

                    case "PHC":
                        SetCheckState(ChkPhCorr, value);
                        break;

                    case "DC":
                        SetCheckState(ChkDcCorr, value);
                        break;

                    case "SWAPIQ":
                        SetCheckState(ChkSwapIq, value);
                        break;

                    case "SWAPENC":
                        SetCheckState(ChkSwapEnc, value);
                        break;

                    case "NOTCH":
                        SetCheckState(ChkNotch, value);
                        break;

                    case "AGC":
                        SetCheckState(ChkAgc, value);
                        SetCheckState(ChkAgcParams, value);
                        break;

                    case "XTAL":
                        if (DateTime.Now >= _xtalHoldUntil && DateTime.Now >= _xtalEditUntil &&
                            !TxtXtall.IsKeyboardFocusWithin && ulong.TryParse(value, out ulong xt))
                            TxtXtall.Text = xt.ToString(CultureInfo.InvariantCulture);
                        break;

                    case "DRV":
                        if (int.TryParse(value, out int drv) && drv >= 0x4C && drv <= 0x4F)
                        {
                            _uiUpdating = true;
                            CmbDrv.SelectedIndex = drv - 0x4C;
                            _uiUpdating = false;
                        }
                        break;

                    case "XLOAD":
                        if (int.TryParse(value, out int xload) &&
                            (xload == 0x40 || xload == 0x80 || xload == 0xC0))
                        {
                            _uiUpdating = true;
                            CmbXtalLoad.SelectedIndex = xload switch { 0x40 => 0, 0x80 => 1, _ => 2 };
                            _uiUpdating = false;
                        }
                        break;

                    case "SMETR":
                        if (DateTime.Now >= _smetrHoldUntil && DateTime.Now >= _smetrEditUntil &&
                            int.TryParse(value, out int smetrVal))
                            _sdrSMetr = smetrVal;
                        break;

                    case "SMODE":
                        if (DateTime.Now >= _smeterModeHoldUntil &&
                            int.TryParse(value, out int smodeVal) &&
                            (smodeVal == 0 || smodeVal == 1))
                            _sdrSMeterMode = smodeVal;
                        break;

                    case "SHOLD":
                        if (DateTime.Now >= _smeterHoldHoldUntil &&
                            int.TryParse(value, out int sholdVal) &&
                            (sholdVal == 0 || sholdVal == 1))
                            _sdrSMeterPeakHold = sholdVal;
                        break;

                    case "FFTSIZE":
                        if (DateTime.Now >= _wfFftHoldUntil &&
                            int.TryParse(value, out int fftSizeVal) &&
                            Array.IndexOf(WfFftSizes, fftSizeVal) >= 0)
                            _sdrWfFft = fftSizeVal;
                        break;

                    case "PLOTTOP":
                        if (DateTime.Now >= _plotTopHoldUntil && DateTime.Now >= _plotTopEditUntil &&
                            int.TryParse(value, out int plotTopVal))
                            _sdrPlotTop = plotTopVal;
                        break;

                    case "PLOTRANGE":
                        if (DateTime.Now >= _plotRangeHoldUntil && DateTime.Now >= _plotRangeEditUntil &&
                            int.TryParse(value, out int plotRangeVal))
                            _sdrPlotRange = plotRangeVal;
                        break;

                    case "WFSPD":
                        if (DateTime.Now >= _wfSpeedHoldUntil &&
                            int.TryParse(value, out int wfSpeedVal) &&
                            wfSpeedVal >= 0 && wfSpeedVal <= 2)
                            _sdrWfSpeed = wfSpeedVal;
                        break;

                    case "BKL":
                        if (int.TryParse(value, out int bklVal))
                            _sdrBacklight = bklVal != 0 ? 1 : 0;
                        break;

                    case "SETUPMODE":
                        if (DateTime.Now >= _setupModeHoldUntil)
                            SetCheckState(ChkSetupMode, value);
                        break;

                    case "TIM8":
                        SetCheckState(ChkTim8, value);
                        break;

                    case "TIM15":
                        SetCheckState(ChkTim15, value);
                        break;

                    case "FT":
                        statFt = value == "1";
                        SetCheckState(ChkFree, value);
                        break;
                }
            }

            if (statFt.HasValue)
                ApplyDeviceFreeTune(statFt.Value, statFtoff ?? 0);

            // Сводка параметров МК — раз в принятый @STAT
            UpdateSdrParamFields();
        }

        private void Mode_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: string mode }) return;

            // FM/NFM с кнопки моды не переключаем: у FM своя пара пресетов полосы.
            SetDemodMode(mode, forceBandwidth: true);
            if (_cat?.IsConnected == true) _cat.CmdModeSet(mode);
        }

        // ==================================================================
        // Демодуляция
        // ==================================================================
        private static float MaxBandwidthForMode(DemodMode mode) => mode switch
        {
            DemodMode.CW => 1000f,
            DemodMode.AM => 10000f,
            DemodMode.FM => 12500f,
            _ => 3500f
        };

        private void SyncPassbandSliders()
        {
            if (SldBwLow == null) return;
            if (SldBw != null)
            {
                SldBw.Minimum = MinBandwidthForMode(_demod.Mode);
                SldBw.Maximum = MaxBandwidthForMode(_demod.Mode);
            }

            bool old = _passInit;
            _passInit = true;
            try
            {
                float high = Math.Clamp(_demod.BandwidthHz, MinBandwidthForMode(_demod.Mode),
                                        MaxBandwidthForMode(_demod.Mode));
                float maxLow = Math.Max(0f, high - 50f);
                SldBwLow.Maximum = maxLow;
                SldBwLow.Value = Math.Clamp(_passLowHz, 0f, maxLow);
            }
            finally
            {
                _passInit = old;
            }
        }

        private void SldBw_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            // При перетаскивании бегунка — шаг 100 Гц.
            if (_bwDragging)
            {
                double snapped = Math.Clamp(Math.Round(e.NewValue / 100.0) * 100.0,
                                            SldBw.Minimum, SldBw.Maximum);
                if (Math.Abs(snapped - e.NewValue) > 0.001)
                {
                    SldBw.Value = snapped;
                    return;
                }
            }

            float high = (float)Math.Clamp(e.NewValue, MinBandwidthForMode(_demod.Mode),
                                           MaxBandwidthForMode(_demod.Mode));
            _demod.BandwidthHz = high;

            float maxLow = Math.Max(0f, high - 50f);
            if (_passLowHz > maxLow) _passLowHz = maxLow;
            _demod.PassLowHz = _passLowHz;

            UpdateDemodLabels();
            UpdateDemodBand();
            UpdateAudioPassband();
            UpdateBwPresetHighlight();
        }

        private void SldBwLow_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_passInit) return;

            // При перетаскивании бегунка — шаг 100 Гц.
            if (_bwLowDragging)
            {
                double snapped = Math.Clamp(Math.Round(e.NewValue / 100.0) * 100.0,
                                            SldBwLow.Minimum, SldBwLow.Maximum);
                if (Math.Abs(snapped - e.NewValue) > 0.001)
                {
                    SldBwLow.Value = snapped;
                    return;
                }
            }

            float high = Math.Max(MinBandwidthForMode(_demod.Mode), _demod.BandwidthHz);
            _passLowHz = Math.Clamp((float)e.NewValue, 0f, Math.Max(0f, high - 50f));
            _demod.PassLowHz = _passLowHz;

            SyncPassbandSliders();
            UpdateDemodLabels();
            UpdateDemodBand();
            UpdateAudioPassband();
            IniFile.Set("Demod", "PassLowHz", _passLowHz);
            UpdateBwPresetHighlight();
        }

        private void AttachCwPitchDragSnap()
        {
            AttachSliderDragSnap(SldBw, v => _bwDragging = v);
            AttachSliderDragSnap(SldBwLow, v => _bwLowDragging = v);
            AttachSliderDragSnap(SldAudioScopeTime, v => _audioScopeTimeDragging = v);
            AttachSliderDragSnap(SldAudioScopeSens, v => _audioScopeSensDragging = v);
            AttachSliderDragSnap(SldSpecSmooth, v => _specSmoothDragging = v);
            AttachSliderDragSnap(SldAudioSmooth, v => _audioSmoothDragging = v);
            AttachSliderDragSnap(SldAudioSpan, v => _audioSpanDragging = v);
            AttachSliderDragSnap(SldAudioRange, v => _audioRangeDragging = v);
            AttachSliderDragSnap(SldAudioRef, v => _audioRefDragging = v);
            AttachSliderDragSnap(SldWfRef, v => _wfRefDragging = v);
            AttachSliderDragSnap(SldWfRange, v => _wfRangeDragging = v);
            AttachSliderDragSnap(SldSpecRef, v => _specRefDragging = v);
            AttachSliderDragSnap(SldSpecRange, v => _specRangeDragging = v);
            AttachSliderDragSnap(SldIqRef, v => _iqRefDragging = v);
            AttachSliderDragSnap(SldIqRange, v => _iqRangeDragging = v);
        }

        private static void AttachSliderDragSnap(Slider slider, Action<bool> setDragging)
        {
            slider.ApplyTemplate();
            var thumb = FindVisualChild<Thumb>(slider);
            if (thumb == null) return;

            thumb.DragStarted += (_, _) => setDragging(true);
            thumb.DragCompleted += (_, _) => setDragging(false);
        }

        private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            int n = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < n; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T match) return match;
                var found = FindVisualChild<T>(child);
                if (found != null) return found;
            }
            return null;
        }

        // Кнопки-пресеты полосы под ползунком: свой набор для каждой моды
        private void BtnBwPreset_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: int idx }) return;

            DemodMode mode = _demod.Mode;
            int mi = (int)mode;
            if (mi < 0 || mi >= _bwPresetLow.Length) return;
            if (idx < 0 || idx >= _bwPresetLow[mi].Length) return;

            ApplyBandwidthPreset(_bwPresetLow[mi][idx], _bwPresetHigh[mi][idx]);
        }

        private void ApplyBandwidthPreset(double rawLow, double rawHigh)
        {
            DemodMode mode = _demod.Mode;
            float minBw = MinBandwidthForMode(mode);
            float maxBw = MaxBandwidthForMode(mode);
            float low = (float)Math.Clamp(rawLow, 0, 14950);
            float high = (float)Math.Clamp(rawHigh, minBw, maxBw);
            if (high < low + 50f) high = Math.Min(maxBw, low + 50f);
            if (low > high - 50f) low = Math.Max(0f, high - 50f);

            _passLowHz = low;
            _demod.BandwidthHz = high;
            _demod.PassLowHz = low;
            SldBw.Minimum = minBw;
            _passInit = true;
            SldBw.Value = high;
            _passInit = false;

            SyncPassbandSliders();
            UpdateDemodLabels();
            UpdateDemodBand();
            UpdateAudioPassband();
            IniFile.Set("Demod", "PassLowHz", low);
            IniFile.Set("Demod", "Bandwidth", high);
            UpdateBwPresetHighlight();
        }

        private void InitBwPresetButtons()
        {
            UpdateBwPresetButtons();
        }

        private static string FormatBandWidth(double widthHz)
        {
            if (widthHz < 1000.0)
                return Math.Round(widthHz).ToString("0", CultureInfo.InvariantCulture);
            return (widthHz / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + "k";
        }

        private void UpdateBwPresetButtons()
        {
            if (BwPresetGrid == null) return;

            int mi = (int)_demod.Mode;
            if (mi < 0 || mi >= _bwPresetLow.Length) return;

            double[] lows = _bwPresetLow[mi];
            double[] highs = _bwPresetHigh[mi];
            int count = highs.Length;

            BwPresetGrid.Columns = Math.Max(1, count);
            BwPresetGrid.Children.Clear();

            string hz = Loc.Instance.Text("Hz");
            for (int i = 0; i < count; i++)
            {
                double low = lows[i];
                double high = highs[i];
                var b = new Button
                {
                    Content = FormatBandWidth(high - low),
                    Tag = i,
                    Style = (Style)FindResource("FlatButton"),
                    Padding = new Thickness(0),
                    Height = 26,
                    FontSize = 11,
                    Margin = new Thickness(0, 0, i == count - 1 ? 0 : 2, 0),
                    ToolTip =
                        $"{Loc.Instance.Text("PassLow")}: {Math.Round(low):0} {hz}\n" +
                        $"{Loc.Instance.Text("PassHigh")}: {Math.Round(high):0} {hz}"
                };
                int presetIndex = i;
                b.Click += BtnBwPreset_Click;
                b.MouseRightButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    OpenBwPresetWindow(presetIndex);
                };
                BwPresetGrid.Children.Add(b);
            }

            UpdateBwPresetHighlight();
        }

        private bool IsBwPresetActive(double low, double high)
        {
            if (Math.Abs(_demod.BandwidthHz - high) >= 1.0) return false;
            if (_demod.Mode is DemodMode.LSB or DemodMode.USB)
                return Math.Abs(_passLowHz - low) < 1.0;
            return true;
        }

        private void UpdateBwPresetHighlight()
        {
            if (BwPresetGrid == null) return;

            int mi = (int)_demod.Mode;
            if (mi < 0 || mi >= _bwPresetLow.Length) return;
            double[] lows = _bwPresetLow[mi];
            double[] highs = _bwPresetHigh[mi];

            Brush activeBg = (Brush)FindResource("AccentDarkBrush");
            Brush inactiveBg = (Brush)FindResource("PanelAltBrush");
            Brush inactiveFg = (Brush)FindResource("TextBrush");

            foreach (var child in BwPresetGrid.Children)
            {
                if (child is not Button b || b.Tag is not int idx) continue;
                bool active = idx >= 0 && idx < highs.Length &&
                              IsBwPresetActive(lows[idx], highs[idx]);
                b.Background = active ? activeBg : inactiveBg;
                b.Foreground = active ? Brushes.White : inactiveFg;
            }
        }

        private void OpenBwPresetWindow(int idx)
        {
            DemodMode mode = _demod.Mode;
            int mi = (int)mode;
            if (mi < 0 || mi >= _bwPresetLow.Length) return;
            double[] lows = _bwPresetLow[mi];
            double[] highs = _bwPresetHigh[mi];
            if (idx < 0 || idx >= lows.Length) return;

            bool isCw = mode == DemodMode.CW;
            bool showLow = mode is DemodMode.LSB or DemodMode.USB;
            double minHigh = MinBandwidthForMode(mode);
            double maxHigh = MaxBandwidthForMode(mode);
            double curLow = Math.Clamp(lows[idx], 0, 14950);
            double curHigh = Math.Clamp(highs[idx], Math.Max(minHigh, curLow + 50), maxHigh);
            if (curLow > curHigh - 50) curLow = Math.Max(0, curHigh - 50);
            string hz = Loc.Instance.Text("Hz");

            var win = new Window
            {
                Title = Loc.Instance.Text("BwPresetTitle"),
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.Height,
                Width = 380,
                ShowInTaskbar = false,
                FontFamily = new FontFamily("Segoe UI"),
            };
            win.SetResourceReference(Window.BackgroundProperty, "BgBrush");
            win.SetResourceReference(Window.ForegroundProperty, "TextBrush");

            var root = new StackPanel { Margin = new Thickness(18) };

            var lowLabel = new TextBlock { Margin = new Thickness(0, 0, 0, 4) };
            var lowSlider = new Slider
            {
                Minimum = 0,
                Maximum = Math.Max(0, curHigh - 50),
                Value = curLow,
                SmallChange = 1,
                LargeChange = 10,
                IsMoveToPointEnabled = false,
            };

            var highLabel = new TextBlock { Margin = new Thickness(0, showLow ? 14 : 0, 0, 4) };
            var highSlider = new Slider
            {
                Minimum = Math.Min(maxHigh, Math.Max(minHigh, curLow + 50)),
                Maximum = maxHigh,
                Value = curHigh,
                SmallChange = 1,
                LargeChange = 10,
                IsMoveToPointEnabled = false,
            };

            var widthLabel = new TextBlock { Margin = new Thickness(0, 14, 0, 0) };

            TextBlock? pitchLabel = null;
            Slider? pitchSlider = null;
            if (isCw)
            {
                pitchLabel = new TextBlock { Margin = new Thickness(0, 14, 0, 4) };
                pitchSlider = new Slider
                {
                    Minimum = 300,
                    Maximum = 1000,
                    Value = Math.Clamp(_demod.CwPitchHz, 300f, 1000f),
                    SmallChange = 10,
                    LargeChange = 50,
                    IsMoveToPointEnabled = false,
                };
            }

            if (showLow)
            {
                root.Children.Add(lowLabel);
                root.Children.Add(lowSlider);
            }
            root.Children.Add(highLabel);
            root.Children.Add(highSlider);
            if (showLow) root.Children.Add(widthLabel);
            if (pitchLabel != null && pitchSlider != null)
            {
                root.Children.Add(pitchLabel);
                root.Children.Add(pitchSlider);
            }

            bool updating = false;
            bool lowDragging = false;
            bool highDragging = false;
            bool pitchDragging = false;

            void UpdateLabels()
            {
                int low = (int)Math.Round(lowSlider.Value);
                int high = (int)Math.Round(highSlider.Value);
                lowLabel.Text = $"{Loc.Instance.Text("PassLow")}: {low} {hz}";
                if (!showLow)
                {
                    // Для CW/FM/AM ползунок задаёт только ширину полосы.
                    highLabel.Text = $"{Loc.Instance.Text("Bandwidth")}: {high} {hz}";
                }
                else
                {
                    highLabel.Text = $"{Loc.Instance.Text("PassHigh")}: {high} {hz}";
                    widthLabel.Text = $"{Loc.Instance.Text("Bandwidth")}: {high - low} {hz}";
                }
                if (pitchLabel != null && pitchSlider != null)
                    pitchLabel.Text = $"{Loc.Instance.Text("CwPitch")}: {pitchSlider.Value:0} {hz}";
            }

            // Пока окно открыто, текущие значения сразу применяются к демодулятору,
            // чтобы изменения было видно на аудио-спектре.
            void ApplyCurrent()
            {
                ApplyBandwidthPreset(lowSlider.Value, highSlider.Value);
            }

            lowSlider.ValueChanged += (_, _) =>
            {
                if (updating) return;
                if (lowDragging)
                {
                    double snapped = Math.Clamp(Math.Round(lowSlider.Value / 100.0) * 100.0,
                                                lowSlider.Minimum, lowSlider.Maximum);
                    if (Math.Abs(snapped - lowSlider.Value) > 0.001)
                    {
                        lowSlider.Value = snapped;
                        return;
                    }
                }
                updating = true;
                int low = (int)Math.Round(lowSlider.Value);
                double highMin = Math.Min(maxHigh, Math.Max(minHigh, low + 50));
                highSlider.Minimum = highMin;
                if (highSlider.Value < highMin) highSlider.Value = highMin;
                UpdateLabels();
                updating = false;
                ApplyCurrent();
            };

            highSlider.ValueChanged += (_, _) =>
            {
                if (updating) return;
                if (highDragging)
                {
                    double snapped = Math.Clamp(Math.Round(highSlider.Value / 100.0) * 100.0,
                                                highSlider.Minimum, highSlider.Maximum);
                    if (Math.Abs(snapped - highSlider.Value) > 0.001)
                    {
                        highSlider.Value = snapped;
                        return;
                    }
                }
                updating = true;
                int high = (int)Math.Round(highSlider.Value);
                double lowMax = Math.Max(0, high - 50);
                lowSlider.Maximum = lowMax;
                if (lowSlider.Value > lowMax) lowSlider.Value = lowMax;
                UpdateLabels();
                updating = false;
                ApplyCurrent();
            };

            // Колесо: ±1 (с Ctrl ±100)
            void OnPresetWheel(object sender, MouseWheelEventArgs e)
            {
                if (sender is not Slider s) return;
                double step = (Keyboard.Modifiers & ModifierKeys.Control) != 0 ? 100.0 : 1.0;
                s.Value = Math.Clamp(s.Value + (e.Delta > 0 ? step : -step), s.Minimum, s.Maximum);
                e.Handled = true;
            }

            // Клик по дорожке: ±10 (с Ctrl ±100)
            void OnPresetClick(object sender, MouseButtonEventArgs e)
            {
                if (sender is not Slider s) return;
                if (IsThumbClick(e.OriginalSource as DependencyObject)) return;

                double step = (Keyboard.Modifiers & ModifierKeys.Control) != 0 ? 100.0 : 10.0;
                double fraction = s.ActualWidth > 0 ? e.GetPosition(s).X / s.ActualWidth : 0.5;
                double target = s.Minimum + fraction * (s.Maximum - s.Minimum);
                double dir = target >= s.Value ? 1.0 : -1.0;
                s.Value = Math.Clamp(s.Value + dir * step, s.Minimum, s.Maximum);
                e.Handled = true;
            }

            lowSlider.PreviewMouseWheel += OnPresetWheel;
            highSlider.PreviewMouseWheel += OnPresetWheel;
            lowSlider.PreviewMouseLeftButtonDown += OnPresetClick;
            highSlider.PreviewMouseLeftButtonDown += OnPresetClick;

            if (pitchSlider != null)
            {
                pitchSlider.ValueChanged += (_, _) =>
                {
                    if (updating) return;
                    if (pitchDragging)
                    {
                        double snapped = Math.Clamp(Math.Round(pitchSlider.Value / 10.0) * 10.0,
                                                    pitchSlider.Minimum, pitchSlider.Maximum);
                        if (Math.Abs(snapped - pitchSlider.Value) > 0.001)
                        {
                            pitchSlider.Value = snapped;
                            return;
                        }
                    }
                    _demod.CwPitchHz = (float)Math.Clamp(Math.Round(pitchSlider.Value), 300.0, 1000.0);
                    UpdateLabels();
                    UpdateDemodLabels();
                    UpdateAudioPassband();
                    IniFile.Set("Demod", "CwPitchHz", _demod.CwPitchHz);
                };
                pitchSlider.PreviewMouseWheel += (_, e) =>
                {
                    double step = (Keyboard.Modifiers & ModifierKeys.Control) != 0 ? 100.0 : 10.0;
                    pitchSlider.Value = Math.Clamp(pitchSlider.Value + (e.Delta > 0 ? step : -step),
                                                   pitchSlider.Minimum, pitchSlider.Maximum);
                    e.Handled = true;
                };
                pitchSlider.PreviewMouseLeftButtonDown += OnPresetClick;
            }

            UpdateLabels();
            ApplyCurrent();

            static T? FindPresetThumb<T>(DependencyObject parent) where T : DependencyObject
            {
                int n = VisualTreeHelper.GetChildrenCount(parent);
                for (int i = 0; i < n; i++)
                {
                    var child = VisualTreeHelper.GetChild(parent, i);
                    if (child is T match) return match;
                    var found = FindPresetThumb<T>(child);
                    if (found != null) return found;
                }
                return null;
            }

            win.Loaded += (_, _) =>
            {
                var sliders = new List<(Slider, Action<bool>)>
                {
                    (highSlider, v => highDragging = v),
                };
                if (showLow) sliders.Add((lowSlider, v => lowDragging = v));
                if (pitchSlider != null) sliders.Add((pitchSlider, v => pitchDragging = v));

                foreach (var (slider, setDragging) in sliders)
                {
                    slider.ApplyTemplate();
                    var thumb = FindPresetThumb<Thumb>(slider);
                    if (thumb == null) continue;

                    var set = setDragging;
                    thumb.DragStarted += (_, _) => set(true);
                    thumb.DragCompleted += (_, _) => set(false);
                }
            };

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 16, 0, 0),
            };

            var okButton = new Button
            {
                Content = Loc.Instance.Text("Close"),
                MinWidth = 96,
                Padding = new Thickness(12, 5, 12, 5),
                IsDefault = true,
                IsCancel = true,
            };
            okButton.SetResourceReference(FrameworkElement.StyleProperty, "FlatButton");
            okButton.Click += (_, _) => win.Close();
            buttons.Children.Add(okButton);
            root.Children.Add(buttons);

            win.Content = root;
            win.Closed += (_, _) =>
            {
                int low = Math.Clamp((int)Math.Round(lowSlider.Value), 0, 14950);
                int high = Math.Clamp((int)Math.Round(highSlider.Value), (int)minHigh, (int)maxHigh);
                if (high < low + 50) high = Math.Min((int)maxHigh, low + 50);
                if (low > high - 50) low = Math.Max(0, high - 50);

                lows[idx] = low;
                highs[idx] = high;
                SaveBwPresetAssignments();
                ApplyBandwidthPreset(low, high);
                UpdateBwPresetButtons();
            };
            win.ShowDialog();
        }

        private static double[][] CreateBwPresetBounds(bool high)
        {
            var all = new double[BwPresetDefaults.Length][];
            for (int m = 0; m < all.Length; m++)
            {
                double[] d = BwPresetDefaults[m];
                all[m] = new double[d.Length];
                if (high)
                {
                    for (int i = 0; i < d.Length; i++)
                        all[m][i] = d[i];
                }
            }
            return all;
        }

        private static void ParseBwPresetAssignments(double[] target, string saved)
        {
            if (string.IsNullOrWhiteSpace(saved)) return;
            string[] parts = saved.Split(',');
            for (int i = 0; i < target.Length && i < parts.Length; i++)
            {
                if (double.TryParse(parts[i].Trim(), NumberStyles.Float,
                                    CultureInfo.InvariantCulture, out double v))
                    target[i] = v;
            }
        }

        private void SaveBwPresetAssignments()
        {
            for (int m = 0; m < BwPresetModes.Length; m++)
            {
                int mi = (int)BwPresetModes[m];
                double[] lows = _bwPresetLow[mi];
                double[] highs = _bwPresetHigh[mi];
                var lowText = new string[lows.Length];
                var highText = new string[highs.Length];
                for (int i = 0; i < lows.Length; i++)
                {
                    lowText[i] = Math.Round(lows[i]).ToString("0", CultureInfo.InvariantCulture);
                    highText[i] = Math.Round(highs[i]).ToString("0", CultureInfo.InvariantCulture);
                }
                string modeName = BwPresetModes[m].ToString();
                IniFile.Set("UI", "BwPresetLowHz_" + modeName, string.Join(",", lowText));
                IniFile.Set("UI", "BwPresetHighHz_" + modeName, string.Join(",", highText));
            }
        }

        private void LoadBwPresetAssignments()
        {
            for (int m = 0; m < BwPresetModes.Length; m++)
            {
                int mi = (int)BwPresetModes[m];
                double[] defaults = BwPresetDefaults[mi];
                for (int i = 0; i < _bwPresetLow[mi].Length; i++)
                {
                    _bwPresetLow[mi][i] = 0;
                    _bwPresetHigh[mi][i] = defaults[i];
                }
            }

            bool[] loaded = new bool[BwPresetDefaults.Length];
            for (int m = 0; m < BwPresetModes.Length; m++)
            {
                int mi = (int)BwPresetModes[m];
                string modeName = BwPresetModes[m].ToString();
                string savedLow = IniFile.Get("UI", "BwPresetLowHz_" + modeName, "");
                string savedHigh = IniFile.Get("UI", "BwPresetHighHz_" + modeName, "");
                if (string.IsNullOrWhiteSpace(savedLow) && string.IsNullOrWhiteSpace(savedHigh))
                    continue;
                ParseBwPresetAssignments(_bwPresetLow[mi], savedLow);
                ParseBwPresetAssignments(_bwPresetHigh[mi], savedHigh);
                loaded[mi] = true;
            }

            // Однократная миграция старых общих ключей [UI] BwPresetLowHz/BwPresetHighHz:
            // при первом запуске дублируем их в LSB/USB/CW.
            string oldLow = IniFile.Get("UI", "BwPresetLowHz", "");
            string oldHigh = IniFile.Get("UI", "BwPresetHighHz", "");
            bool migrated = false;
            if (!string.IsNullOrWhiteSpace(oldLow) || !string.IsNullOrWhiteSpace(oldHigh))
            {
                double[] oldDefaultHigh = { 500, 2400, 2700, 3000, 6000, 10000 };
                foreach (var mode in new[] { DemodMode.LSB, DemodMode.USB, DemodMode.CW })
                {
                    int mi = (int)mode;
                    if (loaded[mi]) continue;
                    for (int i = 0; i < _bwPresetLow[mi].Length && i < oldDefaultHigh.Length; i++)
                    {
                        _bwPresetLow[mi][i] = 0;
                        _bwPresetHigh[mi][i] = oldDefaultHigh[i];
                    }
                    ParseBwPresetAssignments(_bwPresetLow[mi], oldLow);
                    ParseBwPresetAssignments(_bwPresetHigh[mi], oldHigh);
                    migrated = true;
                }
            }

            // Однократная миграция порядка кнопок FM: было 12.5k/6k, стало 6k/12.5k.
            int fmIndex = (int)DemodMode.FM;
            if (loaded[fmIndex] && IniFile.GetInt("UI", "BwPresetFmOrderSwapped", 0) == 0 &&
                _bwPresetHigh[fmIndex].Length == 2 &&
                Math.Abs(_bwPresetHigh[fmIndex][0] - 12500) < 0.5 &&
                Math.Abs(_bwPresetHigh[fmIndex][1] - 6000) < 0.5)
            {
                (_bwPresetHigh[fmIndex][0], _bwPresetHigh[fmIndex][1]) =
                    (_bwPresetHigh[fmIndex][1], _bwPresetHigh[fmIndex][0]);
                migrated = true;
            }
            IniFile.Set("UI", "BwPresetFmOrderSwapped", 1);

            for (int m = 0; m < BwPresetModes.Length; m++)
            {
                int mi = (int)BwPresetModes[m];
                double minHigh = MinBandwidthForMode(BwPresetModes[m]);
                for (int i = 0; i < _bwPresetLow[mi].Length; i++)
                {
                    double low = Math.Clamp(_bwPresetLow[mi][i], 0, 14950);
                    double high = Math.Clamp(_bwPresetHigh[mi][i], minHigh, 15000);
                    if (high < low + 50) high = Math.Min(15000, low + 50);
                    if (low > high - 50) low = Math.Max(0, high - 50);
                    _bwPresetLow[mi][i] = low;
                    _bwPresetHigh[mi][i] = high;
                }
            }

            if (migrated) SaveBwPresetAssignments();
        }

        // ==================================================================
        // Шаг перестройки по панораме (свой для каждой моды)
        // ==================================================================
        private int GetModeTuneStepHz(DemodMode mode)
        {
            int idx = Array.IndexOf(TuneStepModes, mode);
            return idx >= 0 ? _modeTuneStepHz[idx] : 100;
        }

        private int CurrentTuneStepHz => GetModeTuneStepHz(_demod.Mode);

        private void LoadModeTuneSteps()
        {
            for (int i = 0; i < TuneStepModes.Length; i++)
            {
                double v = IniFile.GetDouble("UI", "TuneStep" + TuneStepModes[i], 100.0);
                if (double.IsNaN(v) || double.IsInfinity(v)) v = 100.0;
                _modeTuneStepHz[i] = (int)Math.Clamp(Math.Round(v, MidpointRounding.AwayFromZero),
                                                     MinTuneStepHz, MaxTuneStepHz);
            }
            _tuneStepCtrlMul = IniFile.GetInt("UI", "TuneStepCtrlMul", 0) != 0;
        }

        private void SaveModeTuneSteps()
        {
            for (int i = 0; i < TuneStepModes.Length; i++)
                IniFile.Set("UI", "TuneStep" + TuneStepModes[i], _modeTuneStepHz[i]);
            IniFile.Set("UI", "TuneStepCtrlMul", _tuneStepCtrlMul ? 1 : 0);
        }

        // ПКМ по кнопке моды — окно настройки шага перестройки
        private void InitModeButtons()
        {
            if (ModeButtons == null) return;

            foreach (var child in ModeButtons.Children)
            {
                if (child is not Button b || b.Tag is not string tag) continue;
                if (!Enum.TryParse<DemodMode>(tag, ignoreCase: true, out var mode)) continue;

                b.ContextMenu = null;
                b.MouseRightButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    OpenTuneStepWindow(mode);
                };
            }
        }

        private void OpenTuneStepWindow(DemodMode mode)
        {
            int idx = Array.IndexOf(TuneStepModes, mode);
            if (idx < 0) return;

            int current = Math.Clamp(_modeTuneStepHz[idx], MinTuneStepHz, MaxTuneStepHz);
            Brush normalBorder = (Brush)FindResource("BorderBrush");
            Brush warnBorder = (Brush)FindResource("WarnBrush");

            var win = new Window
            {
                Title = $"{Loc.Instance.Text("TuneStepTitle")} — {mode}",
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.Height,
                Width = 340,
                ShowInTaskbar = false,
                FontFamily = new FontFamily("Segoe UI"),
            };
            win.SetResourceReference(Window.BackgroundProperty, "BgBrush");
            win.SetResourceReference(Window.ForegroundProperty, "TextBrush");

            var root = new StackPanel { Margin = new Thickness(18) };

            var label = new TextBlock
            {
                Text = Loc.Instance.Text("TuneStep"),
                Margin = new Thickness(0, 0, 0, 6),
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");

            var box = new TextBox
            {
                Text = current.ToString(CultureInfo.InvariantCulture),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                TextAlignment = TextAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Height = 32,
                MaxLength = 7,
                BorderBrush = normalBorder,
            };

            bool updating = false;

            bool IsValidStepText(string text, out int value) =>
                int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value) &&
                value >= MinTuneStepHz && value <= MaxTuneStepHz;

            void ApplyValue(int v)
            {
                current = Math.Clamp(v, MinTuneStepHz, MaxTuneStepHz);
                updating = true;
                box.Text = current.ToString(CultureInfo.InvariantCulture);
                box.CaretIndex = box.Text.Length;
                updating = false;
                box.BorderBrush = normalBorder;
            }

            void ValidateBox()
            {
                if (updating) return;
                if (IsValidStepText(box.Text, out int v))
                {
                    current = v;
                    box.BorderBrush = normalBorder;
                }
                else
                {
                    box.BorderBrush = warnBorder;
                }
            }

            void CommitBox()
            {
                if (IsValidStepText(box.Text, out int v)) ApplyValue(v);
                else ApplyValue(current);
            }

            // Действие кнопки «Закрыть» (по Enter в поле — то же самое)
            void CloseIfValid()
            {
                if (IsValidStepText(box.Text, out int v))
                {
                    ApplyValue(v);
                    win.Close();
                }
                else
                {
                    box.BorderBrush = warnBorder;
                    box.Focus();
                    box.SelectAll();
                }
            }

            box.TextChanged += (_, _) => ValidateBox();

            box.LostFocus += (_, _) => CommitBox();

            // Только цифры; пустое поле допустимо на время редактирования
            box.PreviewTextInput += (_, e) =>
            {
                foreach (char ch in e.Text)
                {
                    if (!char.IsDigit(ch)) { e.Handled = true; return; }
                }
            };

            DataObject.AddPastingHandler(box, (_, e) =>
            {
                if (!e.DataObject.GetDataPresent(typeof(string))) { e.CancelCommand(); return; }
                string s = (string?)e.DataObject.GetData(typeof(string)) ?? "";
                if (s.Length == 0 || s.Any(c => !char.IsDigit(c))) e.CancelCommand();
            });

            // Колесо в поле: ±1 Гц, с Ctrl ±100 Гц
            box.PreviewMouseWheel += (_, e) =>
            {
                e.Handled = true;
                bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
                int step = ctrl ? 100 : 1;
                int dir = e.Delta > 0 ? 1 : -1;
                ApplyValue(current + dir * step);
            };

            box.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    CloseIfValid();
                }
            };

            var ctrlMulCheck = new CheckBox
            {
                Content = Loc.Instance.Text(_tuneStepCtrlMul ? "TuneStepCtrlMul" : "TuneStepCtrlDiv"),
                IsChecked = _tuneStepCtrlMul,
                Margin = new Thickness(0, 12, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            ctrlMulCheck.Checked += (_, _) =>
            {
                _tuneStepCtrlMul = true;
                ctrlMulCheck.Content = Loc.Instance.Text("TuneStepCtrlMul");
                IniFile.Set("UI", "TuneStepCtrlMul", 1);
            };
            ctrlMulCheck.Unchecked += (_, _) =>
            {
                _tuneStepCtrlMul = false;
                ctrlMulCheck.Content = Loc.Instance.Text("TuneStepCtrlDiv");
                IniFile.Set("UI", "TuneStepCtrlMul", 0);
            };

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 16, 0, 0),
            };

            var closeButton = new Button
            {
                Content = Loc.Instance.Text("Close"),
                MinWidth = 96,
                Padding = new Thickness(12, 5, 12, 5),
                IsDefault = true,
                IsCancel = true,
            };
            closeButton.SetResourceReference(FrameworkElement.StyleProperty, "FlatButton");
            closeButton.Click += (_, _) => CloseIfValid();
            buttons.Children.Add(closeButton);

            root.Children.Add(label);
            root.Children.Add(box);
            root.Children.Add(ctrlMulCheck);
            root.Children.Add(buttons);

            win.Loaded += (_, _) =>
            {
                box.Focus();
                box.SelectAll();
            };

            win.Closed += (_, _) =>
            {
                _modeTuneStepHz[idx] = current;
                IniFile.Set("UI", "TuneStep" + mode, current);
            };

            win.Content = root;
            win.ShowDialog();
        }

        private void OnPanoramaTuneStep(int direction, bool ctrl)
        {
            if (_txState || _sdrAudioDemod) return;

            double step = CurrentTuneStepHz;
            if (ctrl) step = _tuneStepCtrlMul ? step * 10.0 : step / 10.0;

            double fs = SpectrumRate;
            double center = Math.Clamp(_demod.CenterHz + direction * step, -fs / 2.0, fs / 2.0);
            if (Math.Abs(center - _demod.CenterHz) < 0.01) return;

            OnDemodCenterWheel(center);
        }

        private void OnAudioPassbandDragged(double lowHz, double highHz)
        {
            if (_txState)
            {
                UpdateAudioPassband();
                return;
            }

            if (_passInit || _demod.Mode is not (DemodMode.LSB or DemodMode.USB) &&
                _demod.Mode != DemodMode.CW && _demod.Mode != DemodMode.AM &&
                _demod.Mode != DemodMode.FM)
            {
                UpdateAudioPassband();
                return;
            }

            if (_demod.Mode is DemodMode.AM or DemodMode.FM)
            {
                // Тянем край симметричной полосы ±hi — ширина полосы AM/FM = 2*hi
                float bw = (float)Math.Clamp(Math.Abs(highHz) * 2.0,
                                             MinBandwidthForMode(_demod.Mode),
                                             MaxBandwidthForMode(_demod.Mode));
                _demod.BandwidthHz = bw;
                _passInit = true;
                SldBw.Value = bw;
                _passInit = false;
                UpdateDemodLabels();
                UpdateDemodBand();
                UpdateAudioPassband();
                IniFile.Set("Demod", "Bandwidth", _demod.BandwidthHz);
                UpdateBwPresetHighlight();
                return;
            }

            if (_demod.Mode == DemodMode.CW)
            {
                float width = (float)Math.Clamp(highHz - lowHz, 50.0, 1000.0);
                float pitch = (float)Math.Clamp((lowHz + highHz) * 0.5, 300.0, 1000.0);
                _demod.BandwidthHz = width;
                _demod.CwPitchHz = pitch;
                _passInit = true;
                SldBw.Value = width;
                _passInit = false;
                _demod.PassLowHz = _passLowHz;
                SyncPassbandSliders();
                UpdateDemodLabels();
                UpdateDemodBand();
                UpdateAudioPassband();
                IniFile.Set("Demod", "Bandwidth", _demod.BandwidthHz);
                IniFile.Set("Demod", "CwPitchHz", _demod.CwPitchHz);
                UpdateBwPresetHighlight();
                return;
            }

            float high = (float)Math.Clamp(highHz, 200.0, MaxBandwidthForMode(_demod.Mode));
            float low = (float)Math.Clamp(lowHz, 0.0, Math.Max(0.0, high - 50.0));
            _passLowHz = low;
            _demod.BandwidthHz = high;
            _demod.PassLowHz = low;

            _passInit = true;
            SldBw.Value = high;
            _passInit = false;

            SyncPassbandSliders();
            UpdateDemodLabels();
            UpdateDemodBand();
            UpdateAudioPassband();
            IniFile.Set("Demod", "PassLowHz", low);
            IniFile.Set("Demod", "Bandwidth", high);
            UpdateBwPresetHighlight();
        }

        // Колесо над слайдером: ±1, у полосы пропускания ±10
        private void Slider_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (sender is not Slider slider) return;

            double step = ReferenceEquals(slider, SldTrigLevel) ? 0.00001
                : ReferenceEquals(slider, SldAudioScopeTime) ? 0.01
                : ReferenceEquals(slider, SldAudioScopeSens) ? 0.1
                : ReferenceEquals(slider, SldAudioSpan) ? 0.1
                : 1.0;

            SetSliderValue(slider, slider.Value + (e.Delta > 0 ? step : -step));
            e.Handled = true;
        }

        // Клик по дорожке слайдера: ±10, у полосы пропускания ±100
        private void Slider_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is not Slider slider) return;

            var source = e.OriginalSource as DependencyObject;

            // клик по бегунку — обычное перетаскивание
            if (IsThumbClick(source)) return;

            double fraction = slider.ActualWidth > 0 ? e.GetPosition(slider).X / slider.ActualWidth : 0.5;
            double target = slider.Minimum + fraction * (slider.Maximum - slider.Minimum);

            double step = ReferenceEquals(slider, SldTrigLevel) ? 0.0001
                : ReferenceEquals(slider, SldAudioScopeTime) ? 0.1
                : ReferenceEquals(slider, SldAudioScopeSens) ? 1.0
                : ReferenceEquals(slider, SldAudioSpan) ? 1.0
                : 10.0;

            SetSliderValue(slider, slider.Value + (target >= slider.Value ? step : -step));
            e.Handled = true;
        }

        private static void SetSliderValue(Slider slider, double value)
            => slider.Value = Math.Clamp(value, slider.Minimum, slider.Maximum);

        private static bool IsThumbClick(DependencyObject? d)
        {
            while (d != null)
            {
                if (d is Thumb) return true;
                d = VisualTreeHelper.GetParent(d);
            }

            return false;
        }

        private void SldVolume_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            _demod.VolumePercent = (float)e.NewValue;
            UpdateDemodLabels();
        }

        private void ChkAgc_Changed(object sender, RoutedEventArgs e)
        {
            bool on = ChkAgc.IsChecked == true;
            _demod.AgcEnabled = on;

            if (SldAgcAttack != null) SldAgcAttack.IsEnabled = on;
            if (SldAgcDecay != null) SldAgcDecay.IsEnabled = on;

            if (_uiUpdating) return;
            Cmd($"@SET AGC {(on ? 1 : 0)}");
        }

        private void SldAgcAttack_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_agcInit || SldAgcAttack == null) return;
            _demod.AgcAttackMs = (float)SldAgcAttack.Value;
            _demod.UpdateAgc();
            IniFile.Set("Demod", "AgcAttackMs", _demod.AgcAttackMs);
            UpdateAgcLabels();
        }

        private void SldAgcDecay_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_agcInit || SldAgcDecay == null) return;
            _demod.AgcDecayMs = (float)SldAgcDecay.Value;
            _demod.UpdateAgc();
            IniFile.Set("Demod", "AgcDecayMs", _demod.AgcDecayMs);
            UpdateAgcLabels();
        }

        // ---- Свой нотч (авто) и NNR приложения ----
        private void ChkAppNotch_Changed(object sender, RoutedEventArgs e)
        {
            if (_processingInit) return;

            _demod.AppNotchEnabled = ChkAppNotch.IsChecked == true;

            // При включении сразу ищем пик заново
            _appNotchFreq = 0;
            _lastAutoNotch = DateTime.MinValue;

            IniFile.Set("Demod", "AppNotch", _demod.AppNotchEnabled ? 1 : 0);
            UpdateProcessingLabels();
        }

        private void ChkNnr_Changed(object sender, RoutedEventArgs e)
        {
            if (_processingInit) return;

            _demod.NnrEnabled = ChkNnr.IsChecked == true;
            SldNnr.IsEnabled = _demod.NnrEnabled;
            if (_demod.NnrEnabled) _demod.ResetNnr();

            IniFile.Set("Demod", "Nnr", _demod.NnrEnabled ? 1 : 0);
            UpdateProcessingLabels();
        }

        private void SldNnr_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_processingInit || SldNnr == null) return;
            _demod.NnrStrength = (float)(SldNnr.Value / 100.0);
            IniFile.Set("Demod", "NnrStrength", SldNnr.Value);
            UpdateProcessingLabels();
        }

        // ==================================================================
        // Коррекции и параметры устройства
        // ==================================================================
        private void Cmd(string cmd)
        {
            if (_cat?.IsConnected == true) _cat.SendCommand(cmd);
        }

        private static bool TryParseDouble(string? text, out double value)
        {
            text = (text ?? "").Trim().Replace(',', '.');
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private void SetCheckState(CheckBox box, string value)
        {
            bool on = value == "1" || value.Equals("ON", StringComparison.OrdinalIgnoreCase);
            if (box.IsChecked == on) return;

            _uiUpdating = true;
            box.IsChecked = on;
            _uiUpdating = false;
        }

        private void ChkAmpCorr_Changed(object sender, RoutedEventArgs e)
        {
            if (_uiUpdating) return;
            Cmd($"@SET AMPC {(ChkAmpCorr.IsChecked == true ? 1 : 0)}");
        }

        private void ChkPhCorr_Changed(object sender, RoutedEventArgs e)
        {
            if (_uiUpdating) return;
            Cmd($"@SET PHC {(ChkPhCorr.IsChecked == true ? 1 : 0)}");
        }

        private void ChkDcCorr_Changed(object sender, RoutedEventArgs e)
        {
            if (_uiUpdating) return;
            Cmd($"@SET DC {(ChkDcCorr.IsChecked == true ? 1 : 0)}");
        }

        private void ChkSwapIq_Changed(object sender, RoutedEventArgs e)
        {
            if (_uiUpdating) return;
            Cmd($"@SET SWAPIQ {(ChkSwapIq.IsChecked == true ? 1 : 0)}");
        }

        private void ChkSwapEnc_Changed(object sender, RoutedEventArgs e)
        {
            if (_uiUpdating) return;
            Cmd($"@SET SWAPENC {(ChkSwapEnc.IsChecked == true ? 1 : 0)}");
        }

        private void ChkSetupMode_Changed(object sender, RoutedEventArgs e)
        {
            if (_uiUpdating) return;
            ApplySetupMode(ChkSetupMode.IsChecked == true, restartCapture: true);
        }

        private void ApplySetupMode(bool on, bool restartCapture)
        {
            if (on)
            {
                // Для настройки по водопаду на дисплее SDR захват в приложении
                // не нужен: останавливаем его, чтобы не занимать USB-поток.
                _setupModeWasCapturing = _source != null && _source.IsRunning;
                if (_setupModeWasCapturing)
                {
                    StopSource();
                    Log(Loc.Instance.Text("SetupModeCaptureStopped"));
                }
            }

            _setupModeHoldUntil = DateTime.Now.AddSeconds(1.5);
            Cmd($"@SET SETUPMODE {(on ? 1 : 0)}");

            if (!on)
            {
                bool restart = restartCapture && _setupModeWasCapturing;
                _setupModeWasCapturing = false;

                if (restart && _source?.IsRunning != true)
                    StartCapture();
            }
        }

        // Снять «Режим настройки» при закрытии окна параметров SDR или главного окна
        private void ClearSetupModeForClose(bool restartCapture)
        {
            if (ChkSetupMode?.IsChecked != true)
            {
                if (!restartCapture) _setupModeWasCapturing = false;
                return;
            }

            _uiUpdating = true;
            ChkSetupMode.IsChecked = false;
            _uiUpdating = false;

            ApplySetupMode(false, restartCapture);
        }

        // ---- Подсветка дисплея и сводка параметров со страниц настроек МК ----

        private string[] BacklightItems() => new[]
        {
            Loc.Instance.Text("BacklightOn"),
            Loc.Instance.Text("BacklightAuto")
        };

        private string[] WfSpeedItems() => new[]
        {
            Loc.Instance.Text("WfSpeedSlow"),
            Loc.Instance.Text("WfSpeedNormal"),
            Loc.Instance.Text("WfSpeedFast")
        };

        private static int WfFftIndex(int size) => size switch
        {
            512 => 0,
            2048 => 2,
            4096 => 3,
            _ => 1
        };

        private string[] SMeterModeItems() => new[]
        {
            Loc.Instance.Text("SMeterModePeak"),
            Loc.Instance.Text("SMeterModeRms")
        };

        private void CmbSdrSMeterMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_uiUpdating || CmbSdrSMeterMode.SelectedIndex < 0) return;

            _sdrSMeterMode = CmbSdrSMeterMode.SelectedIndex == 0 ? 0 : 1;
            _smeterModeHoldUntil = DateTime.Now.AddSeconds(1.5);
            Cmd($"@SET SMODE {_sdrSMeterMode}");
        }

        private void ChkSdrSMeterPeakHold_Changed(object sender, RoutedEventArgs e)
        {
            if (_uiUpdating) return;

            _sdrSMeterPeakHold = ChkSdrSMeterPeakHold.IsChecked == true ? 1 : 0;
            _smeterHoldHoldUntil = DateTime.Now.AddSeconds(1.5);
            Cmd($"@SET SHOLD {_sdrSMeterPeakHold}");
        }

        private void CmbSdrWfSpeed_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_wfSpeedInit || _uiUpdating || CmbSdrWfSpeed.SelectedIndex < 0) return;

            _sdrWfSpeed = Math.Clamp(CmbSdrWfSpeed.SelectedIndex, 0, 2);
            _wfSpeedHoldUntil = DateTime.Now.AddSeconds(1.5);
            Cmd($"@SET WFSPEED {_sdrWfSpeed}");
        }

        private void CmbSdrWfFft_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_wfFftInit || _uiUpdating || CmbSdrWfFft.SelectedIndex < 0) return;

            _sdrWfFft = WfFftSizes[Math.Clamp(CmbSdrWfFft.SelectedIndex, 0, WfFftSizes.Length - 1)];
            _wfFftHoldUntil = DateTime.Now.AddSeconds(1.5);
            Cmd($"@SET FFTSIZE {_sdrWfFft}");
        }

        private void CmbBacklight_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_backlightInit || CmbBacklight.SelectedIndex < 0) return;

            _sdrBacklight = CmbBacklight.SelectedIndex == 1 ? 1 : 0;
            Cmd($"@SET BKL {_sdrBacklight}");
        }

        // Заполнение полей параметров значениями, прочитанными из МК (@STAT).
        // Поля, в которых сейчас курсор, не трогаем, чтобы не мешать вводу.
        private void UpdateSdrParamFields()
        {
            if (TxtSMetr == null) return;

            if (!TxtSMetr.IsKeyboardFocusWithin)
                TxtSMetr.Text = _sdrSMetr.ToString(CultureInfo.InvariantCulture);

            if (TxtPlotTop != null && !TxtPlotTop.IsKeyboardFocusWithin)
                TxtPlotTop.Text = _sdrPlotTop.ToString(CultureInfo.InvariantCulture);

            if (TxtPlotRange != null && !TxtPlotRange.IsKeyboardFocusWithin)
                TxtPlotRange.Text = _sdrPlotRange.ToString(CultureInfo.InvariantCulture);

            if (CmbBacklight != null && !CmbBacklight.IsKeyboardFocusWithin)
            {
                _backlightInit = true;
                CmbBacklight.SelectedIndex = _sdrBacklight != 0 ? 1 : 0;
                _backlightInit = false;
            }

            if (CmbSdrWfSpeed != null && !CmbSdrWfSpeed.IsKeyboardFocusWithin)
            {
                _wfSpeedInit = true;
                CmbSdrWfSpeed.SelectedIndex = _sdrWfSpeed;
                _wfSpeedInit = false;
            }

            if (CmbSdrWfFft != null && !CmbSdrWfFft.IsKeyboardFocusWithin)
            {
                _wfFftInit = true;
                CmbSdrWfFft.SelectedIndex = WfFftIndex(_sdrWfFft);
                _wfFftInit = false;
            }

            if (CmbSdrSMeterMode != null && !CmbSdrSMeterMode.IsKeyboardFocusWithin)
            {
                _uiUpdating = true;
                CmbSdrSMeterMode.SelectedIndex = _sdrSMeterMode;
                _uiUpdating = false;
            }

            if (ChkSdrSMeterPeakHold != null && !ChkSdrSMeterPeakHold.IsKeyboardFocusWithin)
            {
                _uiUpdating = true;
                ChkSdrSMeterPeakHold.IsChecked = _sdrSMeterPeakHold != 0;
                _uiUpdating = false;
            }
        }

        private void ChkAgcParams_Changed(object sender, RoutedEventArgs e)
        {
            bool on = ChkAgcParams?.IsChecked == true;

            _demod.AgcEnabled = on;
            if (SldAgcAttack != null) SldAgcAttack.IsEnabled = on;
            if (SldAgcDecay != null) SldAgcDecay.IsEnabled = on;

            if (_uiUpdating) return;

            // Синхронизируем одноимённый чекбокс в основном окне
            if (ChkAgc != null && ChkAgc.IsChecked != on)
            {
                _uiUpdating = true;
                ChkAgc.IsChecked = on;
                _uiUpdating = false;
            }

            Cmd($"@SET AGC {(on ? 1 : 0)}");
        }



        // Сброс амплитудной и фазовой коррекции на всех диапазонах
        private void BtnResetCorr_Click(object sender, RoutedEventArgs e)
        {
            MessageBoxResult res = MessageBox.Show(this,
                Loc.Instance.Text("ResetCorrAsk"),
                Loc.Instance.Text("ResetCorr"),
                MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);

            if (res != MessageBoxResult.OK) return;

            Cmd("@SET CORRDEF 1");

            TxtAmp.Text = NumText.Format(1.0, "F3", 3);
            TxtPh.Text = NumText.Format(0.0, "F4", 4);

            DateTime until = DateTime.Now.AddSeconds(1.5);
            _ampHoldUntil = until;
            _phHoldUntil = until;
            _ampEditUntil = DateTime.MinValue;
            _phEditUntil = DateTime.MinValue;
            _corrLiveAmpPending = false;
            _corrLivePhPending = false;
            _corrLiveSMetrPending = false;
            _corrLivePlotTopPending = false;
            _corrLivePlotRangePending = false;
        }

        // ---- Колесо мыши над числовыми полями коррекций ----

        private void CorrectionBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (sender is not TextBox box || !box.IsKeyboardFocusWithin) return;

            DateTime until = DateTime.Now.AddSeconds(10);

            if (ReferenceEquals(box, TxtAmp))
            {
                _ampEditUntil = until;
                _corrLiveAmpPending = true;
                ScheduleCorrLive();
            }
            else if (ReferenceEquals(box, TxtPh))
            {
                _phEditUntil = until;
                _corrLivePhPending = true;
                ScheduleCorrLive();
            }
            else if (ReferenceEquals(box, TxtSMetr))
            {
                _smetrEditUntil = until;
                _corrLiveSMetrPending = true;
                ScheduleCorrLive();
            }
            else if (ReferenceEquals(box, TxtPlotTop))
            {
                _plotTopEditUntil = until;
                _corrLivePlotTopPending = true;
                ScheduleCorrLive();
            }
            else if (ReferenceEquals(box, TxtPlotRange))
            {
                _plotRangeEditUntil = until;
                _corrLivePlotRangePending = true;
                ScheduleCorrLive();
            }
            else if (ReferenceEquals(box, TxtXtall))
            {
                _xtalEditUntil = until;

                // Ввод частоты опорника применяется сразу (без кнопки «Задать»)
                // после короткой паузы, чтобы не отправлять промежуточные значения.
                string text = (box.Text ?? "").Trim();
                if (ulong.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong xtal) &&
                    xtal >= 1_000_000UL && xtal <= 29_999_999UL)
                    ScheduleXtallApply(xtal);
                else
                    _xtalWheelTimer?.Stop(); // не применяем устаревшее значение, пока ввод невалиден
            }
        }

        // Отложенное живое применение I/Q при вводе с клавиатуры
        private void ScheduleCorrLive()
        {
            if (_corrLiveTimer == null)
            {
                _corrLiveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
                _corrLiveTimer.Tick += (_, _) =>
                {
                    _corrLiveTimer!.Stop();
                    ApplyCorrLive();
                };
            }

            _corrLiveTimer.Stop();
            _corrLiveTimer.Start();
        }

        private void ApplyCorrLive()
        {
            if (_corrLiveAmpPending)
            {
                _corrLiveAmpPending = false;

                if (TryParseDouble(TxtAmp.Text, out double a) && a >= 0.5 && a <= 1.5)
                {
                    a = Math.Round(a, 3);
                    _ampHoldUntil = DateTime.Now.AddSeconds(1.5);
                    Cmd($"@SET AMP {a.ToString("F3", CultureInfo.InvariantCulture)}");
                }
            }

            if (_corrLivePhPending)
            {
                _corrLivePhPending = false;

                if (TryParseDouble(TxtPh.Text, out double p) && p >= -10.0 && p <= 10.0)
                {
                    p = Math.Round(p, 4);
                    _phHoldUntil = DateTime.Now.AddSeconds(1.5);
                    Cmd($"@SET PH {p.ToString("F4", CultureInfo.InvariantCulture)}");
                }
            }

            if (_corrLiveSMetrPending)
            {
                _corrLiveSMetrPending = false;

                if (int.TryParse((TxtSMetr.Text ?? "").Trim(), out int smetr) &&
                    smetr >= 10 && smetr <= 90)
                {
                    _sdrSMetr = smetr;
                    _smetrHoldUntil = DateTime.Now.AddSeconds(1.5);
                    Cmd($"@SET SMETR {smetr}");
                }
            }

            if (_corrLivePlotTopPending)
            {
                _corrLivePlotTopPending = false;

                if (int.TryParse((TxtPlotTop.Text ?? "").Trim(), out int plotTop) &&
                    plotTop >= 0 && plotTop <= 40)
                {
                    _sdrPlotTop = plotTop;
                    _plotTopHoldUntil = DateTime.Now.AddSeconds(1.5);
                    Cmd($"@SET PLOTTOP {plotTop}");
                }
            }

            if (_corrLivePlotRangePending)
            {
                _corrLivePlotRangePending = false;

                if (int.TryParse((TxtPlotRange.Text ?? "").Trim(), out int plotRange) &&
                    plotRange >= 50 && plotRange <= 90)
                {
                    _sdrPlotRange = plotRange;
                    _plotRangeHoldUntil = DateTime.Now.AddSeconds(1.5);
                    Cmd($"@SET PLOTRANGE {plotRange}");
                }
            }
        }

        private void CorrectionBox_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (sender is not TextBox box) return;

            double dir = e.Delta > 0 ? 1.0 : -1.0;
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            DateTime now = DateTime.Now;

            if (ReferenceEquals(box, TxtAmp))
            {
                // Амплитуда: ±0.001; Ctrl ±0.01; Ctrl+Alt ±0.1
                if (!TryParseDouble(box.Text, out double v)) v = 1.0;
                double step = ctrl ? (alt ? 0.1 : 0.01) : 0.001;
                v = Math.Round(Math.Clamp(v + dir * step, 0.5, 1.5), 3);
                box.Text = NumText.Format(v, "F3", 3);
                _ampEditUntil = DateTime.MinValue;
                _ampHoldUntil = now.AddSeconds(1.5);
                Cmd($"@SET AMPL {v.ToString("F3", CultureInfo.InvariantCulture)}");
                // Через паузу сохраняем значение во флеш (как у опорника)
                _corrLiveAmpPending = true;
                ScheduleCorrLive();
            }
            else if (ReferenceEquals(box, TxtPh))
            {
                // Фаза: ±0.0001; Ctrl ±0.001; Ctrl+Alt ±0.01; Ctrl+Alt+Shift ±0.1
                if (!TryParseDouble(box.Text, out double v)) v = 0.0;
                double step = !ctrl ? 0.0001
                            : !alt ? 0.001
                            : shift ? 0.1
                            : 0.01;
                v = Math.Round(Math.Clamp(v + dir * step, -10.0, 10.0), 4);
                box.Text = NumText.Format(v, "F4", 4);
                _phEditUntil = DateTime.MinValue;
                _phHoldUntil = now.AddSeconds(1.5);
                Cmd($"@SET PHL {v.ToString("F4", CultureInfo.InvariantCulture)}");
                _corrLivePhPending = true;
                ScheduleCorrLive();
            }
            else if (ReferenceEquals(box, TxtSMetr))
            {
                if (!int.TryParse(box.Text, out int v)) v = 55;     // SMETR_CORR_DEF
                v = Math.Clamp(v + (dir > 0 ? 1 : -1), 10, 90);
                box.Text = v.ToString(CultureInfo.InvariantCulture);
                _corrLiveSMetrPending = false;
                _sdrSMetr = v;
                _smetrHoldUntil = now.AddSeconds(1.5);
                Cmd($"@SET SMETR {v}");
            }
            else if (ReferenceEquals(box, TxtPlotTop))
            {
                if (!int.TryParse(box.Text, out int v)) v = 5;      // PLOT_TOP_DEF
                v = Math.Clamp(v + (dir > 0 ? 1 : -1), 0, 40);
                box.Text = v.ToString(CultureInfo.InvariantCulture);
                _corrLivePlotTopPending = false;
                _sdrPlotTop = v;
                _plotTopHoldUntil = now.AddSeconds(1.5);
                Cmd($"@SET PLOTTOP {v}");
            }
            else if (ReferenceEquals(box, TxtPlotRange))
            {
                if (!int.TryParse(box.Text, out int v)) v = 70;     // PLOT_RANGE_DEF
                v = Math.Clamp(v + (dir > 0 ? 1 : -1), 50, 90);
                box.Text = v.ToString(CultureInfo.InvariantCulture);
                _corrLivePlotRangePending = false;
                _sdrPlotRange = v;
                _plotRangeHoldUntil = now.AddSeconds(1.5);
                Cmd($"@SET PLOTRANGE {v}");
            }
            else if (ReferenceEquals(box, TxtXtall))
            {
                // Опорник: ±1 Гц; Ctrl ±10 Гц; Ctrl+Alt ±100 Гц.
                // Пишем во флеш не на каждый щелчок, а после паузы 400 мс.
                if (!ulong.TryParse(box.Text, out ulong v)) v = 25_001_000UL;   // типичное значение

                long step = ctrl ? (alt ? 100L : 10L) : 1L;
                long nv = (long)v + (dir > 0 ? step : -step);
                nv = Math.Clamp(nv, 1_000_000L, 29_999_999L);

                box.Text = nv.ToString(CultureInfo.InvariantCulture);
                _xtalEditUntil = DateTime.MinValue;
                _xtalHoldUntil = now.AddSeconds(2);

                ScheduleXtallApply((ulong)nv);
            }

            try { box.CaretIndex = box.Text.Length; } catch { }
            e.Handled = true;
        }

        // ---- Проверка валидности ввода в числовые поля коррекций ----

        private void NumericBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            if (sender is not TextBox box) return;
            e.Handled = !IsNumericInputValid(box, e.Text);
        }

        private void NumericBox_Pasting(object sender, DataObjectPastingEventArgs e)
        {
            if (sender is not TextBox box) { e.CancelCommand(); return; }
            if (!e.DataObject.GetDataPresent(typeof(string))) { e.CancelCommand(); return; }

            string text = (string?)e.DataObject.GetData(typeof(string)) ?? "";
            if (!IsNumericInputValid(box, text)) e.CancelCommand();
        }

        private bool IsNumericInputValid(TextBox box, string input)
        {
            if (input.Length == 0) return true;

            string result;
            try
            {
                result = box.Text.Remove(box.SelectionStart, box.SelectionLength)
                                  .Insert(box.SelectionStart, input);
            }
            catch
            {
                return false;
            }

            // Целые поля: только цифры
            if (ReferenceEquals(box, TxtSMetr) || ReferenceEquals(box, TxtPlotTop) ||
                ReferenceEquals(box, TxtPlotRange) || ReferenceEquals(box, TxtXtall))
                return result.All(char.IsDigit);

            // Дробные поля: знак минус (только для фазы), цифры и один разделитель
            bool signed = ReferenceEquals(box, TxtPh);
            string norm = result.Replace(',', '.');
            if (signed && norm.StartsWith('-')) norm = norm[1..];

            if (norm.Length == 0) return true;

            int dots = 0;
            foreach (char ch in norm)
            {
                if (ch == '.')
                {
                    if (++dots > 1) return false;
                }
                else if (!char.IsDigit(ch))
                {
                    return false;
                }
            }

            int maxDec = ReferenceEquals(box, TxtAmp) ? 3 : ReferenceEquals(box, TxtPh) ? 4 : int.MaxValue;
            int dot = norm.IndexOf('.');
            if (dot >= 0 && norm.Length - dot - 1 > maxDec) return false;

            return true;
        }

        // Параметры SDR в отдельном окне (блоки «ПАРАМЕТРЫ» и «КОРРЕКЦИИ»)
        private void BtnSdrParams_Click(object sender, RoutedEventArgs e)
        {
            if (_tciClientMode) return;
            if (_paramsWindow != null)
            {
                if (_paramsWindow.WindowState == WindowState.Minimized)
                    _paramsWindow.WindowState = WindowState.Normal;

                _paramsWindow.Activate();
                return;
            }

            var win = new ParamsWindow { Owner = this };

            // Карточки остаются с обработчиками MainWindow — просто гостим их в окне
            ParamsHost.Children.Remove(CardParameters);
            ParamsHost.Children.Remove(CardCorrections);
            win.ContentHost.Children.Add(CardParameters);
            win.ContentHost.Children.Add(CardCorrections);
            win.SaveSettingsRequested += async () => await SaveSdrBackupAsync();
            win.LoadSettingsRequested += async () => await LoadSdrBackupAsync();

            win.Closed += (_, _) =>
            {
                ClearSetupModeForClose(restartCapture: true);

                win.ContentHost.Children.Remove(CardParameters);
                win.ContentHost.Children.Remove(CardCorrections);
                ParamsHost.Children.Add(CardParameters);
                ParamsHost.Children.Add(CardCorrections);
                _paramsWindow = null;
            };

            _paramsWindow = win;
            win.Show();
        }

        // Настройка передатчика Travel-SDR — отдельное окно
        private void BtnTxSetup_Click(object sender, RoutedEventArgs e)
        {
            if (_tciClientMode) return;
            if (_txSetupWindow != null)
            {
                if (_txSetupWindow.WindowState == WindowState.Minimized)
                    _txSetupWindow.WindowState = WindowState.Normal;

                _txSetupWindow.Activate();
                return;
            }

            var win = new TxSetupWindow(cmd => Cmd(cmd), () => _uacSsbWarned = true,
                                        GetMicBridgeState, SetMicBridge) { Owner = this };

            win.Closed += (_, _) =>
            {
                _txSetupWindow = null;
            };

            _txSetupWindow = win;
            win.SetConnected(_cat?.IsConnected == true && _deviceIdentified);
            win.Show();
        }

        // ==================================================================
        // Резервное копирование флеша параметров SDR (папка BuckUp)
        // ==================================================================
        private const int FlashBackupSize = 8192;   // сектора A+B W25Q64 (параметры)
        private const int FlashChunkSize = 128;

        private static string BackupFolder => Path.Combine(AppContext.BaseDirectory, "BuckUp");

        private Window BackupOwner => _paramsWindow is { IsLoaded: true } ? _paramsWindow : this;

        private bool CheckFlashBackupFirmware()
        {
            if (string.IsNullOrWhiteSpace(_deviceFw)) return true;

            string[] parts = _deviceFw.Trim().Split(' ')[0].Split('.');
            if (parts.Length < 3 ||
                !int.TryParse(parts[0], out int major) ||
                !int.TryParse(parts[1], out int minor) ||
                !int.TryParse(parts[2], out int patch))
                return true;

            bool ok = major > 2 || (major == 2 && (minor > 0 || (minor == 0 && patch >= 200)));
            if (!ok)
            {
                MessageBox.Show(BackupOwner,
                    string.Format(CultureInfo.CurrentCulture, Loc.Instance.Text("BackupNeedFw"), _deviceFw),
                    Loc.Instance.Text("BackupTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            return true;
        }

        private string FlashFailDetail(string stage, string? response)
            => string.Format(CultureInfo.CurrentCulture, Loc.Instance.Text("BackupFailDetail"),
                stage, response ?? Loc.Instance.Text("BackupTimeout"),
                string.IsNullOrEmpty(_deviceFw) ? "?" : _deviceFw);

        private async Task<string?> SendFlashCommandAsync(string command, string expectPrefix, int timeoutMs)
        {
            if (_cat?.IsConnected != true) return null;

            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            _flashCmdExpect = expectPrefix;
            _flashCmdTcs = tcs;
            _cat.SendCommand(command);

            Task completed = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs));
            if (ReferenceEquals(_flashCmdTcs, tcs))
            {
                _flashCmdTcs = null;
                _flashCmdExpect = "";
            }

            return completed == tcs.Task ? tcs.Task.Result : null;
        }

        private static int FlashHexNibble(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            return -1;
        }

        private static string FlashToHex(byte[] data, int offset, int len)
        {
            var sb = new StringBuilder(len * 2);
            for (int i = 0; i < len; i++)
                sb.Append(data[offset + i].ToString("X2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        private static bool TryParseFlashRead(string msg, int expectedOffset, int expectedLen, byte[] dest)
        {
            if (!msg.StartsWith("@FLASH ", StringComparison.Ordinal)) return false;

            string body = msg[7..].TrimEnd(';');
            int sp = body.IndexOf(' ');
            if (sp <= 0) return false;

            if (!int.TryParse(body[..sp], NumberStyles.Integer, CultureInfo.InvariantCulture, out int off) ||
                off != expectedOffset)
                return false;

            string hex = body[(sp + 1)..].Trim();
            if (hex.Length != expectedLen * 2) return false;

            for (int i = 0; i < expectedLen; i++)
            {
                int hi = FlashHexNibble(hex[i * 2]);
                int lo = FlashHexNibble(hex[i * 2 + 1]);
                if (hi < 0 || lo < 0) return false;
                dest[expectedOffset + i] = (byte)((hi << 4) | lo);
            }

            return true;
        }

        private static bool IsValidFlashDump(byte[] data)
        {
            if (data.Length != FlashBackupSize) return false;

            int valid = 0;
            for (int off = 0; off < FlashBackupSize; off += 8)
            {
                uint key = BitConverter.ToUInt32(data, off);
                uint value = BitConverter.ToUInt32(data, off + 4);

                if (key == 0xFFFFFFFFu && value == 0xFFFFFFFFu)
                    continue;

                uint hi = key >> 24;
                uint low = key & 0x00FFFFFFu;

                bool validKey =
                    (low == 0x00ABCDEFu &&
                     ((hi >= 0x01u && hi <= 0x24u) || (hi >= 0x75u && hi <= 0x90u))) ||
                    (hi == 0x25u && low >= 0x00ABCDEFu && low <= 0x00ABCE20u);

                if (!validKey)
                    return false;

                valid++;
            }

            return valid > 0;
        }

        private async Task SaveSdrBackupAsync()
        {
            if (_backupBusy) return;

            if (_cat?.IsConnected != true || !_deviceIdentified)
            {
                MessageBox.Show(BackupOwner, Loc.Instance.Text("BackupNoDevice"),
                    Loc.Instance.Text("BackupTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!CheckFlashBackupFirmware()) return;

            _backupBusy = true;
            _paramsWindow?.SetSettingsButtonsEnabled(false);

            bool catPollWas = _catPollTimer?.IsEnabled == true;
            bool txPollWas = _txStatPollTimer?.IsEnabled == true;
            _catPollTimer?.Stop();
            _txStatPollTimer?.Stop();
            _txSetupWindow?.SetExternalUpdate(true);

            try
            {
                byte[] flash = new byte[FlashBackupSize];

                for (int off = 0; off < FlashBackupSize; off += FlashChunkSize)
                {
                    bool ok = false;
                    string? lastResp = null;
                    for (int attempt = 0; attempt < 3 && !ok; attempt++)
                    {
                        string? resp = await SendFlashCommandAsync(
                            $"@GET FLASH {off} {FlashChunkSize}",
                            $"@FLASH {off} ", 1500);
                        lastResp = resp;

                        if (resp == null) continue;
                        if (resp.StartsWith("@ERR ", StringComparison.Ordinal)) break;
                        if (TryParseFlashRead(resp, off, FlashChunkSize, flash)) ok = true;
                    }

                    if (!ok)
                        throw new InvalidOperationException(
                            FlashFailDetail(string.Format(CultureInfo.CurrentCulture,
                                Loc.Instance.Text("BackupStageBlock"), off), lastResp));
                }

                string dir = BackupFolder;
                Directory.CreateDirectory(dir);

                DateTime now = DateTime.Now;
                string baseName = $"Travel-SDR_{now:dd-MM-yy_HH-mm-ss}";
                string path = Path.Combine(dir, baseName + ".bin");
                int n = 2;
                while (File.Exists(path))
                    path = Path.Combine(dir, $"{baseName}_{n++}.bin");

                File.WriteAllBytes(path, flash);
                Log($"Дамп флеша сохранён: {path}");

                MessageBox.Show(BackupOwner,
                    string.Format(CultureInfo.CurrentCulture, Loc.Instance.Text("BackupSaved"), path),
                    Loc.Instance.Text("BackupTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                Log($"Ошибка чтения флеша: {ex.Message}");
                MessageBox.Show(BackupOwner,
                    string.Format(CultureInfo.CurrentCulture, Loc.Instance.Text("BackupSaveFailed"), ex.Message),
                    Loc.Instance.Text("BackupTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                if (catPollWas) _catPollTimer?.Start();
                if (txPollWas) _txStatPollTimer?.Start();
                _txSetupWindow?.SetExternalUpdate(false);
                _backupBusy = false;
                _paramsWindow?.SetSettingsButtonsEnabled(true);
            }
        }

        private async Task LoadSdrBackupAsync()
        {
            await Task.CompletedTask;
            if (_backupBusy) return;

            if (_cat?.IsConnected != true || !_deviceIdentified)
            {
                MessageBox.Show(BackupOwner, Loc.Instance.Text("BackupNoDevice"),
                    Loc.Instance.Text("BackupTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (_txState)
            {
                MessageBox.Show(BackupOwner, Loc.Instance.Text("BackupNotTx"),
                    Loc.Instance.Text("BackupTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!CheckFlashBackupFirmware()) return;

            string dir = BackupFolder;
            var dlg = new OpenFileDialog
            {
                Title = Loc.Instance.Text("BackupTitle"),
                Filter = Loc.Instance.Text("BackupFileFilter"),
                InitialDirectory = Directory.Exists(dir) ? dir : AppContext.BaseDirectory,
                CheckFileExists = true
            };
            if (dlg.ShowDialog(BackupOwner) != true) return;

            string path = dlg.FileName;
            byte[] data;
            try
            {
                data = File.ReadAllBytes(path);
            }
            catch (Exception ex)
            {
                MessageBox.Show(BackupOwner,
                    string.Format(CultureInfo.CurrentCulture, Loc.Instance.Text("BackupLoadFailed"), ex.Message),
                    Loc.Instance.Text("BackupTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!IsValidFlashDump(data))
            {
                MessageBox.Show(BackupOwner, Loc.Instance.Text("BackupBadFormat"),
                    Loc.Instance.Text("BackupTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            MessageBoxResult answer = MessageBox.Show(BackupOwner,
                string.Format(CultureInfo.CurrentCulture, Loc.Instance.Text("BackupLoadAsk"), Path.GetFileName(path)),
                Loc.Instance.Text("BackupTitle"),
                MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
            if (answer != MessageBoxResult.OK) return;

            _backupBusy = true;
            _paramsWindow?.SetSettingsButtonsEnabled(false);

            bool catPollWas = _catPollTimer?.IsEnabled == true;
            bool txPollWas = _txStatPollTimer?.IsEnabled == true;
            _catPollTimer?.Stop();
            _txStatPollTimer?.Stop();
            _txSetupWindow?.SetExternalUpdate(true);

            _ampHoldUntil = _phHoldUntil = _smetrHoldUntil = _plotTopHoldUntil = _plotRangeHoldUntil = _xtalHoldUntil = DateTime.MaxValue;
            _ampEditUntil = _phEditUntil = _smetrEditUntil = _plotTopEditUntil = _plotRangeEditUntil = _xtalEditUntil = DateTime.MinValue;
            _corrLiveTimer?.Stop();
            _corrLiveAmpPending = false;
            _corrLivePhPending = false;
            _corrLiveSMetrPending = false;
            _corrLivePlotTopPending = false;
            _corrLivePlotRangePending = false;

            try
            {
                string? writeError = ShowFlashWriteModal(data);
                if (writeError == null)
                {
                    Log($"Дамп флеша записан: {path}");
                    MessageBox.Show(BackupOwner,
                        string.Format(CultureInfo.CurrentCulture, Loc.Instance.Text("BackupLoaded"), path),
                        Loc.Instance.Text("BackupTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    Log($"Ошибка записи флеша: {writeError}");
                    MessageBox.Show(BackupOwner,
                        string.Format(CultureInfo.CurrentCulture, Loc.Instance.Text("BackupLoadFailed"), writeError),
                        Loc.Instance.Text("BackupTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            finally
            {
                if (_cat?.IsConnected == true)
                {
                    _lastFreeOffsetSync = DateTime.MinValue;
                    _lastFreqEdit = DateTime.MinValue;
                    _pendingLo = null;
                }

                DateTime release = DateTime.MinValue;
                _ampHoldUntil = _phHoldUntil = _smetrHoldUntil = _plotTopHoldUntil = _plotRangeHoldUntil = _xtalHoldUntil = release;

                if (catPollWas) _catPollTimer?.Start();
                if (txPollWas) _txStatPollTimer?.Start();
                _txSetupWindow?.SetExternalUpdate(false);

                if (_cat?.IsConnected == true)
                {
                    _cat.CmdStat();
                    _cat.SendCommand("@GET TXSTAT");
                }

                _backupBusy = false;
                _paramsWindow?.SetSettingsButtonsEnabled(true);
            }
        }

        // Модальное окно на время записи дампа: блокирует остальные окна приложения
        private string? ShowFlashWriteModal(byte[] data)
        {
            string? error = null;
            bool allowClose = false;

            var win = new Window
            {
                Title = Loc.Instance.Text("BackupTitle"),
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.Height,
                Width = 430,
                ShowInTaskbar = false,
                FontFamily = new FontFamily("Segoe UI"),
            };
            win.SetResourceReference(Window.BackgroundProperty, "BgBrush");
            win.SetResourceReference(Window.ForegroundProperty, "TextBrush");

            var root = new StackPanel { Margin = new Thickness(18) };

            var status = new TextBlock
            {
                Text = Loc.Instance.Text("BackupWriting"),
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
            };

            var hint = new TextBlock
            {
                Text = Loc.Instance.Text("BackupWritingDevice"),
                TextWrapping = TextWrapping.Wrap,
                FontSize = 11,
                Margin = new Thickness(0, 6, 0, 10),
            };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");

            var progress = new ProgressBar
            {
                Minimum = 0,
                Maximum = FlashBackupSize / FlashChunkSize,
                Height = 16,
                Value = 0,
            };

            root.Children.Add(status);
            root.Children.Add(hint);
            root.Children.Add(progress);
            win.Content = root;

            win.Closing += (_, e) =>
            {
                if (!allowClose) e.Cancel = true;
            };

            win.Loaded += async (_, _) =>
            {
                try
                {
                    await WriteFlashDumpAsync(data,
                        (block, total) =>
                        {
                            progress.Value = block;
                            status.Text = string.Format(CultureInfo.CurrentCulture,
                                Loc.Instance.Text("BackupWritingBlock"), block, total);
                        },
                        () =>
                        {
                            status.Text = Loc.Instance.Text("BackupWritingCommit");
                        });
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                }
                finally
                {
                    allowClose = true;
                    win.Close();
                }
            };

            // Блокируем все остальные окна приложения на время записи
            var disabled = new List<Window>();
            foreach (Window w in Application.Current.Windows)
            {
                if (ReferenceEquals(w, win) || ReferenceEquals(w, this)) continue;
                if (w.IsEnabled)
                {
                    w.IsEnabled = false;
                    disabled.Add(w);
                }
            }

            try
            {
                win.ShowDialog();
            }
            finally
            {
                foreach (Window w in disabled)
                {
                    if (w.IsLoaded) w.IsEnabled = true;
                }
            }

            return error;
        }

        private async Task WriteFlashDumpAsync(byte[] data, Action<int, int>? onBlock, Action? onCommit)
        {
            const int totalBlocks = FlashBackupSize / FlashChunkSize;

            string? beginResp = await SendFlashCommandAsync("@SET FLASHB 1", "@FLASHB ", 1000);
            if (beginResp == null || !beginResp.StartsWith("@FLASHB ", StringComparison.Ordinal))
                throw new InvalidOperationException(
                    FlashFailDetail(Loc.Instance.Text("BackupStageBegin"), beginResp));

            for (int off = 0; off < FlashBackupSize; off += FlashChunkSize)
            {
                string hex = FlashToHex(data, off, FlashChunkSize);
                string cmd = $"@SET FLASHW {off} {hex}";
                // CAT-кадр приходит в приложение без завершающей ';'
                string expect = $"@FLASHW {off}";

                bool ok = false;
                string? lastResp = null;
                for (int attempt = 0; attempt < 3 && !ok; attempt++)
                {
                    string? resp = await SendFlashCommandAsync(cmd, expect, 1500);
                    lastResp = resp;
                    if (resp == null) continue;
                    if (resp.StartsWith("@ERR ", StringComparison.Ordinal)) break;
                    if (resp.StartsWith(expect, StringComparison.Ordinal)) ok = true;
                }

                if (!ok)
                    throw new InvalidOperationException(
                        FlashFailDetail(string.Format(CultureInfo.CurrentCulture,
                            Loc.Instance.Text("BackupStageBlock"), off), lastResp));

                onBlock?.Invoke(off / FlashChunkSize + 1, totalBlocks);
            }

            onCommit?.Invoke();
            string? endResp = await SendFlashCommandAsync("@SET FLASHE 1", "@FLASHE ", 6000);
            if (endResp == null || !endResp.StartsWith("@FLASHE ", StringComparison.Ordinal))
                throw new InvalidOperationException(
                    FlashFailDetail(Loc.Instance.Text("BackupStageCommit"), endResp));
        }

        private void ChkNotch_Changed(object sender, RoutedEventArgs e)
        {
            if (_uiUpdating) return;
            Cmd($"@SET NOTCH {(ChkNotch.IsChecked == true ? 1 : 0)}");
        }

        // Отложенная запись опорника после прокрутки колесом
        private void ScheduleXtallApply(ulong hz)
        {
            _xtalWheelPending = hz;

            if (_xtalWheelTimer == null)
            {
                _xtalWheelTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                _xtalWheelTimer.Tick += (_, _) =>
                {
                    _xtalWheelTimer!.Stop();
                    ApplyXtall(_xtalWheelPending);
                };
            }

            _xtalWheelTimer.Stop();
            _xtalWheelTimer.Start();
        }

        // Запись опорной частоты: диапазон, отправка в МК и возврат на прежнюю частоту
        private void ApplyXtall(ulong hz)
        {
            _xtalWheelTimer?.Stop();

            hz = Math.Clamp(hz, 1_000_000UL, 29_999_999UL);
            TxtXtall.Text = hz.ToString(CultureInfo.InvariantCulture);
            _xtalEditUntil = DateTime.MinValue;
            _xtalHoldUntil = DateTime.Now.AddSeconds(1.5);

            // Прошивка после @SET XTAL всегда уходит на 9995 кГц (режим калибровки).
            // Если галка не стоит — возвращаемся на прежнюю частоту приема.
            ulong keepFreq = _deviceLo != 0 ? _deviceLo : FreqDisplay.Value;
            bool goTo9995 = ChkXtal9995.IsChecked == true;

            Cmd($"@SET XTAL {hz}");

            if (goTo9995)
            {
                // Даем устройству уйти на 9995 кГц и сразу принимаем это значение
                _pendingLo = null;
                _lastFreqEdit = DateTime.MinValue;
            }
            else
            {
                _lastFreqEdit = DateTime.Now;
                _pendingLo = keepFreq;
                _pendingSince = DateTime.Now;

                Cmd($"FA{keepFreq:D11}");
            }
        }

        private void ChkXtal9995_Changed(object sender, RoutedEventArgs e)
        {
            _xtalGoTo9995 = ChkXtal9995.IsChecked == true;
            IniFile.Set("CAT", "Xtal9995", _xtalGoTo9995 ? 1 : 0);

            // Проверка опорника на 9995 кГц — всегда в USB
            if (_xtalGoTo9995)
            {
                SetDemodMode("USB");
                if (_cat?.IsConnected == true) _cat.CmdModeSet("USB");
            }

            // при старте программы галка восстанавливается программно — не перестраиваем
            if (_xtalCheckInit || _cat?.IsConnected != true) return;

            if (_xtalGoTo9995)
            {
                // запоминаем частоту настройки, с которой уходим на 9995
                ulong current = DisplayFrequency();
                if (current == 0) current = _deviceLo != 0 ? _deviceLo : FreqDisplay.Value;

                // 9995 кГц — точная настройка: якорь/сдвиг убираем,
                // иначе на дисплее будет 9995 + сдвиг
                _demod.CenterHz = 0;
                ClearTuneShift();
                UpdateDemodLabels();
                UpdateDemodBand();
                UpdateDemodInfo();
                UpdateShiftButtons();

                if (current != 9995000UL || _freqBefore9995 is null)
                {
                    _freqBefore9995 = current;
                    IniFile.Set("CAT", "FreqBefore9995", (int)current);
                }

                TuneFrequency(9995000UL);
            }
            else if (_freqBefore9995 is ulong back)
            {
                // галку сняли — возвращаемся на частоту, которая была до нее
                TuneFrequency(back);
            }
        }

        // Перестройка приемника с подтверждением частоты через @STAT
        private void TuneFrequency(ulong hz)
        {
            if (_cat?.IsConnected != true) return;

            // ручная перестройка снимает защелку ±10 кГц
            ClearTuneShift();
            UpdateShiftButtons();

            TuneDevice(hz);
        }

        // ==================================================================
        // Нижняя часть: I/Q, осциллограф или ничего
        // ==================================================================
        private void RbBottom_Checked(object sender, RoutedEventArgs e)
        {
            if (_bottomInit) return;
            if (sender is not RadioButton { Tag: string tag }) return;

            var view = tag switch
            {
                "Audio" => BottomView.Audio,
                "Scope" => BottomView.Scope,
                "None" => BottomView.None,
                _ => BottomView.Iq
            };

            if (view == _bottomView) return;

            SwitchBottomView(view);
            IniFile.Set("UI", "BottomView", _bottomView.ToString());
        }

        // Переключение с запоминанием раскладки каждого варианта
        private void SwitchBottomView(BottomView view)
        {
            SaveLayoutForCurrentView();

            _bottomView = view;
            ApplyBottomView();
            RestoreLayoutForCurrentView();
        }

        private void SaveLayoutForCurrentView()
        {
            double wf = RowWaterfall.ActualHeight;
            double sp = RowSpectrum.ActualHeight;
            double bt = _bottomView == BottomView.None ? 0 : RowBottom.ActualHeight;
            double sum = wf + sp + bt;

            if (sum > 10)
            {
                string suffix = _bottomView.ToString();

                IniFile.Set("Layout", "Wf" + suffix, (int)Math.Round(wf / sum * 1000));
                IniFile.Set("Layout", "Sp" + suffix, (int)Math.Round(sp / sum * 1000));

                if (_bottomView != BottomView.None)
                    IniFile.Set("Layout", "Bt" + suffix, (int)Math.Round(bt / sum * 1000));
            }

            // Положение вертикальной границы между спектрами I и Q
            if (_bottomView == BottomView.Iq)
            {
                double left = ColIqLeft.ActualWidth;
                double right = ColIqRight.ActualWidth;

                if (left + right > 10)
                    IniFile.Set("Layout", "IqLeft", (int)Math.Round(left / (left + right) * 1000));
            }

            // Положение границы аудио-спектр / аудио-осциллограф
            if (_bottomView == BottomView.Audio)
            {
                double left = ColAudioLeft.ActualWidth;
                double right = ColAudioRight.ActualWidth;

                if (left + right > 10)
                    IniFile.Set("Layout", "AudioLeft", (int)Math.Round(left / (left + right) * 1000));
            }
        }

        private void RestoreLayoutForCurrentView()
        {
            string suffix = _bottomView.ToString();

            double wf = IniFile.GetInt("Layout", "Wf" + suffix, 0);
            double sp = IniFile.GetInt("Layout", "Sp" + suffix, 0);
            double bt = IniFile.GetInt("Layout", "Bt" + suffix, 0);

            if (wf <= 0 || sp <= 0)
            {
                wf = 30;
                sp = 30;
                bt = 22;
            }

            if (_bottomView == BottomView.None)
            {
                RowWaterfall.Height = new GridLength(wf, GridUnitType.Star);
                RowSpectrum.Height = new GridLength(sp, GridUnitType.Star);
                RowBottom.Height = new GridLength(0);
                return;
            }

            if (bt <= 0) bt = 22;

            RowWaterfall.Height = new GridLength(wf, GridUnitType.Star);
            RowSpectrum.Height = new GridLength(sp, GridUnitType.Star);
            RowBottom.Height = new GridLength(bt, GridUnitType.Star);

            if (_bottomView == BottomView.Iq)
            {
                int left = IniFile.GetInt("Layout", "IqLeft", 500);

                if (left < 50) left = 50;
                if (left > 950) left = 950;

                ColIqLeft.Width = new GridLength(left, GridUnitType.Star);
                ColIqRight.Width = new GridLength(1000 - left, GridUnitType.Star);
            }

            if (_bottomView == BottomView.Audio)
            {
                int left = IniFile.GetInt("Layout", "AudioLeft", 500);

                if (left < 50) left = 50;
                if (left > 950) left = 950;

                ColAudioLeft.Width = new GridLength(left, GridUnitType.Star);
                ColAudioRight.Width = new GridLength(1000 - left, GridUnitType.Star);
            }
        }

        private void ApplyBottomView()
        {
            bool none = _bottomView == BottomView.None;

            RowSplitBottom.Height = none ? new GridLength(0) : new GridLength(8);

            // Минимальная высота графиков не должна мешать скрыть нижнюю панель
            RowBottom.MinHeight = none ? 0 : 160;
            if (none) RowBottom.Height = new GridLength(0);

            SplitBottom.Visibility = none ? Visibility.Collapsed : Visibility.Visible;
            BottomCard.Visibility = none ? Visibility.Collapsed : Visibility.Visible;

            IqPanel.Visibility = _bottomView == BottomView.Iq ? Visibility.Visible : Visibility.Collapsed;
            AudioPanel.Visibility = _bottomView == BottomView.Audio ? Visibility.Visible : Visibility.Collapsed;
            Scope.Visibility = _bottomView == BottomView.Scope ? Visibility.Visible : Visibility.Collapsed;

            if (LblBottomTitle != null)
            {
                LblBottomTitle.Text = Loc.Instance.Text(
                    _bottomView switch
                    {
                        BottomView.Audio => "AudioTitle",
                        BottomView.Scope => "Oscilloscope",
                        _ => "IqTitle"
                    });
            }

            UpdateScopeControls();
        }

        // ==================================================================
        // Осциллограф: управление (как в WinForms)
        // ==================================================================
        private void UpdateScopeControls()
        {
            if (PnlScope == null || PnlIqLevels == null || PnlAudio == null) return;

            bool scope = _bottomView == BottomView.Scope;
            bool audio = _bottomView == BottomView.Audio;
            PnlScope.Visibility = scope ? Visibility.Visible : Visibility.Collapsed;
            PnlIqLevels.Visibility = (!scope && !audio) ? Visibility.Visible : Visibility.Collapsed;
            PnlAudio.Visibility = audio ? Visibility.Visible : Visibility.Collapsed;

            if (audio) UpdateAudioLabels();

            UpdateScopeTimebase();
            UpdateScopeLabels();
        }

        private void ApplyScopeSettings()
        {
            if (Scope == null) return;

            Scope.AutoScale = _scopeAuto;
            Scope.ZeroMode = _scopeZero;
            Scope.Sensitivity = (float)Math.Pow(10.0, _scopeSens / 100.0 * 5.0);
            Scope.TriggerMode = _scopeTrig;
            Scope.TriggerLevel = _scopeTrigLevel;

            if (SldScopeSens != null) SldScopeSens.IsEnabled = !_scopeAuto;
            if (SldTrigLevel != null) SldTrigLevel.IsEnabled = _scopeTrig != OscTriggerMode.None;

            UpdateScopeTimebase();
            UpdateScopeLabels();
        }

        private void UpdateScopeTimebase()
        {
            if (Scope == null) return;

            // Как в WinForms: 100 мкс/дел .. 10 мс/дел, всего 10 делений
            double logMin = Math.Log10(100.0);
            double logMax = Math.Log10(10000.0);
            double logValue = logMin + (logMax - logMin) * (_scopeTime / 100.0);
            double timePerDivUs = Math.Pow(10.0, logValue);
            double totalSec = timePerDivUs * 10.0 / 1_000_000.0;

            double fs = Scope.SampleRate > 0 ? Scope.SampleRate : SpectrumRate;
            if (fs <= 0) fs = 48000;

            Scope.VisibleSamples = (int)Math.Clamp(Math.Round(totalSec * fs), 64, 8192);
        }

        private void UpdateScopeLabels()
        {
            if (LblScopeTime == null) return;

            double logMin = Math.Log10(100.0);
            double logMax = Math.Log10(10000.0);
            double logValue = logMin + (logMax - logMin) * (_scopeTime / 100.0);
            double timePerDivUs = Math.Pow(10.0, logValue);

            string timeText = timePerDivUs < 1000
                ? $"{timePerDivUs:F0} µs/div"
                : $"{timePerDivUs / 1000.0:F2} ms/div";

            LblScopeTime.Text = $"{Loc.Instance.Text("ScopeTime")}: {timeText}";

            double sens = Math.Pow(10.0, _scopeSens / 100.0 * 5.0);
            if (LblScopeSens != null)
                LblScopeSens.Text = $"{Loc.Instance.Text("ScopeSens")}: {FormatScopeVolts(1.0 / sens)}/div";

            if (LblTrigLevel != null)
                LblTrigLevel.Text = $"{Loc.Instance.Text("TriggerLevel")}: {NumText.Format(_scopeTrigLevel * 1000.0, "+0.00;-0.00;0", 2)} mV";
        }

        private static string FormatScopeVolts(double v)
        {
            if (v >= 1.0) return $"{v:F2} V";
            if (v >= 0.001) return $"{v * 1000.0:F1} mV";
            return $"{v * 1_000_000.0:F0} µV";
        }

        private void SldScopeTime_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_scopeInit || SldScopeTime == null) return;

            _scopeTime = SldScopeTime.Value;
            IniFile.Set("UI", "ScopeTimeDiv", _scopeTime);
            UpdateScopeTimebase();
            UpdateScopeLabels();
        }

        private void SldScopeSens_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_scopeInit || SldScopeSens == null) return;

            _scopeSens = SldScopeSens.Value;
            IniFile.Set("UI", "ScopeSens", _scopeSens);

            if (!_scopeAuto && Scope != null)
                Scope.Sensitivity = (float)Math.Pow(10.0, _scopeSens / 100.0 * 5.0);

            UpdateScopeLabels();
        }

        private void ChkScopeAuto_Changed(object sender, RoutedEventArgs e)
        {
            if (_scopeInit || ChkScopeAuto == null) return;

            _scopeAuto = ChkScopeAuto.IsChecked == true;
            if (Scope != null) Scope.AutoScale = _scopeAuto;
            if (SldScopeSens != null) SldScopeSens.IsEnabled = !_scopeAuto;

            IniFile.Set("UI", "ScopeAuto", _scopeAuto ? 1 : 0);
            UpdateScopeLabels();
        }

        private void ChkScopeZero_Changed(object sender, RoutedEventArgs e)
        {
            if (_scopeInit || ChkScopeZero == null) return;

            _scopeZero = ChkScopeZero.IsChecked == true;
            if (Scope != null) Scope.ZeroMode = _scopeZero;

            IniFile.Set("UI", "ScopeZero", _scopeZero ? 1 : 0);
        }

        private void ScopeTrigger_Checked(object sender, RoutedEventArgs e)
        {
            if (_scopeInit || Scope == null) return;

            OscTriggerMode mode = RbTrigI?.IsChecked == true ? OscTriggerMode.IChannel
                : RbTrigQ?.IsChecked == true ? OscTriggerMode.QChannel
                : OscTriggerMode.None;

            _scopeTrig = mode;
            Scope.TriggerMode = mode;
            if (SldTrigLevel != null) SldTrigLevel.IsEnabled = mode != OscTriggerMode.None;

            IniFile.Set("UI", "ScopeTrigger", (int)mode);
            UpdateScopeLabels();
        }

        private void SldTrigLevel_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_scopeInit || SldTrigLevel == null) return;

            _scopeTrigLevel = (float)SldTrigLevel.Value;
            if (Scope != null) Scope.TriggerLevel = _scopeTrigLevel;

            IniFile.Set("UI", "ScopeTrigLevel", (double)_scopeTrigLevel);
            UpdateScopeLabels();
        }

        // Заливка под графиками
        private void ChkSpecFill_Changed(object sender, RoutedEventArgs e)
        {
            _specFill = ChkSpecFill.IsChecked == true;
            Spectrum.FillEnabled = _specFill;
            IniFile.Set("Display", "SpectrumFill", _specFill ? 1 : 0);
        }

        private void ChkIqFill_Changed(object sender, RoutedEventArgs e)
        {
            _iqFill = ChkIqFill.IsChecked == true;
            SpectrumI.FillEnabled = _iqFill;
            SpectrumQ.FillEnabled = _iqFill;
            IniFile.Set("Display", "IqFill", _iqFill ? 1 : 0);
        }

        // ==================================================================
        // Цифровой КИХ-фильтр (как "Digital FIR LPF" в WinForms)
        // ==================================================================
        private void ChkDigitalLpf_Changed(object sender, RoutedEventArgs e)
        {
            _lpfEnabled = ChkDigitalLpf.IsChecked == true;

            if (_lpfInit) return;

            IniFile.Set("Filtering", "DigitalLpfEnabled", _lpfEnabled ? 1 : 0);

            if (_lpfEnabled)
            {
                double fs = _source?.SampleRate ?? 48000;
                RecalcDigitalLpf(fs);
            }
            else
            {
                lock (_lpfSync)
                {
                    _lpfCoeffs = Array.Empty<float>();
                    _lpfIndex = 0;
                }
            }
        }

        private void RecalcDigitalLpf(double sampleRate)
        {
            float cutoff = (float)(sampleRate * LpfCutoffRatio);
            float[] coeffs = DSP.DesignFlatTopLpf(cutoff, (float)sampleRate, LpfOrder);

            lock (_lpfSync)
            {
                _lpfCoeffs = coeffs;
                _lpfBufI = new float[coeffs.Length];
                _lpfBufQ = new float[coeffs.Length];
                _lpfIndex = 0;
            }
        }

        private void CmbDrv_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_uiUpdating || CmbDrv.SelectedIndex < 0) return;

            int code = 0x4C + CmbDrv.SelectedIndex;
            Cmd($"@SET DRV 0x{code:X}");
        }

        private void CmbXtalLoad_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_uiUpdating || CmbXtalLoad.SelectedIndex < 0) return;

            // 6 pF = 0x40, 8 pF = 0x80, 10 pF = 0xC0 (регистр XTAL_CL Si5351)
            int code = 0x40 * (CmbXtalLoad.SelectedIndex + 1);
            Cmd($"@SET XLOAD 0x{code:X}");
        }

        private void ChkTim8_Changed(object sender, RoutedEventArgs e)
        {
            if (_uiUpdating) return;
            Cmd($"@SET TIM8 {(ChkTim8.IsChecked == true ? 1 : 0)}");
        }

        private void ChkTim15_Changed(object sender, RoutedEventArgs e)
        {
            if (_uiUpdating) return;
            Cmd($"@SET TIM15 {(ChkTim15.IsChecked == true ? 1 : 0)}");
        }

        private void ChkFree_Changed(object sender, RoutedEventArgs e)
        {
            if (_uiUpdating) return;
            Cmd($"@SET FREE {(ChkFree.IsChecked == true ? 1 : 0)}");
        }

        private void ChkMute_Changed(object sender, RoutedEventArgs e)
        {
            _demod.Mute = ChkMute.IsChecked == true;
        }

        private void ChkSquelch_Changed(object sender, RoutedEventArgs e)
        {
            if (ChkSquelch == null) return;

            bool on = ChkSquelch.IsChecked == true;
            _demod.SquelchEnabled = on;
            if (SldSquelch != null) SldSquelch.IsEnabled = on;

            UpdateDemodLabels();
        }

        private void SldSquelch_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            _demod.SquelchThresholdDb = (float)e.NewValue;
            UpdateDemodLabels();
        }

        private void BtnCenterReset_Click(object sender, RoutedEventArgs e)
        {
            // В центр спектра: якорь любой моды — на центр, VFO = частота настройки.
            // Если был сдвиг ±10 кГц, возвращаем VFO на базовую частоту.
            if (_shiftMode is ShiftMode.Plus10 or ShiftMode.Minus10)
            {
                if (_cat?.IsConnected == true)
                    TuneDevice(_baseLo);
            }

            _shiftMode = ShiftMode.Center;
            _tuneShift = 0;
            _demod.CenterHz = 0;

            if (_deviceLo != 0) _baseLo = _deviceLo;

            UpdateDemodLabels();
            UpdateDemodBand();
            UpdateDemodInfo();
            UpdateFrequencyDisplay();
            UpdateShiftButtons();
            SyncFreeOffset();
            SaveTuneShift();
        }

        // Кнопки ±10 кГц: сдвигают якорь/полосу приема на ±10 кГц внутри спектра,
        // а VFO — в противоположную сторону, поэтому частота на дисплее не меняется.
        private void BtnCenterShift_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { CommandParameter: string arg }) return;
            if (!int.TryParse(arg, NumberStyles.Integer, CultureInfo.InvariantCulture, out int hz)) return;
            if (_cat?.IsConnected != true || _deviceLo == 0) return;

            var mode = hz > 0 ? ShiftMode.Plus10 : ShiftMode.Minus10;

            // Переход из ручного режима — базой становится текущая частота дисплея.
            if (_shiftMode is not (ShiftMode.Plus10 or ShiftMode.Minus10))
                _baseLo = DisplayFrequency();

            // VFO = база - сдвиг (для +10 кГц VFO уходит на -10 кГц),
            // якорь = +сдвиг. Дисплей = VFO + якорь = база.
            long lo = (long)_baseLo - hz;
            lo = Math.Clamp(lo, 1_000_000L, 29_999_999L);

            _shiftMode = mode;
            _tuneShift = hz;
            _demod.CenterHz = hz;

            UpdateDemodLabels();
            UpdateDemodBand();
            UpdateDemodInfo();

            TuneDevice((ulong)lo);
            UpdateFrequencyDisplay();
            UpdateShiftButtons();
            SaveTuneShift();
        }

        // Снять защелку при ручной настройке (якорь не трогаем)
        private void ClearTuneShift()
        {
            if (_shiftMode == ShiftMode.None && _tuneShift == 0 && _baseLo == 0) return;

            _shiftMode = ShiftMode.None;
            _tuneShift = 0;
            _baseLo = 0;
            SaveTuneShift();
        }

        // Частота на дисплее (VFO + сдвиг демодуляции)
        private ulong DisplayFrequency()
        {
            if (_deviceLo == 0) return 0;

            long hz = (long)_deviceLo + (long)Math.Round(_demod.CenterHz);
            return (ulong)Math.Clamp(hz, 1_000_000L, 29_999_999L);
        }

        // ==================================================================
        // TCI-сервер (частота и мода) + настройки во вкладке TCI
        // ==================================================================
        private sealed class TciBindItem
        {
            public TciBindItem(string address, string text)
            {
                Address = address;
                Text = text;
            }

            public string Address { get; }
            public string Text { get; }
            public override string ToString() => Text;
        }

        private void InitTciSettings()
        {
            _tciPort = Math.Clamp(IniFile.GetInt("TCI", "Port", 50001), 1, 65535);
            _tciTrx = Math.Clamp(IniFile.GetInt("TCI", "TrxCount", 2), 1, 8);
            _tciBind = IniFile.Get("TCI", "Bind", "");

            DataObject.AddPastingHandler(TxtTciPort, TxtTciPort_Pasting);
            DataObject.AddPastingHandler(TxtTciTrx, TxtTciTrx_Pasting);

            BuildTciBindList();

            _tciUiUpdating = true;
            TxtTciPort.Text = _tciPort.ToString();
            TxtTciTrx.Text = _tciTrx.ToString();
            // Сервер при запуске приложения всегда выключен.
            ChkTciEnable.IsChecked = false;
            _tciUiUpdating = false;

            IniFile.Set("TCI", "Enabled", 0);

            // Настройки клиента
            _tciClientHost = IniFile.Get("TCI", "ClientHost", "127.0.0.1");
            if (string.IsNullOrWhiteSpace(_tciClientHost)) _tciClientHost = "127.0.0.1";
            _tciClientPort = Math.Clamp(IniFile.GetInt("TCI", "ClientPort", 50001), 1, 65535);

            _tciModeUiUpdating = true;
            TxtTciClientHost.Text = _tciClientHost;
            TxtTciClientPort.Text = _tciClientPort.ToString();
            CmbTciMode.SelectedIndex = _tciClientMode ? 1 : 0;
            _tciModeUiUpdating = false;

            ValidateTciPort();
            ValidateTciTrx();
            ValidateTciClientHost();
            ValidateTciClientPort();
            ApplyTciMode(_tciClientMode, initial: true);
        }

        private void CmbTciMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_tciModeUiUpdating) return;
            ApplyTciMode(CmbTciMode.SelectedIndex == 1);
        }

        private void ApplyTciMode(bool client, bool initial = false)
        {
            _tciClientMode = client;

            if (PnlTciServer != null)
                PnlTciServer.Visibility = client ? Visibility.Collapsed : Visibility.Visible;
            if (PnlTciClient != null)
                PnlTciClient.Visibility = client ? Visibility.Visible : Visibility.Collapsed;

            if (client)
            {
                // Всё, что относится к нашему SDR, выключаем и блокируем.
                StopTciServer(save: false);
                StopMicBridge();
                StopSource();
                try { _cat?.Disconnect(); } catch { }

                if (_txSetupWindow != null) { try { _txSetupWindow.Close(); } catch { } }
                if (_paramsWindow != null) { try { _paramsWindow.Close(); } catch { } }

                SetSdrAudioMode(false);
                _demod.Reset();
                Volatile.Write(ref _tciIqRate, 0);
                _tciClientError = "";
                _tciClientConnecting = false;

                SetSdrControlsEnabled(false);
                UpdateTciClientStatus();
            }
            else
            {
                DisconnectTciClient();
                SetSdrControlsEnabled(true);
                UpdateTciStatus();
            }

            IniFile.Set("TCI", "Mode", client ? "Client" : "Server");
            UpdateTciIcon();
        }

        /// <summary>
        /// Блокировка элементов нашего SDR в клиентском режиме TCI.
        /// </summary>
        private void SetSdrControlsEnabled(bool enabled)
        {
            if (CmbDevice != null) CmbDevice.IsEnabled = enabled;
            if (BtnStartStop != null) BtnStartStop.IsEnabled = enabled;
            if (CmbPort != null) CmbPort.IsEnabled = enabled;
            if (CmbBaud != null) CmbBaud.IsEnabled = enabled;
            if (BtnConnect != null) BtnConnect.IsEnabled = enabled;
            if (ChkAutoConnect != null) ChkAutoConnect.IsEnabled = enabled;
            if (BtnMicBridge != null) BtnMicBridge.IsEnabled = enabled;
            if (ChkAudioIq != null) ChkAudioIq.IsEnabled = enabled;

            bool cat = enabled && _cat?.IsConnected == true && _deviceIdentified;
            if (BtnSdrParams != null) BtnSdrParams.IsEnabled = cat;
            if (BtnTxSetup != null) BtnTxSetup.IsEnabled = cat;
            if (CmbBand != null) CmbBand.IsEnabled = cat;
            if (BtnPtt != null) BtnPtt.IsEnabled = enabled && _cat?.IsConnected == true;

            if (FreqDisplay != null)
            {
                FreqDisplay.IsEnabled = enabled && _cat?.IsConnected == true;
                FreqDisplay.Opacity = FreqDisplay.IsEnabled ? 1.0 : 0.35;
            }
        }

        private void UpdateTciIcon()
        {
            if (IcoTci == null) return;

            bool on = _tciClientMode
                ? (_tciClient?.IsConnected == true)
                : (_tci?.IsRunning == true);
            bool connecting = _tciClientMode && _tciClientConnecting;

            IcoTci.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,
                                        on || connecting ? "AccentBrush" : "MutedBrush");

            if (connecting) StartTciIconPulse();
            else StopTciIconPulse();
        }

        // Пульсация иконки TCI, пока идёт подключение к серверу.
        private void StartTciIconPulse()
        {
            if (IcoTci == null || _tciIconPulsing) return;
            _tciIconPulsing = true;

            var anim = new DoubleAnimation
            {
                From = 1.0,
                To = 0.25,
                Duration = TimeSpan.FromMilliseconds(500),
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever
            };

            IcoTci.BeginAnimation(UIElement.OpacityProperty, anim);
        }

        private void StopTciIconPulse()
        {
            if (IcoTci == null) return;

            if (_tciIconPulsing)
            {
                _tciIconPulsing = false;
                IcoTci.BeginAnimation(UIElement.OpacityProperty, null);
            }

            IcoTci.Opacity = 1.0;
        }

        private void BuildTciBindList()
        {
            var items = new List<TciBindItem>
            {
                new("127.0.0.1", "127.0.0.1 — " + Loc.Instance.Text("TciBindLocal")),
                new("0.0.0.0", "0.0.0.0 — " + Loc.Instance.Text("TciBindAll"))
            };

            try
            {
                foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up)
                        continue;
                    if (ni.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
                        continue;

                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
                            continue;

                        string ip = ua.Address.ToString();
                        if (ip.StartsWith("169.254.", StringComparison.Ordinal)) continue; // APIPA
                        items.Add(new TciBindItem(ip, $"{ip} — {ni.Name}"));
                    }
                }
            }
            catch { }

            CmbTciBind.ItemsSource = items;

            int sel = items.FindIndex(i => string.Equals(i.Address, _tciBind, StringComparison.OrdinalIgnoreCase));
            if (sel < 0)
            {
                // По умолчанию — текущее сетевое подключение (первый LAN-адрес).
                sel = items.FindIndex(i => i.Address != "127.0.0.1" && i.Address != "0.0.0.0");
                if (sel < 0) sel = 0;
            }

            _tciUiUpdating = true;
            CmbTciBind.SelectedIndex = sel;
            _tciUiUpdating = false;

            _tciBind = items[sel].Address;
        }

        private string SelectedTciBind()
            => (CmbTciBind.SelectedItem as TciBindItem)?.Address ?? "127.0.0.1";

        private bool TryGetTciPort(out int port)
        {
            port = 0;
            string? text = TxtTciPort?.Text?.Trim();
            return int.TryParse(text, out port) && port >= 1 && port <= 65535;
        }

        private void ValidateTciPort()
        {
            if (TxtTciPort == null) return;

            if (TryGetTciPort(out _))
                TxtTciPort.ClearValue(Control.BorderBrushProperty);
            else
                TxtTciPort.BorderBrush = Brushes.Red;
        }

        private bool StartTciServerFromUi()
        {
            if (!TryGetTciPort(out int port))
            {
                ValidateTciPort();
                return false;
            }

            if (!TryGetTciTrx(out int trx))
            {
                ValidateTciTrx();
                return false;
            }

            string bind = SelectedTciBind();

            try { _tci?.Dispose(); } catch { }
            _tci = null;

            try
            {
                _tci = new TciServer { AllowControl = false, TrxCount = trx };
                _tci.Status += s => Dispatcher.BeginInvoke(() =>
                {
                    Log("TCI: " + s);
                    UpdateTciStatus();
                });
                // Обмен с клиентом — в общий лог (для отладки LogHX).
                _tci.Log += s => Dispatcher.BeginInvoke(() => Log("TCI " + s));
                _tci.Start(port, bind);

                _tciPort = port;
                _tciTrx = trx;
                _tciBind = bind;
                IniFile.Set("TCI", "Port", port);
                IniFile.Set("TCI", "TrxCount", trx);
                IniFile.Set("TCI", "Bind", bind);
                IniFile.Set("TCI", "Enabled", 1);

                ValidateTciPort();
                ValidateTciTrx();
                UpdateTciStatus();
                return true;
            }
            catch (Exception ex)
            {
                Log($"TCI: не удалось запустить на {bind}:{port}: {ex.Message}");
                try { _tci?.Dispose(); } catch { }
                _tci = null;
                UpdateTciStatus();
                return false;
            }
        }

        private void StopTciServer(bool save = true)
        {
            try { _tci?.Dispose(); } catch { }
            _tci = null;
            if (save) IniFile.Set("TCI", "Enabled", 0);
            UpdateTciStatus();
        }

        private void UpdateTciStatus()
        {
            bool on = _tci?.IsRunning == true;

            UpdateTciIcon();

            if (TxtTciStatus != null)
            {
                if (on)
                {
                    string freq = _tci!.Frequency > 0
                        ? $", {_tci.Frequency / 1000.0:0.000} кГц {_tci.Mode}"
                        : "";
                    TxtTciStatus.Text = $"{Loc.Instance.Text("TciListens")}: " +
                        $"{_tci.BindAddress}:{_tci.Port}, " +
                        $"{Loc.Instance.Text("TciClients")}: {_tci.ClientCount}{freq}";
                }
                else
                {
                    TxtTciStatus.Text = Loc.Instance.Text("TciOff");
                }
            }

            if (ChkTciEnable != null && ChkTciEnable.IsChecked != on)
            {
                _tciUiUpdating = true;
                ChkTciEnable.IsChecked = on;
                _tciUiUpdating = false;
            }
        }

        private void ChkTciEnable_Changed(object sender, RoutedEventArgs e)
        {
            if (_tciUiUpdating) return;

            if (ChkTciEnable.IsChecked == true)
            {
                if (!StartTciServerFromUi())
                {
                    _tciUiUpdating = true;
                    ChkTciEnable.IsChecked = false;
                    _tciUiUpdating = false;
                }
            }
            else
            {
                StopTciServer();
            }
        }

        private void BtnTci_Click(object sender, RoutedEventArgs e)
        {
            if (_tciClientMode) ToggleTciClient();
            else ToggleTciServer();
        }

        private void ToggleTciServer()
        {
            bool turnOn = _tci?.IsRunning != true;

            _tciUiUpdating = true;
            ChkTciEnable.IsChecked = turnOn;
            _tciUiUpdating = false;

            if (turnOn)
            {
                if (!StartTciServerFromUi())
                {
                    _tciUiUpdating = true;
                    ChkTciEnable.IsChecked = false;
                    _tciUiUpdating = false;
                }
            }
            else
            {
                StopTciServer();
            }
        }

        private void CmbTciBind_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_tciUiUpdating) return;

            _tciBind = SelectedTciBind();
            IniFile.Set("TCI", "Bind", _tciBind);

            if (_tci?.IsRunning == true) StartTciServerFromUi();
        }

        private void TxtTciPort_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_tciUiUpdating) return;
            ValidateTciPort();
        }

        private void TxtTciPort_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            e.Handled = e.Text.Length == 0 || !e.Text.All(char.IsDigit);
        }

        private void TxtTciPort_Pasting(object sender, DataObjectPastingEventArgs e)
        {
            if (!e.DataObject.GetDataPresent(typeof(string)))
            {
                e.CancelCommand();
                return;
            }

            string text = (string)e.DataObject.GetData(typeof(string))!;
            if (text.Length == 0 || !text.All(char.IsDigit))
                e.CancelCommand();
        }

        private void TxtTciPort_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                BtnTciApply_Click(sender, new RoutedEventArgs());
                e.Handled = true;
            }
        }

        private void BtnTciPortUp_Click(object sender, RoutedEventArgs e) => NudgeTciPort(+1);
        private void BtnTciPortDown_Click(object sender, RoutedEventArgs e) => NudgeTciPort(-1);

        private void NudgeTciPort(int delta)
        {
            int value = int.TryParse(TxtTciPort.Text, out int parsed) ? parsed : _tciPort;
            value = Math.Clamp(value + delta, 1, 65535);

            _tciUiUpdating = true;
            TxtTciPort.Text = value.ToString();
            _tciUiUpdating = false;
            ValidateTciPort();
        }

        private bool TryGetTciTrx(out int trx)
        {
            trx = 0;
            string? text = TxtTciTrx?.Text?.Trim();
            return int.TryParse(text, out trx) && trx >= 1 && trx <= 8;
        }

        private void ValidateTciTrx()
        {
            if (TxtTciTrx == null) return;

            if (TryGetTciTrx(out _))
                TxtTciTrx.ClearValue(Control.BorderBrushProperty);
            else
                TxtTciTrx.BorderBrush = Brushes.Red;
        }

        private void TxtTciTrx_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_tciUiUpdating) return;
            ValidateTciTrx();
        }

        private void TxtTciTrx_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            e.Handled = e.Text.Length == 0 || !e.Text.All(char.IsDigit);
        }

        private void TxtTciTrx_Pasting(object sender, DataObjectPastingEventArgs e)
        {
            if (!e.DataObject.GetDataPresent(typeof(string)))
            {
                e.CancelCommand();
                return;
            }

            string text = (string)e.DataObject.GetData(typeof(string))!;
            if (text.Length == 0 || !text.All(char.IsDigit))
                e.CancelCommand();
        }

        private void TxtTciTrx_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                BtnTciApply_Click(sender, new RoutedEventArgs());
                e.Handled = true;
            }
        }

        private void BtnTciTrxUp_Click(object sender, RoutedEventArgs e) => NudgeTciTrx(+1);
        private void BtnTciTrxDown_Click(object sender, RoutedEventArgs e) => NudgeTciTrx(-1);

        private void NudgeTciTrx(int delta)
        {
            int value = int.TryParse(TxtTciTrx.Text, out int parsed) ? parsed : _tciTrx;
            value = Math.Clamp(value + delta, 1, 8);

            _tciUiUpdating = true;
            TxtTciTrx.Text = value.ToString();
            _tciUiUpdating = false;
            ValidateTciTrx();
        }

        private void BtnTciApply_Click(object sender, RoutedEventArgs e)
        {
            if (!TryGetTciPort(out int port))
            {
                ValidateTciPort();
                MessageBox.Show(this, Loc.Instance.Text("TciPortInvalid"), "TCI",
                                MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!TryGetTciTrx(out int trx))
            {
                ValidateTciTrx();
                MessageBox.Show(this, Loc.Instance.Text("TciTrxInvalid"), "TCI",
                                MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string bind = SelectedTciBind();
            _tciPort = port;
            _tciTrx = trx;
            _tciBind = bind;
            IniFile.Set("TCI", "Port", port);
            IniFile.Set("TCI", "TrxCount", trx);
            IniFile.Set("TCI", "Bind", bind);

            if (ChkTciEnable.IsChecked == true)
                StartTciServerFromUi();
            else
                UpdateTciStatus();
        }

        // ==================================================================
        // TCI-клиент (IQ-поток)
        // ==================================================================
        private void BtnTciClientConnect_Click(object sender, RoutedEventArgs e) => ToggleTciClient();

        private void ToggleTciClient()
        {
            if (_tciClient != null)
            {
                if (_tciClient.IsConnected || _tciClientConnecting)
                {
                    DisconnectTciClient();
                    return;
                }

                // Неудачная/закрытая попытка — пробуем подключиться заново.
                DisconnectTciClient();
            }

            if (!TryGetTciClientHost(out string host))
            {
                ValidateTciClientHost();
                MessageBox.Show(this, Loc.Instance.Text("TciClientHostInvalid"), "TCI",
                                MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!TryGetTciClientPort(out int port))
            {
                ValidateTciClientPort();
                MessageBox.Show(this, Loc.Instance.Text("TciPortInvalid"), "TCI",
                                MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _tciClientError = "";
            _tciClientConnecting = true;

            var client = new TciClient();
            client.Status += s => Dispatcher.BeginInvoke(() =>
            {
                if (!ReferenceEquals(_tciClient, client)) return;
                _tciClientConnecting = false;
                Log(Loc.Instance.Text("TciClientLog") + ": " + s);
                UpdateTciClientStatus();
                UpdateTciIcon();
            });
            client.Log += s => Dispatcher.BeginInvoke(() => Log("TCI " + s));
            client.Error += msg => Dispatcher.BeginInvoke(() =>
            {
                if (!ReferenceEquals(_tciClient, client)) return;
                ShowTciClientError(host, port, msg);
            });
            client.Iq += OnTciIq;

            _tciClient = client;
            _tciClientHost = host;
            _tciClientPort = port;
            IniFile.Set("TCI", "ClientHost", host);
            IniFile.Set("TCI", "ClientPort", port);

            UpdateTciClientStatus();
            UpdateTciIcon();

            _ = client.ConnectAsync(host, port);
        }

        private void ShowTciClientError(string host, int port, string message)
        {
            _tciClientConnecting = false;
            _tciClientError = message;
            UpdateTciClientStatus();
            UpdateTciIcon();

            string text = string.Format(
                Loc.Instance.Text("TciClientConnectFailed"), host, port, message);

            MessageBox.Show(this, text, "TCI",
                            MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        private void DisconnectTciClient()
        {
            var client = _tciClient;
            _tciClient = null;
            if (client == null) return;

            try { client.Iq -= OnTciIq; } catch { }
            try { client.Dispose(); } catch { }

            RunOnUi(StopAudioOutput);

            Volatile.Write(ref _tciIqRate, 0);
            _dcBlocker.Reset();
            _tciClientError = "";
            _tciClientConnecting = false;
            UpdateTciClientStatus();
            UpdateTciIcon();
        }

        private void OnTciIq(float[] i, float[] q, int rate)
        {
            if (!_tciClientMode) return;

            if (rate > 0)
            {
                int prev = Volatile.Read(ref _tciIqRate);
                if (prev != rate)
                {
                    Volatile.Write(ref _tciIqRate, rate);
                    _dcBlocker.SetSampleRate(rate);
                    _demod.SetSampleRate(rate);
                    _demod.Reset();

                    // Аудиовыход открываем на частоте IQ-потока TCI-сервера
                    // (демодуляция и АРУ/шумодав/нотч/громкость — в общем тракте).
                    int r = rate;
                    RunOnUi(() =>
                    {
                        if (_tciClientMode && _tciClient != null)
                            StartAudioOutput(r);
                    });
                }
            }

            OnSamples(i, q);
        }

        // Выполнить действие в UI-потоке (события TCI приходят из потока WebSocket)
        private void RunOnUi(Action action)
        {
            if (Dispatcher.CheckAccess()) action();
            else Dispatcher.BeginInvoke(action);
        }

        private void UpdateTciClientStatus()
        {
            if (TxtTciClientStatus == null) return;

            var client = _tciClient;
            string text;

            if (client?.IsConnected == true)
            {
                _tciClientConnecting = false;
                text = $"{Loc.Instance.Text("TciConnected")}: {client.Host}:{client.Port}, " +
                       $"IQ {Volatile.Read(ref _tciIqRate)}";
                TxtTciClientStatus.ClearValue(TextBlock.ForegroundProperty);
            }
            else if (_tciClientConnecting)
            {
                text = Loc.Instance.Text("TciConnecting");
                TxtTciClientStatus.ClearValue(TextBlock.ForegroundProperty);
            }
            else if (!string.IsNullOrEmpty(_tciClientError))
            {
                text = Loc.Instance.Text("TciError") + ": " + _tciClientError;
                TxtTciClientStatus.SetResourceReference(TextBlock.ForegroundProperty, "WarnBrush");
            }
            else
            {
                text = Loc.Instance.Text("TciNotConnected");
                TxtTciClientStatus.ClearValue(TextBlock.ForegroundProperty);
            }

            TxtTciClientStatus.Text = text;

            if (BtnTciClientConnect != null)
                BtnTciClientConnect.Content = client?.IsConnected == true
                    ? Loc.Instance.Text("Disconnect")
                    : _tciClientConnecting
                        ? Loc.Instance.Text("TciCancel")
                        : Loc.Instance.Text("Connect");
        }

        private bool TryGetTciClientHost(out string host)
        {
            host = TxtTciClientHost?.Text?.Trim() ?? "";
            if (host.Length == 0) return false;
            return Uri.CheckHostName(host) != UriHostNameType.Unknown;
        }

        private void ValidateTciClientHost()
        {
            if (TxtTciClientHost == null) return;

            if (TryGetTciClientHost(out _))
                TxtTciClientHost.ClearValue(Control.BorderBrushProperty);
            else
                TxtTciClientHost.BorderBrush = Brushes.Red;
        }

        private void TxtTciClientHost_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_tciModeUiUpdating) return;
            ValidateTciClientHost();
        }

        private bool TryGetTciClientPort(out int port)
        {
            port = 0;
            string? text = TxtTciClientPort?.Text?.Trim();
            return int.TryParse(text, out port) && port >= 1 && port <= 65535;
        }

        private void ValidateTciClientPort()
        {
            if (TxtTciClientPort == null) return;

            if (TryGetTciClientPort(out _))
                TxtTciClientPort.ClearValue(Control.BorderBrushProperty);
            else
                TxtTciClientPort.BorderBrush = Brushes.Red;
        }

        private void TxtTciClientPort_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            e.Handled = e.Text.Length == 0 || !e.Text.All(char.IsDigit);
        }

        private void TxtTciClientPort_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_tciModeUiUpdating) return;
            ValidateTciClientPort();
        }

        private void PushTciState()
        {
            if (_tci == null) return;

            ulong freq = DisplayFrequency();
            if (freq == 0) return;

            _tci.SetState(freq, TciMode(_demod.Mode));
            UpdateTciStatus();
        }

        private static string TciMode(DemodMode mode) => mode switch
        {
            DemodMode.LSB => "LSB",
            DemodMode.USB => "USB",
            DemodMode.CW  => "CW",
            DemodMode.FM  => "FM",
            DemodMode.AM  => "AM",
            _ => "USB"
        };

        // FreeTune-смещение в прошивке: дисплей SDR показывает VFO + сдвиг.
        // Приложение демодулирует само, но аппаратный дисплей должен совпадать
        // с частотой на дисплее приложения.
        private void SyncFreeOffset()
        {
            if (_cat?.IsConnected != true) return;

            // Своё смещение только что отправили — не перетираем его устаревшим @STAT.
            _lastFreeOffsetSync = DateTime.Now;

            // Прошивка принимает смещение в пределах ±FREETUNE_EDGE_HZ (20 кГц).
            int offset = Math.Clamp((int)Math.Round(_demod.CenterHz), -20000, 20000);
            Cmd($"@SET FTOFF {offset}");
        }

        // Энкодер на плате в режиме FreeTune меняет смещение демодуляции
        // (freetune_offset_hz), прошивка отдаёт его в @STAT как FTOFF/FT.
        // Обновляем центр демодуляции и частоту на дисплее.
        private void ApplyDeviceFreeTune(bool enabled, int offsetHz)
        {
            if (_txState) return;
            if ((DateTime.Now - _lastFreeOffsetSync).TotalMilliseconds < 2000) return;

            int center = enabled ? Math.Clamp(offsetHz, -20000, 20000) : 0;
            if (Math.Abs(center - _demod.CenterHz) < 0.5f) return;

            _demod.CenterHz = center;
            ClearTuneShift();
            UpdateShiftButtons();
            UpdateDemodLabels();
            UpdateDemodBand();
            UpdateDemodInfo();
            UpdateFrequencyDisplay();
        }

        private void SaveTuneShift()
        {
            IniFile.Set("UI", "TuneShift", _tuneShift);
            IniFile.Set("UI", "TuneBaseLo", (int)_baseLo);
            IniFile.Set("UI", "TuneMode", (int)_shiftMode);
        }

        private void UpdateShiftButtons()
        {
            if (BtnPlus10k == null || BtnMinus10k == null) return;

            // Подсветка — через Tag="active" (шаблон FlatButton берет
            // акцентную кисть по DynamicResource и сама обновляется при смене темы)
            if (BtnCenter != null)
                BtnCenter.Tag = _shiftMode == ShiftMode.Center ? "active" : null;

            BtnPlus10k.Tag = _shiftMode == ShiftMode.Plus10 ? "active" : null;
            BtnMinus10k.Tag = _shiftMode == ShiftMode.Minus10 ? "active" : null;
        }

        // Частота на дисплее = LO устройства + сдвиг демодуляции
        private void UpdateFrequencyDisplay()
        {
            if (_deviceLo == 0) return;

            long shown = (long)_deviceLo + (long)Math.Round(_demod.CenterHz);
            shown = Math.Clamp(shown, 1_000_000, 29_999_999);

            FreqDisplay.SetValueSilent((ulong)shown);
            SyncBandByFrequency((ulong)shown);
            UpdateButtons();
        }

        // Отправка LO в устройство (без сброса сдвига ±10 кГц)
        private void TuneDevice(ulong lo)
        {
            if (_txState) return;
            if (_cat?.IsConnected != true) return;

            _bandExpect = null;

            _deviceLo = lo;
            UpdateFrequencyDisplay();

            _lastFreqEdit = DateTime.Now;
            _pendingLo = lo;
            _pendingSince = DateTime.Now;

            _cat.CmdLoFreqSet((uint)lo);
            SyncFreeOffset();
        }

        private void OnFrequencyPicked(double freq)
        {
            if (_txState) return;

            _bandExpect = null;
            // Как в WinForms: клик — шаг 100 Гц, Ctrl+клик — 1 кГц.
            // В WinForms частота настройки — это сам сдвиг демодуляции, а в WPF
            // на дисплее показана сумма LO+сдвиг, поэтому округляем именно
            // итоговую (абсолютную) частоту: тогда после клика она всегда
            // попадает на сетку 100 Гц (Ctrl — 1 кГц), даже если LO выставлен
            // по CAT с точностью до герца.
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            double step = ctrl ? 1000.0 : 100.0;

            double absolute = _deviceLo + freq;
            double snapped = Math.Round(absolute / step) * step;

            // Если LO стоит не на сетке 100 Гц (например, выставлен по CAT
            // с точностью до герца), подтягиваем и его — иначе «Центр»
            // получит герцовый остаток. Перестройка не больше 50 Гц.
            ulong lo = _deviceLo;
            if (lo != 0)
            {
                double loSnap = Math.Round(lo / 100.0) * 100.0;
                if (loSnap >= 1_000_000 && loSnap <= 29_999_999 && (ulong)loSnap != lo)
                {
                    lo = (ulong)loSnap;
                    TuneDevice(lo);
                }
            }

            double rounded = snapped - lo;
            double nyquist = SpectrumRate / 2.0;

            _demod.CenterHz = (float)Math.Clamp(rounded, -nyquist, nyquist);
            ClearTuneShift();
            UpdateShiftButtons();

            UpdateDemodBand();
            UpdateDemodLabels();
            UpdateDemodInfo();
            UpdateFrequencyDisplay();
            SyncFreeOffset();
        }

        private void OnDemodCenterWheel(double center)
        {
            if (_txState) return;

            _demod.CenterHz = (float)center;
            ClearTuneShift();
            UpdateShiftButtons();

            UpdateDemodLabels();
            UpdateDemodBand();
            UpdateDemodInfo();
            UpdateFrequencyDisplay();
            SyncFreeOffset();
        }

        private double SpectrumRate
        {
            get
            {
                if (_tciClientMode)
                {
                    int r = Volatile.Read(ref _tciIqRate);
                    return r > 0 ? r : 48000;
                }

                return _source?.SampleRate ?? 48000;
            }
        }

        private static int DemodTypeCode(DemodMode mode) => mode switch
        {
            DemodMode.LSB => 0,
            DemodMode.USB => 1,
            DemodMode.AM => 2,
            DemodMode.FM => 3,
            DemodMode.CW => 4,
            _ => 1
        };

        private void UpdateDemodBand()
        {
            if (Spectrum == null) return;
            // В режиме Demod главный спектр — это спектр звука, полосу не рисуем
            Spectrum.SetDemodBand(!_sdrAudioDemod, _demod.CenterHz, _demod.BandwidthHz,
                DemodTypeCode(_demod.Mode), _passLowHz, _demod.CwPitchHz);
        }

        private void UpdateDemodInfo()
        {
            // Полный текст со значениями пика обновляется в Timer_Tick
        }

        // Пик в полосе демодуляции (границы как при отрисовке полосы)
        private float PeakInDemodBand(float[] spec, double fs, out double left, out double right)
        {
            float high = Math.Max(100f, _demod.BandwidthHz);
            float low = Math.Clamp(_passLowHz, 0f, Math.Max(0f, high - 50f));

            switch (_demod.Mode)
            {
                case DemodMode.LSB:
                    left = _demod.CenterHz - high;
                    right = _demod.CenterHz - low;
                    break;
                case DemodMode.USB:
                    left = _demod.CenterHz + low;
                    right = _demod.CenterHz + high;
                    break;
                case DemodMode.CW:
                {
                    double pitch = Math.Clamp(_demod.CwPitchHz, 200f, 1200.0);
                    double width = Math.Clamp(_demod.BandwidthHz, 50f, 1000f);
                    double half = width / 2.0;
                    left = _demod.CenterHz + Math.Max(0.0, pitch - half);
                    right = _demod.CenterHz + pitch + half;
                    break;
                }
                default:
                    left = _demod.CenterHz - _demod.BandwidthHz / 2.0;
                    right = _demod.CenterHz + _demod.BandwidthHz / 2.0;
                    break;
            }

            int n = spec.Length;
            int i0 = (int)Math.Floor((left / fs + 0.5) * (n - 1));
            int i1 = (int)Math.Ceiling((right / fs + 0.5) * (n - 1));

            i0 = Math.Clamp(i0, 0, n - 1);
            i1 = Math.Clamp(i1, 0, n - 1);

            float max = float.MinValue;
            for (int i = i0; i <= i1; i++)
                if (spec[i] > max) max = spec[i];

            return max;
        }

        /// <summary>RMS уровня в полосе демодуляции: средняя мощность по бинам
        /// (в отличие от пика — максимального бина).</summary>
        private float RmsInDemodBand(float[] spec, double fs)
        {
            float high = Math.Max(100f, _demod.BandwidthHz);
            float low = Math.Clamp(_passLowHz, 0f, Math.Max(0f, high - 50f));

            switch (_demod.Mode)
            {
                case DemodMode.LSB:
                    {
                        double left = _demod.CenterHz - high;
                        double right = _demod.CenterHz - low;
                        return RmsInRange(spec, fs, left, right);
                    }
                case DemodMode.USB:
                    {
                        double left = _demod.CenterHz + low;
                        double right = _demod.CenterHz + high;
                        return RmsInRange(spec, fs, left, right);
                    }
                case DemodMode.CW:
                    {
                        double pitch = Math.Clamp(_demod.CwPitchHz, 200f, 1200.0);
                        double width = Math.Clamp(_demod.BandwidthHz, 50f, 1000f);
                        double half = width / 2.0;
                        double left = _demod.CenterHz + Math.Max(0.0, pitch - half);
                        double right = _demod.CenterHz + pitch + half;
                        return RmsInRange(spec, fs, left, right);
                    }
                default:
                    {
                        double left = _demod.CenterHz - _demod.BandwidthHz / 2.0;
                        double right = _demod.CenterHz + _demod.BandwidthHz / 2.0;
                        return RmsInRange(spec, fs, left, right);
                    }
            }
        }

        private static float RmsInRange(float[] spec, double fs, double left, double right)
        {
            int n = spec.Length;
            int i0 = (int)Math.Floor((left / fs + 0.5) * (n - 1));
            int i1 = (int)Math.Ceiling((right / fs + 0.5) * (n - 1));
            i0 = Math.Clamp(i0, 0, n - 1);
            i1 = Math.Clamp(i1, 0, n - 1);

            double sum = 0.0;
            int count = 0;
            for (int i = i0; i <= i1; i++)
            {
                sum += Math.Pow(10.0, spec[i] / 10.0);
                count++;
            }

            if (count == 0) return -127f;
            return (float)(10.0 * Math.Log10(sum / count));
        }

        private void OpenSMeterCalWindow()
        {
            var win = new Window
            {
                Title = Loc.Instance.Text("SMeterCal"),
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.Height,
                Width = 360,
                ShowInTaskbar = false,
                FontFamily = new FontFamily("Segoe UI"),
            };
            win.SetResourceReference(Window.BackgroundProperty, "BgBrush");
            win.SetResourceReference(Window.ForegroundProperty, "TextBrush");

            var root = new StackPanel { Margin = new Thickness(18) };

            var calLabel = new TextBlock { Margin = new Thickness(0, 0, 0, 6) };
            var calSlider = new Slider
            {
                Minimum = -30,
                Maximum = 30,
                Value = _smCalDb,
                SmallChange = 0.5,
                LargeChange = 1,
                IsMoveToPointEnabled = false,
            };

            var calApplyCheck = new CheckBox
            {
                Content = Loc.Instance.Text("SMeterCalApply"),
                IsChecked = _smCalApplied,
                Margin = new Thickness(0, 12, 0, 0),
            };

            var levelsButton = new Button
            {
                Content = Loc.Instance.Text("SMeterLevels"),
                Margin = new Thickness(0, 12, 0, 0),
                Padding = new Thickness(12, 5, 12, 5),
            };
            levelsButton.SetResourceReference(FrameworkElement.StyleProperty, "FlatButton");
            levelsButton.Click += (_, _) => OpenSMeterLevelsWindow(win);

            root.Children.Add(calLabel);
            root.Children.Add(calSlider);
            root.Children.Add(calApplyCheck);
            root.Children.Add(levelsButton);

            void UpdateCalLabel()
            {
                calLabel.Text = $"{Loc.Instance.Text("SMeterCal")}: {NumText.Format(_smCalDb, "+0.0;-0.0;0.0", 1)} dBm";
            }

            calSlider.ValueChanged += (_, e) =>
            {
                _smCalDb = Math.Clamp(e.NewValue, -30.0, 30.0);
                ResetSMeterPeaks();
                IniFile.Set("UI", "SMeterCalDb", _smCalDb);
                UpdateCalLabel();
            };

            calApplyCheck.Checked += (_, _) =>
            {
                _smCalApplied = true;
                ResetSMeterPeaks();
                IniFile.Set("UI", "SMeterCalApplied", 1);
            };
            calApplyCheck.Unchecked += (_, _) =>
            {
                _smCalApplied = false;
                ResetSMeterPeaks();
                IniFile.Set("UI", "SMeterCalApplied", 0);
            };

            void OnCalWheel(object sender, MouseWheelEventArgs e)
            {
                if (sender is not Slider s) return;
                double step = 0.5;
                s.Value = Math.Clamp(s.Value + (e.Delta > 0 ? step : -step), s.Minimum, s.Maximum);
                e.Handled = true;
            }

            void OnCalClick(object sender, MouseButtonEventArgs e)
            {
                if (sender is not Slider s) return;

                // Двойной клик по ползунку — сброс калибровки в 0
                if (e.ClickCount == 2)
                {
                    s.Value = 0.0;
                    e.Handled = true;
                    return;
                }

                if (IsThumbClick(e.OriginalSource as DependencyObject)) return;

                double step = 1.0;
                double fraction = s.ActualWidth > 0 ? e.GetPosition(s).X / s.ActualWidth : 0.5;
                double target = s.Minimum + fraction * (s.Maximum - s.Minimum);
                double dir = target >= s.Value ? 1.0 : -1.0;
                s.Value = Math.Clamp(s.Value + dir * step, s.Minimum, s.Maximum);
                e.Handled = true;
            }

            calSlider.PreviewMouseWheel += OnCalWheel;
            calSlider.PreviewMouseLeftButtonDown += OnCalClick;
            UpdateCalLabel();

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 16, 0, 0),
            };
            var okButton = new Button
            {
                Content = Loc.Instance.Text("Close"),
                MinWidth = 96,
                Padding = new Thickness(12, 5, 12, 5),
                IsDefault = true,
                IsCancel = true,
            };
            okButton.SetResourceReference(FrameworkElement.StyleProperty, "FlatButton");
            okButton.Click += (_, _) => win.Close();
            buttons.Children.Add(okButton);
            root.Children.Add(buttons);

            win.Content = root;
            win.ShowDialog();
        }

        private Window? _sMeterLevelsWindow;

        // Немодальное информационное окно: стандартные уровни КВ от S1 до S9+60
        private void OpenSMeterLevelsWindow(Window owner)
        {
            if (_sMeterLevelsWindow != null)
            {
                if (_sMeterLevelsWindow.WindowState == WindowState.Minimized)
                    _sMeterLevelsWindow.WindowState = WindowState.Normal;
                _sMeterLevelsWindow.Activate();
                return;
            }

            var win = new Window
            {
                Title = Loc.Instance.Text("SMeterLevelsTitle"),
                Owner = owner,
                ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.Height,
                Width = 520,
                ShowInTaskbar = false,
                FontFamily = new FontFamily("Segoe UI"),
            };
            win.SetResourceReference(Window.BackgroundProperty, "BgBrush");
            win.SetResourceReference(Window.ForegroundProperty, "TextBrush");

            double savedLeft = IniFile.GetDouble("Window", "SMeterLevelsLeft", double.NaN);
            double savedTop = IniFile.GetDouble("Window", "SMeterLevelsTop", double.NaN);
            if (!double.IsNaN(savedLeft) && !double.IsNaN(savedTop))
            {
                double minLeft = SystemParameters.VirtualScreenLeft - win.Width + 120;
                double maxLeft = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 120;
                double minTop = SystemParameters.VirtualScreenTop;
                double maxTop = SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 80;

                win.WindowStartupLocation = WindowStartupLocation.Manual;
                win.Left = Math.Clamp(savedLeft, minLeft, maxLeft);
                win.Top = Math.Clamp(savedTop, minTop, maxTop);
            }
            else
            {
                win.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }

            var root = new StackPanel { Margin = new Thickness(16) };

            var header = new TextBlock
            {
                Text = Loc.Instance.Text("SMeterLevelsTitle"),
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10),
            };
            root.Children.Add(header);

            Brush borderBrush = (Brush)FindResource("BorderBrush");
            Brush headerBrush = (Brush)FindResource("MutedBrush");

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(145) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            void AddCell(int row, int col, string text, bool isHeader = false)
            {
                var border = new Border
                {
                    BorderBrush = borderBrush,
                    BorderThickness = new Thickness(0, 0, col == 2 ? 0 : 1, 1),
                    Padding = new Thickness(8, 5, 8, 5),
                };
                var tb = new TextBlock
                {
                    Text = text,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = isHeader ? 12.0 : 12.5,
                    FontWeight = isHeader ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = isHeader ? headerBrush : (Brush)FindResource("TextBrush"),
                    TextAlignment = isHeader ? (col == 0 ? TextAlignment.Left : TextAlignment.Center) : TextAlignment.Left,
                };
                border.Child = tb;
                Grid.SetRow(border, row);
                Grid.SetColumn(border, col);
                grid.Children.Add(border);
            }

            // Заголовок таблицы
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            AddCell(0, 0, Loc.Instance.Text("SMeterColS"), isHeader: true);
            AddCell(0, 1, Loc.Instance.Text("SMeterColDbm"), isHeader: true);
            AddCell(0, 2, Loc.Instance.Text("SMeterColUv"), isHeader: true);

            // Стандартная шкала КВ: S9 = −73 дБм (50 мкВ на 50 Ом), 6 дБ на балл S
            // (S9+60 … S1, как в справочной таблице)
            var rows = new List<(string label, int dbm, double uv, bool showMv)>
            {
                ("S9+60", -13, 50000.0, true),
                ("S9+50", -23, 16000.0, true),
                ("S9+40", -33,  5000.0, true),
                ("S9+30", -43,  1600.0, true),
                ("S9+20", -53,   500.0, false),
                ("S9+10", -63,   160.0, false),
                ("S9",    -73,    50.0, false),
                ("S8",    -79,    25.0, false),
                ("S7",    -85,    12.6, false),
                ("S6",    -91,     6.3, false),
                ("S5",    -97,     3.2, false),
                ("S4",   -103,     1.6, false),
                ("S3",   -109,     0.8, false),
                ("S2",   -115,     0.4, false),
                ("S1",   -121,     0.2, false),
            };

            int rowIndex = 1;
            foreach (var (label, dbm, uv, showMv) in rows)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                AddCell(rowIndex, 0, label);
                AddCell(rowIndex, 1, dbm.ToString(CultureInfo.CurrentCulture));

                string uvText = NumText.Format(uv, "#,##0.#", 1) + " " + Loc.Instance.Text("UnitUv");
                if (showMv)
                {
                    string mvText = NumText.Format(uv / 1000.0, "0.#", 1) + " " + Loc.Instance.Text("UnitMv");
                    uvText += $" ({mvText})";
                }
                AddCell(rowIndex, 2, uvText);
                rowIndex++;
            }

            root.Children.Add(new Border
            {
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1, 1, 1, 0),
                CornerRadius = new CornerRadius(4),
                Child = grid,
            });

            win.Content = root;
            win.Closed += (_, _) =>
            {
                Rect b = win.WindowState == WindowState.Normal
                    ? new Rect(win.Left, win.Top, win.Width, win.Height)
                    : win.RestoreBounds;
                IniFile.Set("Window", "SMeterLevelsLeft", b.Left);
                IniFile.Set("Window", "SMeterLevelsTop", b.Top);
                _sMeterLevelsWindow = null;
            };

            _sMeterLevelsWindow = win;
            win.Show();
        }

        private void ResetSMeterPeaks()
        {
            _smPeakDb = -127f;
            _smRmsPeakDb = -127f;
            _smPeakLastTicks = 0;
            _smPeakHoldTicks = 0;
            _smRmsPeakLastTicks = 0;
            _smRmsPeakHoldTicks = 0;
            _smAvgPowerSum = 0;
            _smAvgSamples = 0;
            _smAvgWindowTicks = 0;
            _smAvgSync = true;
        }

        // Пик: держится, затем падает всё быстрее (ступени 1.5 → 5 → 12 → 25 → 50 дБ/с).
        private static float UpdatePeakTracker(float peakDb, ref long lastTicks, ref long holdTicks,
                                               float targetDb)
        {
            long now = Environment.TickCount64;
            float target = Math.Clamp(targetDb, -127f, -13f);

            if (target >= peakDb || peakDb <= -127f)
            {
                lastTicks = now;
                holdTicks = now;
                return target;
            }

            double dt = lastTicks == 0
                ? 0.0
                : Math.Clamp((now - lastTicks) / 1000.0, 0.0, 0.2);
            lastTicks = now;
            if (dt <= 0.0) return peakDb;

            double age = holdTicks == 0 ? 0.0 : Math.Max(0.0, (now - holdTicks) / 1000.0);
            double rate = age < 0.5 ? 1.5
                        : age < 1.0 ? 5.0
                        : age < 1.5 ? 12.0
                        : age < 2.0 ? 25.0
                        : 50.0;

            float next = peakDb - (float)(rate * dt);
            if (next <= target)
                return target;
            return Math.Clamp(next, -127f, -13f);
        }

        // S-метр (S9 = -73 dBm, 6 дБ на балл) — как в WinForms
        private void UpdateSMeter(float levelDb, float peakDb)
        {
            if (SMeter == null) return;
            if (float.IsNaN(levelDb) || float.IsInfinity(levelDb)) levelDb = -127f;
            if (float.IsNaN(peakDb) || float.IsInfinity(peakDb)) peakDb = levelDb;

            if (_smCalApplied)
            {
                levelDb += (float)_smCalDb;
                peakDb += (float)_smCalDb;
            }

            float peakForDisplay;
            if (_smModeRms)
            {
                // В RMS-режиме «пик» — это пик RMS-уровня, а не мгновенный пик.
                _smRmsPeakDb = UpdatePeakTracker(_smRmsPeakDb, ref _smRmsPeakLastTicks,
                                                 ref _smRmsPeakHoldTicks, levelDb);
                peakForDisplay = _smRmsPeakDb;
            }
            else
            {
                _smPeakDb = UpdatePeakTracker(_smPeakDb, ref _smPeakLastTicks,
                                              ref _smPeakHoldTicks, peakDb);
                peakForDisplay = _smPeakDb;
            }

            SMeter.LevelDb = levelDb;
            SMeter.PeakDb = peakForDisplay;

            if (LblSMeterS != null)
            {
                string sp = ConvertToSMeter(peakForDisplay);
                LblSMeterPeak.Text = $"{Loc.Instance.Text("Peak")} {sp}";

                // mV/dBm: усредняем мощность за окно 0,5 с и обновляем подписи раз в 0,5 с.
                long nowTicks = Stopwatch.GetTimestamp();
                if (_smAvgWindowTicks == 0)
                {
                    _smAvgWindowTicks = nowTicks;
                    _smAvgPowerSum = 0;
                    _smAvgSamples = 0;
                }

                _smAvgPowerSum += Math.Pow(10.0, levelDb / 10.0);
                _smAvgSamples++;

                double elapsed = (nowTicks - _smAvgWindowTicks) / (double)Stopwatch.Frequency;
                if (_smAvgSync || elapsed >= 0.5)
                {
                    double avgPower = _smAvgSamples > 0 ? _smAvgPowerSum / _smAvgSamples : 1e-30;
                    float avgDb = (float)(10.0 * Math.Log10(Math.Max(avgPower, 1e-300)));

                    LblSMeterS.Text = FormatMv(avgDb);
                    LblSMeterDb.Text = $"{NumText.Format(avgDb, "F1", 1)} dBm";

                    _smAvgSync = false;
                    _smAvgPowerSum = 0;
                    _smAvgSamples = 0;
                    _smAvgWindowTicks = nowTicks;
                }
            }
        }

        private void BtnSMeterMode_Click(object sender, RoutedEventArgs e)
        {
            _smModeRms = !_smModeRms;
            ResetSMeterPeaks();
            IniFile.Set("UI", "SMeterModeRms", _smModeRms ? 1 : 0);
            UpdateSMeterModeButton();
        }

        private void UpdateSMeterModeButton()
        {
            if (BtnSMeterMode != null)
                BtnSMeterMode.Content = _smModeRms ? "RMS" : "PEAK";
        }

        /// <summary>
        /// Текущий уровень сигнала в милливольтах (полная шкала АЦП 3.3 В —
        /// как в осциллографе).
        /// </summary>
        private static string FormatMv(float db)
        {
            double mv = 3300.0 * Math.Pow(10.0, db / 20.0);

            if (mv >= 100.0) return mv.ToString("0") + " mV";
            if (mv >= 10.0) return mv.ToString("0.0") + " mV";
            if (mv >= 1.0) return mv.ToString("0.00") + " mV";
            return mv.ToString("0.000") + " mV";
        }

        /// <summary>
        /// Авто-нотч приложения: находит самый сильный тональный пик
        /// в полосе пропускания и настраивает на него режектор.
        /// </summary>
        private void UpdateAutoNotch(float[] spec, double fs, bool audioDomain)
        {
            if (!_demod.AppNotchEnabled) return;
            if ((DateTime.Now - _lastAutoNotch).TotalMilliseconds < 120) return;
            _lastAutoNotch = DateTime.Now;

            double f = FindNotchFreq(spec, fs, audioDomain);
            if (f <= 0) return;

            f = Math.Clamp(f, 60, 5000);

            if (_appNotchFreq <= 0 || Math.Abs(_appNotchFreq - f) > 150)
                _appNotchFreq = f;
            else
                _appNotchFreq += 0.35 * (f - _appNotchFreq);

            float nf = (float)_appNotchFreq;
            if (Math.Abs(nf - _demod.AppNotchFreqHz) > 1.0f)
            {
                _demod.AppNotchFreqHz = nf;
                _demod.RefreshAppNotch();
                UpdateProcessingLabels();
            }
        }

        /// <summary>
        /// Частота самого сильного тонального пика в полосе, приведенная
        /// к частоте демодулированного звука (0 — пик не найден).
        /// </summary>
        private double FindNotchFreq(float[] spec, double fs, bool audioDomain)
        {
            int n = spec.Length;
            if (n < 16 || fs <= 0) return 0;

            double center = _demod.CenterHz;
            double bw = Math.Max(200.0, _demod.BandwidthHz);

            double binHz = audioDomain ? fs / (2.0 * (n - 1)) : fs / n;
            double left, right;

            if (audioDomain)
            {
                left = 60;
                right = Math.Min(5000.0, fs * 0.45);
            }
            else
            {
                switch (_demod.Mode)
                {
                    case DemodMode.LSB:
                        left = center - bw; right = center;
                        break;
                    case DemodMode.USB:
                        left = center; right = center + bw;
                        break;
                    case DemodMode.CW:
                        {
                            double pitch = Math.Clamp(_demod.CwPitchHz, 200.0, 1200.0);
                            double width = Math.Clamp(_demod.BandwidthHz, 50.0, 1000.0);
                            double half = width / 2.0;
                            left = center + Math.Max(0.0, pitch - half);
                            right = center + pitch + half;
                            break;
                        }
                    default:
                        left = center - bw / 2; right = center + bw / 2;
                        break;
                }
            }

            int i0, i1;
            if (audioDomain)
            {
                i0 = (int)Math.Ceiling(left / binHz);
                i1 = (int)Math.Floor(right / binHz);
            }
            else
            {
                i0 = (int)Math.Ceiling(left / binHz + n / 2.0);
                i1 = (int)Math.Floor(right / binHz + n / 2.0);
            }

            i0 = Math.Clamp(i0, 1, n - 2);
            i1 = Math.Clamp(i1, 1, n - 2);
            if (i1 - i0 < 2) return 0;

            // Средний уровень полосы — чтобы не резать случайный шумовой выброс
            double sum = 0;
            for (int i = i0; i <= i1; i++) sum += spec[i];
            float floorDb = (float)(sum / (i1 - i0 + 1));

            int best = -1;
            float bestDb = float.MinValue;

            for (int i = i0; i <= i1; i++)
            {
                double fAudio;
                if (audioDomain)
                {
                    fAudio = i * binHz;
                }
                else
                {
                    double f = (i - n / 2.0) * binHz;
                    fAudio = _demod.Mode == DemodMode.LSB ? center - f
                           : (_demod.Mode == DemodMode.AM || _demod.Mode == DemodMode.FM)
                               ? Math.Abs(f - center)
                               : f - center;
                }

                if (fAudio < 60.0 || fAudio > 5000.0) continue;
                if (spec[i] > bestDb)
                {
                    bestDb = spec[i];
                    best = i;
                }
            }

            if (best < 0 || bestDb < floorDb + 9.0f) return 0;

            // Пик должен быть узким (гетеродин/несущая), а не формантом речи:
            // сравниваем с уровнем в стороне 250…700 Гц
            int d1 = Math.Max(3, (int)Math.Round(250.0 / binHz));
            int d2 = Math.Max(d1 + 3, (int)Math.Round(700.0 / binHz));
            double around = 0;
            int aroundN = 0;

            for (int side = -1; side <= 1; side += 2)
            {
                for (int j = d1; j <= d2; j++)
                {
                    int i = best + side * j;
                    if (i <= i0 || i >= i1) continue;
                    around += spec[i];
                    aroundN++;
                }
            }

            if (aroundN > 0 && bestDb < around / aroundN + 10.0)
                return 0;

            // Параболическая интерполяция вершины (точнее, чем целый бин)
            double delta = 0;
            if (best > 0 && best < n - 1)
            {
                double y1 = spec[best - 1], y2 = spec[best], y3 = spec[best + 1];
                double den = y1 - 2 * y2 + y3;
                if (Math.Abs(den) > 1e-6)
                    delta = Math.Clamp(0.5 * (y1 - y3) / den, -0.5, 0.5);
            }

            if (audioDomain) return (best + delta) * binHz;

            double peakFreq = (best + delta - n / 2.0) * binHz;
            return _demod.Mode == DemodMode.LSB ? center - peakFreq
                 : (_demod.Mode == DemodMode.AM || _demod.Mode == DemodMode.FM)
                     ? Math.Abs(peakFreq - center)
                     : peakFreq - center;
        }

        private static string ConvertToSMeter(float peakDb)
        {
            float dbAboveS9 = peakDb + 73.0f;

            if (dbAboveS9 >= 55) return "S9+60";
            if (dbAboveS9 >= 45) return "S9+50";
            if (dbAboveS9 >= 35) return "S9+40";
            if (dbAboveS9 >= 25) return "S9+30";
            if (dbAboveS9 >= 15) return "S9+20";
            if (dbAboveS9 >= 5) return "S9+10";
            if (dbAboveS9 >= -3) return "S9";

            int stepsBelow = (int)Math.Ceiling(-dbAboveS9 / 6.0f);
            int sNumber = 9 - stepsBelow;
            sNumber = Math.Clamp(sNumber, 0, 9);
            return $"S{sNumber}";
        }

        // Шрифт частоты — по правой кнопке мыши
        private void BuildFreqMenu()
        {
            var menu = new ContextMenu();

            AddFreqStyleItem(menu, "FreqFontSegment7", FreqDisplayStyle.Segment7);
            AddFreqStyleItem(menu, "FreqFontThin", FreqDisplayStyle.Thin);
            AddFreqStyleItem(menu, "FreqFontDsegClassic", FreqDisplayStyle.DsegClassic);
            AddFreqStyleItem(menu, "FreqFontDsegModern", FreqDisplayStyle.DsegModern);

            menu.Items.Add(new Separator());

            menu.Items.Add(ColorMenuItem(Loc.Instance.Text("DigitColor"), _freqDigitColor, (s, e) =>
                PickColor("UI", "FreqColor", _freqDigitColor, c =>
                {
                    _freqDigitColor = c;
                    FreqDisplay.DigitColor = c;
                    BuildFreqMenu();
                })));

            menu.Items.Add(ColorMenuItem(Loc.Instance.Text("BackColor"), _freqBackColor, (s, e) =>
                PickColor("UI", "FreqBackColor", _freqBackColor, c =>
                {
                    _freqBackColor = c;
                    FreqDisplay.BackgroundColor = c;
                    BuildFreqMenu();
                })));

            FreqDisplay.ContextMenu = menu;
            FreqDisplay.DisplayStyle = _freqStyle;
        }

        private void AddFreqStyleItem(ContextMenu menu, string key, FreqDisplayStyle style)
        {
            var item = new MenuItem
            {
                Header = Loc.Instance.Text(key),
                IsCheckable = true,
                IsChecked = _freqStyle == style
            };

            item.Click += (s, e) =>
            {
                _freqStyle = style;
                FreqDisplay.DisplayStyle = style;
                IniFile.Set("UI", "FreqFont", style.ToString());
                BuildFreqMenu();
            };

            menu.Items.Add(item);
        }

        private void SetDemodMode(string mode, bool forceBandwidth = false)
        {
            if (Enum.TryParse<DemodMode>(mode, ignoreCase: true, out var m))
            {
                bool changed = _demod.Mode != m;
                _demod.Mode = m;

                // Передача разрешена только в LSB/USB на 80/40/20/15/10 м:
                // при недопустимой моде во время TX снимаем PTT и возвращаемся в RX.
                if (_txState && !IsTxModeAllowed(m))
                {
                    if (_cat?.IsConnected == true) _cat.CmdPtt(false);
                    _txState = false;
                    Interlocked.Exchange(ref _lastSamplesTicks, DateTime.UtcNow.Ticks);
                    _demod.Reset();
                }

                // Смена моды — начинаем с чистого состояния фильтров/АРУ,
                // иначе хвосты предыдущей демодуляции слышны как артефакты.
                if (changed) _demod.Reset();
                if (changed) ApplyAudioLevelsForMode();

                // При смене моды — типовая полоса, как в WinForms.
                // Первую синхронизацию с SSB при выборе диапазона/CAT не трогаем,
                // чтобы не сбросить сохраненную пользователем полосу; для AM/FM/CW
                // и для кнопок режима ставим всегда (даже если мода уже активна).
                if ((changed && (_modeSeen || m is DemodMode.AM or DemodMode.FM or DemodMode.CW)) ||
                    forceBandwidth)
                    ApplyModeBandwidth(m);

                _modeSeen = true;

                UpdateBwPresetButtons();
                HighlightMode(m);
                UpdateDemodLabels();
                UpdateDemodBand();
                UpdateAudioPassband();
                UpdateButtons();
            }
        }

        private static float MinBandwidthForMode(DemodMode mode) =>
            mode == DemodMode.CW ? 50f : 200f;

        private void ApplyModeBandwidth(DemodMode mode)
        {
            float bw = mode switch
            {
                DemodMode.AM => 6000f,
                DemodMode.FM => 12500f,
                DemodMode.CW => 500f,
                _ => 2700f
            };

            if (SldBw == null) return;

            SldBw.Minimum = MinBandwidthForMode(mode);
            SldBw.Maximum = MaxBandwidthForMode(mode);
            bw = (float)Math.Clamp(bw, SldBw.Minimum, SldBw.Maximum);

            if (Math.Abs(SldBw.Value - bw) < 0.5)
            {
                _demod.BandwidthHz = bw;
                UpdateDemodLabels();
                UpdateDemodBand();
                return;
            }

            SldBw.Value = bw;
        }

        // Подсветка активной кнопки моды
        private void HighlightMode(DemodMode mode)
        {
            if (ModeButtons == null) return;

            foreach (var child in ModeButtons.Children)
            {
                if (child is not Button b || b.Tag is not string tag) continue;

                bool active = Enum.TryParse<DemodMode>(tag, ignoreCase: true, out var m) && m == mode;

                b.Background = active
                    ? (Brush)FindResource("AccentDarkBrush")
                    : (Brush)FindResource("PanelAltBrush");
                b.Foreground = active ? Brushes.White : (Brush)FindResource("TextBrush");
            }

            UpdateBwPresetHighlight();
        }

        private void UpdateDemodLabels()
        {
            if (LblBw == null || LblCenter == null || LblVolume == null) return;

            string hz = Loc.Instance.Text("Hz");
            bool ssb = _demod.Mode is DemodMode.LSB or DemodMode.USB;

            LblBw.Text = ssb
                ? $"{Loc.Instance.Text("PassHigh")}: {_demod.BandwidthHz:0} {hz}"
                : $"{Loc.Instance.Text("Bandwidth")}: {_demod.BandwidthHz:0} {hz}";

            if (LblBwLow != null && SldBwLow != null)
            {
                LblBwLow.Text = $"{Loc.Instance.Text("PassLow")}: {Math.Clamp(_passLowHz, 0f, Math.Max(0f, _demod.BandwidthHz - 50f)):0} {hz}";
                SldBwLow.IsEnabled = ssb;
            }

            SyncPassbandSliders();

            LblCenter.Text = $"{Loc.Instance.Text("Center")}: {NumText.Format(_demod.CenterHz, "+0;-0;0", 0)} {hz}";
            LblVolume.Text = $"{Loc.Instance.Text("Volume")}: {NumText.Format(_demod.VolumePercent, "0", 0)}%";

            if (LblSquelch != null)
            {
                LblSquelch.Text = _demod.SquelchEnabled
                    ? $"{Loc.Instance.Text("SquelchThreshold")}: {NumText.Format(_demod.SquelchThresholdDb, "0", 0)} {Loc.Instance.Text("Db")}"
                    : $"{Loc.Instance.Text("SquelchThreshold")}: —";
            }

            UpdateAgcLabels();
            UpdateProcessingLabels();
        }

        private void UpdateAgcLabels()
        {
            if (LblAgcAttack == null || LblAgcDecay == null) return;

            string ms = Loc.Instance.Text("Ms");
            LblAgcAttack.Text = $"{Loc.Instance.Text("AgcAttack")}: {_demod.AgcAttackMs:0} {ms}";
            LblAgcDecay.Text = $"{Loc.Instance.Text("AgcDecay")}: {_demod.AgcDecayMs:0} {ms}";
        }

        private void UpdateProcessingLabels()
        {
            if (LblAppNotchFreq == null || LblNnr == null) return;

            LblAppNotchFreq.Text = _demod.AppNotchEnabled
                ? $"{Loc.Instance.Text("AppNotchFreq")}: {_demod.AppNotchFreqHz:0} {Loc.Instance.Text("Hz")}"
                : $"{Loc.Instance.Text("AppNotchFreq")}: —";

            LblNnr.Text = $"{Loc.Instance.Text("NnrStrength")}: {_demod.NnrStrength * 100:0}%";
        }

        // Кнопка PTT — переключатель: нажал — передача, нажал еще раз — прием.
        private void BtnPtt_Click(object sender, RoutedEventArgs e)
        {
            TogglePtt();
        }

        private void ToggleParamsWindow()
        {
            if (_tciClientMode) return;
            if (_paramsWindow != null)
            {
                _paramsWindow.Close();
                return;
            }
            BtnSdrParams_Click(this, new RoutedEventArgs());
        }

        private void ToggleTxSetupWindow()
        {
            if (_tciClientMode) return;
            if (_txSetupWindow != null)
            {
                _txSetupWindow.Close();
                return;
            }
            BtnTxSetup_Click(this, new RoutedEventArgs());
        }

        /// <summary>
        /// F1/F2/F3 — общая обработка из главного и дочерних окон.
        /// Возвращает true, если клавиша обработана.
        /// </summary>
        public bool HandleHotkey(Key key)
        {
            switch (key)
            {
                case Key.F1: ToggleMicBridge();      return true;
                case Key.F2:
                    // ОСНОВНОЕ -> НАСТРОЙКИ -> TCI -> ОСНОВНОЕ
                    if (PanelTabs != null && PanelTabs.Items.Count > 0)
                    {
                        PanelTabs.SelectedIndex =
                            (PanelTabs.SelectedIndex + 1) % PanelTabs.Items.Count;
                        return true;
                    }
                    return false;
                case Key.F3: ToggleParamsWindow();   return true;
                case Key.F4: ToggleTxSetupWindow();  return true;
                case Key.F5:
                    if (_tciClientMode) ToggleTciClient();
                    else ToggleTciServer();
                    return true;
                case Key.Escape:
                    if (_cat?.IsConnected == true)
                    {
                        TogglePtt();
                        return true;
                    }
                    return false;
                default: return false;
            }
        }

        // ESC — переключение TX/RX: одно нажатие — передача, еще одно — прием.
        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (HandleHotkey(e.Key))
                e.Handled = true;
        }

        // Разрешение передачи по частоте: только 80/40/20/15/10 м.
        private static bool IsTxBandFrequency(ulong hz) =>
            (hz >= 3_500_000 && hz < 3_800_000) ||     // 80 м
            (hz >= 7_000_000 && hz < 7_200_000) ||     // 40 м
            (hz >= 14_000_000 && hz < 14_350_000) ||   // 20 м
            (hz >= 21_000_000 && hz < 21_450_000) ||   // 15 м
            (hz >= 28_000_000 && hz < 30_000_000);     // 10 м

        private bool TxBandAllowed => IsTxBandFrequency(DisplayFrequency());

        // Передача разрешена только в LSB/USB и на 80/40/20/15/10 м
        private bool TxModeAllowed =>
            (_demod.Mode is DemodMode.LSB or DemodMode.USB) && TxBandAllowed;

        private bool IsTxModeAllowed(DemodMode mode) =>
            (mode is DemodMode.LSB or DemodMode.USB) && TxBandAllowed;

        // Общее переключение TX/RX для кнопки и ESC
        private void TogglePtt()
        {
            if (_tciClientMode) return;
            if (_cat?.IsConnected != true) return;

            bool turnOn = !_txState;
            if (turnOn && !TxModeAllowed)
            {
                // Кнопка заблокирована, но ESC/вызов может прийти напрямую
                UpdateButtons();
                return;
            }

            _cat.CmdPtt(turnOn);

            // Не ждем следующего @STAT — сразу обновляем интерфейс
            _txState = turnOn;
            if (!turnOn)
            {
                // Поток RX возобновится не сразу — не даём watchdog'у
                // сработать по старой метке до прихода первых отсчётов.
                Interlocked.Exchange(ref _lastSamplesTicks, DateTime.UtcNow.Ticks);
                _demod.Reset();   // чистый старт приема после передачи
            }
            UpdateButtons();
        }

        // ==================================================================
        // Прочее
        // ==================================================================
        private void Log(string text)
        {
            string line = $"{DateTime.Now:HH:mm:ss}  {text}";

            _logLines.Add(line);
            if (_logLines.Count > 1000)
                _logLines.RemoveRange(0, _logLines.Count - 1000);

            _terminal?.Append(line);
        }

        // Терминал CAT в отдельном окне
        private void BtnTerminal_Click(object sender, RoutedEventArgs e)
        {
            if (_terminal == null || !_terminal.IsVisible)
            {
                _terminal = new CatTerminalWindow
                {
                    Owner = this,
                    SendCommand = cmd =>
                    {
                        if (_cat?.IsConnected != true) return false;

                        _cat.SendCommand(cmd);
                        return true;
                    }
                };
                _terminal.Closed += (s, args) => _terminal = null;
                _terminal.SetLines(_logLines);
                _terminal.Show();
            }
            else
            {
                _terminal.Activate();
            }
        }

        // ==================================================================
        // Менеджер частот
        // ==================================================================
        private void BtnAbout_Click(object sender, RoutedEventArgs e) => OpenAboutWindow();

        private void OpenAboutWindow()
        {
            var win = new Window
            {
                Title = Loc.Instance.Text("AboutTitle"),
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.Height,
                Width = 460,
                ShowInTaskbar = false,
                FontFamily = new FontFamily("Segoe UI"),
            };
            win.SetResourceReference(Window.BackgroundProperty, "BgBrush");
            win.SetResourceReference(Window.ForegroundProperty, "TextBrush");

            var root = new StackPanel { Margin = new Thickness(20) };

            var title = new TextBlock
            {
                Text = "SDR-DEV",
                FontSize = 20,
                FontWeight = FontWeights.Bold,
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            root.Children.Add(title);

            var tagline = new TextBlock
            {
                Text = Loc.Instance.Text("Tagline"),
                FontSize = 11,
                Margin = new Thickness(0, 1, 0, 0),
            };
            tagline.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            root.Children.Add(tagline);

            root.Children.Add(new TextBlock
            {
                Text = Loc.Instance.Text("AboutDescription"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 14, 0, 0),
            });

            var info = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
            info.Children.Add(new TextBlock
            {
                Text = $"{Loc.Instance.Text("AboutAuthor")} R9OFG",
                Margin = new Thickness(0, 0, 0, 4),
            });

            var siteLine = new TextBlock { Margin = new Thickness(0, 0, 0, 4) };
            siteLine.Inlines.Add(new Run(Loc.Instance.Text("AboutSite") + " "));
            var siteLink = new Hyperlink(new Run("R9OFG.RU"))
            {
                NavigateUri = new Uri("https://r9ofg.ru"),
            };
            siteLink.SetResourceReference(TextElement.ForegroundProperty, "AccentBrush");
            siteLink.RequestNavigate += (_, args) =>
            {
                try
                {
                    Process.Start(new ProcessStartInfo(args.Uri.AbsoluteUri) { UseShellExecute = true });
                }
                catch { }
                args.Handled = true;
            };
            siteLine.Inlines.Add(siteLink);
            info.Children.Add(siteLine);

            info.Children.Add(new TextBlock
            {
                Text = $"{Loc.Instance.Text("AboutRelease")} {AppVersion}",
            });
            root.Children.Add(info);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 18, 0, 0),
            };
            var okButton = new Button
            {
                Content = Loc.Instance.Text("Close"),
                MinWidth = 96,
                Padding = new Thickness(12, 5, 12, 5),
                IsDefault = true,
                IsCancel = true,
            };
            okButton.SetResourceReference(FrameworkElement.StyleProperty, "FlatButton");
            okButton.Click += (_, _) => win.Close();
            buttons.Children.Add(okButton);
            root.Children.Add(buttons);

            win.Content = root;
            win.ShowDialog();
        }

        private void BtnFreqManager_Click(object sender, RoutedEventArgs e)
        {
            if (_freqManager == null || !_freqManager.IsVisible)
            {
                _freqManager = new FrequencyManagerWindow
                {
                    Owner = this,
                    TuneRequested = OnFreqManagerTune,
                    CurrentState = GetReceiverState
                };
                _freqManager.Closed += (s, args) => _freqManager = null;
                _freqManager.PrefillFromReceiver();
                _freqManager.Show();
            }
            else
            {
                _freqManager.PrefillFromReceiver();
                _freqManager.Activate();
            }
        }

        /// <summary>Частота на дисплее (кГц) и текущая мода для менеджера частот.</summary>
        private (double FreqKhz, string Mode) GetReceiverState()
        {
            double hz = (double)_deviceLo + _demod.CenterHz;
            return (hz / 1000.0, _demod.Mode.ToString());
        }

        private bool OnFreqManagerTune(uint hz, string mode)
        {
            if (_txState) return false;
            if (_cat?.IsConnected != true) return false;

            // Менеджер задает частоту настройки (то, что на дисплее).
            // Сдвиг демодуляции, заданный кнопками «В центр / −10 / +10»,
            // сохраняем: VFO считаем с его учетом, а не сбрасываем в 0.
            long vfo = (long)hz - (long)Math.Round(_demod.CenterHz);
            vfo = Math.Clamp(vfo, 1_000_000L, 29_999_999L);

            // База для кнопок ±10 кГц — выбранная частота настройки
            if (_shiftMode != ShiftMode.None) _baseLo = hz;

            _lastFreqEdit = DateTime.Now;
            TuneDevice((ulong)vfo);      // FA + синхронизация FreeTune-смещения

            UpdateDemodLabels();
            UpdateDemodBand();
            UpdateDemodInfo();
            UpdateFrequencyDisplay();
            UpdateShiftButtons();
            SaveTuneShift();

            if (!string.IsNullOrEmpty(mode))
            {
                SetDemodMode(mode);
                _cat.CmdModeSet(mode);
            }

            Log($"Менеджер частот: {hz / 1000.0:0.###} кГц{(mode.Length > 0 ? " " + mode : "")}");
            return true;
        }

        // ==================================================================
        // Настройки (INI)
        // ==================================================================
        private void LoadSettings()
        {
            double w = IniFile.GetDouble("Window", "Width", 1320);
            double h = IniFile.GetDouble("Window", "Height", 840);
            double l = IniFile.GetDouble("Window", "Left", double.NaN);
            double t = IniFile.GetDouble("Window", "Top", double.NaN);

            Width = Math.Max(MinWidth, w);
            Height = Math.Max(MinHeight, h);

            if (!double.IsNaN(l) && !double.IsNaN(t))
            {
                double vl = SystemParameters.VirtualScreenLeft;
                double vt = SystemParameters.VirtualScreenTop;
                double vr = vl + SystemParameters.VirtualScreenWidth;
                double vb = vt + SystemParameters.VirtualScreenHeight;

                // Не даем окну уехать за пределы экрана
                if (l >= vl - 50 && l <= vr - 100 && t >= vt - 50 && t <= vb - 100)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual;
                    Left = l;
                    Top = t;
                }
            }

            if (Enum.TryParse(IniFile.Get("Window", "State", "Normal"), out WindowState state) &&
                state != WindowState.Normal)
            {
                WindowState = state;
            }

            _savedCaptureId = IniFile.Get("Audio", "CaptureId", "");
            _savedRenderId = IniFile.Get("Audio", "RenderId", "");
            _autoStart = IniFile.GetInt("Audio", "AutoStart", 0) != 0;

            _wavPath = IniFile.Get("Audio", "WavFile", "");
            _wavLoop = IniFile.GetInt("Audio", "WavLoop", 0) != 0;
            _wavSelected = IniFile.GetInt("Audio", "WavSelected", 0) != 0;

            _wavInit = true;
            ChkLoopWav.IsChecked = _wavLoop;
            _wavInit = false;

            // Язык интерфейса: из INI, иначе из системы
            string lang = IniFile.Get("UI", "Language", Loc.SystemDefault());
            Loc.Instance.Language = lang == "ENG" ? "ENG" : "RUS";

            string font = IniFile.Get("UI", "FreqFont", "Segment7");
            _freqStyle = font switch
            {
                "Thin" => FreqDisplayStyle.Thin,
                "DsegClassic" => FreqDisplayStyle.DsegClassic,
                "DsegModern" => FreqDisplayStyle.DsegModern,
                _ => FreqDisplayStyle.Segment7
            };

            // CAT
            _savedPort = IniFile.Get("CAT", "Port", "");
            _baudRate = IniFile.GetInt("CAT", "Baud", 115200);
            _autoConnect = IniFile.GetInt("CAT", "AutoConnect", 0) != 0;
            _xtalGoTo9995 = IniFile.GetInt("CAT", "Xtal9995", 0) != 0;
            _sdrAudioDemod = IniFile.GetInt("CAT", "AudioIq", 1) == 0;

            int freqBefore = IniFile.GetInt("CAT", "FreqBefore9995", 0);
            _freqBefore9995 = freqBefore > 0 ? (ulong)freqBefore : null;

            // Отображение
            _fftSize = IniFile.GetInt("Display", "FftSize", 4096);

            _wfRef = (float)IniFile.GetDouble("Display", "WaterfallRef", -70);
            _wfRange = (float)IniFile.GetDouble("Display", "WaterfallRange", 60);
            _specRef = (float)IniFile.GetDouble("Display", "SpectrumRef", -60);
            _specRange = (float)IniFile.GetDouble("Display", "SpectrumRange", 100);
            _iqRef = (float)IniFile.GetDouble("Display", "IqRef", -60);
            _iqRange = (float)IniFile.GetDouble("Display", "IqRange", 100);

            _specFill = IniFile.GetInt("Display", "SpectrumFill", 1) != 0;
            _specSmooth = Math.Clamp(IniFile.GetInt("Display", "SpectrumSmooth", 0), 0, 100);
            _iqFill = IniFile.GetInt("Display", "IqFill", 1) != 0;
            _pointInfo = IniFile.GetInt("UI", "PointInfo", 0) != 0;
            _spectrumStats = IniFile.GetInt("UI", "SpectrumStats", 1) != 0;
            _audioSpectrumStats = IniFile.GetInt("UI", "AudioSpectrumStats", 1) != 0;
            if (Spectrum != null) Spectrum.ShowInfo = _spectrumStats;
            if (AudioSpectrum != null) AudioSpectrum.ShowInfo = _audioSpectrumStats;
            _bandEdges = IniFile.GetInt("UI", "SpectrumBandEdges", 1) != 0;
            if (Spectrum != null) Spectrum.ShowDemodBandEdges = _bandEdges;
            int savedGridSec = IniFile.GetInt("UI", "WaterfallTimeGridSec", -1);
            if (savedGridSec < 0)
                savedGridSec = IniFile.GetInt("UI", "WaterfallTimeGrid", 1) != 0 ? 5 : 0;
            if (Array.IndexOf(new[] { 0, 1, 5, 15, 30, 45, 60 }, savedGridSec) < 0)
                savedGridSec = 5;
            _wfTimeGridSec = savedGridSec;
            if (Waterfall != null) Waterfall.TimeGridSeconds = _wfTimeGridSec;
            _smLabelsAbove = IniFile.GetInt("UI", "SMeterLabelsAbove", 0) != 0;
            _smHorizontal = IniFile.GetInt("UI", "SMeterHorizontal", 0) != 0;
            _smModeRms = IniFile.GetInt("UI", "SMeterModeRms", 0) != 0;
            _smPeakArrow = IniFile.GetInt("UI", "SMeterPeakArrow", 0) != 0;
            _smCalDb = Math.Clamp(IniFile.GetDouble("UI", "SMeterCalDb", 0), -30.0, 30.0);
            _smCalApplied = IniFile.GetInt("UI", "SMeterCalApplied", 1) != 0;
            LoadBwPresetAssignments();
            LoadModeTuneSteps();
            GraphFonts.Large = IniFile.GetInt("UI", "GraphLargeFont", 0) != 0;

            // Цвета спектров (как в WinForms: [Spectrum] R,G,B) — отдельно для скина
            LoadGraphColors();

            // Цвета индикатора частоты
            _freqDigitColor = ParseSkColor(IniFile.Get("UI", "FreqColor", ""), _freqDigitColor);
            _freqBackColor = ParseSkColor(IniFile.Get("UI", "FreqBackColor", ""), _freqBackColor);

            // Нижняя часть: I/Q, осциллограф или ничего
            string bottom = IniFile.Get("UI", "BottomView", "Iq");
            _bottomView = bottom switch
            {
                "Audio" => BottomView.Audio,
                "Scope" => BottomView.Scope,
                "None" => BottomView.None,
                _ => BottomView.Iq
            };

            // Осциллограф: развертка, усиление, триггер (как в WinForms)
            _scopeTime = Math.Clamp(IniFile.GetDouble("UI", "ScopeTimeDiv", 13), 0, 100);
            _scopeSens = Math.Clamp(IniFile.GetDouble("UI", "ScopeSens", 50), 0, 100);
            _scopeAuto = IniFile.GetInt("UI", "ScopeAuto", 1) != 0;
            _scopeZero = IniFile.GetInt("UI", "ScopeZero", 0) != 0;
            _scopeTrig = (OscTriggerMode)Math.Clamp(IniFile.GetInt("UI", "ScopeTrigger", 0), 0, 2);
            _scopeTrigLevel = (float)Math.Clamp(IniFile.GetDouble("UI", "ScopeTrigLevel", 0), -0.5, 0.5);

            _scopeInit = true;
            SldScopeTime.Value = _scopeTime;
            SldScopeSens.Value = _scopeSens;
            ChkScopeAuto.IsChecked = _scopeAuto;
            ChkScopeZero.IsChecked = _scopeZero;
            SldTrigLevel.Value = _scopeTrigLevel;
            RbTrigNone.IsChecked = _scopeTrig == OscTriggerMode.None;
            RbTrigI.IsChecked = _scopeTrig == OscTriggerMode.IChannel;
            RbTrigQ.IsChecked = _scopeTrig == OscTriggerMode.QChannel;
            _scopeInit = false;

            ApplyScopeSettings();

            // Аудио-анализ
            double legacyAudioSpan = Math.Clamp(IniFile.GetDouble("UI", "AudioSpanKHz", 8), 1, 20);
            float legacyAudioRef = (float)Math.Clamp(IniFile.GetDouble("UI", "AudioRef", -80), -160, 60);
            float legacyAudioRange = (float)Math.Clamp(IniFile.GetDouble("UI", "AudioRange", 80), 20, 200);
            _audioSpanKhz = legacyAudioSpan;
            _audioRef = legacyAudioRef;
            _audioRange = legacyAudioRange;
            foreach (var audioMode in BwPresetModes)
            {
                int am = (int)audioMode;
                string modeName = audioMode.ToString();
                _audioSpanByMode[am] = Math.Clamp(
                    IniFile.GetDouble("UI", "AudioSpanKHz_" + modeName, legacyAudioSpan), 1, 20);
                _audioRefByMode[am] = (float)Math.Clamp(
                    IniFile.GetDouble("UI", "AudioRef_" + modeName, legacyAudioRef), -160, 60);
                _audioRangeByMode[am] = (float)Math.Clamp(
                    IniFile.GetDouble("UI", "AudioRange_" + modeName, legacyAudioRange), 20, 200);
            }
            _audioSmooth = Math.Clamp(IniFile.GetInt("UI", "AudioSmooth", 0), 0, 100);
            _audioFill = IniFile.GetInt("UI", "AudioFill", 1) != 0;
            _audioHoldEnabled = IniFile.GetInt("UI", "AudioHold", 0) != 0;
            _audioScopeAuto = IniFile.GetInt("UI", "AudioScopeAuto", 1) != 0;
            _audioScopeTime = Math.Clamp(IniFile.GetDouble("UI", "AudioScopeTime", 30), 0, 100);
            _audioScopeSens = Math.Clamp(IniFile.GetDouble("UI", "AudioScopeSens", 50), 0, 100);
            _wfHistorySec = Math.Clamp(IniFile.GetDouble("Display", "WfHistorySec", 10), 5, 60);

            int audioFft = IniFile.GetInt("UI", "AudioFft", 1024);
            _audioFftSize = audioFft is 512 or 1024 or 2048 or 4096 or 8192 or 16384 ? audioFft : 1024;

            _lpfEnabled = IniFile.GetInt("Filtering", "DigitalLpfEnabled", 0) != 0;

            // Кнопки «В центр / ±10 кГц»: сохраненное состояние
            ShiftMode savedMode = (ShiftMode)Math.Clamp(
                IniFile.GetInt("UI", "TuneMode", (int)ShiftMode.Center), 0, 3);
            int tuneBase = IniFile.GetInt("UI", "TuneBaseLo", 0);

            if (savedMode is ShiftMode.Plus10 or ShiftMode.Minus10 && tuneBase > 0)
            {
                _shiftMode = savedMode;
                _tuneShift = savedMode == ShiftMode.Plus10 ? 10000 : -10000;
                _baseLo = (ulong)tuneBase;
                _demod.CenterHz = _tuneShift;
            }
            else
            {
                _shiftMode = savedMode == ShiftMode.None ? ShiftMode.None : ShiftMode.Center;
                _tuneShift = 0;
                _baseLo = 0;
            }

            SldWfRef.Value = _wfRef;
            SldWfRange.Value = _wfRange;
            SldSpecRef.Value = _specRef;
            SldSpecRange.Value = _specRange;
            SldSpecSmooth.Value = _specSmooth;
            if (Spectrum != null) Spectrum.Smoothing = _specSmooth / 100f;
            SldIqRef.Value = _iqRef;
            SldIqRange.Value = _iqRange;

            // Демодуляция
            _passLowHz = (float)Math.Clamp(IniFile.GetDouble("Demod", "PassLowHz", 0), 0, 14950);
            _demod.PassLowHz = _passLowHz;
            _demod.CwPitchHz = (float)Math.Clamp(IniFile.GetDouble("Demod", "CwPitchHz", 600), 300, 1000);

            string savedDemodMode = IniFile.Get("Demod", "Mode", "");
            bool hasDemodMode = Enum.TryParse<DemodMode>(savedDemodMode, true, out var loadedMode);
            if (hasDemodMode) _demod.Mode = loadedMode;
            else _demod.Mode = DemodMode.USB;

            _audioSpanKhz = _audioSpanByMode[(int)_demod.Mode];
            _audioRef = _audioRefByMode[(int)_demod.Mode];
            _audioRange = _audioRangeByMode[(int)_demod.Mode];

            double savedBw = IniFile.GetDouble("Demod", "Bandwidth", 2700);
            if (!hasDemodMode) savedBw = 2700; // старый INI без моды — полоса по умолчанию USB
            SldBw.Minimum = MinBandwidthForMode(_demod.Mode);
            SldBw.Maximum = MaxBandwidthForMode(_demod.Mode);
            SldBw.Value = Math.Clamp(savedBw, SldBw.Minimum, SldBw.Maximum);
            _modeSeen = hasDemodMode;
            SldVolume.Value = IniFile.GetDouble("Demod", "Volume", 50);
            ChkAgc.IsChecked = IniFile.GetInt("Demod", "Agc", 1) != 0;
            ChkMute.IsChecked = IniFile.GetInt("Demod", "Mute", 0) != 0;

            // Шумоподавитель: порог и включение
            SldSquelch.Value = Math.Clamp(IniFile.GetDouble("Demod", "SquelchDb", -40), -80, -10);
            ChkSquelch.IsChecked = IniFile.GetInt("Demod", "Squelch", 0) != 0;
            _demod.SquelchEnabled = ChkSquelch.IsChecked == true;
            SldSquelch.IsEnabled = _demod.SquelchEnabled;
            _demod.SquelchThresholdDb = (float)SldSquelch.Value;

            _demod.AgcAttackMs = (float)Math.Clamp(IniFile.GetDouble("Demod", "AgcAttackMs", 10), 5, 500);
            _demod.AgcDecayMs = (float)Math.Clamp(IniFile.GetDouble("Demod", "AgcDecayMs", 500), 5, 500);
            _demod.UpdateAgc();

            _agcInit = true;
            SldAgcAttack.Value = _demod.AgcAttackMs;
            SldAgcDecay.Value = _demod.AgcDecayMs;
            _agcInit = false;
            UpdateAgcLabels();

            // Свой нотч и NNR
            _demod.AppNotchEnabled = IniFile.GetInt("Demod", "AppNotch", 0) != 0;
            _nnrStrength = Math.Clamp(IniFile.GetDouble("Demod", "NnrStrength", 70), 0, 100);
            _demod.NnrEnabled = IniFile.GetInt("Demod", "Nnr", 0) != 0;

            // Нотч приложения — автоматический: частота находится по спектру
            _appNotchFreq = 0;
            _demod.AppNotchQ = 20f;
            _demod.NnrStrength = (float)(_nnrStrength / 100.0);
            _demod.RefreshAppNotch();

            _processingInit = true;
            ChkAppNotch.IsChecked = _demod.AppNotchEnabled;
            ChkNnr.IsChecked = _demod.NnrEnabled;
            SldNnr.Value = _nnrStrength;
            _processingInit = false;

            SldNnr.IsEnabled = _demod.NnrEnabled;
            UpdateProcessingLabels();

            // Мостик микрофона: запоминаем только выбранный микрофон.
            // Сама галка при запуске принудительно выключена.
            _micDeviceId = IniFile.Get("Mic", "DeviceId", "");
            IniFile.Set("Mic", "Enabled", 0);

            _passInit = false;
            _demod.PassLowHz = _passLowHz;
            SyncPassbandSliders();
        }

        private void SaveSettings()
        {
            Rect b = WindowState == WindowState.Normal
                ? new Rect(Left, Top, Width, Height)
                : RestoreBounds;

            if (b.Width > 0 && b.Height > 0)
            {
                IniFile.Set("Window", "Left", b.Left);
                IniFile.Set("Window", "Top", b.Top);
                IniFile.Set("Window", "Width", b.Width);
                IniFile.Set("Window", "Height", b.Height);
            }

            IniFile.Set("Window", "State", WindowState.ToString());

            IniFile.Set("UI", "Language", Loc.Instance.Language);
            IniFile.Set("UI", "Skin", Skins.CurrentId);
            IniFile.Set("UI", "FreqFont", _freqStyle.ToString());
            IniFile.Set("UI", "FreqColor", ColorToIni(_freqDigitColor));
            IniFile.Set("UI", "FreqBackColor", ColorToIni(_freqBackColor));
            IniFile.Set("UI", "BottomView", _bottomView.ToString());
            IniFile.Set("Filtering", "DigitalLpfEnabled", _lpfEnabled ? 1 : 0);
            SaveTuneShift();

            // CAT
            IniFile.Set("CAT", "Port", _savedPort);
            IniFile.Set("CAT", "Baud", _baudRate);
            IniFile.Set("CAT", "AutoConnect", _autoConnect ? 1 : 0);
            IniFile.Set("CAT", "Xtal9995", _xtalGoTo9995 ? 1 : 0);
            IniFile.Set("CAT", "AudioIq", _sdrAudioDemod ? 0 : 1);

            if (_freqBefore9995 is ulong before)
                IniFile.Set("CAT", "FreqBefore9995", (int)before);

            if (CmbDevice.SelectedIndex >= 1 && CmbDevice.SelectedIndex - 1 < _devices.Count)
                IniFile.Set("Audio", "CaptureId", _devices[CmbDevice.SelectedIndex - 1].ID);

            IniFile.Set("Audio", "WavSelected", CmbDevice.SelectedIndex == 0 ? 1 : 0);
            IniFile.Set("Audio", "WavFile", _wavPath);
            IniFile.Set("Audio", "WavLoop", _wavLoop ? 1 : 0);

            if (CmbOutput.SelectedIndex >= 0 && CmbOutput.SelectedIndex < _renderDevices.Count)
                IniFile.Set("Audio", "RenderId", _renderDevices[CmbOutput.SelectedIndex].ID);

            IniFile.Set("Audio", "AutoStart", _autoStart ? 1 : 0);

            // Отображение
            IniFile.Set("Display", "FftSize", _fftSize);
            IniFile.Set("Display", "WaterfallRef", _wfRef);
            IniFile.Set("Display", "WaterfallRange", _wfRange);
            IniFile.Set("Display", "SpectrumRef", _specRef);
            IniFile.Set("Display", "SpectrumRange", _specRange);
            IniFile.Set("Display", "IqRef", _iqRef);
            IniFile.Set("Display", "IqRange", _iqRange);
            IniFile.Set("Display", "SpectrumFill", _specFill ? 1 : 0);
            IniFile.Set("Display", "SpectrumSmooth", _specSmooth);
            IniFile.Set("Display", "IqFill", _iqFill ? 1 : 0);
            IniFile.Set("UI", "AudioSpanKHz", _audioSpanKhz);
            IniFile.Set("UI", "AudioFft", _audioFftSize);
            IniFile.Set("UI", "AudioRef", _audioRef);
            IniFile.Set("UI", "AudioRange", _audioRange);
            foreach (var audioMode in BwPresetModes)
            {
                int am = (int)audioMode;
                string modeName = audioMode.ToString();
                IniFile.Set("UI", "AudioSpanKHz_" + modeName, _audioSpanByMode[am]);
                IniFile.Set("UI", "AudioRef_" + modeName, _audioRefByMode[am]);
                IniFile.Set("UI", "AudioRange_" + modeName, _audioRangeByMode[am]);
            }
            IniFile.Set("UI", "AudioSmooth", _audioSmooth);
            IniFile.Set("UI", "AudioFill", _audioFill ? 1 : 0);
            IniFile.Set("UI", "AudioHold", _audioHoldEnabled ? 1 : 0);
            IniFile.Set("UI", "PointInfo", _pointInfo ? 1 : 0);
            IniFile.Set("UI", "SpectrumStats", _spectrumStats ? 1 : 0);
            IniFile.Set("UI", "AudioSpectrumStats", _audioSpectrumStats ? 1 : 0);
            IniFile.Set("UI", "SpectrumBandEdges", _bandEdges ? 1 : 0);
            IniFile.Set("UI", "WaterfallTimeGridSec", _wfTimeGridSec);
            IniFile.Set("UI", "ScopeTimeDiv", _scopeTime);
            IniFile.Set("UI", "ScopeSens", _scopeSens);
            IniFile.Set("UI", "ScopeAuto", _scopeAuto ? 1 : 0);
            IniFile.Set("UI", "ScopeZero", _scopeZero ? 1 : 0);
            IniFile.Set("UI", "ScopeTrigger", (int)_scopeTrig);
            IniFile.Set("UI", "ScopeTrigLevel", (double)_scopeTrigLevel);
            IniFile.Set("UI", "AudioScopeAuto", _audioScopeAuto ? 1 : 0);
            IniFile.Set("UI", "AudioScopeTime", _audioScopeTime);
            IniFile.Set("UI", "AudioScopeSens", _audioScopeSens);

            // Цвета графиков (линии и фоны) — отдельно для каждого скина
            SaveGraphColors();

            // Демодуляция
            IniFile.Set("Demod", "Mode", _demod.Mode.ToString());
            IniFile.Set("Demod", "Bandwidth", _demod.BandwidthHz);
            IniFile.Set("Demod", "PassLowHz", _demod.PassLowHz);
            IniFile.Set("Demod", "CwPitchHz", _demod.CwPitchHz);
            IniFile.Set("UI", "SMeterCalDb", _smCalDb);
            SaveBwPresetAssignments();
            SaveModeTuneSteps();
            IniFile.Set("Demod", "Volume", _demod.VolumePercent);
            IniFile.Set("Demod", "Agc", _demod.AgcEnabled ? 1 : 0);
            IniFile.Set("Demod", "AgcAttackMs", _demod.AgcAttackMs);
            IniFile.Set("Demod", "AgcDecayMs", _demod.AgcDecayMs);
            IniFile.Set("Demod", "AppNotch", _demod.AppNotchEnabled ? 1 : 0);
            IniFile.Set("Demod", "Nnr", _demod.NnrEnabled ? 1 : 0);
            IniFile.Set("Demod", "NnrStrength", _nnrStrength);
            IniFile.Set("Demod", "Mute", _demod.Mute ? 1 : 0);
            IniFile.Set("Demod", "Squelch", _demod.SquelchEnabled ? 1 : 0);
            IniFile.Set("Demod", "SquelchDb", _demod.SquelchThresholdDb);
        }

        private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            SaveLayoutForCurrentView();
            SaveSettings();

            _timer?.Stop();
            _catPollTimer?.Stop();
            _txStatPollTimer?.Stop();
            _tciStateTimer?.Stop();
            try { _tci?.Dispose(); } catch { }
            _tci = null;
            IniFile.Set("TCI", "Enabled", 0);
            _terminal?.Close();
            _freqManager?.Close();
            ClearSetupModeForClose(restartCapture: false);
            StopSource();

            // При закрытии приложения мостик принудительно выключаем.
            StopMicBridge();
            IniFile.Set("Mic", "Enabled", 0);

            try { _cat?.Disconnect(); } catch { }
            _cat = null;

            foreach (var d in _devices)
            {
                try { d.Dispose(); } catch { }
            }
            _devices.Clear();

            foreach (var d in _renderDevices)
            {
                try { d.Dispose(); } catch { }
            }
            _renderDevices.Clear();

            try { _mmEnum?.Dispose(); } catch { }
            _mmEnum = null;
        }
    }
}
