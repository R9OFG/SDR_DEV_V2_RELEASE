using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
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
        private float _audioRef = -80f, _audioRange = 80f;
        private bool _audioFill = true;
        private bool _audioHoldEnabled;
        private bool _audioScopeAuto = true;
        private double _audioScopeTime = 30.0;
        private double _audioScopeSens = 50.0;
        private bool _audioInit = true;
        private DateTime _lastWaterfall = DateTime.MinValue;
        private long _samplesDiag;
        private DateTime _lastDiag = DateTime.MinValue;
        private int _diagCount;

        private string _savedCaptureId = "";
        private string _savedRenderId = "";

        // Воспроизведение WAV/IQ-файла
        private const string WavEntry = "WAV_IQ_FILE";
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

        // После выбора любительского диапазона ждём VFO именно из его участка
        private BandItem? _bandExpect;
        private DateTime _bandExpectUntil;

        private DispatcherTimer? _timer;
        private DispatcherTimer? _catPollTimer;
        private ParamsWindow? _paramsWindow;
        private DateTime _lastFreqEdit = DateTime.MinValue;
        private ulong? _pendingLo;
        private DateTime _pendingSince = DateTime.MinValue;
        private CAT? _cat;
        private bool _txState;
        private FreqDisplayStyle _freqStyle = FreqDisplayStyle.Segment7;
        private bool _modeSeen;

        // FM: узкая полоса (FMN) — переключается повторным нажатием кнопки FM
        private bool _fmNarrow;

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

        // Цвета как в WinForms-версии (ChangedParams) — меняются по двойному клику
        private SKColor _spectrumColor = new SKColor(0x20, 0xB2, 0xAA); // LightSeaGreen
        private SKColor _audioSpectrumColor = new SKColor(0x20, 0xB2, 0xAA);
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
        private bool _specFill = true;
        private bool _iqFill = true;
        private bool _pointInfo;

        // USB-аудио SDR: false = I/Q, true = Demod (уже демодулированный звук)
        private bool _sdrAudioDemod;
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
        private float _smPeakDb = -121f;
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
            UpdateDeviceInfo();

            Spectrum.SetStyle(_spectrumColor, centerZero: !_sdrAudioDemod);
            SpectrumI.SetStyle(_iColor, centerZero: false, logAxis: true);
            SpectrumQ.SetStyle(_qColor, centerZero: false, logAxis: true);
            AudioSpectrum.SetStyle(_audioSpectrumColor, centerZero: false);

            Spectrum.FrequencyPicked += OnFrequencyPicked;
            Spectrum.DemodCenterChanged += OnDemodCenterWheel;
            Waterfall.FrequencyPicked += OnFrequencyPicked;
            FreqDisplay.ValueChanged += OnFrequencyWheel;

            // Цвет спектра меняется двойным кликом, как в WinForms
            Spectrum.MouseLeftButtonDown += Spectrum_DoubleClick;
            SpectrumI.MouseLeftButtonDown += SpectrumI_DoubleClick;
            SpectrumQ.MouseLeftButtonDown += SpectrumQ_DoubleClick;

            // Все слайдеры: колесо ±1, клик по дорожке ±10 (полоса — ±100)
            foreach (var slider in new[] { SldBw, SldVolume, SldSquelch, SldWfRef, SldWfRange, SldSpecRef, SldSpecRange, SldIqRef, SldIqRange, SldAudioSpan, SldAudioRef, SldAudioRange, SldAudioScopeTime, SldAudioScopeSens, SldScopeTime, SldScopeSens, SldTrigLevel, SldAgcAttack, SldAgcDecay, SldNnr })
            {
                slider.PreviewMouseWheel += Slider_PreviewMouseWheel;
                slider.PreviewMouseLeftButtonDown += Slider_PreviewMouseLeftButtonDown;
            }

            LoadSettings();
            ApplySpectrumColors();
            AudioSpectrum.SetStyle(_audioSpectrumColor, centerZero: false);
            ApplyAudioSettings();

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

            UpdateSMeter(-121f);

            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            _timer.Tick += Timer_Tick;
            _timer.Start();

            // Опрос состояния устройства (частота, мода, TX) — как в WinForms
            _catPollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _catPollTimer.Tick += (s, e) =>
            {
                if (_cat?.IsConnected == true) _cat.CmdStat();
            };
            _catPollTimer.Start();

            Log("Готово. Выберите устройство захвата и нажмите «Старт».");

            // Автостарт захвата
            if (_autoStart)
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(StartCapture));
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

        private void LoadOutputDevices(string? preferId = null)
        {
            try
            {
                if (_mmEnum == null) _mmEnum = new MMDeviceEnumerator();

                string? prevId = null;
                if (CmbOutput.SelectedIndex >= 0 && CmbOutput.SelectedIndex < _renderDevices.Count)
                    prevId = _renderDevices[CmbOutput.SelectedIndex].ID;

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
                    wav.SamplesAvailable += OnSamples;
                    wav.PositionChanged += p => Dispatcher.BeginInvoke(() => UpdateWavProgress(p));
                    wav.PlaybackCompleted += () => Dispatcher.BeginInvoke(() =>
                    {
                        if (ReferenceEquals(_source, wav)) StopSource();
                    });
                    wav.CaptureError += msg => Dispatcher.BeginInvoke(() => Log("wav: " + msg));
                    wav.Start();

                    _wavSource = wav;
                    src = wav;
                    startText = $"WAV: {Path.GetFileName(_wavPath)}, {wav.SampleRate:0} Гц";
                }
                else
                {
                    var dev = _devices[CmbDevice.SelectedIndex - 1];
                    var wasapi = new WasapiSignalSource(dev);
                    wasapi.SamplesAvailable += OnSamples;
                    wasapi.CaptureError += msg => Dispatcher.BeginInvoke(() => Log("audio: " + msg));
                    wasapi.Start();

                    src = wasapi;
                    startText = $"Старт: {dev.FriendlyName}, {wasapi.SampleRate:0} Гц";
                }

                _source = src;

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

            // Смена аудиоустройства на лету: если захват уже идёт —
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
        // выбран источник WAV, независимо от того, идёт воспроизведение или нет.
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

        private void OnSamples(float[] i, float[] q)
        {
            int n = Math.Min(i.Length, q.Length);
            if (n <= 0) return;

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
                    // Устройство уже отдаёт демодулированный звук — не демодулируем повторно,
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
                // не рвём захват из-за ошибки вывода
            }
            finally
            {
                ArrayPool<float>.Shared.Return(buf);
                ArrayPool<float>.Shared.Return(raw);
            }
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
            float[] view;

            if (_audioHoldEnabled)
            {
                for (int i = 0; i < _audioHold.Length && i < spectrum.Length; i++)
                {
                    if (spectrum[i] > _audioHold[i]) _audioHold[i] = spectrum[i];
                }
                view = _audioHold;
            }
            else
            {
                view = spectrum;
            }

            AudioScope.SampleRate = fs;

            AudioSpectrum.SetFrequencySpan(_audioSpanKhz * 1000.0);
            AudioSpectrum.SetData(view, fs, _audioRef, _audioRange);

            var (peak, peakFreq, _) = DSP.AnalyzeRealSpectrum(view, fs);
            AudioSpectrum.SetInfo($"Peak {peak:F1} dBFS  {peakFreq:F0} Hz");

            UpdateAudioPassband();
            AudioScope.InvalidateVisual();
        }

        private void UpdateAudioPassband()
        {
            double bw = Math.Max(100.0, _demod.BandwidthHz);
            double lo = 0.0;
            double hi = Math.Min(bw, 20000.0);

            switch (_demod.Mode)
            {
                case DemodMode.CW:
                {
                    double center = 600.0;
                    double half = Math.Max(100.0, bw * 0.5);
                    lo = Math.Max(0.0, center - half);
                    hi = center + half;
                    break;
                }

                case DemodMode.AM:
                case DemodMode.FM:
                    lo = 0.0;
                    hi = 3000.0;
                    break;

                default:
                    lo = 0.0;
                    hi = Math.Min(bw, 20000.0);
                    break;
            }

            AudioSpectrum.SetAudioPassband(true, lo, hi);
        }

        private static double AudioTimePerDivMs(double slider)
        {
            return 0.1 * Math.Pow(200.0, Math.Clamp(slider, 0, 100) / 100.0);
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

                AudioSpectrum.FillEnabled = _audioFill;
                AudioSpectrum.SetFrequencySpan(_audioSpanKhz * 1000.0);
                AudioScope.AutoScale = _audioScopeAuto;
                AudioScope.TimePerDivMs = AudioTimePerDivMs(_audioScopeTime);
                AudioScope.Sensitivity = AudioSensitivity(_audioScopeSens);
                SldAudioScopeSens.IsEnabled = !_audioScopeAuto;
                if (_audioHoldEnabled) ResetAudioHold();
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
                LblAudioScopeTime == null || LblAudioScopeSens == null)
                return;

            LblAudioSpan.Text = $"{Loc.Instance.Text("AudioSpan")}: {_audioSpanKhz:F1} kHz";
            LblAudioRef.Text = $"{Loc.Instance.Text("Level")}: {_audioRef:F0} dB";
            LblAudioRange.Text = $"{Loc.Instance.Text("Range")}: {_audioRange:F0} dB";

            double t = AudioTimePerDivMs(_audioScopeTime);
            string time = t < 1.0 ? $"{t * 1000.0:F0} µs/div" : $"{t:F2} ms/div";
            LblAudioScopeTime.Text = $"{Loc.Instance.Text("ScopeTime")}: {time}";

            double s = AudioSensitivity(_audioScopeSens);
            LblAudioScopeSens.Text = $"{Loc.Instance.Text("ScopeSens")}: x{s:F1}";
        }

        private void SldAudioSpan_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_audioInit) return;
            _audioSpanKhz = Math.Clamp(e.NewValue, 1.0, 20.0);
            AudioSpectrum.SetFrequencySpan(_audioSpanKhz * 1000.0);
            UpdateAudioLabels();
            IniFile.Set("UI", "AudioSpanKHz", _audioSpanKhz);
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
            _audioRef = (float)e.NewValue;
            UpdateAudioLabels();
            IniFile.Set("UI", "AudioRef", _audioRef);
        }

        private void SldAudioRange_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_audioInit) return;
            _audioRange = (float)e.NewValue;
            UpdateAudioLabels();
            IniFile.Set("UI", "AudioRange", _audioRange);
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
            _audioScopeTime = e.NewValue;
            AudioScope.TimePerDivMs = AudioTimePerDivMs(_audioScopeTime);
            UpdateAudioLabels();
            IniFile.Set("UI", "AudioScopeTime", _audioScopeTime);
        }

        private void SldAudioScopeSens_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_audioInit) return;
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
            if (_bottomView == BottomView.Scope) Scope.InvalidateVisual();

            var src = _source;
            if (src == null || !src.IsRunning) return;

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

                double fs = src.SampleRate;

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

                float smLevel = -121f;

                if (_sdrAudioDemod)
                {
                    var (aPeak, aFreq, _) = DSP.AnalyzeRealSpectrum(iSpec, fs);
                    smLevel = aPeak;
                    Spectrum.SetInfo($"USB audio | Peak {aPeak:F1} dB | {aFreq:F0} Hz");
                    SpectrumI.SetInfo($"Audio Peak {aPeak:F1} dB  {aFreq:F0} Hz");
                    SpectrumQ.SetInfo($"Audio Peak {aPeak:F1} dB  {aFreq:F0} Hz");
                }
                else
                {
                    // Метки в углах графиков (как в WinForms)
                    var (iPeak, iFreq, iSnr) = DSP.AnalyzeRealSpectrum(iSpec, fs);
                    var (qPeak, qFreq, qSnr) = DSP.AnalyzeRealSpectrum(qSpec, fs);

                    float peakInBand = PeakInDemodBand(full, fs, out _, out _);
                    smLevel = peakInBand;

                    Spectrum.SetInfo(
                        $"Mode: {_demod.Mode} | BW: {_demod.BandwidthHz:0} Hz | Freq: {_demod.CenterHz:+0;-0;0} Hz\n" +
                        $"Peak in BW: {peakInBand:F1} dB | {ConvertToSMeter(peakInBand)}");

                    SpectrumI.SetInfo($"I  Peak {iPeak:F1} dB  {iFreq:F0} Hz  SNR {iSnr:F1} dB");
                    SpectrumQ.SetInfo($"Q  Peak {qPeak:F1} dB  {qFreq:F0} Hz  SNR {qSnr:F1} dB");
                }

                UpdateSMeter(smLevel);
                UpdateAutoNotch(full, fs, _sdrAudioDemod);

                if ((DateTime.Now - _lastWaterfall).TotalMilliseconds >= 40)
                {
                    _lastWaterfall = DateTime.Now;
                    Waterfall.AddSpectrum(full, _wfRef - _wfRange, _wfRef);
                }

                // Диагностика: первые несколько отчётов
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
                        Log($"данные: {got} отсч./2с, пик {peak:0.0} дБ, fs {fs:0}");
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
            _wfRef = (float)e.NewValue;
            UpdateDisplayLabels();
        }

        private void SldWfRange_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            _wfRange = (float)e.NewValue;
            UpdateDisplayLabels();
        }

        private void SldSpecRef_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            _specRef = (float)e.NewValue;
            UpdateDisplayLabels();
        }

        private void SldSpecRange_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            _specRange = (float)e.NewValue;
            UpdateDisplayLabels();
        }

        private void SldIqRef_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            _iqRef = (float)e.NewValue;
            UpdateDisplayLabels();
        }

        private void SldIqRange_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            _iqRange = (float)e.NewValue;
            UpdateDisplayLabels();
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

            LblWfRef.Text = $"{level}: {_wfRef:0} {db}";
            LblWfRange.Text = $"{range}: {_wfRange:0} {db}";

            LblSpecRef.Text = $"{level}: {_specRef:0} {db}";
            LblSpecRange.Text = $"{range}: {_specRange:0} {db}";

            LblIqRef.Text = $"{level}: {_iqRef:0} {db}";
            LblIqRange.Text = $"{range}: {_iqRange:0} {db}";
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

        private void UpdateAllTexts()
        {
            UpdateDisplayLabels();
            UpdateDemodLabels();
            UpdateButtons();
            UpdateScopeLabels();
            UpdateDeviceInfo();
            RefreshBandNames();
            BuildFreqMenu();
            BuildGraphMenus();
            ApplyBottomView();
            InitSkins();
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

            // PTT доступен только при связи с устройством и работающем захвате
            BtnPtt.IsEnabled = cat && running;
            BtnPtt.Content = _txState ? "TX ●" : Loc.Instance.Text("Ptt");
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
        }

        private void LoadGraphColors()
        {
            // Линии графиков: ключ своего скина, иначе старый общий ключ (как было)
            _spectrumColor = ParseSkColor(IniFile.Get("Spectrum", SkinKey("FullSpectrumColor"),
                IniFile.Get("Spectrum", "FullSpectrumColor", "")), _spectrumColor);
            _audioSpectrumColor = ParseSkColor(IniFile.Get("Spectrum", SkinKey("AudioSpectrumColor"),
                IniFile.Get("Spectrum", "AudioSpectrumColor", "")), _audioSpectrumColor);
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
        }

        private void SaveGraphColors()
        {
            IniFile.Set("Spectrum", SkinKey("FullSpectrumColor"), ColorToIni(_spectrumColor));
            IniFile.Set("Spectrum", SkinKey("AudioSpectrumColor"), ColorToIni(_audioSpectrumColor));
            IniFile.Set("Spectrum", SkinKey("AudioScopeColor"), ColorToIni(_audioScopeColor));
            IniFile.Set("Spectrum", SkinKey("IChannelColor"), ColorToIni(_iColor));
            IniFile.Set("Spectrum", SkinKey("QChannelColor"), ColorToIni(_qColor));
            IniFile.Set("Spectrum", SkinKey("ScopeIColor"), ColorToIni(_scopeIColor));
            IniFile.Set("Spectrum", SkinKey("ScopeQColor"), ColorToIni(_scopeQColor));

            SaveGraphBackgrounds();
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
            Spectrum.ContextMenu = MakeGraphMenu("FullSpectrumColor", () => _spectrumColor, c =>
            {
                _spectrumColor = c;
                Spectrum.SetStyle(c, centerZero: !_sdrAudioDemod);
            },
            "FullSpectrumBackColor", () => _spectrumBackColor, c =>
            {
                _spectrumBackColor = c;
                Spectrum.BackgroundColor = c;
            });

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

            AudioSpectrum.ContextMenu = MakeGraphMenu("AudioSpectrumColor", () => _audioSpectrumColor, c =>
            {
                _audioSpectrumColor = c;
                AudioSpectrum.SetStyle(c, centerZero: false);
            },
            "AudioSpectrumBackColor", () => _audioSpectrumBackColor, c =>
            {
                _audioSpectrumBackColor = c;
                AudioSpectrum.BackgroundColor = c;
            });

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
            Waterfall.ContextMenu = MakePointInfoMenu();

            // Осциллограф: цвета лучей I/Q, фон + «Точка курсора»
            Scope.ContextMenu = MakeScopeMenu();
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

            menu.Items.Add(iItem);
            menu.Items.Add(qItem);
            menu.Items.Add(bgItem);
            menu.Items.Add(new Separator());
            menu.Items.Add(MakePointInfoItem());

            menu.Opened += (s, e) =>
            {
                UpdateColorSwatch(iItem, _scopeIColor);
                UpdateColorSwatch(qItem, _scopeQColor);
                UpdateColorSwatch(bgItem, _scopeBackColor);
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

        private ContextMenu MakePointInfoMenu()
        {
            var menu = new ContextMenu();
            menu.Items.Add(MakePointInfoItem());

            return menu;
        }

        private void SetPointInfo(bool enabled)
        {
            _pointInfo = enabled;
            ApplyPointInfo();
            IniFile.Set("UI", "PointInfo", enabled ? 1 : 0);
            BuildGraphMenus();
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
                                          Action<SKColor>? applyBack = null)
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

            // При каждом открытии подставляем актуальные цвета
            menu.Opened += (s, e) =>
            {
                UpdateColorSwatch(colorItem, current());
                if (backItem != null && currentBack != null) UpdateColorSwatch(backItem, currentBack());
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

        // Колесо мыши по цифровому индикатору частоты
        private void OnFrequencyWheel(ulong hz)
        {
            _lastFreqEdit = DateTime.Now;
            _bandExpect = null;

            if (_cat?.IsConnected == true)
            {
                // ручная настройка снимает защёлку ±10 кГц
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

            if (_autoConnect)
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(TryConnect));
        }

        private void TryConnect()
        {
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
            if (_bandInit) return;
            if (CmbBand.SelectedItem is not BandItem band) return;

            bool cat = _cat?.IsConnected == true;

            // Любительский диапазон при подключённом SDR: МК восстановит
            // последние сохранённые во флеше частоту и моду этого диапазона.
            if (band.CatBand > 0 && cat)
            {
                _demod.CenterHz = 0;
                ClearTuneShift();
                UpdateShiftButtons();

                // Ждём VFO из этого участка; устаревшие @STAT игнорируем
                _bandExpect = band;
                _bandExpectUntil = DateTime.Now.AddSeconds(3);

                _cat!.CmdBandSet(band.CatBand);
                return;
            }

            // Вещательный/CB (или SDR не подключён) — настраиваемся локально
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
                if (!msg.StartsWith("@STAT ", StringComparison.Ordinal))
                    Log("← " + msg);

                if (msg.StartsWith("@ID SDR_DEV", StringComparison.Ordinal))
                {
                    _deviceIdentified = true;
                    _deviceUnknown = false;
                    if (BtnSdrParams != null) BtnSdrParams.IsEnabled = true;
                    if (CmbBand != null) CmbBand.IsEnabled = true;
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
                        if (CmbBand != null) CmbBand.IsEnabled = true;
                    }

                    UpdateDeviceInfo();
                }

                ParseServiceStatus(msg);
            });
        }

        private void OnCatState(bool connected)
        {
            Dispatcher.BeginInvoke(() =>
            {
                // «Не наше устройство» — только при неудачной идентификации
                _deviceUnknown = !connected && (_cat?.NotOurDevice == true);
                _deviceIdentified = false;
                _deviceFw = "";
                _bandExpect = null;
                if (BtnSdrParams != null) BtnSdrParams.IsEnabled = connected && _deviceIdentified;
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

                    // Сохранённая галка «Перейти на 9995 кГц (USB)»:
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

        private void ParseServiceStatus(string msg)
        {
            if (!msg.StartsWith("@STAT ", StringComparison.Ordinal)) return;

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
                            // из его участка — иначе старый @STAT вернёт список назад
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

                        // После передачи — чистый старт приёма (без хвостов фильтров)
                        if (wasTx && !_txState) _demod.Reset();

                        UpdateButtons();
                        break;
                    }

                    case "AMP":
                        if (!TxtAmp.IsKeyboardFocusWithin &&
                            double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double amp))
                            TxtAmp.Text = amp.ToString("F3", CultureInfo.CurrentCulture);
                        break;

                    case "AMPC":
                        SetCheckState(ChkAmpCorr, value);
                        break;

                    case "PH":
                        if (!TxtPh.IsKeyboardFocusWithin &&
                            double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double ph))
                            TxtPh.Text = ph.ToString("F4", CultureInfo.CurrentCulture);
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
                        break;

                    case "XTAL":
                        if (!TxtXtall.IsKeyboardFocusWithin && ulong.TryParse(value, out ulong xt))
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

                    case "TIM8":
                        SetCheckState(ChkTim8, value);
                        break;

                    case "TIM15":
                        SetCheckState(ChkTim15, value);
                        break;

                    case "FT":
                        SetCheckState(ChkFree, value);
                        break;
                }
            }
        }

        private void Mode_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: string mode }) return;

            // Повторное нажатие FM переключает полосу: FM ↔ FMN.
            // Меняется только демодуляция в приложении, в устройство не шлём.
            if (mode == "FM" && _demod.Mode == DemodMode.FM)
            {
                _fmNarrow = !_fmNarrow;
                IniFile.Set("Demod", "FmNarrow", _fmNarrow ? 1 : 0);

                ApplyModeBandwidth(DemodMode.FM);
                HighlightMode(DemodMode.FM);
                return;
            }

            SetDemodMode(mode);
            if (_cat?.IsConnected == true) _cat.CmdModeSet(mode);
        }

        // ==================================================================
        // Демодуляция
        // ==================================================================
        private void SldBw_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            _demod.BandwidthHz = (float)e.NewValue;
            UpdateDemodLabels();
            UpdateDemodBand();
        }

        // Кнопки-пресеты полосы под ползунком
        private void BtnBwPreset_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: string text }) return;
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double hz)) return;

            SldBw.Value = hz;
        }

        // Колесо над слайдером: ±1, у полосы пропускания ±10
        private void Slider_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (sender is not Slider slider) return;

            double step = ReferenceEquals(slider, SldTrigLevel) ? 0.00001
                : ReferenceEquals(slider, SldBw) ? 10.0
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

            double step = ReferenceEquals(slider, SldBw) ? 100.0
                : ReferenceEquals(slider, SldTrigLevel) ? 0.0001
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

        private void BtnAmpSet_Click(object sender, RoutedEventArgs e)
        {
            if (!TryParseDouble(TxtAmp.Text, out double v)) return;

            v = Math.Clamp(v, 0.5, 1.5);
            TxtAmp.Text = v.ToString("F3", CultureInfo.CurrentCulture);
            Cmd($"@SET AMP {v.ToString("F3", CultureInfo.InvariantCulture)}");
        }

        private void ChkPhCorr_Changed(object sender, RoutedEventArgs e)
        {
            if (_uiUpdating) return;
            Cmd($"@SET PHC {(ChkPhCorr.IsChecked == true ? 1 : 0)}");
        }

        private void BtnPhSet_Click(object sender, RoutedEventArgs e)
        {
            if (!TryParseDouble(TxtPh.Text, out double v)) return;

            v = Math.Clamp(v, -10.0, 10.0);
            TxtPh.Text = v.ToString("F4", CultureInfo.CurrentCulture);
            Cmd($"@SET PH {v.ToString("F4", CultureInfo.InvariantCulture)}");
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

        // Параметры SDR в отдельном окне (блоки «ПАРАМЕТРЫ» и «КОРРЕКЦИИ»)
        private void BtnSdrParams_Click(object sender, RoutedEventArgs e)
        {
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

            win.Closed += (_, _) =>
            {
                win.ContentHost.Children.Remove(CardParameters);
                win.ContentHost.Children.Remove(CardCorrections);
                ParamsHost.Children.Add(CardParameters);
                ParamsHost.Children.Add(CardCorrections);
                _paramsWindow = null;
            };

            _paramsWindow = win;
            win.Show();
        }

        private void ChkNotch_Changed(object sender, RoutedEventArgs e)
        {
            if (_uiUpdating) return;
            Cmd($"@SET NOTCH {(ChkNotch.IsChecked == true ? 1 : 0)}");
        }

        private void BtnXtallSet_Click(object sender, RoutedEventArgs e)
        {
            string text = (TxtXtall.Text ?? "").Trim();
            if (!ulong.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong hz)) return;

            hz = Math.Clamp(hz, 1_000_000UL, 29_999_999UL);
            TxtXtall.Text = hz.ToString(CultureInfo.InvariantCulture);

            // Прошивка после @SET XTAL всегда уходит на 9995 кГц (режим калибровки).
            // Если галка не стоит — возвращаемся на прежнюю частоту приёма.
            ulong keepFreq = _deviceLo != 0 ? _deviceLo : FreqDisplay.Value;
            bool goTo9995 = ChkXtal9995.IsChecked == true;

            Cmd($"@SET XTAL {hz}");

            if (goTo9995)
            {
                // Даём устройству уйти на 9995 кГц и сразу принимаем это значение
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
                // галку сняли — возвращаемся на частоту, которая была до неё
                TuneFrequency(back);
            }
        }

        // Перестройка приёмника с подтверждением частоты через @STAT
        private void TuneFrequency(ulong hz)
        {
            if (_cat?.IsConnected != true) return;

            // ручная перестройка снимает защёлку ±10 кГц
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
                LblTrigLevel.Text = $"{Loc.Instance.Text("TriggerLevel")}: {_scopeTrigLevel * 1000.0:+0.00;-0.00;0} mV";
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

        // Кнопки ±10 кГц: сдвигают якорь/полосу приёма на ±10 кГц внутри спектра,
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

        // Снять защёлку при ручной настройке (якорь не трогаем)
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

        // FreeTune-смещение в прошивке: дисплей SDR показывает VFO + сдвиг.
        // Приложение демодулирует само, но аппаратный дисплей должен совпадать
        // с частотой на дисплее приложения.
        private void SyncFreeOffset()
        {
            if (_cat?.IsConnected != true) return;

            // Прошивка принимает смещение в пределах ±FREETUNE_EDGE_HZ (20 кГц).
            int offset = Math.Clamp((int)Math.Round(_demod.CenterHz), -20000, 20000);
            Cmd($"@SET FTOFF {offset}");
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

            // Подсветка — через Tag="active" (шаблон FlatButton берёт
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
        }

        // Отправка LO в устройство (без сброса сдвига ±10 кГц)
        private void TuneDevice(ulong lo)
        {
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
            _demod.CenterHz = (float)center;
            ClearTuneShift();
            UpdateShiftButtons();

            UpdateDemodLabels();
            UpdateDemodBand();
            UpdateDemodInfo();
            UpdateFrequencyDisplay();
            SyncFreeOffset();
        }

        private double SpectrumRate => _source?.SampleRate ?? 48000;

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
            Spectrum.SetDemodBand(!_sdrAudioDemod, _demod.CenterHz, _demod.BandwidthHz, DemodTypeCode(_demod.Mode));
        }

        private void UpdateDemodInfo()
        {
            // Полный текст со значениями пика обновляется в Timer_Tick
        }

        // Пик в полосе демодуляции (границы как при отрисовке полосы)
        private float PeakInDemodBand(float[] spec, double fs, out double left, out double right)
        {
            switch (_demod.Mode)
            {
                case DemodMode.LSB:
                    left = _demod.CenterHz - _demod.BandwidthHz;
                    right = _demod.CenterHz;
                    break;
                case DemodMode.USB:
                case DemodMode.CW:
                    left = _demod.CenterHz;
                    right = _demod.CenterHz + _demod.BandwidthHz;
                    break;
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

        // S-метр по уровню в полосе (S9 = -73 dBm, 6 дБ на балл) — как в WinForms
        private void UpdateSMeter(float db)
        {
            if (SMeter == null) return;
            if (float.IsNaN(db) || float.IsInfinity(db)) db = -121f;

            _smPeakDb = Math.Clamp(Math.Max(db, _smPeakDb - 0.15f), -121f, -13f);

            SMeter.LevelDb = db;
            SMeter.PeakDb = _smPeakDb;

            if (LblSMeterS != null)
            {
                string sp = ConvertToSMeter(_smPeakDb);

                LblSMeterS.Text = FormatMv(db).PadRight(8);
                LblSMeterDb.Text = $"{db,6:F1} dB";
                LblSMeterPeak.Text = $"{Loc.Instance.Text("Peak")} {sp.PadRight(5)}";
            }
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
        /// Частота самого сильного тонального пика в полосе, приведённая
        /// к частоте демодулированного звука (0 — пик не найден).
        /// </summary>
        private double FindNotchFreq(float[] spec, double fs, bool audioDomain)
        {
            int n = spec.Length;
            if (n < 16 || fs <= 0) return 0;

            double center = _demod.CenterHz + (_demod.Mode == DemodMode.CW ? 600.0 : 0.0);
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
                    case DemodMode.CW:
                        left = center; right = center + bw;
                        break;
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
            sNumber = Math.Clamp(sNumber, 1, 9);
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

        private void SetDemodMode(string mode)
        {
            if (Enum.TryParse<DemodMode>(mode, ignoreCase: true, out var m))
            {
                bool changed = _demod.Mode != m;
                _demod.Mode = m;

                // Смена моды — начинаем с чистого состояния фильтров/АРУ,
                // иначе хвосты предыдущей демодуляции слышны как артефакты.
                if (changed) _demod.Reset();

                // При смене моды — типовая полоса, как в WinForms.
                // Первую синхронизацию с SSB не трогаем, чтобы не сбросить
                // сохранённую пользователем полосу; для AM/FM ставим всегда.
                if (changed && (_modeSeen || m is DemodMode.AM or DemodMode.FM))
                    ApplyModeBandwidth(m);

                _modeSeen = true;

                HighlightMode(m);
                UpdateDemodLabels();
                UpdateDemodBand();
            }
        }

        private void ApplyModeBandwidth(DemodMode mode)
        {
            float bw = mode switch
            {
                DemodMode.AM => 6000f,
                DemodMode.FM => _fmNarrow ? 6000f : 12500f,
                DemodMode.CW => 500f,
                _ => 2700f
            };

            if (SldBw == null) return;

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

            // Кнопка FM показывает выбранную полосу: FM (широкая) / FMN (узкая)
            foreach (var child in ModeButtons.Children)
            {
                if (child is Button fb && fb.Tag is string ftag && ftag == "FM")
                    fb.Content = (mode == DemodMode.FM && _fmNarrow) ? "FMN" : "FM";
            }
        }

        private void UpdateDemodLabels()
        {
            if (LblBw == null || LblCenter == null || LblVolume == null) return;

            LblBw.Text = $"{Loc.Instance.Text("Bandwidth")}: {_demod.BandwidthHz:0} {Loc.Instance.Text("Hz")}";
            LblCenter.Text = $"{Loc.Instance.Text("Center")}: {_demod.CenterHz:+0;-0;0} {Loc.Instance.Text("Hz")}";
            LblVolume.Text = $"{Loc.Instance.Text("Volume")}: {_demod.VolumePercent:0}%";

            if (LblSquelch != null)
            {
                LblSquelch.Text = _demod.SquelchEnabled
                    ? $"{Loc.Instance.Text("SquelchThreshold")}: {_demod.SquelchThresholdDb:0} {Loc.Instance.Text("Db")}"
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

        private void BtnPtt_Down(object sender, MouseButtonEventArgs e)
        {
            if (!BtnPtt.IsEnabled) return;
            if (_cat?.IsConnected == true)
            {
                BtnPtt.CaptureMouse();
                _cat.CmdPtt(true);
            }
        }

        // ESC — переключение TX/RX: одно нажатие — передача, ещё одно — приём
        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            if (_cat?.IsConnected != true) return;

            bool turnOn = !_txState;
            _cat.CmdPtt(turnOn);

            // Не ждём следующего @STAT — сразу обновляем интерфейс
            _txState = turnOn;
            if (!turnOn) _demod.Reset();   // чистый старт приёма после передачи
            UpdateButtons();
            e.Handled = true;
        }

        private void BtnPtt_Up(object sender, MouseButtonEventArgs e)
        {
            if (_cat?.IsConnected == true) _cat.CmdPtt(false);
            if (BtnPtt.IsMouseCaptured) BtnPtt.ReleaseMouseCapture();
        }

        // Если кнопку отпустили вне её (или она стала недоступна) — обязательно снимаем PTT
        private void BtnPtt_LostCapture(object sender, MouseEventArgs e)
        {
            if (_cat?.IsConnected == true) _cat.CmdPtt(false);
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
        private void BtnFreqManager_Click(object sender, RoutedEventArgs e)
        {
            if (_freqManager == null || !_freqManager.IsVisible)
            {
                _freqManager = new FrequencyManagerWindow
                {
                    Owner = this,
                    TuneRequested = OnFreqManagerTune
                };
                _freqManager.Closed += (s, args) => _freqManager = null;
                _freqManager.Show();
            }
            else
            {
                _freqManager.Activate();
            }
        }

        private bool OnFreqManagerTune(uint hz, string mode)
        {
            if (_cat?.IsConnected != true) return false;

            // Менеджер задаёт частоту настройки (то, что на дисплее).
            // Сдвиг демодуляции, заданный кнопками «В центр / −10 / +10»,
            // сохраняем: VFO считаем с его учётом, а не сбрасываем в 0.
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

                // Не даём окну уехать за пределы экрана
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
            _iqFill = IniFile.GetInt("Display", "IqFill", 1) != 0;
            _pointInfo = IniFile.GetInt("UI", "PointInfo", 0) != 0;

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

            // Осциллограф: развёртка, усиление, триггер (как в WinForms)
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
            _audioSpanKhz = Math.Clamp(IniFile.GetDouble("UI", "AudioSpanKHz", 8), 1, 20);
            _audioRef = (float)Math.Clamp(IniFile.GetDouble("UI", "AudioRef", -80), -160, 60);
            _audioRange = (float)Math.Clamp(IniFile.GetDouble("UI", "AudioRange", 80), 20, 200);
            _audioFill = IniFile.GetInt("UI", "AudioFill", 1) != 0;
            _audioHoldEnabled = IniFile.GetInt("UI", "AudioHold", 0) != 0;
            _audioScopeAuto = IniFile.GetInt("UI", "AudioScopeAuto", 1) != 0;
            _audioScopeTime = Math.Clamp(IniFile.GetDouble("UI", "AudioScopeTime", 30), 0, 100);
            _audioScopeSens = Math.Clamp(IniFile.GetDouble("UI", "AudioScopeSens", 50), 0, 100);

            int audioFft = IniFile.GetInt("UI", "AudioFft", 1024);
            _audioFftSize = audioFft is 512 or 1024 or 2048 or 4096 or 8192 or 16384 ? audioFft : 1024;

            _lpfEnabled = IniFile.GetInt("Filtering", "DigitalLpfEnabled", 0) != 0;

            // Кнопки «В центр / ±10 кГц»: сохранённое состояние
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
            SldIqRef.Value = _iqRef;
            SldIqRange.Value = _iqRange;

            // Демодуляция
            SldBw.Value = IniFile.GetDouble("Demod", "Bandwidth", 2700);
            SldVolume.Value = IniFile.GetDouble("Demod", "Volume", 50);
            ChkAgc.IsChecked = IniFile.GetInt("Demod", "Agc", 1) != 0;
            ChkMute.IsChecked = IniFile.GetInt("Demod", "Mute", 0) != 0;

            // Шумоподавитель: порог и включение
            SldSquelch.Value = Math.Clamp(IniFile.GetDouble("Demod", "SquelchDb", -40), -80, -10);
            ChkSquelch.IsChecked = IniFile.GetInt("Demod", "Squelch", 0) != 0;
            _demod.SquelchEnabled = ChkSquelch.IsChecked == true;
            SldSquelch.IsEnabled = _demod.SquelchEnabled;
            _demod.SquelchThresholdDb = (float)SldSquelch.Value;

            // FM: узкая полоса (FMN) — запоминаем выбор
            _fmNarrow = IniFile.GetInt("Demod", "FmNarrow", 0) != 0;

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
            IniFile.Set("Display", "IqFill", _iqFill ? 1 : 0);
            IniFile.Set("UI", "AudioSpanKHz", _audioSpanKhz);
            IniFile.Set("UI", "AudioFft", _audioFftSize);
            IniFile.Set("UI", "AudioRef", _audioRef);
            IniFile.Set("UI", "AudioRange", _audioRange);
            IniFile.Set("UI", "AudioFill", _audioFill ? 1 : 0);
            IniFile.Set("UI", "AudioHold", _audioHoldEnabled ? 1 : 0);
            IniFile.Set("UI", "PointInfo", _pointInfo ? 1 : 0);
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
            IniFile.Set("Demod", "Bandwidth", _demod.BandwidthHz);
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
            IniFile.Set("Demod", "FmNarrow", _fmNarrow ? 1 : 0);
        }

        private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            SaveLayoutForCurrentView();
            SaveSettings();

            _timer?.Stop();
            _catPollTimer?.Stop();
            _terminal?.Close();
            _freqManager?.Close();
            StopSource();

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
