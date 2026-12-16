/*
 * OscilloscopeControl.cs
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 14-12-2026
 *
 * Двухканальный осциллограф I/Q.
 */

using SkiaSharp;
using SkiaSharp.Views.Desktop;
using SkiaSharp.Views.WPF;

namespace SdrWpf.Controls
{
    public enum OscTriggerMode { None, IChannel, QChannel }

    /// <summary>
    /// Простой двухканальный осциллограф I/Q: последние N отсчетов, авто-масштаб по амплитуде.
    /// </summary>
    public class OscilloscopeControl : SKElement
    {
        private const int BufferSize = 8192;

        private readonly float[] _i = new float[BufferSize];
        private readonly float[] _q = new float[BufferSize];
        private readonly object _sync = new();

        private int _writePos;
        private float _peak = 0.1f;

        private int _visibleSamples = 512;
        private float _sensitivity = 1f;
        private bool _autoScale = true;
        private bool _zeroMode;
        private OscTriggerMode _triggerMode = OscTriggerMode.None;
        private float _triggerLevel;

        /// <summary>Частота дискретизации для оси времени.</summary>
        public double SampleRate { get; set; } = 48000;

        /// <summary>Сколько отсчетов показывать (10 делений развертки).</summary>
        public int VisibleSamples
        {
            get => _visibleSamples;
            set
            {
                int v = Math.Clamp(value, 64, BufferSize);
                if (_visibleSamples == v) return;
                _visibleSamples = v;
                InvalidateVisual();
            }
        }

        /// <summary>Ручное усиление (1..100000); больше — крупнее сигнал.</summary>
        public float Sensitivity
        {
            get => _sensitivity;
            set
            {
                float v = Math.Clamp(value, 1f, 100000f);
                if (Math.Abs(_sensitivity - v) < 0.001f) return;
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

        /// <summary>Показывать I и Q от нулевой линии (для настройки фазы/амплитуды).</summary>
        public bool ZeroMode
        {
            get => _zeroMode;
            set
            {
                if (_zeroMode == value) return;
                _zeroMode = value;
                InvalidateVisual();
            }
        }

        public OscTriggerMode TriggerMode
        {
            get => _triggerMode;
            set
            {
                if (_triggerMode == value) return;
                _triggerMode = value;
                InvalidateVisual();
            }
        }

        /// <summary>Уровень триггера в вольтах (-0.5..0.5).</summary>
        public float TriggerLevel
        {
            get => _triggerLevel;
            set
            {
                float v = Math.Clamp(value, -0.5f, 0.5f);
                if (Math.Abs(_triggerLevel - v) < 0.0000001f) return;
                _triggerLevel = v;
                if (_triggerMode != OscTriggerMode.None) InvalidateVisual();
            }
        }

        private bool _showPointInfo;
        private bool _hasMouse;
        private float _mouseX;
        private float _mouseY;
        private int _lastPixelWidth;
        private int _lastPixelHeight;
        private string _markerText = "";        private int _markerIdx = -1;
        private long _markerStamp;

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

        /// <summary>Цвет луча I.</summary>
        public SKColor ITraceColor
        {
            get => _iTraceColor;
            set
            {
                if (_iTraceColor == value) return;
                _iTraceColor = value;
                InvalidateVisual();
            }
        }

        /// <summary>Цвет луча Q.</summary>
        public SKColor QTraceColor
        {
            get => _qTraceColor;
            set
            {
                if (_qTraceColor == value) return;
                _qTraceColor = value;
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

        private SKColor _bgColor = new SKColor(0x08, 0x0A, 0x0E);
        private static readonly SKColor GridColor = new SKColor(0x1C, 0x22, 0x2E);
        private static readonly SKColor CenterColor = new SKColor(0x50, 0x58, 0x66);
        private SKColor _iTraceColor = new SKColor(0xFF, 0xD2, 0x3F);
        private SKColor _qTraceColor = new SKColor(0x00, 0xE5, 0xFF);

        public OscilloscopeControl()
        {
            PaintSurface += OnPaint;
            MouseMove += OnMouseMove;
            MouseLeave += OnMouseLeave;
        }

        private void OnMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (_lastPixelWidth <= 0 || ActualWidth <= 0) return;

            double scaleX = _lastPixelWidth / Math.Max(1.0, ActualWidth);
            double scaleY = _lastPixelHeight / Math.Max(1.0, ActualHeight);

            var p = e.GetPosition(this);
            _mouseX = (float)(p.X * scaleX);
            _mouseY = (float)(p.Y * scaleY);
            _hasMouse = true;
            _markerStamp = 0;

            if (_showPointInfo) InvalidateVisual();
        }

        private void OnMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
        {
            _hasMouse = false;
            if (_showPointInfo) InvalidateVisual();
        }

        public void Append(float[] i, float[] q)
        {
            int n = Math.Min(i.Length, q.Length);
            if (n <= 0) return;

            lock (_sync)
            {
                for (int k = 0; k < n; k++)
                {
                    _i[_writePos] = i[k];
                    _q[_writePos] = q[k];

                    if (++_writePos >= BufferSize) _writePos = 0;
                }
            }
        }

        public void Clear()
        {
            lock (_sync)
            {
                Array.Clear(_i);
                Array.Clear(_q);
                _writePos = 0;
                _peak = 0.1f;
            }

            InvalidateVisual();
        }

        private void OnPaint(object? sender, SKPaintSurfaceEventArgs e)
        {
            var canvas = e.Surface.Canvas;
            int w = e.Info.Width;
            int h = e.Info.Height;

            canvas.Clear(_bgColor);
            if (w < 20 || h < 20) return;

            // Сетка
            using (var grid = new SKPaint { Color = GridColor, StrokeWidth = 1, IsAntialias = false })
            {
                for (int i = 1; i < 10; i++)
                {
                    float x = w * i / 10f;
                    canvas.DrawLine(x, 0, x, h, grid);
                }

                for (int i = 1; i < 8; i++)
                {
                    float y = h * i / 8f;
                    canvas.DrawLine(0, y, w, y, grid);
                }
            }

            using (var center = new SKPaint { Color = CenterColor, StrokeWidth = 1, IsAntialias = false })
            {
                if (_zeroMode)
                {
                    canvas.DrawLine(0, h * 0.5f, w, h * 0.5f, center);
                }
                else
                {
                    canvas.DrawLine(0, h * 0.27f, w, h * 0.27f, center);
                    canvas.DrawLine(0, h * 0.73f, w, h * 0.73f, center);
                }
            }

            int visible = Math.Clamp(_visibleSamples, 64, BufferSize);

            float[] wi = new float[visible];
            float[] wq = new float[visible];

            lock (_sync)
            {
                int start = _writePos - visible;
                if (start < 0) start += BufferSize;

                // Триггер: ищем нарастающий фронт выбранного канала
                if (_triggerMode != OscTriggerMode.None)
                {
                    float level = _triggerLevel / 3.3f;
                    const float hysteresis = 0.0015f; // ~5 мВ, чтобы линия совпадала с фронтом
                    bool below = false;
                    int triggerIndex = -1;

                    for (int k = 0; k < visible; k++)
                    {
                        int idx = start + k;
                        if (idx >= BufferSize) idx -= BufferSize;

                        float s = _triggerMode == OscTriggerMode.IChannel ? _i[idx] : _q[idx];

                        if (s < level - hysteresis)
                        {
                            below = true;
                        }
                        else if (below && s > level + hysteresis)
                        {
                            triggerIndex = k;
                            break;
                        }
                    }

                    if (triggerIndex > 0)
                    {
                        // Уточняем точку пересечения уровня между отсчетами,
                        // чтобы маркер стоял ровно на линии триггера
                        int prev = start + triggerIndex - 1;
                        if (prev >= BufferSize) prev -= BufferSize;
                        int cur = start + triggerIndex;
                        if (cur >= BufferSize) cur -= BufferSize;

                        float s0 = _triggerMode == OscTriggerMode.IChannel ? _i[prev] : _q[prev];
                        float s1 = _triggerMode == OscTriggerMode.IChannel ? _i[cur] : _q[cur];

                        double frac = Math.Abs(s1 - s0) > 1e-12
                            ? (level - s0) / (double)(s1 - s0)
                            : 0.0;
                        frac = Math.Clamp(frac, 0.0, 1.0);

                        int triggerPos = (int)Math.Round(triggerIndex - 1 + frac);
                        start = start + triggerPos - visible / 5; // триггер на 20% ширины
                        start %= BufferSize;
                        if (start < 0) start += BufferSize;
                    }
                }

                for (int k = 0; k < visible; k++)
                {
                    int idx = start + k;
                    if (idx >= BufferSize) idx -= BufferSize;

                    wi[k] = _i[idx];
                    wq[k] = _q[idx];
                }
            }

            double sumI = 0, sumQ = 0, dot = 0;
            float peakI = 0f, peakQ = 0f;

            for (int k = 0; k < visible; k++)
            {
                float ai = Math.Abs(wi[k]);
                float aq = Math.Abs(wq[k]);

                if (ai > peakI) peakI = ai;
                if (aq > peakQ) peakQ = aq;

                sumI += wi[k] * (double)wi[k];
                sumQ += wq[k] * (double)wq[k];
                dot += wi[k] * (double)wq[k];
            }

            float rmsI = (float)Math.Sqrt(sumI / visible);
            float rmsQ = (float)Math.Sqrt(sumQ / visible);

            // Сдвиг фаз между I и Q (идеал — 90°) и отношение амплитуд
            double phaseDeg = double.NaN;
            double ampRatio = double.NaN;

            if (sumI > 1e-12 && sumQ > 1e-12)
            {
                double cos = dot / Math.Sqrt(sumI * sumQ);
                cos = Math.Clamp(cos, -1.0, 1.0);
                phaseDeg = Math.Acos(cos) * 180.0 / Math.PI;
                ampRatio = Math.Sqrt(sumQ / sumI);
            }

            if (_autoScale)
            {
                // Плавный авто-масштаб по СКЗ, чтобы луч не прыгал на одиночных пиках
                float target = Math.Max(Math.Max(rmsI, rmsQ) * 2.2f, 0.0005f);
                _peak = Math.Max(target, _peak * 0.90f);
                if (_peak < 0.0005f) _peak = 0.0005f;
            }
            else
            {
                // Ручное усиление: полная шкала = 3.3 В / sensitivity
                _peak = Math.Max(1.0f / Math.Max(_sensitivity, 1f), 0.000001f);
            }

            if (_peak > 4f) _peak = 4f;

            // Обычно I — верхняя дорожка, Q — нижняя; в Zero оба луча на нуле
            float lane = _zeroMode ? h * 0.42f : h * 0.23f;
            float scale = lane / _peak;
            float centerI = _zeroMode ? h * 0.5f : h * 0.27f;
            float centerQ = _zeroMode ? h * 0.5f : h * 0.73f;

            DrawTrace(canvas, wi, w, h, centerI, scale, _iTraceColor);
            DrawTrace(canvas, wq, w, h, centerQ, scale, _qTraceColor);

            // Уровень триггера и маркер (как в WinForms)
            if (_triggerMode != OscTriggerMode.None)
            {
                float laneCenter = _zeroMode ? h * 0.5f
                    : (_triggerMode == OscTriggerMode.IChannel ? h * 0.27f : h * 0.73f);
                float trigY = laneCenter - (_triggerLevel / 3.3f) * scale;
                var trigColor = _triggerMode == OscTriggerMode.IChannel ? _iTraceColor : _qTraceColor;

                using (var trigPaint = new SKPaint
                {
                    Color = trigColor.WithAlpha(150),
                    StrokeWidth = 1,
                    IsAntialias = true,
                    PathEffect = SKPathEffect.CreateDash(new[] { 4f, 3f }, 0)
                })
                {
                    canvas.DrawLine(0, trigY, w, trigY, trigPaint);
                }

                using var markerPaint = new SKPaint { Color = trigColor, IsAntialias = true };
                float markerX = w * 0.2f;
                using var marker = new SKPath();
                marker.MoveTo(markerX - 6, trigY - 4);
                marker.LineTo(markerX - 6, trigY + 4);
                marker.LineTo(markerX + 2, trigY);
                marker.Close();
                canvas.DrawPath(marker, markerPaint);
            }

            // Метки как в WinForms: пик, вольты, СКЗ + фаза/амплитуда I/Q
            using var statPaint = new SKPaint
            {
                IsAntialias = true,
                TextSize = GraphFonts.InfoSize,
                Typeface = SKTypeface.FromFamilyName("Consolas") ?? SKTypeface.Default
            };

            string phaseText = double.IsNaN(phaseDeg) ? "φ —" : $"φ {phaseDeg:F1}°";

            statPaint.Color = _iTraceColor;
            DrawBadge(canvas, $"I Peak: {FormatDb(peakI)}, {FormatVolts(peakI * 3.3f)}, RMS {FormatVolts(rmsI * 3.3f)} {phaseText}",
                      6, 13, statPaint);

            string ampText = double.IsNaN(ampRatio) ? "Q/I —" : $"Q/I {ampRatio:F2}";

            statPaint.Color = _qTraceColor;
            DrawBadge(canvas, $"Q Peak: {FormatDb(peakQ)}, {FormatVolts(peakQ * 3.3f)}, RMS {FormatVolts(rmsQ * 3.3f)} {ampText}",
                      6, h - 5, statPaint);

            _lastPixelWidth = w;
            _lastPixelHeight = h;

            // ---- Инфо под курсором (Mouse Point Info) ----
            if (_showPointInfo && _hasMouse)
            {
                float mx = Math.Clamp(_mouseX, 0, w);
                float my = Math.Clamp(_mouseY, 0, h);

                int idx = (int)Math.Round(mx / w * (visible - 1));
                idx = Math.Clamp(idx, 0, visible - 1);

                double timeMs = (idx - (visible - 1)) / SampleRate * 1000.0;

                // Значения сигнала обновляем не чаще 5 раз в секунду и только
                // при смене индекса — иначе подпись «мельтешит» на каждом кадре.
                long now = Environment.TickCount64;
                if (idx != _markerIdx || now - _markerStamp >= 200 || _markerText.Length == 0)
                {
                    // Без выравнивания пробелами — компактно, один пробел между параметрами
                    _markerText = "I=" + FormatVoltage(wi[idx] * 3.3f, 1) + " Q="
                                + FormatVoltage(wq[idx] * 3.3f, 1);
                    _markerIdx = idx;
                    _markerStamp = now;
                }

                // Основное — координаты курсора: время по X и напряжение по Y
                // в той дорожке (I или Q), где стоит курсор. В скобках — сигнал.
                bool inILane = _zeroMode || my < h * 0.5f;
                float laneCenter = _zeroMode ? h * 0.5f : (inILane ? centerI : centerQ);
                float uCursor = (laneCenter - my) / Math.Max(0.000001f, scale) * 3.3f;

                string text = "t=" + timeMs.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)
                            + " ms U=" + FormatVoltage(uCursor, 1)
                            + " (Sig. " + _markerText + ")";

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

                using var infoPaint = new SKPaint
                {
                    IsAntialias = true,
                    TextSize = GraphFonts.InfoSize,
                    Color = new SKColor(0xDE, 0xE4, 0xEF),
                    Typeface = SKTypeface.FromFamilyName("Consolas") ?? SKTypeface.Default
                };

                // Статистика под курсором — рядом с мышью, с учётом краёв графика
                float tw = infoPaint.MeasureText(text);
                float bx = mx + 12f;
                if (bx + tw + 4f > w) bx = Math.Max(4f, mx - tw - 12f);

                float by = my - 12f;
                if (by - infoPaint.TextSize < 2f) by = my + infoPaint.TextSize + 4f;
                by = Math.Clamp(by, infoPaint.TextSize + 2f, Math.Max(infoPaint.TextSize + 2f, h - 4f));

                DrawBadge(canvas, text, bx, by, infoPaint);
            }
        }

        private static string FormatDb(float peak)
            => peak > 0 ? (20.0 * Math.Log10(peak)).ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + " dB"
                        : "-inf dB";

        // Напряжение с автоподбором единиц: В / мВ / мкВ
        private static string FormatVoltage(double volts, int width)
        {
            double a = Math.Abs(volts);
            var inv = System.Globalization.CultureInfo.InvariantCulture;

            if (a >= 1.0)
                return volts.ToString("F2", inv).PadLeft(width) + " V";
            if (a >= 0.001)
                return (volts * 1e3).ToString("F1", inv).PadLeft(width) + " mV";
            return (volts * 1e6).ToString("F0", inv).PadLeft(width) + " µV";
        }

        private static string FormatVolts(double volts) => FormatVoltage(volts, 1);

        private static void DrawBadge(SKCanvas canvas, string text, float x, float baseline, SKPaint paint)
        {
            float tw = paint.MeasureText(text);
            float top = baseline - paint.TextSize;

            using var bg = new SKPaint { Color = new SKColor(0, 0, 0, 130), IsAntialias = true };
            canvas.DrawRoundRect(new SKRect(x - 3, top - 1, x + tw + 3, baseline + 2), 3, 3, bg);
            canvas.DrawText(text, x, baseline, paint);
        }

        private static void DrawTrace(SKCanvas canvas, float[] samples, int w, int h, float centerY, float scale, SKColor color)
        {
            if (samples.Length < 2) return;

            using var paint = new SKPaint
            {
                Color = color,
                StrokeWidth = 1.4f,
                IsAntialias = true,
                Style = SKPaintStyle.Stroke
            };

            using var path = new SKPath();

            for (int k = 0; k < samples.Length; k++)
            {
                float x = k * (w - 1f) / (samples.Length - 1f);
                float y = centerY - samples[k] * scale;

                if (y < 1) y = 1;
                if (y > h - 1) y = h - 1;

                if (k == 0) path.MoveTo(x, y);
                else path.LineTo(x, y);
            }

            canvas.DrawPath(path, paint);
        }
    }
}
