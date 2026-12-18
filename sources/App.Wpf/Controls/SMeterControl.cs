/*
 * SMeterControl.cs
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 14-12-2026
 *
 * S-метр: шкала, зоны, риски уровня и пика.
 */

using SkiaSharp;
using SkiaSharp.Views.Desktop;
using SkiaSharp.Views.WPF;

namespace SdrWpf.Controls
{
    /// <summary>
    /// Аналоговый S-метр в стиле трансивера:
    /// сегментная шкала S1…S9 и +10/+20/+30/+40/+60 дБ,
    /// стрелка текущего уровня и маркер пика.
    /// Цвета зон/фона/пика настраиваются из меню ПКМ.
    /// </summary>
    public class SMeterControl : SKElement
    {
        private float _levelDb = -121f;
        private float _peakDb = -121f;

        // Шкала: S0 = -127 дБ, S9 = -73 дБ, 6 дБ на балл, S9+60 = -13 дБ
        private const float MinDb = -127f; // S0
        private const float MaxDb = -13f;  // S9+60
        private const float S9Db = -73f;
        private const float RangeDb = MaxDb - MinDb;

        private const float SweepDeg = 70f;    // угол дуги
        private const float StartDeg = 235f;   // левый край, верхняя дуга 235…305
        private const int Segments = 54;

        // ---- Настраиваемые цвета ----
        private SKColor _bgColor = new(0x08, 0x0A, 0x0E);
        private SKColor _low5Color = new(0x5C, 0xEA, 0x46); // S1…S5
        private SKColor _lowColor = new(0x5C, 0xEA, 0x46);  // S5…S9
        private SKColor _hi1Color = new(0xFF, 0x3B, 0x30);  // от S9
        private SKColor _hi2Color = new(0xFF, 0x3B, 0x30);  // от S9+10
        private SKColor _hi3Color = new(0xFF, 0x3B, 0x30);  // от S9+20
        private SKColor _hi4Color = new(0xFF, 0x3B, 0x30);  // от S9+30
        private SKColor _dimColor = new(0x18, 0x1E, 0x26);  // незажжённые сегменты
        private SKColor _peakColor = new(0xFF, 0xC1, 0x3A); // риска пика
        private bool _peakArrow;
        private SKColor _needleColor = new(0xFF, 0x6B, 0x5A); // стрелка
        private SKColor _arrowColor = new(0xFF, 0x6B, 0x5A);  // стрелка дугового S-метра
        private SKColor _digitsColor = new(0xC8, 0xD0, 0xDD); // цвет цифр шкалы

        // Сглаживание стрелки текущего уровня (0…1, доля шага за обновление)
        private float _levelSmoothing = 0.25f;

        // Цифры шкалы снаружи (над шкалой) или внутри
        private bool _labelsAbove;

        // Горизонтальная шкала (полоса) вместо дуги
        private bool _horizontal;

        public SKColor BackgroundColor
        {
            get => _bgColor;
            set { if (_bgColor != value) { _bgColor = value; InvalidateVisual(); } }
        }

        public SKColor Low5Color
        {
            get => _low5Color;
            set { if (_low5Color != value) { _low5Color = value; InvalidateVisual(); } }
        }

        public SKColor LowColor
        {
            get => _lowColor;
            set { if (_lowColor != value) { _lowColor = value; InvalidateVisual(); } }
        }

        public SKColor High1Color
        {
            get => _hi1Color;
            set { if (_hi1Color != value) { _hi1Color = value; InvalidateVisual(); } }
        }

        public SKColor High2Color
        {
            get => _hi2Color;
            set { if (_hi2Color != value) { _hi2Color = value; InvalidateVisual(); } }
        }

        public SKColor High3Color
        {
            get => _hi3Color;
            set { if (_hi3Color != value) { _hi3Color = value; InvalidateVisual(); } }
        }

        public SKColor High4Color
        {
            get => _hi4Color;
            set { if (_hi4Color != value) { _hi4Color = value; InvalidateVisual(); } }
        }

        public SKColor DimColor
        {
            get => _dimColor;
            set { if (_dimColor != value) { _dimColor = value; InvalidateVisual(); } }
        }

        /// <summary>Сглаживание стрелки: 1 — без сглаживания, меньше — плавнее.</summary>
        public float LevelSmoothing
        {
            get => _levelSmoothing;
            set => _levelSmoothing = Math.Clamp(value, 0.02f, 1f);
        }

        /// <summary>Цифры шкалы над шкалой (снаружи дуги).</summary>
        public bool LabelsAbove
        {
            get => _labelsAbove;
            set { if (_labelsAbove != value) { _labelsAbove = value; InvalidateVisual(); } }
        }

        /// <summary>Горизонтальная шкала (полоса).</summary>
        public bool Horizontal
        {
            get => _horizontal;
            set { if (_horizontal != value) { _horizontal = value; InvalidateVisual(); } }
        }

        public SKColor PeakColor
        {
            get => _peakColor;
            set { if (_peakColor != value) { _peakColor = value; InvalidateVisual(); } }
        }

        /// <summary>Пик рисовать стрелкой (как текущий уровень), а не риской.</summary>
        public bool PeakArrow
        {
            get => _peakArrow;
            set { if (_peakArrow != value) { _peakArrow = value; InvalidateVisual(); } }
        }

        public SKColor NeedleColor
        {
            get => _needleColor;
            set { if (_needleColor != value) { _needleColor = value; InvalidateVisual(); } }
        }

        public SKColor ArrowColor
        {
            get => _arrowColor;
            set { if (_arrowColor != value) { _arrowColor = value; InvalidateVisual(); } }
        }

        public SKColor DigitsColor
        {
            get => _digitsColor;
            set { if (_digitsColor != value) { _digitsColor = value; InvalidateVisual(); } }
        }

        public float LevelDb
        {
            get => _levelDb;
            set
            {
                float target = Math.Clamp(value, MinDb, MaxDb);

                // Экспоненциальное сглаживание стрелки (пик не сглаживается)
                float v = _levelDb + (target - _levelDb) * _levelSmoothing;

                if (Math.Abs(_levelDb - v) < 0.02f)
                {
                    _levelDb = v;
                    return;
                }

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

        private static float DbToT(float db) => Math.Clamp((db - MinDb) / RangeDb, 0f, 1f);        private static float AngleAt(float t) => (StartDeg + t * SweepDeg) * (float)Math.PI / 180f;

        private static SKPoint PointAt(float cx, float cy, float r, float t)
        {
            float a = AngleAt(t);
            return new SKPoint(cx + (float)Math.Cos(a) * r,
                               cy + (float)Math.Sin(a) * r);
        }

        private SKColor ZoneColor(float t, float tS5, float tS9, float t10, float t20, float t30)
        {
            if (t <= tS5) return _low5Color;
            if (t <= tS9) return _lowColor;
            if (t <= t10) return _hi1Color;
            if (t <= t20) return _hi2Color;
            if (t <= t30) return _hi3Color;
            return _hi4Color;
        }

        private void DrawHorizontal(SKCanvas canvas, int w, int h)
        {
            float textSize = Math.Clamp(h * 0.29f, 9.5f, 13f);
            float x0 = 24f;
            float x1 = w - 24f;
            if (x1 - x0 < 60) return;

            float barThickness = Math.Max(4f, h * 0.187f);

            float labelBaseline, tickOuter, tickShort, tickLong, barTop;

            if (_labelsAbove)
            {
                labelBaseline = textSize + 2f;
                tickOuter = labelBaseline + 3f;
                tickShort = tickOuter + 4f;
                tickLong = tickOuter + 7f;
                barTop = tickLong + 1f;
            }
            else
            {
                barTop = Math.Max(3f, h * 0.08f);
                tickOuter = barTop + barThickness + 1f;
                tickShort = tickOuter + 4f;
                tickLong = tickOuter + 7f;
                labelBaseline = tickLong + textSize - 2f;
            }

            float barBottom = barTop + barThickness;
            float midY = barTop + barThickness * 0.5f;

            float tS5 = DbToT(S9Db - 24f);
            float tS9 = DbToT(S9Db);
            float t10 = DbToT(S9Db + 10f);
            float t20 = DbToT(S9Db + 20f);
            float t30 = DbToT(S9Db + 30f);
            float tLevel = DbToT(_levelDb);

            float X(float t) => x0 + (x1 - x0) * Math.Clamp(t, 0f, 1f);

            using var tickPaint = new SKPaint
            {
                StrokeWidth = 2.5f,
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeCap = SKStrokeCap.Round
            };

            using var textPaint = new SKPaint
            {
                TextSize = textSize,
                IsAntialias = true,
                Typeface = SKTypeface.FromFamilyName("Consolas", SKFontStyleWeight.SemiBold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright) ?? SKTypeface.Default,
                TextAlign = SKTextAlign.Center
            };

            // Сегменты шкалы
            const int segs = 60;
            float step = (x1 - x0) / segs;

            using var segPaint = new SKPaint
            {
                Style = SKPaintStyle.Stroke,
                StrokeWidth = barThickness,
                StrokeCap = SKStrokeCap.Butt,
                IsAntialias = true
            };

            for (int i = 0; i < segs; i++)
            {
                float t = (i + 0.5f) / segs;
                float xa = x0 + i * step + step * 0.18f;
                float xb = x0 + (i + 1) * step - step * 0.18f;

                var zone = ZoneColor(t, tS5, tS9, t10, t20, t30);
                segPaint.Color = t <= tLevel ? zone : _dimColor;
                canvas.DrawLine(xa, midY, xb, midY, segPaint);
            }

            void Tick(float t, bool longTick)
            {
                float x = X(t);
                tickPaint.Color = _digitsColor.WithAlpha(0x99);
                canvas.DrawLine(x, tickOuter, x, longTick ? tickLong : tickShort, tickPaint);
            }

            void Label(float t, string s)
            {
                textPaint.Color = _digitsColor;
                canvas.DrawText(s, X(t), labelBaseline, textPaint);
                Tick(t, true);
            }

            Label(DbToT(-121f), "1");
            Label(DbToT(-109f), "3");
            Label(DbToT(-97f), "5");
            Label(DbToT(-85f), "7");
            Label(tS9, "9");
            Label(t20, "+20");
            Label(DbToT(-33f), "+40");
            Label(1f, "+60");

            Tick(DbToT(-127f), false);
            Tick(DbToT(-115f), false);
            Tick(DbToT(-103f), false);
            Tick(DbToT(-91f), false);
            Tick(DbToT(-79f), false);
            Tick(DbToT(-63f), false);
            Tick(DbToT(-43f), false);
            Tick(DbToT(-23f), false);

            // Маркер пика
            if (_peakDb > MinDb + 0.5f)
            {
                float xp = X(DbToT(_peakDb));
                using var peakPaint = new SKPaint
                {
                    Color = _peakColor,
                    StrokeWidth = 2.2f,
                    IsAntialias = true,
                    StrokeCap = SKStrokeCap.Round
                };
                canvas.DrawLine(xp, barTop - 3f, xp, barBottom + 3f, peakPaint);
            }

            // Стрелка текущего уровня
            {
                float xn = X(tLevel);
                using var needle = new SKPaint
                {
                    Color = _needleColor,
                    StrokeWidth = 2.2f,
                    IsAntialias = true,
                    StrokeCap = SKStrokeCap.Round
                };
                canvas.DrawLine(xn, barTop - 3f, xn, barBottom + 3f, needle);
            }
        }

        private void OnPaint(object? sender, SKPaintSurfaceEventArgs e)
        {
            var canvas = e.Surface.Canvas;
            int w = e.Info.Width, h = e.Info.Height;

            canvas.Clear(_bgColor);
            if (w < 80 || h < 50) return;

            if (_horizontal)
            {
                DrawHorizontal(canvas, w, h);
                return;
            }

            float leftMargin = 32f;
            float rightMargin = 40f;
            float chord = w - leftMargin - rightMargin;
            if (chord < 60) return;

            float halfSweep = SweepDeg * 0.5f * (float)Math.PI / 180f;
            float r = chord / (2f * (float)Math.Sin(halfSweep));

            float cx = leftMargin + chord * 0.5f;

            float arcThickness = Math.Max(7f, h * 0.085f);
            float barR = r;
            float textSize = Math.Clamp(h * 0.145f, 10.5f, 16f);

            // Режим «цифры сверху»: риски и цифры снаружи дуги (сверху).
            // Иначе риски внутри, цифры под рисками.
            float topY = _labelsAbove ? Math.Max(h * 0.17f, textSize + 10.2f) : h * 0.17f;
            float cy = topY + r;

            var arcRect = new SKRect(cx - barR, cy - barR, cx + barR, cy + barR);

            using var tickPaint = new SKPaint
            {
                Color = _digitsColor,
                StrokeWidth = 2.5f,
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeCap = SKStrokeCap.Round
            };

            using var textPaint = new SKPaint
            {
                TextSize = textSize,
                IsAntialias = true,
                Typeface = SKTypeface.FromFamilyName("Consolas", SKFontStyleWeight.SemiBold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright) ?? SKTypeface.Default,
                TextAlign = SKTextAlign.Center
            };

            // ---- Пороги зон ----
            float tS5 = DbToT(S9Db - 24f);   // S5 = S9 − 4 балла
            float tS9 = DbToT(S9Db);
            float t10 = DbToT(S9Db + 10f);
            float t20 = DbToT(S9Db + 20f);
            float t30 = DbToT(S9Db + 30f);
            float tLevel = DbToT(_levelDb);

            // ---- Сегментная шкала ----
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

                bool lit = t <= tLevel;
                var zone = ZoneColor(t, tS5, tS9, t10, t20, t30);

                segPaint.Color = lit ? zone : _dimColor;

                canvas.DrawArc(arcRect, a, segSweep, false, segPaint);
            }

            // ---- Риски и подписи ----
            // Снаружи (цифры сверху): риски над дугой, цифры над рисками.
            // Иначе: риски внутри дуги, цифры под рисками.
            float tickOuter = _labelsAbove ? r + 5f : r - 6f;
            float tickLong = _labelsAbove ? r + 11f : r - 12f;
            float tickShort = _labelsAbove ? r + 9f : r - 10f;

            float labelR = _labelsAbove
                ? r + textSize * 0.35f + 12.5f
                : r - arcThickness * 1.9f - 5f;

            DrawLabel(canvas, cx, cy, labelR, tickOuter, tickLong, DbToT(-121f), "1",
                      _digitsColor, tickPaint, textPaint);
            DrawLabel(canvas, cx, cy, labelR, tickOuter, tickLong, DbToT(-109f), "3",
                      _digitsColor, tickPaint, textPaint);
            DrawLabel(canvas, cx, cy, labelR, tickOuter, tickLong, DbToT(-97f), "5",
                      _digitsColor, tickPaint, textPaint);
            DrawLabel(canvas, cx, cy, labelR, tickOuter, tickLong, DbToT(-85f), "7",
                      _digitsColor, tickPaint, textPaint);
            DrawLabel(canvas, cx, cy, labelR, tickOuter, tickLong, tS9, "9",
                      _digitsColor, tickPaint, textPaint);
            DrawLabel(canvas, cx, cy, labelR, tickOuter, tickLong, t20, "+20",
                      _digitsColor, tickPaint, textPaint);
            DrawLabel(canvas, cx, cy, labelR, tickOuter, tickLong, DbToT(-33f), "+40",
                      _digitsColor, tickPaint, textPaint);
            DrawLabel(canvas, cx, cy, labelR, tickOuter, tickLong, 1f, "+60",
                      _digitsColor, tickPaint, textPaint);

            // Риски без цифр (чуть короче подписанных): 0, 2, 4, 6, 8, +10, +30, +50
            DrawTick(canvas, cx, cy, tickOuter, tickShort, DbToT(-127f), _digitsColor, tickPaint);
            DrawTick(canvas, cx, cy, tickOuter, tickShort, DbToT(-115f), _digitsColor, tickPaint);
            DrawTick(canvas, cx, cy, tickOuter, tickShort, DbToT(-103f), _digitsColor, tickPaint);
            DrawTick(canvas, cx, cy, tickOuter, tickShort, DbToT(-91f), _digitsColor, tickPaint);
            DrawTick(canvas, cx, cy, tickOuter, tickShort, DbToT(-79f), _digitsColor, tickPaint);
            DrawTick(canvas, cx, cy, tickOuter, tickShort, DbToT(-63f), _digitsColor, tickPaint);
            DrawTick(canvas, cx, cy, tickOuter, tickShort, DbToT(-43f), _digitsColor, tickPaint);
            DrawTick(canvas, cx, cy, tickOuter, tickShort, DbToT(-23f), _digitsColor, tickPaint);

            // "dB" справа от +60 (шкала выше S9 — относительные дБ)
            var rightEnd = PointAt(cx, cy, labelR, 1f);
            textPaint.Color = _digitsColor;
            textPaint.TextAlign = SKTextAlign.Left;
            canvas.DrawText("dB", rightEnd.X + 11f, rightEnd.Y + textSize * 0.35f, textPaint);
            textPaint.TextAlign = SKTextAlign.Center;

            // ---- Маркер пика: риска или стрелка (как у текущего уровня) ----
            if (_peakDb > MinDb + 0.5f)
            {
                float tp = DbToT(_peakDb);
                if (_peakArrow)
                {
                    DrawArcNeedle(canvas, cx, cy, r, h, arcThickness, tp, _peakColor);
                }
                else
                {
                    var p1 = PointAt(cx, cy, r + arcThickness * 1.15f, tp);
                    var p2 = PointAt(cx, cy, r - arcThickness * 0.95f, tp);

                    using var peakPaint = new SKPaint
                    {
                        Color = _peakColor,
                        StrokeWidth = 2.2f,
                        IsAntialias = true,
                        StrokeCap = SKStrokeCap.Round
                    };
                    canvas.DrawLine(p1, p2, peakPaint);
                }
            }

            // ---- Стрелка текущего уровня ----
            DrawArcNeedle(canvas, cx, cy, r, h, arcThickness, tLevel, _arrowColor);
        }

        // Стрелка-указатель дугового S-метра: радиально от центра дуги,
        // появляется из нижнего края окна и смотрит точно по риске.
        private static void DrawArcNeedle(SKCanvas canvas, float cx, float cy, float r, float h,
                                          float arcThickness, float t, SKColor color)
        {
            t = Math.Clamp(t, 0f, 1f);
            var tip = PointAt(cx, cy, r + arcThickness * 0.55f, t);

            float startX = cx;
            float startY = cy;
            float dy = tip.Y - cy;
            if (cy > h && MathF.Abs(dy) > 0.001f)
            {
                float u = (h + 1f - cy) / dy;
                startX = cx + (tip.X - cx) * u;
                startY = h + 1f;
            }

            using var needle = new SKPaint
            {
                Color = color,
                StrokeWidth = 2.2f,
                IsAntialias = true,
                StrokeCap = SKStrokeCap.Round
            };
            canvas.DrawLine(startX, startY, tip.X, tip.Y, needle);
        }

        private static void DrawTick(SKCanvas canvas, float cx, float cy,
                                     float tickFrom, float tickTo,
                                     float t, SKColor color, SKPaint tickPaint)
        {
            t = Math.Clamp(t, 0f, 1f);

            var p1 = PointAt(cx, cy, tickFrom, t);
            var p2 = PointAt(cx, cy, tickTo, t);

            tickPaint.Color = color.WithAlpha(0x99);
            canvas.DrawLine(p1, p2, tickPaint);
        }

        private static void DrawLabel(SKCanvas canvas, float cx, float cy, float labelR,
                                      float tickFrom, float tickTo,
                                      float t, string label, SKColor digitsColor,
                                      SKPaint tickPaint, SKPaint textPaint)
        {
            t = Math.Clamp(t, 0f, 1f);

            var p1 = PointAt(cx, cy, tickFrom, t);
            var p2 = PointAt(cx, cy, tickTo, t);

            tickPaint.Color = digitsColor.WithAlpha(0x99);
            canvas.DrawLine(p1, p2, tickPaint);

            var p = PointAt(cx, cy, labelR, t);
            textPaint.Color = digitsColor;
            canvas.DrawText(label, p.X, p.Y + textPaint.TextSize * 0.35f, textPaint);
        }
    }
}
