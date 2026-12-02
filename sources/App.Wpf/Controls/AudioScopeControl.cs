/*
 *  AudioScopeControl.cs
 *  
 *  SDR_DEV_WPF
 *  Version: 2.0.0 beta
 *  Modified: 02-12-2026
 *  
 *  Autor: R9OFG.RU https://r9ofg.ru/
 *  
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
        private const int BufferSize = 16384;

        private readonly float[] _buf = new float[BufferSize];
        private readonly float[] _view = new float[BufferSize];
        private readonly object _sync = new();

        private int _writePos;
        private double _sampleRate = 48000;
        private double _timePerDivMs = 2.0;
        private double _sensitivity = 1.0;
        private bool _autoScale = true;

        private static readonly SKColor BgColor = new(0x08, 0x0A, 0x0E);
        private static readonly SKColor GridColor = new(0x1C, 0x22, 0x2E);
        private static readonly SKColor CenterColor = new(0x50, 0x58, 0x66);
        private static readonly SKColor WaveColor = new(0x00, 0xE5, 0xFF);
        private static readonly SKColor TextColor = new(0x9A, 0xA4, 0xB4);

        public AudioScopeControl()
        {
            PaintSurface += OnPaint;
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
                double v = Math.Clamp(value, 0.05, 50.0);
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

        private void OnPaint(object? sender, SKPaintSurfaceEventArgs e)
        {
            var canvas = e.Surface.Canvas;
            canvas.Clear(BgColor);

            int w = e.Info.Width;
            int h = e.Info.Height;
            if (w <= 1 || h <= 1) return;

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

            using var wavePaint = new SKPaint
            {
                Color = WaveColor,
                StrokeWidth = 1.2f,
                IsAntialias = true,
                Style = SKPaintStyle.Stroke
            };
            canvas.DrawPath(path, wavePaint);

            string time = _timePerDivMs < 1.0
                ? $"{_timePerDivMs * 1000.0:F0} µs/div"
                : $"{_timePerDivMs:F2} ms/div";
            canvas.DrawText(time, 6, h - 6, textPaint);
        }
    }
}
