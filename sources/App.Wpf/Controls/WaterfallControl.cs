/*
 *  WaterfallControl.cs
 *  
 *  SDR_DEV_WPF
 *  Version: 2.0.0 beta
 *  Modified: 02-12-2026
 *  
 *  Autor: R9OFG.RU https://r9ofg.ru/
 *  
 */

using System.Runtime.InteropServices;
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
        private const int Rows = 320;
        private const int RowBytes = Cols * 4;

        private readonly byte[] _pixels = new byte[Cols * Rows * 4];
        private readonly SKColor[] _palette = BuildPalette();
        private readonly object _sync = new();

        private readonly SKBitmap _bitmap;
        private readonly IntPtr _bitmapPtr;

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
        private float _lastMinDb;
        private float _lastMaxDb = 1f;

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
            _bitmap = new SKBitmap(new SKImageInfo(Cols, Rows, SKColorType.Bgra8888, SKAlphaType.Opaque));
            _bitmapPtr = _bitmap.GetPixels();

            PaintSurface += OnPaint;
            MouseMove += OnMouseMove;
            MouseLeave += OnMouseLeave;
            MouseLeftButtonDown += OnMouseDown;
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
            lock (_sync) Array.Clear(_pixels, 0, _pixels.Length);
            InvalidateVisual();
        }

        /// <summary>Добавить строку спектра (dB) в водопад.</summary>
        public void AddSpectrum(float[] db, float minDb, float maxDb)
        {
            if (db == null || db.Length < 8) return;

            float span = maxDb - minDb;
            if (span <= 0.01f) span = 1f;

            _lastMinDb = minDb;
            _lastMaxDb = maxDb;

            int n = db.Length;

            lock (_sync)
            {
                // Сдвиг истории
                if (ScrollDown)
                    Array.Copy(_pixels, RowBytes, _pixels, 0, (Rows - 1) * RowBytes);
                else
                    Array.Copy(_pixels, 0, _pixels, RowBytes, (Rows - 1) * RowBytes);

                int off = ScrollDown ? (Rows - 1) * RowBytes : 0;

                for (int x = 0; x < Cols; x++)
                {
                    int i0 = (int)((long)x * n / Cols);
                    int i1 = (int)((long)(x + 1) * n / Cols);
                    if (i1 <= i0) i1 = i0 + 1;
                    if (i1 > n) i1 = n;

                    float max = float.MinValue;
                    for (int i = i0; i < i1; i++)
                        if (db[i] > max) max = db[i];

                    float t = (max - minDb) / span;
                    if (t < 0f) t = 0f;
                    if (t > 1f) t = 1f;

                    SKColor c = _palette[(int)(t * 255f)];
                    int o = off + x * 4;
                    _pixels[o + 0] = c.Blue;
                    _pixels[o + 1] = c.Green;
                    _pixels[o + 2] = c.Red;
                    _pixels[o + 3] = 255;
                }
            }

            InvalidateVisual();
        }

        private void OnPaint(object? sender, SKPaintSurfaceEventArgs e)
        {
            var canvas = e.Surface.Canvas;
            canvas.Clear(BgColor);

            lock (_sync)
            {
                Marshal.Copy(_pixels, 0, _bitmapPtr, _pixels.Length);
            }

            var dest = new SKRect(0, 0, e.Info.Width, e.Info.Height);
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

            int col = Math.Clamp((int)(mx / w * Cols), 0, Cols - 1);
            int row = Math.Clamp((int)(my / h * Rows), 0, Rows - 1);

            byte r, g, b;
            float minDb, maxDb;

            lock (_sync)
            {
                int o = row * RowBytes + col * 4;
                b = _pixels[o + 0];
                g = _pixels[o + 1];
                r = _pixels[o + 2];
                minDb = _lastMinDb;
                maxDb = _lastMaxDb;
            }

            // ближайший цвет палитры → уровень
            int best = 0;
            int bestDist = int.MaxValue;

            for (int i = 0; i < 256; i++)
            {
                SKColor c = _palette[i];
                int dr = c.Red - r;
                int dg = c.Green - g;
                int db = c.Blue - b;
                int dist = dr * dr + dg * dg + db * db;

                if (dist < bestDist)
                {
                    bestDist = dist;
                    best = i;
                }
            }

            float level = minDb + best / 255f * (maxDb - minDb);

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
                ? $"{freq:F0} Hz"
                : $"{freq / 1000.0:+0.0;-0.0;0} kHz";

            string text = $"Freq: {freqText}   Level: {level:F1} dB";

            using var textPaint = new SKPaint
            {
                Color = new SKColor(0xDE, 0xE4, 0xEF),
                TextSize = 10,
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

        // Палитра как в WinForms-версии: тёмно-синий → голубой → жёлтый → красный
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
