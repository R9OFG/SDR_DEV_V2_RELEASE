/*
 * LevelMeter.cs
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 14-12-2026
 *
 * Сегментированный индикатор уровня с удержанием пика.
 */

using System;
using System.Windows;
using System.Windows.Media;

namespace SdrWpf.Controls
{
    /// <summary>
    /// Сегментированный индикатор уровня (зелёный/жёлтый/красный) с
    /// удержанием пика. Без XAML-шаблона — рисуется напрямую.
    /// </summary>
    public sealed class LevelMeter : FrameworkElement
    {
        private static readonly Brush Bg = Frozen(Color.FromRgb(0x0E, 0x12, 0x16));

        private static readonly Brush GreenOn = Frozen(Color.FromRgb(0x35, 0xD0, 0x6A));
        private static readonly Brush GreenOff = Frozen(Color.FromRgb(0x12, 0x24, 0x1A));
        private static readonly Brush YellowOn = Frozen(Color.FromRgb(0xE6, 0xC8, 0x4A));
        private static readonly Brush YellowOff = Frozen(Color.FromRgb(0x26, 0x22, 0x0F));
        private static readonly Brush RedOn = Frozen(Color.FromRgb(0xE8, 0x50, 0x50));
        private static readonly Brush RedOff = Frozen(Color.FromRgb(0x2A, 0x12, 0x12));
        private static readonly Brush Peak = Frozen(Color.FromRgb(0xE8, 0xF0, 0xF5));

        private double _level;
        private double _peak;

        public void SetLevel(double level, double peak)
        {
            level = Math.Clamp(level, 0.0, 1.0);
            peak = Math.Clamp(peak, 0.0, 1.0);

            if (Math.Abs(level - _level) < 0.002 && Math.Abs(peak - _peak) < 0.002)
                return;

            _level = level;
            _peak = peak;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth;
            double h = ActualHeight;
            if (w < 2.0 || h < 2.0) return;

            dc.DrawRectangle(Bg, null, new Rect(0, 0, w, h));

            const int Segments = 40;
            const double Gap = 1.0;
            double segW = (w - Gap * (Segments - 1)) / Segments;
            if (segW < 0.5)
            {
                // Слишком узко — просто полоса заполнения без сегментов.
                dc.DrawRectangle(GreenOn, null, new Rect(0, 0, w * _level, h));
                return;
            }

            int lit = (int)Math.Ceiling(_level * Segments);
            int peakSeg = (int)Math.Ceiling(_peak * Segments) - 1;

            for (int i = 0; i < Segments; i++)
            {
                double x = i * (segW + Gap);
                double frac = (i + 1) / (double)Segments;

                Brush on = frac > 0.92 ? RedOn : frac > 0.72 ? YellowOn : GreenOn;
                Brush off = frac > 0.92 ? RedOff : frac > 0.72 ? YellowOff : GreenOff;

                dc.DrawRectangle(i < lit ? on : off, null, new Rect(x, 0, segW, h));
            }

            if (peakSeg >= 0)
            {
                double x = peakSeg * (segW + Gap);
                dc.DrawRectangle(Peak, null, new Rect(x, 0, segW, h));
            }
        }

        private static Brush Frozen(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }
}
