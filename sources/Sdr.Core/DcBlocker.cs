/*
 * DcBlocker.cs
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Непрерывный DC-блокер для комплексного I/Q (однополюсный ФВЧ).
 * Оценка постоянной составляющей обновляется на каждом отсчёте,
 * поэтому нет ступенек и комбинационных составляющих на границах блоков.
 */

using System;

namespace SDR_DEV_APP
{
    /// <summary>
    /// Непрерывный DC-блокер: вычитает медленно следящую оценку DC из I и Q.
    /// Частота среза очень низкая (0.5 Гц) — сигналы и демодуляция не страдают,
    /// а постоянная составляющая сходит с постоянной времени ~0.32 с.
    /// </summary>
    public sealed class DcBlocker
    {
        public const double CutoffHz = 0.5;

        private double _sampleRate = 48000.0;
        private double _alpha = 1.0 - Math.Exp(-2.0 * Math.PI * CutoffHz / 48000.0);
        private double _dcI;
        private double _dcQ;

        public void SetSampleRate(double sampleRate)
        {
            if (sampleRate <= 0 || !double.IsFinite(sampleRate)) return;
            if (Math.Abs(_sampleRate - sampleRate) < 0.5) return;

            _sampleRate = sampleRate;
            _alpha = 1.0 - Math.Exp(-2.0 * Math.PI * CutoffHz / sampleRate);
            _dcI = 0.0;
            _dcQ = 0.0;
        }

        public void Reset()
        {
            _dcI = 0.0;
            _dcQ = 0.0;
        }

        /// <summary>
        /// Убрать DC из блока I/Q на месте (in-place).
        /// </summary>
        public void Process(Span<float> iSamples, Span<float> qSamples)
        {
            int n = Math.Min(iSamples.Length, qSamples.Length);
            if (n <= 0) return;

            double a = _alpha;
            double keep = 1.0 - a;
            double dcI = _dcI;
            double dcQ = _dcQ;

            for (int k = 0; k < n; k++)
            {
                dcI = keep * dcI + a * iSamples[k];
                dcQ = keep * dcQ + a * qSamples[k];

                iSamples[k] -= (float)dcI;
                qSamples[k] -= (float)dcQ;
            }

            _dcI = dcI;
            _dcQ = dcQ;
        }
    }
}
