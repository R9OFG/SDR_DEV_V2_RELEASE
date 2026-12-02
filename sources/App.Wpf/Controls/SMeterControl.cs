/*
 *  SMeterControl.cs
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
    /// Аналоговый S-метр в стиле трансивера:
    /// сегментная шкала S1…S9 (зелёная) и +20/+40/+60 дБ (красная),
    /// стрелка текущего уровня и маркер пика.
    /// </summary>
    public class SMeterControl : SKElement
    {
        private float _levelDb = -121f;
        private float _peakDb = -121f;

        // S9 = -73 дБ, 6 дБ на балл, S9+60 = -13 дБ
        private const float MinDb = -121f; // S1
        private const float MaxDb = -13f;  // S9+60
        private const float S9Db = -73f;
        private const float RangeDb = MaxDb - MinDb;

        private const float SweepDeg = 70f;    // угол дуги
        private const float StartDeg = 235f;   // левый край, верхняя дуга 235…305
        private const int Segments = 54;

        private static readonly SKColor BgColor = new(0x08, 0x0A, 0x0E);
        private static readonly SKColor TextColor = new(0xC8, 0xD0, 0xDD);
        private static readonly SKColor DimColor = new(0x3A, 0x44, 0x52);

        private static readonly SKColor GreenColor = new(0x5C, 0xEA, 0x46);
        private static readonly SKColor GreenDim = new(0x0C, 0x1A, 0x0E);
        private static readonly SKColor RedColor = new(0xFF, 0x3B, 0x30);
        private static readonly SKColor RedDim = new(0x22, 0x0C, 0x0A);
        private static readonly SKColor AmberColor = new(0xFF, 0xC1, 0x3A);
        private static readonly SKColor NeedleColor = new(0xFF, 0x6B, 0x5A);

        public float LevelDb
        {
            get => _levelDb;
            set
            {
                float v = Math.Clamp(value, MinDb, MaxDb);
                if (Math.Abs(_levelDb - v) < 0.05f) return;
                _levelDb = v;
                InvalidateVisual();
            }
        }

        public float PeakDb
        {
            get => _peakDb;
            set
            {
                float v = Math.Clamp(value, MinDb, MaxDb);
                if (Math.Abs(_peakDb - v) < 0.05f) return;
                _peakDb = v;
                InvalidateVisual();
            }
        }

        public SMeterControl()
        {
            PaintSurface += OnPaint;
        }

        private static float DbToT(float db) => Math.Clamp((db - MinDb) / RangeDb, 0f, 1f);

        private static float AngleAt(float t) => (StartDeg + t * SweepDeg) * (float)Math.PI / 180f;

        private static SKPoint PointAt(float cx, float cy, float r, float t)
        {
            float a = AngleAt(t);
            return new SKPoint(cx + (float)Math.Cos(a) * r,
                               cy + (float)Math.Sin(a) * r);
        }

        private void OnPaint(object? sender, SKPaintSurfaceEventArgs e)
        {
            var canvas = e.Surface.Canvas;
            int w = e.Info.Width, h = e.Info.Height;

            canvas.Clear(BgColor);
            if (w < 80 || h < 50) return;

            float leftMargin = 32f;
            float rightMargin = 40f;
            float chord = w - leftMargin - rightMargin;
            if (chord < 60) return;

            float halfSweep = SweepDeg * 0.5f * (float)Math.PI / 180f;
            float r = chord / (2f * (float)Math.Sin(halfSweep));

            float cx = leftMargin + chord * 0.5f;
            float topY = h * 0.17f;
            float cy = topY + r;

            float arcThickness = Math.Max(7f, h * 0.085f);
            float barR = r;
            float textSize = Math.Clamp(h * 0.115f, 9f, 13f);

            var arcRect = new SKRect(cx - barR, cy - barR, cx + barR, cy + barR);

            using var tickPaint = new SKPaint
            {
                Color = DimColor,
                StrokeWidth = 1.1f,
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeCap = SKStrokeCap.Round
            };

            using var textPaint = new SKPaint
            {
                TextSize = textSize,
                IsAntialias = true,
                Typeface = SKTypeface.FromFamilyName("Consolas") ?? SKTypeface.Default,
                TextAlign = SKTextAlign.Center
            };

            // ---- Сегментная шкала ----
            float tS9 = DbToT(S9Db);
            float tLevel = DbToT(_levelDb);
            float segAngle = SweepDeg / Segments;
            float segSweep = segAngle * 0.66f;

            using var segPaint = new SKPaint
            {
                StrokeWidth = arcThickness,
                Style = SKPaintStyle.Stroke,
                StrokeCap = SKStrokeCap.Butt,
                IsAntialias = true
            };

            for (int i = 0; i < Segments; i++)
            {
                float t = (i + 0.5f) / Segments;
                float a = StartDeg + (t * SweepDeg) - segSweep * 0.5f;

                bool over = t >= tS9;
                bool lit = t <= tLevel;

                segPaint.Color = lit
                    ? (over ? RedColor : GreenColor)
                    : (over ? RedDim : GreenDim);

                canvas.DrawArc(arcRect, a, segSweep, false, segPaint);
            }

            // ---- Риски и подписи ----
            float labelR = r - arcThickness * 1.9f;

            DrawLabel(canvas, cx, cy, labelR, r, 0f, "1", GreenColor, tickPaint, textPaint);
            DrawLabel(canvas, cx, cy, labelR, r, (6f * 2f) / RangeDb, "3", GreenColor, tickPaint, textPaint);
            DrawLabel(canvas, cx, cy, labelR, r, (6f * 4f) / RangeDb, "5", GreenColor, tickPaint, textPaint);
            DrawLabel(canvas, cx, cy, labelR, r, (6f * 6f) / RangeDb, "7", GreenColor, tickPaint, textPaint);
            DrawLabel(canvas, cx, cy, labelR, r, tS9, "9", GreenColor, tickPaint, textPaint);
            DrawLabel(canvas, cx, cy, labelR, r, (6f * 8f + 20f) / RangeDb, "+20", RedColor, tickPaint, textPaint);
            DrawLabel(canvas, cx, cy, labelR, r, (6f * 8f + 40f) / RangeDb, "+40", RedColor, tickPaint, textPaint);
            DrawLabel(canvas, cx, cy, labelR, r, 1f, "+60", RedColor, tickPaint, textPaint);

            // "S" слева от начала шкалы
            var leftEnd = PointAt(cx, cy, labelR, 0f);
            textPaint.Color = GreenColor;
            textPaint.TextAlign = SKTextAlign.Center;
            canvas.DrawText("S", leftEnd.X - 17f, leftEnd.Y + textSize * 0.35f, textPaint);

            // "dB" справа от +60
            var rightEnd = PointAt(cx, cy, labelR, 1f);
            textPaint.Color = RedColor;
            textPaint.TextAlign = SKTextAlign.Left;
            canvas.DrawText("dB", rightEnd.X + 11f, rightEnd.Y + textSize * 0.35f, textPaint);
            textPaint.TextAlign = SKTextAlign.Center;

            // ---- Маркер пика ----
            if (_peakDb > MinDb + 0.5f)
            {
                float tp = DbToT(_peakDb);
                var p1 = PointAt(cx, cy, r + arcThickness * 1.15f, tp);
                var p2 = PointAt(cx, cy, r - arcThickness * 0.95f, tp);

                using var peakPaint = new SKPaint
                {
                    Color = AmberColor,
                    StrokeWidth = 2.2f,
                    IsAntialias = true,
                    StrokeCap = SKStrokeCap.Round
                };
                canvas.DrawLine(p1, p2, peakPaint);
            }

            // ---- Стрелка ----
            {
                var p1 = PointAt(cx, cy, r + arcThickness * 1.15f, tLevel);
                var p2 = PointAt(cx, cy, r - arcThickness * 0.95f, tLevel);

                using var needle = new SKPaint
                {
                    Color = NeedleColor,
                    StrokeWidth = 2.2f,
                    IsAntialias = true,
                    StrokeCap = SKStrokeCap.Round
                };
                canvas.DrawLine(p1, p2, needle);
            }
        }

        private static void DrawLabel(SKCanvas canvas, float cx, float cy, float labelR, float barR,
                                      float t, string label, SKColor color,
                                      SKPaint tickPaint, SKPaint textPaint)
        {
            t = Math.Clamp(t, 0f, 1f);

            var p1 = PointAt(cx, cy, barR - 6f, t);
            var p2 = PointAt(cx, cy, barR - 12f, t);

            tickPaint.Color = color.WithAlpha(0x99);
            canvas.DrawLine(p1, p2, tickPaint);

            var p = PointAt(cx, cy, labelR, t);
            textPaint.Color = color;
            canvas.DrawText(label, p.X, p.Y + textPaint.TextSize * 0.35f, textPaint);
        }
    }
}
