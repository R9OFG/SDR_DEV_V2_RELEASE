/*
 *  FrequencyDisplay.cs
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
using System.IO;
using System.Windows.Input;

namespace SdrWpf.Controls
{
    public enum FreqDisplayStyle { Thin, DsegClassic, DsegModern, Segment7 }

    /// <summary>
    /// Цифровой индикатор частоты.
    /// Колесо мыши над разрядом меняет этот разряд; над точкой перед герцами — ±500 Гц.
    /// Стили: Segment7, тонкий встроенный, DSEG7 Classic и DSEG7 Modern.
    /// </summary>
    public class FrequencyDisplay : SKElement
    {
        private const ulong MinHz = 1_000_000;
        private const ulong MaxHz = 29_999_999;

        private ulong _value = 14_101_000;
        private int _lastPixelWidth;
        private FreqDisplayStyle _style = FreqDisplayStyle.Segment7;

        public event Action<ulong>? ValueChanged;

        private struct Glyph
        {
            public float X;
            public float W;
            public int Place;
            public bool IsDot;
            public bool Blank;
            public int Digit;
        }

        private readonly List<Glyph> _glyphs = new();

        private SKColor _digitColor = new SKColor(0x35, 0xD0, 0xA5);
        private SKColor _backgroundColor = new SKColor(0x08, 0x0A, 0x0E);
        private SKColor _offColor = new SKColor(0x17, 0x1C, 0x26);
        private SKColor _dotColor = new SKColor(0x35, 0xD0, 0xA5);

        /// <summary>Цвет светящихся сегментов.</summary>
        public SKColor DigitColor
        {
            get => _digitColor;
            set
            {
                _digitColor = value;
                _dotColor = value;
                UpdateOffColor();
                InvalidateVisual();
            }
        }

        /// <summary>Цвет фона индикатора.</summary>
        public SKColor BackgroundColor
        {
            get => _backgroundColor;
            set
            {
                _backgroundColor = value;
                UpdateOffColor();
                InvalidateVisual();
            }
        }

        private void UpdateOffColor()
        {
            // погасшие сегменты — 14% цвета цифр на фоне
            const float t = 0.14f;
            _offColor = new SKColor(
                (byte)(_backgroundColor.Red + (_digitColor.Red - _backgroundColor.Red) * t),
                (byte)(_backgroundColor.Green + (_digitColor.Green - _backgroundColor.Green) * t),
                (byte)(_backgroundColor.Blue + (_digitColor.Blue - _backgroundColor.Blue) * t));
        }

        // Шрифты рядом с exe: DSEG7 (SIL OFL 1.1) и Segment7 (SIL OFL 1.1)
        private static SKTypeface? _dsegClassic;
        private static SKTypeface? _dsegModern;
        private static SKTypeface? _segment7;

        private static SKTypeface? LoadFont(string fileName)
        {
            try
            {
                string path = Path.Combine(AppContext.BaseDirectory, "Fonts", fileName);

                if (File.Exists(path))
                    return SKTypeface.FromFile(path);

                // В single-file сборке шрифты встроены в exe как EmbeddedResource.
                var asm = typeof(FrequencyDisplay).Assembly;
                string suffix = ".Fonts." + fileName;

                foreach (string name in asm.GetManifestResourceNames())
                {
                    if (!name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                        continue;

                    using Stream? stream = asm.GetManifestResourceStream(name);
                    if (stream != null)
                        return SKTypeface.FromStream(stream);
                }

                return null;
            }
            catch
            {
                return null;
            }
        }

        // Порядок сегментов: a, b, c, d, e, f, g
        private static readonly bool[][] Seg =
        {
            new[]{ true,  true,  true,  true,  true,  true,  false }, // 0
            new[]{ false, true,  true,  false, false, false, false }, // 1
            new[]{ true,  true,  false, true,  true,  false, true  }, // 2
            new[]{ true,  true,  true,  true,  false, false, true  }, // 3
            new[]{ false, true,  true,  false, false, true,  true  }, // 4
            new[]{ true,  false, true,  true,  false, true,  true  }, // 5
            new[]{ true,  false, true,  true,  true,  true,  true  }, // 6
            new[]{ true,  true,  true,  false, false, false, false }, // 7
            new[]{ true,  true,  true,  true,  true,  true,  true  }, // 8
            new[]{ true,  true,  true,  true,  false, true,  true  }, // 9
        };

        public FrequencyDisplay()
        {
            PaintSurface += OnPaint;
            MouseWheel += OnWheel;
        }

        public ulong Value
        {
            get => _value;
            set => SetValue(value, notify: true);
        }

        public FreqDisplayStyle DisplayStyle
        {
            get => _style;
            set
            {
                if (_style == value) return;
                _style = value;
                InvalidateVisual();
            }
        }

        /// <summary>Установить значение без генерации ValueChanged (например, из CAT).</summary>
        public void SetValueSilent(ulong hz) => SetValue(hz, notify: false);

        private void SetValue(ulong hz, bool notify)
        {
            if (hz < MinHz) hz = MinHz;
            if (hz > MaxHz) hz = MaxHz;
            if (hz == _value) return;

            _value = hz;
            InvalidateVisual();

            if (notify) ValueChanged?.Invoke(_value);
        }

        private void OnPaint(object? sender, SKPaintSurfaceEventArgs e)
        {
            var canvas = e.Surface.Canvas;
            canvas.Clear(SKColors.Transparent);

            int w = e.Info.Width;
            int h = e.Info.Height;
            if (w < 30 || h < 12) return;

            _lastPixelWidth = w;

            using (var bg = new SKPaint { Color = _backgroundColor, IsAntialias = true })
                canvas.DrawRoundRect(new SKRect(0, 0, w, h), 6, 6, bg);

            float pad = 3f;
            float digitH = h - 2 * pad;
            float digitW = digitH * 0.60f;
            float sepW = digitH * 0.34f;

            float total = 8 * digitW + 2 * sepW;
            float scale = Math.Min(1f, (w - 6) / total);

            digitH *= scale;
            digitW *= scale;
            sepW *= scale;
            total = 8 * digitW + 2 * sepW;

            float x = (w - total) / 2f;
            float y0 = (h - digitH) / 2f;

            // Шрифтовые стили: DSEG7 и Segment7 (файлы в папке Fonts)
            SKTypeface? face = _style switch
            {
                FreqDisplayStyle.DsegClassic => _dsegClassic ??= LoadFont("DSEG7Classic-Bold.ttf"),
                FreqDisplayStyle.DsegModern => _dsegModern ??= LoadFont("DSEG7Modern-Bold.ttf"),
                FreqDisplayStyle.Segment7 => _segment7 ??= LoadFont("Segment7.otf"),
                _ => null
            };

            // нет файла шрифта — рисуем встроенный тонкий 7-сегментный
            bool fontStyle = face != null;

            using var glyphOn = fontStyle ? new SKPaint { Color = _digitColor, IsAntialias = true } : null;
            using var glyphOff = fontStyle && _style != FreqDisplayStyle.Segment7
                ? new SKPaint { Color = _offColor, IsAntialias = true }
                : null;

            _glyphs.Clear();

            for (int place = 7; place >= 0; place--)
            {
                ulong p10 = Pow10(place);
                int digit = (int)((_value / p10) % 10);
                bool blank = _value < p10;

                _glyphs.Add(new Glyph
                {
                    X = x,
                    W = digitW,
                    Place = place,
                    IsDot = false,
                    Blank = blank,
                    Digit = digit
                });

                var r = new SKRect(x, y0, x + digitW, y0 + digitH);

                if (fontStyle)
                {
                    // у DSEG7 есть глиф "!" — все сегменты погашены; Segment7 такого не имеет
                    if (glyphOff != null) DrawFontGlyph(canvas, r, "!", face!, glyphOff);

                    if (!blank) DrawFontGlyph(canvas, r, digit.ToString(), face!, glyphOn!);
                }
                else if (!blank)
                {
                    DrawDigit(canvas, r, digit, thin: true);
                }

                x += digitW;

                if (place == 6)
                {
                    x += sepW;
                }
                else if (place == 3)
                {
                    _glyphs.Add(new Glyph { X = x, W = sepW, IsDot = true });

                    float t = Math.Max(2f, digitH * 0.10f);
                    using var dp = new SKPaint { Color = _dotColor, IsAntialias = true };
                    canvas.DrawCircle(x + sepW / 2f, y0 + digitH - t * 0.6f, t * 0.5f, dp);

                    x += sepW;
                }
            }
        }

        private static void DrawFontGlyph(SKCanvas canvas, SKRect cell, string text, SKTypeface face, SKPaint paint)
        {
            using var pathPaint = new SKPaint { Typeface = face, TextSize = 100f, IsAntialias = true };
            using var path = pathPaint.GetTextPath(text, 0, 0);
            var b = path.Bounds;
            if (b.Width <= 0 || b.Height <= 0) return;

            float scale = cell.Height * 0.98f / b.Height;
            float maxScale = cell.Width / b.Width;
            if (scale > maxScale) scale = maxScale;

            canvas.Save();
            canvas.Translate(cell.MidX, cell.MidY);
            canvas.Scale(scale);
            canvas.Translate(-b.MidX, -b.MidY);
            canvas.DrawPath(path, paint);
            canvas.Restore();
        }

        private void DrawDigit(SKCanvas canvas, SKRect r, int digit, bool thin)
        {
            float t = Math.Max(2f, r.Height * (thin ? 0.10f : 0.14f));
            bool[] seg = Seg[digit];

            void Horizontal(int idx, float y)
            {
                var rect = new SKRect(r.Left + t * 0.9f, y, r.Right - t * 0.9f, y + t);
                DrawSeg(canvas, rect, seg[idx], thin, t);
            }

            void Vertical(int idx, float x, float y0, float y1)
            {
                var rect = new SKRect(x, y0, x + t, y1);
                DrawSeg(canvas, rect, seg[idx], thin, t);
            }

            float mid = r.Top + (r.Height - t) / 2f;

            Horizontal(0, r.Top);
            Horizontal(6, mid);
            Horizontal(3, r.Bottom - t);

            Vertical(5, r.Left, r.Top + t * 0.8f, mid);
            Vertical(1, r.Right - t, r.Top + t * 0.8f, mid);
            Vertical(4, r.Left, mid + t, r.Bottom - t * 0.8f);
            Vertical(2, r.Right - t, mid + t, r.Bottom - t * 0.8f);
        }

        private void DrawSeg(SKCanvas canvas, SKRect rect, bool on, bool thin, float t)
        {
            if (!on && thin) return;

            using var p = new SKPaint
            {
                Color = on ? _digitColor : _offColor,
                IsAntialias = true
            };
            canvas.DrawRoundRect(rect, t * 0.35f, t * 0.35f, p);
        }

        private void OnWheel(object sender, MouseWheelEventArgs e)
        {
            if (_lastPixelWidth <= 0 || ActualWidth <= 0) return;

            double scale = _lastPixelWidth / ActualWidth;
            float x = (float)(e.GetPosition(this).X * scale);

            Glyph? hit = null;
            foreach (var g in _glyphs)
            {
                if (x >= g.X && x <= g.X + g.W) { hit = g; break; }
            }

            if (hit == null) return;

            Glyph gl = hit.Value;
            int dir = e.Delta > 0 ? 1 : -1;
            long step = gl.IsDot ? 500L : (long)Pow10(gl.Place);

            long v = (long)_value + step * dir;
            if (v < (long)MinHz) v = (long)MinHz;
            if (v > (long)MaxHz) v = (long)MaxHz;

            if ((ulong)v != _value)
            {
                _value = (ulong)v;
                InvalidateVisual();
                ValueChanged?.Invoke(_value);
            }

            e.Handled = true;
        }

        private static ulong Pow10(int n)
        {
            ulong v = 1;
            for (int i = 0; i < n; i++) v *= 10;
            return v;
        }
    }
}
