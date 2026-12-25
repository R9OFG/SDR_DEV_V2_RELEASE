/*
 * SpectrumControl.cs
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 14-12-2026
 *
 * Спектр на SkiaSharp: комплексный, аудио и удержание пиков.
 */

using SkiaSharp;
using SkiaSharp.Views.Desktop;
using SkiaSharp.Views.WPF;
using System.Windows.Input;

namespace SdrWpf.Controls
{
    /// <summary>
    /// Спектр (комплексный или одного канала) на SkiaSharp.
    /// Отрисовка повторяет проверенную WinForms-версию:
    /// ComplexSpectrumView — линейная шкала частоты,
    /// RealIQSpectrumView — логарифмическая шкала от 30 Гц до Fs/2.
    /// </summary>
    public class SpectrumControl : SKElement
    {
        private readonly object _sync = new();

        private float[]? _data;
        private double _sampleRate = 48000;
        private float _refDb = 0f;
        private float _rangeDb = 100f;
        private double _maxFrequencyHz;
        private bool _showAudioPassband;
        private bool _audioPassbandInteractive = true;
        private bool _audioPassbandMovable = true;
        private double _audioPassLo;
        private double _audioPassHi;
        private bool _showCwPitchLine;
        private double _cwPitchLineHz;
        private SKColor _cwPitchLineColor = new SKColor(0xFF, 0xD2, 0x3F);
        private bool _centerZero = true;
        private bool _centerSymmetric;
        private bool _logAxis;
        private SKColor _lineColor = new SKColor(0x35, 0xD0, 0xA5);

        private int _lastPixelWidth;
        private int _lastPixelHeight;

        // Удержание пиков — отдельный график (линейный аудио-спектр)
        private float[]? _holdData;
        private bool _showHold;
        private SKColor _holdColor = new SKColor(0xFF, 0xB0, 0x40);

        public SKColor HoldColor
        {
            get => _holdColor;
            set
            {
                if (_holdColor == value) return;
                _holdColor = value;
                InvalidateVisual();
            }
        }

        /// <summary>Отдельный график удержания пиков (null/off — не рисовать).</summary>
        public void SetHold(float[]? data, bool show)
        {
            _holdData = data;
            _showHold = show;
            InvalidateVisual();
        }

        private string _info = "";
        private bool _showDemodBand;
        private bool _fillEnabled = true;
        private float _smoothing; // 0…1, временное сглаживание комплексного спектра (VBW)
        private float[]? _smoothData;
        private bool _smoothInit;

        private bool _showInfo = true;
        private bool _showPointInfo;
        private bool _hasMouse;
        private float _mouseX;
        private float _mouseY;
        private float _plotLeft; // фактический левый отступ графика (пиксели)
        private double _demodCenterHz;
        private double _demodBandwidthHz = 2700;
        private double _demodLowHz;
        private double _demodCwPitchHz = 600;
        private int _demodType; // 0=LSB, 1=USB, 2=AM, 3=FM, 4=CW
        private bool _showDemodBandEdges = true;

        /// <summary>Показывать границы полосы демодуляции; иначе только линию якорной частоты 1px.</summary>
        public bool ShowDemodBandEdges
        {
            get => _showDemodBandEdges;
            set
            {
                if (_showDemodBandEdges == value) return;
                _showDemodBandEdges = value;
                InvalidateVisual();
            }
        }

        // Перетаскивание полосы пропускания аудио-спектра:
        // 0 — нет, 1 — нижняя граница, 2 — верхняя граница, 3 — вся полоса
        private int _dragEdge;
        private double _dragGrabOffsetHz;
        private double _dragWidthHz;
        public event Action<double, double>? AudioPassbandDragged;

        private static readonly SKTypeface MonoTypeface =
            SKTypeface.FromFamilyName("Consolas", SKFontStyle.Bold)
            ?? SKTypeface.FromFamilyName("Courier New", SKFontStyle.Bold)
            ?? SKTypeface.Default;

        /// <summary>Клик по графику: возвращает частоту в Гц относительно центра.</summary>
        public event Action<double>? FrequencyPicked;

        /// <summary>
        /// Колесо мыши по панораме: направление шага (+1/-1) и признак Ctrl (шаг ×10).
        /// Шаг берётся из настроек текущей моды в MainWindow.
        /// </summary>
        public event Action<int, bool>? TuneStepRequested;

        private SKColor _bgColor = new SKColor(0x00, 0x00, 0x00);
        private static readonly SKColor TextColor = new SKColor(0xD0, 0xD6, 0xE2);
        private static readonly SKColor GridColor = new SKColor(255, 255, 255, 40);
        private static readonly SKColor NoSignalColor = new SKColor(0x6B, 0x74, 0x88);

        private const double LogFreqMin = 30.0;

        public SpectrumControl()
        {
            PaintSurface += OnPaint;
            MouseLeftButtonDown += OnMouseDown;
            MouseWheel += OnWheel;
            MouseMove += OnMouseMove;
            MouseLeave += OnMouseLeave;
            MouseLeftButtonUp += OnMouseUp;
        }

        /// <summary>Цвет фона графика.</summary>
        public SKColor BackgroundColor
        {
            get => _bgColor;
            set
            {
                if (_bgColor == value) return;
                _bgColor = value;
                InvalidateVisual();
            }
        }

        /// <summary>Показывать статистику в правом верхнем углу (пик/SNR/полоса).</summary>
        public bool ShowInfo
        {
            get => _showInfo;
            set
            {
                if (_showInfo == value) return;
                _showInfo = value;
                InvalidateVisual();
            }
        }

        /// <summary>Показывать частоту/уровень под курсором.</summary>
        public bool ShowPointInfo        {
            get => _showPointInfo;
            set
            {
                if (_showPointInfo == value) return;
                _showPointInfo = value;
                InvalidateVisual();
            }
        }

        // Попадание курсора на край полосы пропускания аудио-спектра:
        // 0 — нет, 1 — нижний/левый край, 2 — верхний/правый край, 3 — внутри (перемещение).
        private int HitTestAudioPassbandEdge(float x)
        {
            if (!_showAudioPassband || !_audioPassbandInteractive) return 0;

            double fs;
            bool centerZero, centerSymmetric, logAxis;
            lock (_sync)
            {
                fs = _sampleRate;
                centerZero = _centerZero;
                centerSymmetric = _centerSymmetric;
                logAxis = _logAxis;
            }

            if (centerZero || logAxis || _lastPixelWidth <= 0) return 0;

            float dataLeft = _plotLeft > 0 ? _plotLeft : 0f;
            double maxFreq = _maxFrequencyHz > 0 ? Math.Min(_maxFrequencyHz, fs / 2.0) : fs / 2.0;
            float span = _lastPixelWidth - dataLeft;
            if (maxFreq <= 1.0 || span <= 1f) return 0;

            const float hit = 8f;

            if (centerSymmetric)
            {
                // Зеркальный спектр (AM/FM): только внешние края ±hi, перемещения всей полосы нет
                if (_audioPassLo > 0.001) return 0;

                float centerX = dataLeft + span * 0.5f;
                float half = span * 0.5f;
                float xL = centerX - (float)(_audioPassHi / maxFreq * half);
                float xR = centerX + (float)(_audioPassHi / maxFreq * half);
                if (Math.Abs(x - xL) <= hit) return 1;
                if (Math.Abs(x - xR) <= hit) return 2;
                return 0;
            }

            float x1 = dataLeft + (float)(_audioPassLo / maxFreq * span);
            float x2 = dataLeft + (float)(_audioPassHi / maxFreq * span);

            if (Math.Abs(x - x1) <= hit) return 1;
            if (Math.Abs(x - x2) <= hit) return 2;
            if (_audioPassbandMovable && x > x1 && x < x2) return 3;
            return 0;
        }

        private void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (_lastPixelWidth <= 0 || ActualWidth <= 0) return;

            double scaleX = _lastPixelWidth / ActualWidth;
            double scaleY = _lastPixelHeight / Math.Max(1.0, ActualHeight);

            var p = e.GetPosition(this);
            _mouseX = (float)(p.X * scaleX);
            _mouseY = (float)(p.Y * scaleY);
            _hasMouse = true;

            int edge = _dragEdge != 0 ? _dragEdge : HitTestAudioPassbandEdge(_mouseX);
            Cursor = edge is 1 or 2 ? Cursors.SizeWE : edge == 3 ? Cursors.SizeAll : Cursors.Arrow;

            if (_dragEdge != 0)
            {
                if (e.LeftButton != MouseButtonState.Pressed)
                {
                    _dragEdge = 0;
                    ReleaseMouseCapture();
                }
                else
                {
                    double fs;
                    bool centerZero, centerSymmetric, logAxis;
                    lock (_sync)
                    {
                        fs = _sampleRate;
                        centerZero = _centerZero;
                        centerSymmetric = _centerSymmetric;
                        logAxis = _logAxis;
                    }

                    float dataLeft = _plotLeft > 0 ? _plotLeft : 0f;
                    double maxFreq = _maxFrequencyHz > 0 ? Math.Min(_maxFrequencyHz, fs / 2.0) : fs / 2.0;
                    if (!centerZero && !logAxis && _showAudioPassband && _audioPassbandInteractive &&
                        maxFreq > 1.0 && _lastPixelWidth - dataLeft > 1f)
                    {
                        double x = _mouseX;
                        double span = _lastPixelWidth - dataLeft;

                        if (centerSymmetric && (_dragEdge == 1 || _dragEdge == 2))
                        {
                            // AM/FM: тянем любой из зеркальных краёв ±hi — меняем ширину
                            // полосы (нижняя граница остаётся 0), полоса симметрична.
                            double pos = (x - dataLeft) / span - 0.5;
                            double hz = Math.Abs(pos) * 2.0 * maxFreq;
                            _audioPassLo = 0.0;
                            _audioPassHi = Math.Clamp(hz, 0.0, maxFreq);
                        }
                        else if (!centerSymmetric)
                        {
                            double hz = (x - dataLeft) / span * maxFreq;
                            if (_showCwPitchLine && (_dragEdge == 1 || _dragEdge == 2))
                            {
                                // CW: ширина полосы меняется симметрично относительно
                                // питча; сам питч при перетаскивании края не смещается.
                                double pitch = Math.Clamp(_cwPitchLineHz, 0.0, maxFreq);
                                double maxHalf = Math.Min(500.0, Math.Min(pitch, maxFreq - pitch));
                                double half = Math.Clamp(Math.Abs(hz - pitch), 25.0,
                                                         Math.Max(25.0, maxHalf));
                                _audioPassLo = Math.Max(0.0, pitch - half);
                                _audioPassHi = Math.Min(maxFreq, pitch + half);
                            }
                            else if (_dragEdge == 1)
                            {
                                double lo = Math.Clamp(hz, 0.0, Math.Max(0.0, _audioPassHi - 50.0));
                                _audioPassLo = lo;
                            }
                            else if (_dragEdge == 2)
                            {
                                double hi = Math.Clamp(hz, Math.Min(maxFreq, _audioPassLo + 50.0), maxFreq);
                                _audioPassHi = hi;
                            }
                            else if (_audioPassbandMovable)
                            {
                                // Смещение всей полосы с сохранением ширины
                                double width = _dragWidthHz > 0 ? _dragWidthHz : _audioPassHi - _audioPassLo;
                                double maxLo = Math.Max(0.0, maxFreq - width);
                                double lo = Math.Clamp(hz - _dragGrabOffsetHz, 0.0, maxLo);
                                _audioPassLo = lo;
                                _audioPassHi = Math.Min(maxFreq, lo + width);
                            }
                        }
                        AudioPassbandDragged?.Invoke(_audioPassLo, _audioPassHi);
                        InvalidateVisual();
                    }
                    e.Handled = true;
                    return;
                }
            }

            if (_showPointInfo) InvalidateVisual();
        }

        private void OnMouseLeave(object sender, MouseEventArgs e)
        {
            _hasMouse = false;
            if (_dragEdge == 0) Cursor = Cursors.Arrow;
            if (_showPointInfo) InvalidateVisual();
        }

        private void OnMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_dragEdge == 0) return;
            _dragEdge = 0;
            ReleaseMouseCapture();
            e.Handled = true;
        }

        public void SetData(float[] data, double sampleRate, float refDb, float rangeDb)
        {
            lock (_sync)
            {
                _data = data;
                _sampleRate = sampleRate > 0 ? sampleRate : 48000;
                _refDb = refDb;
                _rangeDb = rangeDb > 1 ? rangeDb : 100;

                // Временное сглаживание (видео-полоса): EMA по кадрам.
                // Частотное разрешение не меняется — узкие несущие сохраняются.
                if (_smoothing > 0.001f && data != null && data.Length > 1)
                {
                    int n = data.Length;
                    if (_smoothData == null || _smoothData.Length != n)
                    {
                        _smoothData = new float[n];
                        _smoothInit = false;
                    }

                    float a = 0.02f + 0.38f * (1f - _smoothing);
                    if (!_smoothInit)
                    {
                        Array.Copy(data, _smoothData, n);
                        _smoothInit = true;
                    }
                    else
                    {
                        for (int i = 0; i < n; i++)
                            _smoothData[i] += (data[i] - _smoothData[i]) * a;
                    }
                }
                else
                {
                    _smoothInit = false;
                }
            }
            InvalidateVisual();
        }

        public void SetStyle(SKColor lineColor, bool centerZero, bool logAxis = false)
        {
            _lineColor = lineColor;
            _centerZero = centerZero;
            _logAxis = logAxis;
        }

        /// <summary>Ограничить ось частоты (0 — полный диапазон 0…Fs/2).</summary>
        public void SetFrequencySpan(double maxHz)
        {
            _maxFrequencyHz = maxHz > 0 ? maxHz : 0;
            InvalidateVisual();
        }

        /// <summary>
        /// Симметричное отображение вещественного аудио-спектра: ось ±maxFreq
        /// с нулём по центру (зеркало относительно 0). Для FM/AM.
        /// </summary>
        public bool CenterSymmetric
        {
            get => _centerSymmetric;
            set
            {
                if (_centerSymmetric == value) return;
                _centerSymmetric = value;
                InvalidateVisual();
            }
        }

        /// <summary>
        /// Разрешено ли перетаскивание границ/полосы пропускания аудио-спектра.
        /// Для TX выключается: полоса только отображается.
        /// </summary>
        public bool AudioPassbandInteractive
        {
            get => _audioPassbandInteractive;
            set
            {
                if (_audioPassbandInteractive == value) return;
                _audioPassbandInteractive = value;
                if (!value)
                {
                    _dragEdge = 0;
                    if (IsMouseCaptured) ReleaseMouseCapture();
                    if (Cursor != Cursors.Arrow) Cursor = Cursors.Arrow;
                }
            }
        }

        /// <summary>
        /// Разрешено ли перемещение всей полосы пропускания (за её середину).
        /// Для AM выключено — доступны только края (меняют ширину полосы).
        /// </summary>
        public bool AudioPassbandMovable
        {
            get => _audioPassbandMovable;
            set
            {
                if (_audioPassbandMovable == value) return;
                _audioPassbandMovable = value;
                if (!value && _dragEdge == 3)
                {
                    _dragEdge = 0;
                    if (IsMouseCaptured) ReleaseMouseCapture();
                    if (Cursor != Cursors.Arrow) Cursor = Cursors.Arrow;
                }
            }
        }

        /// <summary>Подсветка полосы пропускания для аудио-спектра.</summary>
        public void SetAudioPassband(bool show, double lowHz, double highHz)
        {
            _showAudioPassband = show;
            _audioPassLo = lowHz;
            _audioPassHi = highHz;
            InvalidateVisual();
        }

        /// <summary>Пунктирная линия CW-питча на аудио-спектре.</summary>
        public void SetCwPitchLine(bool show, double pitchHz)
        {
            if (_showCwPitchLine == show && Math.Abs(_cwPitchLineHz - pitchHz) < 0.5) return;
            _showCwPitchLine = show;
            _cwPitchLineHz = pitchHz;
            InvalidateVisual();
        }

        public SKColor CwPitchLineColor
        {
            get => _cwPitchLineColor;
            set
            {
                if (_cwPitchLineColor == value) return;
                _cwPitchLineColor = value;
                InvalidateVisual();
            }
        }

        /// <summary>Текст в правом верхнем углу (например, пик/SNR/полоса).</summary>
        public void SetInfo(string text)
        {
            text ??= "";
            if (_info == text) return;
            _info = text;
            InvalidateVisual();
        }

        /// <summary>Заливка под графиком спектра.</summary>
        public bool FillEnabled
        {
            get => _fillEnabled;
            set
            {
                if (_fillEnabled == value) return;
                _fillEnabled = value;
                InvalidateVisual();
            }
        }

        /// <summary>Временное сглаживание спектра (0…1): EMA по кадрам,
        /// не меняет разрешение по частоте и не расширяет узкие несущие.</summary>
        public float Smoothing
        {
            get => _smoothing;
            set
            {
                float v = Math.Clamp(value, 0f, 1f);
                if (Math.Abs(_smoothing - v) < 0.001f) return;
                _smoothing = v;
                InvalidateVisual();
            }
        }

        /// <summary>Фактический левый отступ области графика (пиксели поверхности).
        /// Нужен водопаду, чтобы его центр совпадал с центром спектра.</summary>
        public float PlotLeft => _plotLeft;

        /// <summary>Полоса демодуляции на комплексном спектре.</summary>
        public void SetDemodBand(bool show, double centerHz, double bandwidthHz, int type,
                                 double lowHz = 0, double cwPitchHz = 600)
        {
            _showDemodBand = show;
            _demodCenterHz = centerHz;
            _demodBandwidthHz = bandwidthHz;
            _demodLowHz = lowHz;
            _demodCwPitchHz = cwPitchHz;
            _demodType = type;
            InvalidateVisual();
        }

        /// <summary>Точка (в координатах контрола) попадает в полосу демодуляции.</summary>
        public bool IsPointInDemodBand(System.Windows.Point p)
        {
            if (!_showDemodBand || _lastPixelWidth <= 1 || _lastPixelHeight <= 1 ||
                ActualWidth <= 0 || ActualHeight <= 0)
                return false;

            double fs;
            bool centerZero;
            lock (_sync)
            {
                fs = _sampleRate;
                centerZero = _centerZero;
            }
            if (!centerZero) return false;

            float x = (float)(p.X * _lastPixelWidth / ActualWidth);
            float y = (float)(p.Y * _lastPixelHeight / ActualHeight);
            if (x < 0 || x > _lastPixelWidth || y < 0 || y > _lastPixelHeight) return false;

            float dataLeft = _plotLeft;
            float w = _lastPixelWidth;
            double left, right;
            switch (_demodType)
            {
                case 2:
                case 3:
                    left = _demodCenterHz - _demodBandwidthHz / 2.0;
                    right = _demodCenterHz + _demodBandwidthHz / 2.0;
                    break;
                case 4: // CW: полоса сдвинута от якоря на питч
                    {
                        double pitch = Math.Clamp(_demodCwPitchHz, 200.0, 1200.0);
                        double width = Math.Clamp(_demodBandwidthHz, 200.0, 1000.0);
                        double half = width / 2.0;
                        left = _demodCenterHz + Math.Max(0.0, pitch - half);
                        right = _demodCenterHz + pitch + half;
                        break;
                    }
                case 1:
                    left = _demodCenterHz + _demodLowHz;
                    right = _demodCenterHz + _demodBandwidthHz;
                    break;
                case 0:
                    left = _demodCenterHz - _demodBandwidthHz;
                    right = _demodCenterHz - _demodLowHz;
                    break;
                default:
                    left = _demodCenterHz - _demodBandwidthHz / 2.0;
                    right = _demodCenterHz + _demodBandwidthHz / 2.0;
                    break;
            }

            float xL = dataLeft + (float)(left / fs + 0.5) * (w - dataLeft);
            float xR = dataLeft + (float)(right / fs + 0.5) * (w - dataLeft);
            if (xL < dataLeft) xL = dataLeft;
            if (xR > w) xR = w;

            return xR > xL && x >= xL && x <= xR;
        }

        private void OnPaint(object? sender, SKPaintSurfaceEventArgs e)
        {
            var canvas = e.Surface.Canvas;
            canvas.Clear(_bgColor);

            int w = e.Info.Width;
            int h = e.Info.Height;
            if (w <= 1 || h <= 1) return;

            _lastPixelWidth = w;
            _lastPixelHeight = h;

            float refDb, rangeDb;
            float[]? data;
            double fs;
            bool centerZero, centerSymmetric, logAxis;
            SKColor lineColor;

            lock (_sync)
            {
                refDb = _refDb;
                rangeDb = _rangeDb > 1 ? _rangeDb : 100f;
                data = _data;
                fs = _sampleRate;
                centerZero = _centerZero;
                centerSymmetric = _centerSymmetric;
                logAxis = _logAxis;
                lineColor = _lineColor;
            }

            if (data == null || data.Length < 2)
            {
                using var np = new SKPaint { Color = NoSignalColor, TextSize = 11, IsAntialias = true };
                const string txt = "no signal";
                DrawTextOnBackdrop(canvas, txt, w / 2f, h / 2f, np, centered: true);
                return;
            }

            int n = data.Length;

            // Используем временно сглаженный массив (если включено).
            if (_smoothing > 0.001f && _smoothData != null && _smoothData.Length == n)
                data = _smoothData;

            float yScale = h / rangeDb;

            double halfFs = fs / 2.0;
            double maxFreq = _maxFrequencyHz > 0
                ? Math.Min(_maxFrequencyHz, halfFs)
                : halfFs;
            if (maxFreq <= 0) maxFreq = halfFs;
            double binHz = fs / (2.0 * (n - 1));

            double logMin = Math.Log10(LogFreqMin);
            double logMax = Math.Log10(Math.Max(LogFreqMin, fs / 2.0));

            // Левый отступ линейного спектра (аудио и комплексного):
            // график начинается правее шкалы дБ.
            float dataLeft = 0f;
            if (!logAxis)
            {
                using var dbMeasure = new SKPaint { TextSize = 10, IsAntialias = true };
                float dbW = dbMeasure.MeasureText($"{(int)(refDb - rangeDb)} dB");
                dataLeft = 2f + dbW + 6f;
                if (dataLeft > w * 0.45f) dataLeft = w * 0.45f;
            }
            _plotLeft = dataLeft;

            // ---- Спектр ----
            using var linePath = new SKPath();
            bool started = false;

            // Симметричное зеркало вещественного спектра (±maxFreq, 0 в центре)
            bool mirror = centerSymmetric && !centerZero && !logAxis;
            float centerX = dataLeft + (w - dataLeft) * 0.5f;
            float halfWidth = (w - dataLeft) * 0.5f;

            if (mirror)
            {
                int mirrorMax = Math.Min(n - 1, (int)Math.Floor(maxFreq / binHz));

                void AddMirrorPoint(int idx, bool left)
                {
                    double freq = idx * binHz;
                    float x = left
                        ? centerX - (float)(freq / maxFreq * halfWidth)
                        : centerX + (float)(freq / maxFreq * halfWidth);
                    float y = h - (data[idx] - (refDb - rangeDb)) * yScale;
                    if (y < 0) y = 0;
                    if (y > h - 1) y = h - 1;

                    if (!started) { linePath.MoveTo(x, y); started = true; }
                    else linePath.LineTo(x, y);
                }

                for (int k = mirrorMax; k >= 0; k--) AddMirrorPoint(k, true);
                for (int k = 1; k <= mirrorMax; k++) AddMirrorPoint(k, false);
            }
            else
            {
                for (int i = 0; i < n; i++)
                {
                    float x;

                    if (!centerZero && logAxis)
                    {
                        // Логарифмическая шкала: 30 Гц … Fs/2
                        double freq = i * binHz;

                        x = freq >= LogFreqMin
                            ? (float)((Math.Log10(freq) - logMin) / (logMax - logMin) * w)
                            : 0f;
                    }
                    else if (!centerZero)
                    {
                        double freq = i * binHz;
                        if (freq > maxFreq) break;

                        x = dataLeft + (float)(freq / maxFreq * (w - dataLeft));
                    }
                    else
                    {
                        x = dataLeft + (float)i / (n - 1) * (w - dataLeft);
                    }

                    float y = h - (data[i] - (refDb - rangeDb)) * yScale;
                    if (y < 0) y = 0;
                    if (y > h - 1) y = h - 1;

                    if (!started) { linePath.MoveTo(x, y); started = true; }
                    else linePath.LineTo(x, y);
                }
            }

            // Заливка под спектр с вертикальным градиентом
            if (_fillEnabled)
            {
                using var fillPath = new SKPath(linePath);
                fillPath.LineTo(w, h);
                fillPath.LineTo(dataLeft, h);
                fillPath.Close();

                using var shader = SKShader.CreateLinearGradient(
                    new SKPoint(0, 0),
                    new SKPoint(0, h),
                    new[] { lineColor.WithAlpha(200), lineColor.WithAlpha(80) },
                    new[] { 0f, 1f },
                    SKShaderTileMode.Clamp);

                using var fillPaint = new SKPaint { Shader = shader, IsAntialias = true };
                canvas.DrawPath(fillPath, fillPaint);
            }

            // Линия спектра поверх заливки
            using var linePaint = new SKPaint
            {
                Color = lineColor,
                StrokeWidth = 1f,
                IsAntialias = true,
                Style = SKPaintStyle.Stroke
            };
            canvas.DrawPath(linePath, linePaint);

            // ---- Удержание пиков: отдельный график ----
            if (_showHold && _holdData != null && !centerZero && !logAxis)
            {
                int hn = Math.Min(_holdData.Length, n);

                using var holdPath = new SKPath();
                bool holdStarted = false;

                void AddHoldPoint(int idx, float x)
                {
                    float y = h - (_holdData[idx] - (refDb - rangeDb)) * yScale;
                    if (y < 0) y = 0;
                    if (y > h - 1) y = h - 1;

                    if (!holdStarted) { holdPath.MoveTo(x, y); holdStarted = true; }
                    else holdPath.LineTo(x, y);
                }

                if (mirror)
                {
                    int mirrorMax = Math.Min(hn - 1, (int)Math.Floor(maxFreq / binHz));
                    for (int k = mirrorMax; k >= 0; k--)
                    {
                        double freq = k * binHz;
                        AddHoldPoint(k, centerX - (float)(freq / maxFreq * halfWidth));
                    }
                    for (int k = 1; k <= mirrorMax; k++)
                    {
                        double freq = k * binHz;
                        AddHoldPoint(k, centerX + (float)(freq / maxFreq * halfWidth));
                    }
                }
                else
                {
                    for (int i = 0; i < hn; i++)
                    {
                        double freq = i * binHz;
                        if (freq > maxFreq) break;

                        float x = dataLeft + (float)(freq / maxFreq * (w - dataLeft));
                        AddHoldPoint(i, x);
                    }
                }

                if (holdStarted)
                {
                    using var holdPaint = new SKPaint
                    {
                        Color = _holdColor,
                        StrokeWidth = 1.1f,
                        IsAntialias = true,
                        Style = SKPaintStyle.Stroke
                    };
                    canvas.DrawPath(holdPath, holdPaint);
                }
            }

            // ---- Сетка и подписи ----
            using var gridPaint = new SKPaint { Color = GridColor, StrokeWidth = 1, IsAntialias = false };
            using var textPaint = new SKPaint { Color = TextColor, TextSize = 10, IsAntialias = true };

            // Горизонтальные линии: каждые 20 дБ
            for (int db = (int)(refDb - rangeDb); db <= (int)refDb; db += 20)
            {
                float y = h - (db - (refDb - rangeDb)) * yScale;
                canvas.DrawLine(0, y, w, y, gridPaint);
                DrawTextOnBackdrop(canvas, $"{db} dB", 2, y - 2, textPaint);
            }

            if (centerZero)
            {
                // Вертикали каждые 5 кГц, ноль в центре
                double centerHalfFs = fs / 2.0;
                double step = fs <= 96000.0 ? 5000.0 : 10000.0;

                double start = Math.Floor(-centerHalfFs / step) * step;
                for (double f = start; f <= centerHalfFs + 0.1; f += step)
                {
                    // Крайние метки за пределами ±Fs/2 не показываем
                    if (Math.Abs(f) > centerHalfFs + 0.1) continue;

                    float x = dataLeft + (float)(f / fs + 0.5) * (w - dataLeft);
                    if (x < -1 || x > w + 1) continue;

                    canvas.DrawLine(x, 0, x, h, gridPaint);

                    string label = Math.Abs(f) < 1e-6
                        ? "0"
                        : (f > 0 ? "+" : "") + NumText.Format(f / 1000.0, "F0", 0) + "k";
                    DrawTextOnBackdrop(canvas, label, x, h - 3, textPaint, centered: true);
                }
            }
            else if (mirror)
            {
                // Симметричные подписи: -span … 0 … +span, ноль в центре
                double rawStep = Math.Max(1.0, 2.0 * maxFreq / 8.0);
                double mag = Math.Pow(10.0, Math.Floor(Math.Log10(rawStep)));
                double norm = rawStep / mag;
                double nice = norm <= 1.0 ? 1.0 : norm <= 2.0 ? 2.0 : norm <= 5.0 ? 5.0 : 10.0;
                double step = Math.Max(1000.0, nice * mag);

                double start = Math.Ceiling(-maxFreq / step) * step;
                for (double f = start; f <= maxFreq + 0.1; f += step)
                {
                    float x = centerX + (float)(f / maxFreq * halfWidth);
                    if (x < -1 || x > w + 1) continue;

                    canvas.DrawLine(x, 0, x, h, gridPaint);

                    string label = Math.Abs(f) < 0.5
                        ? "0"
                        : (f > 0 ? "+" : "") + NumText.Format(f / 1000.0, "F0", 0) + "k";
                    DrawTextOnBackdrop(canvas, label, x, h - 3, textPaint, centered: true);
                }
            }
            else if (logAxis)
            {
                // Логарифмические подписи 1/2/5 × 10^n (как в RealIQSpectrumView)
                double logFreqMax = Math.Max(LogFreqMin, fs / 2.0);
                double[] baseSteps = { 1, 2, 5 };
                double decade = 10.0;

                while (decade <= logFreqMax * 10)
                {
                    foreach (double step in baseSteps)
                    {
                        double freq = step * decade;
                        if (freq < LogFreqMin || freq > logFreqMax) continue;

                        string label = freq >= 1000
                            ? $"{freq / 1000:F0}k"
                            : $"{(int)freq}";

                        float x = (float)((Math.Log10(freq) - logMin) / (logMax - logMin) * w);

                        // Вертикальная сетка по меткам частот (как на комплексном спектре)
                        canvas.DrawLine(x, 0, x, h, gridPaint);

                        DrawTextOnBackdrop(canvas, label, x, h - 3, textPaint, centered: true);
                    }
                    decade *= 10.0;
                }
            }
            else
            {
                // Линейные подписи 0…выбранный максимум
                double step = maxFreq <= 10000.0 ? 1000.0 : 5000.0;

                for (double f = 0; f <= maxFreq + 0.1; f += step)
                {
                    float x = dataLeft + (float)(f / maxFreq * (w - dataLeft));
                    if (x < -1 || x > w + 1) continue;

                    canvas.DrawLine(x, 0, x, h, gridPaint);

                    string label = $"{f / 1000:F0}k";

                    // «0k» — у левого края области графика (правее шкалы дБ)
                    if (f < 0.5)
                        DrawTextOnBackdrop(canvas, label, dataLeft, h - 3, textPaint,
                                           centered: false);
                    else
                        DrawTextOnBackdrop(canvas, label, x, h - 3, textPaint, centered: true);
                }
            }

            // ---- Подсветка полосы пропускания аудио ----
            if (!centerZero && _showAudioPassband && maxFreq > 0)
            {
                double lo = Math.Clamp(_audioPassLo, 0, maxFreq);
                double hi = Math.Clamp(_audioPassHi, 0, maxFreq);
                if (hi > lo)
                {
                    void DrawPassband(float x1, float x2)
                    {
                        if (x2 <= x1) return;

                        using var passFill = new SKPaint
                        {
                            Color = new SKColor(0xFF, 0xD2, 0x3F, 48),
                            Style = SKPaintStyle.Fill
                        };
                        canvas.DrawRect(SKRect.Create(x1, 0, x2 - x1, h), passFill);

                        using var passEdge = new SKPaint
                        {
                            Color = new SKColor(0xFF, 0xD2, 0x3F, 210),
                            StrokeWidth = 1,
                            IsAntialias = true
                        };
                        canvas.DrawLine(x1, 0, x1, h, passEdge);
                        canvas.DrawLine(x2, 0, x2, h, passEdge);
                    }

                    if (mirror)
                    {
                        float left = centerX - (float)(hi / maxFreq * halfWidth);
                        float right = centerX + (float)(hi / maxFreq * halfWidth);
                        if (lo <= 0.001)
                        {
                            // Полоса от нуля: одна симметричная область -hi…+hi
                            DrawPassband(left, right);
                        }
                        else
                        {
                            float leftInner = centerX - (float)(lo / maxFreq * halfWidth);
                            float rightInner = centerX + (float)(lo / maxFreq * halfWidth);
                            DrawPassband(left, leftInner);
                            DrawPassband(rightInner, right);
                        }
                    }
                    else
                    {
                        float x1 = dataLeft + (float)(lo / maxFreq * (w - dataLeft));
                        float x2 = dataLeft + (float)(hi / maxFreq * (w - dataLeft));
                        DrawPassband(x1, x2);
                    }
                }
            }

            // ---- Пунктирная линия CW-питча на аудио-спектре ----
            if (!centerZero && !mirror && _showCwPitchLine && maxFreq > 0 &&
                _cwPitchLineHz >= 0 && _cwPitchLineHz <= maxFreq)
            {
                float xp = dataLeft + (float)(_cwPitchLineHz / maxFreq * (w - dataLeft));
                using var dash = SKPathEffect.CreateDash(new[] { 6f, 4f }, 0);
                using var pitchPaint = new SKPaint
                {
                    Color = _cwPitchLineColor,
                    StrokeWidth = 1f,
                    IsAntialias = true,
                    Style = SKPaintStyle.Stroke,
                    PathEffect = dash,
                };
                canvas.DrawLine(xp, 0, xp, h, pitchPaint);
            }

            // ---- Полоса демодуляции (только комплексный спектр, как в WinForms) ----
            if (centerZero && _showDemodBand)
            {
                double left, right;

                switch (_demodType)
                {
                    case 2: // AM
                    case 3: // FM
                        left = _demodCenterHz - _demodBandwidthHz / 2.0;
                        right = _demodCenterHz + _demodBandwidthHz / 2.0;
                        break;
                    case 4: // CW: полоса сдвинута от якоря на питч
                        {
                            double pitch = Math.Clamp(_demodCwPitchHz, 200.0, 1200.0);
                            double width = Math.Clamp(_demodBandwidthHz, 200.0, 1000.0);
                            double half = width / 2.0;
                            left = _demodCenterHz + Math.Max(0.0, pitch - half);
                            right = _demodCenterHz + pitch + half;
                            break;
                        }
                    case 1: // USB
                        left = _demodCenterHz + _demodLowHz;
                        right = _demodCenterHz + _demodBandwidthHz;
                        break;
                    case 0: // LSB
                        left = _demodCenterHz - _demodBandwidthHz;
                        right = _demodCenterHz - _demodLowHz;
                        break;
                    default:
                        left = _demodCenterHz - _demodBandwidthHz / 2.0;
                        right = _demodCenterHz + _demodBandwidthHz / 2.0;
                        break;
                }

                float xL = dataLeft + (float)(left / fs + 0.5) * (w - dataLeft);
                float xR = dataLeft + (float)(right / fs + 0.5) * (w - dataLeft);
                if (xL < dataLeft) xL = dataLeft;
                if (xR > w) xR = w;

                float xC = dataLeft + (float)(_demodCenterHz / fs + 0.5) * (w - dataLeft);

                if (xR > xL)
                {
                    // Полупрозрачный фон полосы (в обоих режимах).
                    using var bandPaint = new SKPaint
                    {
                        Color = new SKColor(0x32, 0xCD, 0x32, 40),
                        IsAntialias = false
                    };
                    canvas.DrawRect(new SKRect(xL, 0, xR, h), bandPaint);

                    if (_showDemodBandEdges)
                    {
                        using var borderPaint = new SKPaint
                        {
                            Color = new SKColor(0x32, 0xCD, 0x32),
                            StrokeWidth = 1.5f,
                            IsAntialias = true
                        };
                        canvas.DrawLine(xL, 0, xL, h, borderPaint);
                        canvas.DrawLine(xR, 0, xR, h, borderPaint);
                    }
                }

                if (_showDemodBandEdges)
                {
                    using var centerPaint = new SKPaint
                    {
                        Color = SKColors.Yellow,
                        StrokeWidth = 2f,
                        IsAntialias = true
                    };
                    canvas.DrawLine(xC, 0, xC, h, centerPaint);
                }
                else
                {
                    // Без границ: линия якорной частоты — ровно 1 пиксель, без сглаживания.
                    float cx = MathF.Round(xC) + 0.5f;
                    using var centerPaint = new SKPaint
                    {
                        Color = SKColors.Yellow,
                        StrokeWidth = 1f,
                        IsAntialias = false
                    };
                    canvas.DrawLine(cx, 0, cx, h, centerPaint);
                }
            }

            // ---- Информация в правом верхнем углу (пик/SNR/полоса) ----
            if (_showInfo && !string.IsNullOrEmpty(_info))
            {
                using var infoPaint = new SKPaint
                {
                    Color = new SKColor(0xDE, 0xE4, 0xEF),
                    TextSize = GraphFonts.InfoSize,
                    IsAntialias = true,
                    Typeface = MonoTypeface,
                    TextAlign = SKTextAlign.Right
                };

                string[] lines = _info.Split('\n');
                float lineH = GraphFonts.LineHeight;
                float maxW = 0;

                foreach (string line in lines)
                    maxW = Math.Max(maxW, infoPaint.MeasureText(line));

                // Прибито к правому краю: длина строк меняется, блок не дрожит
                float right = w - 10f;
                float by = 4;

                using var shadowPaint = new SKPaint { Color = new SKColor(0, 0, 0, 180), IsAntialias = false };
                canvas.DrawRect(new SKRect(right - maxW - 4, by, right + 4, by + lines.Length * lineH + 2), shadowPaint);

                for (int i = 0; i < lines.Length; i++)
                    canvas.DrawText(lines[i], right, by + 11 + i * lineH, infoPaint);
            }

            // ---- Инфо под курсором (Mouse Point Info) ----
            if (_showPointInfo && _hasMouse)
            {
                float mx = _mouseX;
                if (mx < 0) mx = 0;
                if (mx > w) mx = w;

                double freq;
                int idx;

                if (centerZero)
                {
                    double span = Math.Max(1.0, w - dataLeft);
                    double pos = (mx - dataLeft) / span;
                    freq = (pos - 0.5) * fs;
                    idx = (int)Math.Round(pos * (n - 1));
                }
                else if (mirror)
                {
                    double span = Math.Max(1.0, w - dataLeft);
                    double pos = (mx - dataLeft) / span - 0.5;
                    freq = pos * 2.0 * maxFreq;
                    idx = (int)Math.Round(Math.Abs(freq) / binHz);
                }
                else if (logAxis)
                {
                    double lf = (double)mx / w * (logMax - logMin) + logMin;
                    freq = Math.Pow(10.0, lf);
                    idx = (int)Math.Round(freq / binHz);
                }
                else
                {
                    // Как при отрисовке: область графика начинается от dataLeft
                    double span = Math.Max(1.0, w - dataLeft);
                    freq = (mx - dataLeft) / span * maxFreq;
                    if (freq < 0) freq = 0;
                    idx = (int)Math.Round(freq / binHz);
                }

                idx = Math.Clamp(idx, 0, n - 1);
                float level = data[idx];

                // Перекрестие — под курсором.
                // Основное значение — координаты курсора (частота + уровень по Y),
                // в скобках — уровень сигнала на этой частоте.
                float my = Math.Clamp(_mouseY, 0, h);
                float cursorDb = refDb - (my / Math.Max(1f, h)) * rangeDb;

                using (var cursorPaint = new SKPaint
                {
                    Color = new SKColor(0x35, 0xD0, 0xA5, 170),
                    StrokeWidth = 1,
                    IsAntialias = true,
                    PathEffect = SKPathEffect.CreateDash(new[] { 4f, 3f }, 0)
                })
                {
                    canvas.DrawLine(mx, 0, mx, h, cursorPaint);
                    canvas.DrawLine(0, my, w, my, cursorPaint);
                }

                string freqText = Math.Abs(freq) < 1000
                    ? NumText.Format(freq, "F0", 0).PadLeft(7) + " Hz"
                    : NumText.Format(freq / 1000.0, "+0.0;-0.0;0", 1).PadLeft(6) + " kHz";

                // Поля фиксированной ширины — строка не меняет длину,
                // подложка/текст не дрожат при изменении цифр
                string text = $"Freq: {freqText}   Level: {NumText.Format(cursorDb, "F1", 1).PadLeft(6)} dB (Sig. {NumText.Format(level, "F1", 1).PadLeft(6)} dB)";

                using var pointPaint = new SKPaint
                {
                    Color = new SKColor(0xDE, 0xE4, 0xEF),
                    TextSize = GraphFonts.InfoSize,
                    IsAntialias = true,
                    Typeface = MonoTypeface
                };

                float textW = pointPaint.MeasureText(text);
                float bx2 = Math.Clamp(mx + 12f, 4f, Math.Max(4f, w - textW - 4f));
                float by2 = Math.Clamp(_mouseY - 18f, 14f, h - 6f);

                DrawTextOnBackdrop(canvas, text, bx2, by2, pointPaint);
            }
        }

        // Текст на полупрозрачной подложке, чтобы читался поверх спектра
        private static void DrawTextOnBackdrop(SKCanvas canvas, string text, float x, float baseline, SKPaint paint, bool centered = false)
        {
            float tw = paint.MeasureText(text);
            float left = centered ? x - tw / 2f : x;
            float top = baseline - paint.TextSize;

            using var bg = new SKPaint { Color = new SKColor(0, 0, 0, 120), IsAntialias = true };
            canvas.DrawRoundRect(new SKRect(left - 2.5f, top - 1, left + tw + 2.5f, baseline + 2), 2.5f, 2.5f, bg);
            canvas.DrawText(text, left, baseline, paint);
        }

        private void OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_lastPixelWidth <= 0 || ActualWidth <= 0) return;

            double scale = _lastPixelWidth / ActualWidth;
            double x = e.GetPosition(this).X * scale;

            if (x < 0 || x > _lastPixelWidth) return;

            double fs;
            bool centerZero, logAxis;
            lock (_sync)
            {
                fs = _sampleRate;
                centerZero = _centerZero;
                logAxis = _logAxis;
            }

            double f;

            float dataLeft = 0f;
            if (!logAxis)
            {
                using var dbMeasure = new SKPaint { TextSize = 10, IsAntialias = true };
                float dbW = dbMeasure.MeasureText($"{(int)(_refDb - _rangeDb)} dB");
                dataLeft = 2f + dbW + 6f;
                if (dataLeft > _lastPixelWidth * 0.45f) dataLeft = _lastPixelWidth * 0.45f;
            }

            // Перетаскивание полосы пропускания аудио-спектра:
            // края меняют границу, внутри полосы — смещается вся полоса
            int hitEdge = HitTestAudioPassbandEdge((float)x);
            if (hitEdge != 0)
            {
                _dragEdge = hitEdge;
                if (hitEdge == 3)
                {
                    double maxFreq = _maxFrequencyHz > 0
                        ? Math.Min(_maxFrequencyHz, fs / 2.0)
                        : fs / 2.0;
                    double span = Math.Max(1.0, _lastPixelWidth - dataLeft);
                    double hzAtX = (x - dataLeft) / span * maxFreq;

                    _dragGrabOffsetHz = hzAtX - _audioPassLo;
                    _dragWidthHz = _audioPassHi - _audioPassLo;
                    Cursor = Cursors.SizeAll;
                }
                else
                {
                    Cursor = Cursors.SizeWE;
                }
                CaptureMouse();
                e.Handled = true;
                return;
            }

            if (!centerZero && logAxis)
            {
                double logMin = Math.Log10(LogFreqMin);
                double logMax = Math.Log10(Math.Max(LogFreqMin, fs / 2.0));
                double logFreq = x / _lastPixelWidth * (logMax - logMin) + logMin;
                f = Math.Pow(10.0, logFreq);
                f = Math.Clamp(f, LogFreqMin, fs / 2.0);
            }
            else if (centerZero)
            {
                double span = Math.Max(1.0, _lastPixelWidth - dataLeft);
                f = ((x - dataLeft) / span - 0.5) * fs;
                f = Math.Clamp(f, -fs / 2.0, fs / 2.0);
            }
            else
            {
                double maxFreq = _maxFrequencyHz > 0
                    ? Math.Min(_maxFrequencyHz, fs / 2.0)
                    : fs / 2.0;
                double span = Math.Max(1.0, _lastPixelWidth - dataLeft);
                f = (x - dataLeft) / span * maxFreq;
                if (f < 0) f = 0;
            }

            FrequencyPicked?.Invoke(f);
        }

        private void OnWheel(object sender, MouseWheelEventArgs e)
        {
            if (!_showDemodBand) return;

            bool centerZero;
            lock (_sync)
            {
                centerZero = _centerZero;
            }

            if (!centerZero) return;

            e.Handled = true;
            TuneStepRequested?.Invoke(e.Delta > 0 ? 1 : -1,
                (Keyboard.Modifiers & ModifierKeys.Control) != 0);
        }
    }
}
