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

        public bool ScrollDown { get; set; } = true;

        /// <summary>Частота дискретизации для оси частот и клика.</summary>
        public double SampleRate { get; set; } = 48000;

        public event Action<double>? FrequencyPicked;

        private bool _showPointInfo;
        private bool _hasMouse;
        private float _mouseX;
        private float _mouseY;
        private int _lastPixelWidth;
        private int _lastPixelHeight;

        // История и скорость: строки добавляются раз в HistorySeconds/_rows,
        // накопленные кадры усредняются.
        private double _historySeconds = 10.0;
        private double[] _acc = Array.Empty<double>();
        private int _accCount;
        private long _lastRowTicks;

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

        public WaterfallControl()
        {
            _bitmap = new SKBitmap(new SKImageInfo(Cols, _rows, SKColorType.Bgra8888, SKAlphaType.Opaque));
            _bitmapPtr = _bitmap.GetPixels();

            PaintSurface += OnPaint;
            MouseMove += OnMouseMove;
            MouseLeave += OnMouseLeave;
            MouseLeftButtonDown += OnMouseDown;

            // 30 кадров/с: между строками картинка едет плавно (доли пикселя)
            _animTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            _animTimer.Tick += (_, __) =>
            {
                if (!IsVisible || _lastRowTicks == 0) return;

                // Промежуточные кадры нужны только при медленной истории
                double interval = _historySeconds * 1000.0 / Math.Max(1, _rows);
                if (interval > 40.0) InvalidateVisual();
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

            double freq = (x / _lastPixelWidth - 0.5) * SampleRate;

            bool ctrl = (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) != 0;
            double step = ctrl ? 1000.0 : 100.0;

            freq = Math.Round(freq / step) * step;
            freq = Math.Clamp(freq, -SampleRate / 2.0, SampleRate / 2.0);

            FrequencyPicked?.Invoke(freq);
        }

        public void Clear()
        {
            lock (_sync)
            {
                Array.Clear(_pixels, 0, _pixels.Length);
                _accCount = 0;
                _lastRowTicks = 0;
                if (_acc.Length > 0) Array.Clear(_acc, 0, _acc.Length);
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
                // Копим кадры; строка добавляется раз в HistorySeconds/_rows
                if (_acc.Length < n) _acc = new double[n];
                for (int i = 0; i < n; i++) _acc[i] += db[i];
                _accCount++;

                long now = Environment.TickCount64;
                double intervalMs = _historySeconds * 1000.0 / Math.Max(1, _rows);

                if (_lastRowTicks == 0) _lastRowTicks = now - (long)intervalMs;
                if (now - _lastRowTicks < intervalMs) return;

                double inv = _accCount > 0 ? 1.0 / _accCount : 1.0;

                // Сдвиг истории
                if (ScrollDown)
                    Array.Copy(_pixels, RowBytes, _pixels, 0, (_rows - 1) * RowBytes);
                else
                    Array.Copy(_pixels, 0, _pixels, RowBytes, (_rows - 1) * RowBytes);

                int off = ScrollDown ? (_rows - 1) * RowBytes : 0;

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
                    int o = off + x * 4;
                    _pixels[o + 0] = c.Blue;
                    _pixels[o + 1] = c.Green;
                    _pixels[o + 2] = c.Red;
                    _pixels[o + 3] = 255;
                }

                _accCount = 0;
                Array.Clear(_acc, 0, n);
                _lastRowTicks = now;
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

                // Доля до следующей строки (0…1) → сдвиг в пикселях
                double interval = _historySeconds * 1000.0 / Math.Max(1, _rows);
                double frac = _lastRowTicks == 0 || interval <= 0
                    ? 0
                    : (Environment.TickCount64 - _lastRowTicks) / interval;
                dy = (float)Math.Clamp(frac, 0.0, 1.0);
            }

            // Рисуем со сдвигом на доли пикселя (билинейно, 1:1 по вертикали)
            var dest = new SKRect(0, -dy, e.Info.Width, wantRows - dy);
            using var paint = new SKPaint { IsAntialias = false, FilterQuality = SKFilterQuality.Low };
            canvas.DrawBitmap(_bitmap, dest, paint);

            _lastPixelWidth = e.Info.Width;
            _lastPixelHeight = e.Info.Height;

            if (_showPointInfo && _hasMouse)
                DrawCursorInfo(canvas, e.Info.Width, e.Info.Height);
        }

        private void DrawCursorInfo(SKCanvas canvas, int w, int h)
        {
            if (w <= 1 || h <= 1) return;

            float mx = Math.Clamp(_mouseX, 0, w);
            float my = Math.Clamp(_mouseY, 0, h);

            double freq = ((double)mx / w - 0.5) * SampleRate;

            using (var cursorPaint = new SKPaint
            {
                Color = new SKColor(0x35, 0xD0, 0xA5, 170),
                StrokeWidth = 1,
                IsAntialias = true,
                PathEffect = SKPathEffect.CreateDash(new[] { 4f, 3f }, 0)
            })
            {
                canvas.DrawLine(mx, 0, mx, h, cursorPaint);
            }

            string freqText = Math.Abs(freq) < 1000
                ? $"{freq,7:F0} Hz"
                : $"{freq / 1000.0,6:+0.0;-0.0;0} kHz";

            // На водопаде показываем только частоту (уровень тут — по цвету, неточно)
            string text = $"Freq: {freqText}";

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
