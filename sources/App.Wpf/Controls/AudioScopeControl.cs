/*
 * AudioScopeControl.cs
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 14-12-2026
 *
 * Аудио-осциллограф демодулированного сигнала.
 */

using SkiaSharp;
using SkiaSharp.Views.Desktop;
using SkiaSharp.Views.WPF;

namespace SdrWpf.Controls
{
    /// <summary>
    /// Одноканальный осциллограф демодулированного аудио: свободный ход,
    /// без триггера, с авто-масштабом или ручным усилением.
    /// </summary>
    public class AudioScopeControl : SKElement
    {
        private const int BufferSize = 2_097_152; // до ~10 с при 192 кГц / ~21 с при 96 кГц

        private readonly float[] _buf = new float[BufferSize];
        private readonly float[] _view = new float[BufferSize];
        private readonly object _sync = new();

        private int _writePos;
        private double _sampleRate = 48000;
        private double _timePerDivMs = 2.0;
        private double _sensitivity = 1.0;
        private bool _autoScale = true;

        private SKColor _bgColor = new SKColor(0x08, 0x0A, 0x0E);
        private static readonly SKColor GridColor = new(0x1C, 0x22, 0x2E);
        private static readonly SKColor CenterColor = new(0x50, 0x58, 0x66);
        private static readonly SKColor DefaultWaveColor = new(0x00, 0xE5, 0xFF);
        private static readonly SKColor TextColor = new(0x9A, 0xA4, 0xB4);

        private SKColor _waveColor = DefaultWaveColor;
        private bool _showPointInfo;
        private bool _hasMouse;
        private float _mouseX;
        private float _mouseY;
        private int _lastPixelWidth;
        private int _lastPixelHeight;

        public AudioScopeControl()
        {
            PaintSurface += OnPaint;
            MouseMove += OnMouseMove;
            MouseLeave += OnMouseLeave;
        }

        /// <summary>Цвет луча осциллограммы.</summary>
        public SKColor WaveColor
        {
            get => _waveColor;
            set
            {
                if (_waveColor == value) return;
                _waveColor = value;
                InvalidateVisual();
            }
        }

        public void SetStyle(SKColor color) => WaveColor = color;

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

        public bool ShowPointInfo
        {
            get => _showPointInfo;            set
            {
                if (_showPointInfo == value) return;
                _showPointInfo = value;
                InvalidateVisual();
            }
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

        public double SampleRate
        {
            get => _sampleRate;
            set
            {
                double v = value > 0 ? value : 48000;
                if (Math.Abs(_sampleRate - v) < 0.1) return;
                _sampleRate = v;
                InvalidateVisual();
            }
        }

        /// <summary>Время одного деления, мс (всего 10 делений).</summary>
        public double TimePerDivMs
        {
            get => _timePerDivMs;
            set
            {
                double v = Math.Clamp(value, 0.05, 1000.0);
                if (Math.Abs(_timePerDivMs - v) < 0.0001) return;
                _timePerDivMs = v;
                InvalidateVisual();
            }
        }

        /// <summary>Ручное усиление (только при AutoScale = false).</summary>
        public double Sensitivity
        {
            get => _sensitivity;
            set
            {
                double v = Math.Clamp(value, 0.01, 1000.0);
                if (Math.Abs(_sensitivity - v) < 0.0001) return;
                _sensitivity = v;
                if (!_autoScale) InvalidateVisual();
            }
        }

        public bool AutoScale
        {
            get => _autoScale;
            set
            {
                if (_autoScale == value) return;
                _autoScale = value;
                InvalidateVisual();
            }
        }

        public void Append(float[] samples, int count)
        {
            if (count <= 0) return;

            lock (_sync)
            {
                int start = count > BufferSize ? count - BufferSize : 0;
                for (int i = start; i < count; i++)
                {
                    _buf[_writePos] = samples[i];
                    _writePos = (_writePos + 1) % BufferSize;
                }
            }
        }

        public void Clear()
        {
            lock (_sync)
            {
                Array.Clear(_buf, 0, _buf.Length);
                _writePos = 0;
            }
            InvalidateVisual();
        }

        private void ColumnRange(int px, int w, int visible, float mean, float gain,
                                 float half, float h, out float yTop, out float yBot)
        {
            int i0 = (int)((long)px * visible / w);
            int i1 = (int)((long)(px + 1) * visible / w);
            if (i1 <= i0) i1 = i0 + 1;
            if (i1 > visible) i1 = visible;

            float mn = float.MaxValue, mx = float.MinValue;
            for (int i = i0; i < i1; i++)
            {
                float v = _view[i] - mean;
                if (v < mn) mn = v;
                if (v > mx) mx = v;
            }
            if (mx < mn) mx = mn = 0f;

            yTop = half - mx * gain * half;
            yBot = half - mn * gain * half;
            if (yTop < 0) yTop = 0; else if (yTop > h - 1) yTop = h - 1;
            if (yBot < 0) yBot = 0; else if (yBot > h - 1) yBot = h - 1;
            if (yBot - yTop < 1f) yBot = Math.Min(h, yTop + 1f);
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

            int visible = (int)Math.Clamp(Math.Round(_sampleRate * _timePerDivMs * 10.0 / 1000.0),
                                          32, BufferSize);

            int start;
            lock (_sync)
            {
                start = _writePos - visible;
                if (start < 0) start += BufferSize;

                for (int i = 0; i < visible; i++)
                {
                    _view[i] = _buf[(start + i) % BufferSize];
                }
            }

            float mean = 0.0f;
            for (int i = 0; i < visible; i++)
                mean += _view[i];
            mean /= visible;

            float peak = 0.000001f;
            for (int i = 0; i < visible; i++)
            {
                float a = MathF.Abs(_view[i] - mean);
                if (a > peak) peak = a;
            }

            float gain = _autoScale
                ? 0.42f / Math.Max(peak, 0.000001f)
                : (float)_sensitivity;

            using var gridPaint = new SKPaint
            {
                Color = GridColor,
                StrokeWidth = 1,
                IsAntialias = false
            };
            using var centerPaint = new SKPaint
            {
                Color = CenterColor,
                StrokeWidth = 1,
                IsAntialias = false
            };
            using var textPaint = new SKPaint
            {
                Color = TextColor,
                TextSize = 10,
                IsAntialias = true
            };

            for (int i = 0; i <= 10; i++)
            {
                float x = w * i / 10f;
                canvas.DrawLine(x, 0, x, h, gridPaint);
            }
            for (int i = 0; i <= 8; i++)
            {
                float y = h * i / 8f;
                canvas.DrawLine(0, y, w, y, gridPaint);
            }
            canvas.DrawLine(0, h / 2f, w, h / 2f, centerPaint);

            using var wavePaint = new SKPaint
            {
                Color = _waveColor,
                StrokeWidth = 1.2f,
                IsAntialias = true,
                Style = SKPaintStyle.Stroke
            };

            if (visible <= Math.Max(w * 64, 120_000))
            {
                // Обычная развёртка: точная кривая по всем отсчётам
                using var path = new SKPath();
                for (int i = 0; i < visible; i++)
                {
                    float x = w * i / (visible - 1f);
                    float y = h / 2f - (_view[i] - mean) * gain * (h / 2f);
                    if (y < 0) y = 0;
                    else if (y > h - 1) y = h - 1;

                    if (i == 0) path.MoveTo(x, y);
                    else path.LineTo(x, y);
                }
                canvas.DrawPath(path, wavePaint);
            }
            else
            {
                // Очень длинная развёртка: непрерывная огибающая min…max
                // по пиксельным колонкам (без разрывов и «пунктира»).
                float half = h / 2f;
                using var envPath = new SKPath();
                bool started = false;

                for (int px = 0; px < w; px++)
                {
                    ColumnRange(px, w, visible, mean, gain, half, h, out float yTop, out _);
                    float x = px + 0.5f;
                    if (!started) { envPath.MoveTo(x, yTop); started = true; }
                    else envPath.LineTo(x, yTop);
                }
                for (int px = w - 1; px >= 0; px--)
                {
                    ColumnRange(px, w, visible, mean, gain, half, h, out _, out float yBot);
                    envPath.LineTo(px + 0.5f, yBot);
                }
                if (started) envPath.Close();

                using var densePaint = new SKPaint
                {
                    Color = _waveColor,
                    IsAntialias = true,
                    Style = SKPaintStyle.Fill
                };
                if (started) canvas.DrawPath(envPath, densePaint);
            }

            string time = _timePerDivMs < 1.0
                ? $"{_timePerDivMs * 1000.0:F0} µs/div"
                : _timePerDivMs < 1000.0
                    ? $"{_timePerDivMs:F2} ms/div"
                    : $"{_timePerDivMs / 1000.0:F2} s/div";
            canvas.DrawText(time, 6, h - 6, textPaint);

            // ---- Инфо под курсором (Mouse Point Info) ----
            if (_showPointInfo && _hasMouse)
            {
                float mx = Math.Clamp(_mouseX, 0, w);

                int idx = (int)Math.Round((double)mx / w * (visible - 1));
                idx = Math.Clamp(idx, 0, visible - 1);

                float amp = _view[idx];
                double tMs = (double)idx / _sampleRate * 1000.0;

                float my = Math.Clamp(_mouseY, 0, h);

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

                // Фиксированная ширина полей — метка не дергается при смене значений
                // Основное — координаты курсора (время + амплитуда по Y),
                // в скобках — значение сигнала в этой точке времени.
                float aCursor = mean + (h / 2f - my) / Math.Max(0.000001f, gain * (h / 2f));

                string text = "t = " + tMs.ToString("F2", System.Globalization.CultureInfo.InvariantCulture).PadLeft(8)
                            + " ms   A = " + (aCursor * 100f).ToString("F1", System.Globalization.CultureInfo.InvariantCulture).PadLeft(7)
                            + " %   (Sig. " + (amp * 100f).ToString("F1", System.Globalization.CultureInfo.InvariantCulture).PadLeft(7) + " %)";

                using var pointPaint = new SKPaint
                {
                    Color = new SKColor(0xDE, 0xE4, 0xEF),
                    TextSize = GraphFonts.InfoSize,
                    IsAntialias = true,
                    Typeface = SKTypeface.FromFamilyName("Consolas") ?? SKTypeface.Default
                };

                float tw = pointPaint.MeasureText(text);
                float bx = Math.Clamp(mx + 12f, 4f, Math.Max(4f, w - tw - 4f));
                float by = Math.Clamp(my - 18f, 14f, h - 6f);

                using var bg = new SKPaint { Color = new SKColor(0, 0, 0, 140), IsAntialias = true };
                canvas.DrawRoundRect(new SKRect(bx - 2.5f, by - 12f, bx + tw + 2.5f, by + 2f), 2.5f, 2.5f, bg);
                canvas.DrawText(text, bx, by, pointPaint);
            }
        }
    }
}
