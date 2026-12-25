/*
 * WaterfallControl.cs
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 14-12-2026
 *
 * Водопад (спектрограмма) на SkiaSharp.
 */

using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using SkiaSharp.Views.WPF;

namespace SdrWpf.Controls
{
    /// <summary>
    /// Водопад на SkiaSharp: внутренний буфер Cols×Rows, новые строки добавляются
    /// снизу (ScrollDown) или сверху.
    /// </summary>
    public class WaterfallControl : SKElement
    {
        private const int Cols = 1024;
        private const int RowBytes = Cols * 4;

        // Число строк истории подстраивается под высоту контрола:
        // 1 строка = 1 пиксель, без масштабирования и «мерцания».
        private int _rows = 320;

        private byte[] _pixels = new byte[Cols * 320 * 4];
        private readonly SKColor[] _palette = BuildPalette();
        private readonly object _sync = new();

        private SKBitmap _bitmap;
        private IntPtr _bitmapPtr;

        private static readonly SKColor BgColor = new SKColor(0x0B, 0x0D, 0x12);

        public bool ScrollDown { get; set; } = false;

        /// <summary>Частота дискретизации для оси частот и клика.</summary>
        public double SampleRate { get; set; } = 48000;

        /// <summary>Левый отступ графика (пиксели). Задаётся комплексным спектром,
        /// чтобы 0 Гц у водопада и спектра были на одной вертикали.</summary>
        public float LeftInset { get; set; } = -1f;

        public event Action<double>? FrequencyPicked;

        /// <summary>
        /// Колесо мыши по водопаду: направление шага (+1/-1) и признак Ctrl (шаг ×10).
        /// </summary>
        public event Action<int, bool>? TuneStepRequested;

        private bool _showPointInfo;
        private int _timeGridSeconds = 5;
        private SKColor _cursorColor = new SKColor(0x35, 0xD0, 0xA5);
        private bool _hasMouse;
        private float _mouseX;
        private float _mouseY;
        private int _lastPixelWidth;
        private int _lastPixelHeight;

        // Левый отступ под вертикальную шкалу времени (секунды)
        private float _dataLeft = 30f;

        // История и скорость: строки добавляются раз в HistorySeconds/_rows,
        // накопленные кадры усредняются.
        private double _historySeconds = 10.0;
        private double[] _acc = Array.Empty<double>();
        private int _accCount;
        private long _lastRowTicks;

        // Признак поступления живых данных: при остановленном захвате водопад
        // и временная сетка замирают (не едут по часам).
        private long _lastDataTicks;
        private double _lastDataWallSec;
        private bool _paused;
        private const long DataActiveTimeoutMs = 250;

        // Сколько строк добавлено последней вставкой (для плавной прокрутки)
        private int _lastInsertRows = 1;
        private readonly byte[] _newRow = new byte[RowBytes];

        // Плавная субпиксельная прокрутка: перерисовка между строками
        private readonly DispatcherTimer _animTimer;

        public double HistorySeconds
        {
            get => _historySeconds;
            set => _historySeconds = Math.Clamp(value, 2.0, 120.0);
        }

        private static readonly SKTypeface MonoTypeface =
            SKTypeface.FromFamilyName("Consolas") ?? SKTypeface.Default;

        public bool ShowPointInfo
        {
            get => _showPointInfo;
            set
            {
                if (_showPointInfo == value) return;
                _showPointInfo = value;
                InvalidateVisual();
            }
        }

        /// <summary>Шаг временной сетки в секундах; 0 — без сетки.</summary>
        public int TimeGridSeconds
        {
            get => _timeGridSeconds;
            set
            {
                int v = Math.Clamp(value, 0, 60);
                if (_timeGridSeconds == v) return;
                _timeGridSeconds = v;
                InvalidateVisual();
            }
        }

        public SKColor CursorColor
        {
            get => _cursorColor;
            set
            {
                if (_cursorColor == value) return;
                _cursorColor = value;
                InvalidateVisual();
            }
        }

        public WaterfallControl()
        {
            _bitmap = new SKBitmap(new SKImageInfo(Cols, _rows, SKColorType.Bgra8888, SKAlphaType.Opaque));
            _bitmapPtr = _bitmap.GetPixels();

            PaintSurface += OnPaint;
            MouseMove += OnMouseMove;
            MouseLeave += OnMouseLeave;
            MouseLeftButtonDown += OnMouseDown;
            MouseWheel += OnWheel;

            // 30 кадров/с: между строками картинка едет плавно (доли пикселя)
            _animTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            _animTimer.Tick += (_, __) =>
            {
                long lastRowTicks, lastDataTicks;
                bool paused;
                lock (_sync)
                {
                    lastRowTicks = _lastRowTicks;
                    lastDataTicks = _lastDataTicks;
                    paused = _paused;
                }

                if (!IsVisible || lastRowTicks == 0 || paused) return;

                // Нет свежих данных (остановлен захват / пауза TX / пропал источник) —
                // не перерисовываем: картинка и временная сетка стоят на месте.
                if (lastDataTicks == 0 ||
                    Environment.TickCount64 - lastDataTicks > DataActiveTimeoutMs)
                    return;

                // Промежуточные кадры нужны при медленной истории
                // и для плавного движения временной сетки.
                double interval = _historySeconds * 1000.0 / Math.Max(1, _rows);
                if (_timeGridSeconds > 0 || interval > 40.0) InvalidateVisual();
            };
            _animTimer.Start();
        }

        private void OnMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (_lastPixelWidth <= 0 || ActualWidth <= 0) return;

            double scaleX = _lastPixelWidth / ActualWidth;
            double scaleY = _lastPixelHeight / Math.Max(1.0, ActualHeight);

            var p = e.GetPosition(this);
            _mouseX = (float)(p.X * scaleX);
            _mouseY = (float)(p.Y * scaleY);
            _hasMouse = true;

            if (_showPointInfo) InvalidateVisual();
        }

        private void OnMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
        {
            _hasMouse = false;
            if (_showPointInfo) InvalidateVisual();
        }

        private void OnMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (_lastPixelWidth <= 0) return;

            double scaleX = _lastPixelWidth / Math.Max(1.0, ActualWidth);
            double x = e.GetPosition(this).X * scaleX;

            // Клик по шкале времени игнорируем
            if (x < _dataLeft) return;

            double span = Math.Max(1.0, _lastPixelWidth - _dataLeft);
            double freq = ((x - _dataLeft) / span - 0.5) * SampleRate;

            bool ctrl = (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) != 0;
            double step = ctrl ? 1000.0 : 100.0;

            freq = Math.Round(freq / step) * step;
            freq = Math.Clamp(freq, -SampleRate / 2.0, SampleRate / 2.0);

            FrequencyPicked?.Invoke(freq);
        }

        private void OnWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
        {
            e.Handled = true;
            TuneStepRequested?.Invoke(e.Delta > 0 ? 1 : -1,
                (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) != 0);
        }

        public void Clear()
        {
            lock (_sync)
            {
                Array.Clear(_pixels, 0, _pixels.Length);
                _accCount = 0;
                _lastRowTicks = 0;
                _lastDataTicks = 0;
                _lastDataWallSec = 0;
                _paused = false;
                if (_acc.Length > 0) Array.Clear(_acc, 0, _acc.Length);
            }
            InvalidateVisual();
        }

        /// <summary>
        /// Остановить анимацию водопада и временной сетки, сохранив картинку.
        /// Вызывается при остановке захвата; новые данные снова запускают анимацию.
        /// </summary>
        public void Pause()
        {
            lock (_sync)
            {
                _paused = true;
            }
            InvalidateVisual();
        }

        /// <summary>Добавить строку спектра (dB) в водопад.</summary>
        public void AddSpectrum(float[] db, float minDb, float maxDb)
        {
            if (db == null || db.Length < 8) return;

            float span = maxDb - minDb;
            if (span <= 0.01f) span = 1f;

            int n = db.Length;

            lock (_sync)
            {
                long now = Environment.TickCount64;
                _lastDataTicks = now;
                _lastDataWallSec = DateTime.Now.TimeOfDay.TotalSeconds;
                _paused = false;

                // Копим кадры; строка добавляется раз в HistorySeconds/_rows
                if (_acc.Length < n) _acc = new double[n];
                for (int i = 0; i < n; i++) _acc[i] += db[i];
                _accCount++;

                double intervalMs = _historySeconds * 1000.0 / Math.Max(1, _rows);
                if (intervalMs < 1.0) intervalMs = 1.0;

                if (_lastRowTicks == 0) _lastRowTicks = now - (long)intervalMs;

                double elapsedMs = now - _lastRowTicks;
                if (elapsedMs < intervalMs) return;

                // Сколько строк должно появиться с прошлой вставки. Если спектр
                // приходит реже, чем нужно для выбранной скорости, дублируем
                // строку — так реальное течение совпадает с ползунком скорости
                // при любой текущей высоте водопада.
                int rowsToAdd = (int)Math.Round(elapsedMs / intervalMs);
                if (rowsToAdd < 1) rowsToAdd = 1;
                if (rowsToAdd > _rows - 1) rowsToAdd = _rows - 1;

                double inv = _accCount > 0 ? 1.0 / _accCount : 1.0;

                // Сдвиг истории на rowsToAdd строк
                if (ScrollDown)
                    Array.Copy(_pixels, rowsToAdd * RowBytes, _pixels, 0, (_rows - rowsToAdd) * RowBytes);
                else
                    Array.Copy(_pixels, 0, _pixels, rowsToAdd * RowBytes, (_rows - rowsToAdd) * RowBytes);

                // Готовим строку один раз и дублируем её rowsToAdd раз
                for (int x = 0; x < Cols; x++)
                {
                    int i0 = (int)((long)x * n / Cols);
                    int i1 = (int)((long)(x + 1) * n / Cols);
                    if (i1 <= i0) i1 = i0 + 1;
                    if (i1 > n) i1 = n;

                    double max = double.MinValue;
                    for (int i = i0; i < i1; i++)
                    {
                        double v = _acc[i] * inv;
                        if (v > max) max = v;
                    }

                    float t = (float)((max - minDb) / span);
                    if (t < 0f) t = 0f;
                    if (t > 1f) t = 1f;

                    SKColor c = _palette[(int)(t * 255f)];
                    int o = x * 4;
                    _newRow[o + 0] = c.Blue;
                    _newRow[o + 1] = c.Green;
                    _newRow[o + 2] = c.Red;
                    _newRow[o + 3] = 255;
                }

                int baseOff = ScrollDown ? (_rows - rowsToAdd) * RowBytes : 0;
                for (int j = 0; j < rowsToAdd; j++)
                    Array.Copy(_newRow, 0, _pixels, baseOff + j * RowBytes, RowBytes);

                _lastInsertRows = rowsToAdd;
                _accCount = 0;
                Array.Clear(_acc, 0, n);

                // Держим фазу: продвигаем отметку ровно на rowsToAdd интервалов,
                // чтобы не накапливать расхождение со скоростью.
                _lastRowTicks += (long)Math.Round(rowsToAdd * intervalMs);
                if (_lastRowTicks > now) _lastRowTicks = now;
            }

            InvalidateVisual();
        }

        private void OnPaint(object? sender, SKPaintSurfaceEventArgs e)
        {
            var canvas = e.Surface.Canvas;
            canvas.Clear(BgColor);

            // +1 строка, чтобы при субпиксельном сдвиге низ был закрыт
            int wantRows = Math.Clamp(e.Info.Height + 1, 17, 2049);
            float dy;
            double frozenWallSec = -1.0;

            lock (_sync)
            {
                // История под высоту контрола: 1 строка = 1 пиксель,
                // без масштабирования (иначе на малой высоте — мерцание)
                if (wantRows != _rows)
                {
                    _rows = wantRows;
                    _pixels = new byte[Cols * _rows * 4];
                    _bitmap.Dispose();
                    _bitmap = new SKBitmap(new SKImageInfo(Cols, _rows, SKColorType.Bgra8888, SKAlphaType.Opaque));
                    _bitmapPtr = _bitmap.GetPixels();
                }

                Marshal.Copy(_pixels, 0, _bitmapPtr, _pixels.Length);

                // Доля до следующей строки: при дублировании строк сдвиг
                // может быть больше 1 пикселя (зависит от скорости и высоты).
                // Если данных нет (захват остановлен), фиксируем положение
                // на моменте последних данных — картинка и сетка не едут.
                double interval = _historySeconds * 1000.0 / Math.Max(1, _rows);
                long nowTicks = Environment.TickCount64;
                bool dataActive = !_paused && _lastDataTicks != 0 &&
                                  nowTicks - _lastDataTicks <= DataActiveTimeoutMs;
                long scrollTicks = !dataActive && _lastDataTicks != 0
                    ? _lastDataTicks
                    : nowTicks;
                double frac = _lastRowTicks == 0 || interval <= 0
                    ? 0
                    : (scrollTicks - _lastRowTicks) / interval;
                dy = (float)Math.Clamp(frac, 0.0, _lastInsertRows + 1.0);
                if (!dataActive && _lastDataWallSec > 0)
                    frozenWallSec = _lastDataWallSec;
            }

            // Левый отступ под вертикальную шкалу времени
            float dataLeft = LeftInset >= 8f ? LeftInset : ComputeDataLeft();
            _dataLeft = dataLeft;

            // Рисуем со сдвигом на доли пикселя (билинейно, 1:1 по вертикали).
            // Поток вниз: новые строки сверху, старые уходят вниз.
            float top = ScrollDown ? -dy : dy;
            var dest = new SKRect(dataLeft, top, e.Info.Width, top + wantRows);
            using var paint = new SKPaint { IsAntialias = false, FilterQuality = SKFilterQuality.Low };
            canvas.DrawBitmap(_bitmap, dest, paint);

            // Закрываем субпиксельный зазор: сверху — самой новой строкой,
            // снизу — самой старой (при потоке вверх).
            if (!ScrollDown && dy > 0.01f)
            {
                var srcTop = new SKRect(0, 0, Cols, 1);
                var dstTop = new SKRect(dataLeft, 0, e.Info.Width, dy + 0.5f);
                canvas.DrawBitmap(_bitmap, srcTop, dstTop, paint);
            }
            else if (ScrollDown && dy > 1.01f)
            {
                float gap = dy - 1f;
                var srcBottom = new SKRect(0, _rows - 1, Cols, _rows);
                var dstBottom = new SKRect(dataLeft, e.Info.Height - gap, e.Info.Width, e.Info.Height);
                canvas.DrawBitmap(_bitmap, srcBottom, dstBottom, paint);
            }

            if (_timeGridSeconds > 0)
                DrawTimeGrid(canvas, e.Info.Width, e.Info.Height, dataLeft, frozenWallSec);
            DrawTimeAxis(canvas, e.Info.Width, e.Info.Height, dataLeft);

            _lastPixelWidth = e.Info.Width;
            _lastPixelHeight = e.Info.Height;

            if (_showPointInfo && _hasMouse)
                DrawCursorInfo(canvas, e.Info.Width, e.Info.Height);
        }

        // Ширина левого отступа под подписи времени (например «120s»)
        private float ComputeDataLeft()
        {
            using var measure = new SKPaint
            {
                TextSize = 10,
                IsAntialias = true,
                Typeface = MonoTypeface
            };
            float tw = measure.MeasureText($"{_historySeconds:F0}s");
            return Math.Clamp(tw + 12f, 28f, 72f);
        }

        // Время по координате Y: 0 — верхняя кромка, HistorySeconds — нижняя.
        // При потоке вниз сверху самые новые строки, вниз — всё более старые.
        private double TimeAtY(float y, int h)
        {
            double frac = Math.Clamp((double)y / Math.Max(1, h), 0.0, 1.0);
            return frac * _historySeconds;
        }

        // Горизонтальная сетка времени с выбранным шагом (5/15/30/45/60 с),
        // привязанная к секундам текущего времени; движется вместе с водопадом.
        private void DrawTimeGrid(SKCanvas canvas, int w, int h, float dataLeft, double frozenWallSec)
        {
            if (_timeGridSeconds <= 0 || dataLeft < 8f || h < 24 || w <= dataLeft) return;

            double span = Math.Max(0.1, _historySeconds);
            double step = _timeGridSeconds;

            double nowSec = frozenWallSec > 0
                ? frozenWallSec
                : DateTime.Now.TimeOfDay.TotalSeconds;
            double oldestSec = nowSec - span;

            long first = (long)Math.Ceiling(oldestSec / step);
            long last = (long)Math.Floor(nowSec / step);

            using var paint = new SKPaint
            {
                Color = new SKColor(255, 255, 255, 42),
                StrokeWidth = 2,
                IsAntialias = false
            };

            for (long k = first; k <= last; k++)
            {
                double wallSec = k * step;
                double age = nowSec - wallSec;
                if (age < 0 || age > span) continue;

                double frac = age / span;
                if (ScrollDown) frac = 1.0 - frac;
                float y = (float)(frac * h);
                if (y <= 1f || y >= h - 1f) continue;
                canvas.DrawLine(dataLeft, y, w, y, paint);
            }
        }

        // Вертикальная шкала времени (секунды) слева от водопада.
        // Диапазон соответствует скорости истории, заданной ползунком.
        private void DrawTimeAxis(SKCanvas canvas, int w, int h, float dataLeft)
        {
            if (dataLeft < 8f || h < 24) return;

            using var linePaint = new SKPaint
            {
                Color = new SKColor(255, 255, 255, 38),
                StrokeWidth = 1,
                IsAntialias = false
            };
            using var textPaint = new SKPaint
            {
                Color = new SKColor(0xC8, 0xD0, 0xDD),
                TextSize = 10,
                IsAntialias = true,
                Typeface = MonoTypeface
            };

            // Разделитель шкалы и поля водопада
            canvas.DrawLine(dataLeft - 1, 0, dataLeft - 1, h, linePaint);

            double span = Math.Max(0.1, _historySeconds);

            // Шаг подписей считается от фактической высоты водопада:
            // на высоком окне подписей больше, на низком — меньше.
            double secPerPx = span / Math.Max(1, h);
            double rawStep = secPerPx * 48.0;
            double[] steps = { 0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 20, 30, 60, 120 };
            double step = steps[steps.Length - 1];
            foreach (double s in steps)
            {
                if (s >= rawStep) { step = s; break; }
            }

            bool fractional = step < 1.0;

            for (double t = 0; t <= span + 1e-6; t += step)
            {
                double frac = t / span; // 0 — верхняя кромка, растёт вниз
                float y = (float)(frac * h);
                y = Math.Clamp(y, 0f, h - 1f);

                canvas.DrawLine(dataLeft - 5f, y, dataLeft - 1f, y, linePaint);

                string label = fractional
                    ? t.ToString("0.0", CultureInfo.InvariantCulture) + "s"
                    : ((int)Math.Round(t)).ToString(CultureInfo.InvariantCulture) + "s";

                float tw = textPaint.MeasureText(label);
                float tx = Math.Max(1f, dataLeft - 8f - tw);
                float ty = Math.Clamp(y + 3.5f, 9f, h - 3f);
                canvas.DrawText(label, tx, ty, textPaint);
            }
        }

        private void DrawCursorInfo(SKCanvas canvas, int w, int h)
        {
            if (w <= 1 || h <= 1) return;

            float dataLeft = Math.Min(_dataLeft, w - 1f);
            float mx = Math.Clamp(_mouseX, dataLeft, w);
            float my = Math.Clamp(_mouseY, 0, h);

            double span = Math.Max(1.0, w - dataLeft);
            double freq = ((mx - dataLeft) / span - 0.5) * SampleRate;

            using (var cursorPaint = new SKPaint
            {
                Color = _cursorColor.WithAlpha(170),
                StrokeWidth = 1,
                IsAntialias = true,
                PathEffect = SKPathEffect.CreateDash(new[] { 4f, 3f }, 0)
            })
            {
                canvas.DrawLine(mx, 0, mx, h, cursorPaint);
            }

            string freqText = Math.Abs(freq) < 1000
                ? NumText.Format(freq, "F0", 0) + " Hz"
                : NumText.Format(freq / 1000.0, "+0.0;-0.0;0", 1) + " kHz";

            // На водопаде показываем частоту, время строки по шкале слева (с)
            // и локальное время строки (MM:SS).
            double rowAgeSec = TimeAtY(my, h);
            DateTime rowTime = DateTime.Now.AddSeconds(-rowAgeSec);
            string rowTimeText = rowTime.ToString("mm\\:ss", CultureInfo.InvariantCulture);
            string ageText = rowAgeSec.ToString("0.0", CultureInfo.InvariantCulture) + "s";
            string text = $"Freq: {freqText}  t={ageText} ({rowTimeText})";

            using var textPaint = new SKPaint
            {
                Color = new SKColor(0xDE, 0xE4, 0xEF),
                TextSize = GraphFonts.InfoSize,
                IsAntialias = true,
                Typeface = MonoTypeface
            };

            float tw = textPaint.MeasureText(text);
            float bx = Math.Clamp(mx + 12f, 4f, Math.Max(4f, w - tw - 4f));
            float by = Math.Clamp(my - 18f, 14f, h - 6f);

            using var bg = new SKPaint { Color = new SKColor(0, 0, 0, 140), IsAntialias = true };
            canvas.DrawRoundRect(new SKRect(bx - 2.5f, by - 12f, bx + tw + 2.5f, by + 2f), 2.5f, 2.5f, bg);
            canvas.DrawText(text, bx, by, textPaint);
        }

        // Палитра как в WinForms-версии: темно-синий → голубой → желтый → красный
        private static SKColor[] BuildPalette()
        {
            var pal = new SKColor[256];
            for (int i = 0; i < 256; i++)
            {
                byte r, g, b;
                if (i < 64)
                {
                    r = 0; g = 0; b = (byte)(i * 4);
                }
                else if (i < 128)
                {
                    r = 0; g = (byte)((i - 64) * 4); b = 255;
                }
                else if (i < 192)
                {
                    r = (byte)((i - 128) * 4); g = 255; b = (byte)(255 - (i - 128) * 4);
                }
                else
                {
                    r = 255; g = (byte)(255 - (i - 192) * 4); b = 0;
                }
                pal[i] = new SKColor(r, g, b);
            }
            return pal;
        }
    }
}
