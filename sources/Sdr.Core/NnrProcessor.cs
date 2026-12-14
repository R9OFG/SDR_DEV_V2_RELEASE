/*
 * NnrProcessor.cs
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 14-12-2026
 *
 * Спектральное шумоподавление (NR) в реальном времени.
 */

using System;
using System.Numerics;
using MathNet.Numerics.IntegralTransforms;

namespace SDR_DEV_APP
{
    /// <summary>
    /// Спектральное подавление шума (NR): STFT 512/256 с окном Ханна,
    /// VAD-оценка шума по бинам и decision-directed фильтр Винера
    /// (Ephraim–Malah) с over-subtraction и сглаживанием маски по частоте.
    ///
    /// Это классический NR, не нейросеть. Речь (быстро меняющаяся) сохраняется,
    /// стационарный шум давится существенно сильнее, чем в прежней версии.
    /// Работает в реальном времени без аллокаций.
    /// </summary>
    public sealed class NnrProcessor
    {
        private const int N = 512;
        private const int Hop = 256;
        private const int Bins = N / 2 + 1;

        private readonly float[] _window = new float[N];
        private readonly float[] _frame = new float[N];
        private readonly float[] _outAcc = new float[N];
        private readonly float[] _inHop = new float[Hop];
        private readonly float[] _noise = new float[Bins];
        private readonly float[] _power = new float[Bins];
        private readonly float[] _prevPower = new float[Bins];
        private readonly float[] _prevGain = new float[Bins];
        private readonly float[] _gain = new float[Bins];
        private readonly float[] _gainSmooth = new float[Bins];
        private readonly Complex[] _fft = new Complex[N];

        // Кольцевой буфер готовых (нормализованных) отсчетов для выдачи
        private readonly float[] _ready = new float[N];
        private int _readyRead;
        private int _readyCount;

        private int _hopPos;
        private bool _noiseInit;

        private double _sampleRate = 48000;

        public NnrProcessor()
        {
            for (int i = 0; i < N; i++)
                _window[i] = (float)(0.5 - 0.5 * Math.Cos(2.0 * Math.PI * i / (N - 1)));
        }

        public void SetSampleRate(double fs)
        {
            if (fs > 0) _sampleRate = fs;
            Reset();
        }

        public void Reset()
        {
            Array.Clear(_frame);
            Array.Clear(_outAcc);
            Array.Clear(_inHop);
            Array.Clear(_noise);
            Array.Clear(_power);
            Array.Clear(_prevPower);
            Array.Clear(_prevGain);
            Array.Clear(_gain);
            Array.Clear(_gainSmooth);
            Array.Clear(_ready);
            _readyRead = 0;
            _readyCount = 0;
            _hopPos = 0;
            _noiseInit = false;
        }

        /// <summary>
        /// Обработка блока звука на месте.
        /// strength 0..1: 0 — прозрачно, 1 — максимальное подавление.
        /// </summary>
        public void Process(Span<float> audio, float strength)
        {
            if (audio.Length == 0) return;

            float s = Math.Clamp(strength, 0f, 1f);

            for (int i = 0; i < audio.Length; i++)
            {
                float x = audio[i];

                // 1. Выдаем готовый (задержанный) отсчет
                if (_readyCount > 0)
                {
                    audio[i] = _ready[_readyRead];
                    _readyRead++;
                    if (_readyRead >= N) _readyRead = 0;
                    _readyCount--;
                }
                else
                {
                    audio[i] = 0f;
                }

                // 2. Накапливаем вход
                _inHop[_hopPos++] = x;
                if (_hopPos < Hop) continue;

                _hopPos = 0;
                ProcessHop(s);
            }
        }

        private void ProcessHop(float strength)
        {
            // Сдвигаем кадр на Hop и добавляем новый хоп
            Array.Copy(_frame, Hop, _frame, 0, N - Hop);
            Array.Copy(_inHop, 0, _frame, N - Hop, Hop);

            // Анализ: окно + FFT
            for (int i = 0; i < N; i++)
                _fft[i] = new Complex(_frame[i] * _window[i], 0.0);

            Fourier.Forward(_fft, FourierOptions.Matlab);

            bool firstFrame = !_noiseInit;

            // 1. Спектр мощности и энергии кадра
            float framePower = 0f;
            float frameNoise = 0f;

            for (int k = 0; k < Bins; k++)
            {
                double re = _fft[k].Real;
                double im = _fft[k].Imaginary;
                float p = (float)(re * re + im * im);
                _power[k] = p;
                framePower += p;
                frameNoise += _noise[k];
            }

            // 2. Простой VAD: кадр без речи, если энергии близка к шумовой
            bool noiseOnly = firstFrame || framePower < 2.5f * frameNoise;

            // 3. Оценка шума по бинам.
            //    В паузах подстраиваемся быстро, во время речи — вниз быстро,
            //    вверх очень медленно (чтобы речь не «врастала» в шум).
            for (int k = 0; k < Bins; k++)
            {
                float p = _power[k];
                float n = _noise[k];

                if (firstFrame)
                {
                    n = p;
                }
                else if (noiseOnly || p < n)
                {
                    n = 0.90f * n + 0.10f * p;
                }
                else
                {
                    n = 0.9995f * n + 0.0005f * p;
                }

                if (n < 1e-12f) n = 1e-12f;
                _noise[k] = n;
            }

            // 4. Decision-directed фильтр Винера с over-subtraction
            const float alpha = 0.96f;
            float oversub = 1.0f + 2.0f * strength;                 // 1 … 3
            float floorGain = (float)Math.Pow(10.0, -2.0 * strength); // 0 … −40 дБ

            for (int k = 0; k < Bins; k++)
            {
                float p = _power[k];
                float n = _noise[k];

                float pSub = p - oversub * n;
                if (pSub < 0f) pSub = 0f;
                float gammaSub = pSub / n;

                float xiPrev = _prevGain[k] * _prevGain[k] * _prevPower[k] / n;
                float xi = alpha * xiPrev + (1.0f - alpha) * gammaSub;
                if (xi < 0f) xi = 0f;

                _gain[k] = xi / (1.0f + xi);
            }

            // 5. Сглаживание маски по частоте — меньше «музыкального» шума
            for (int k = 0; k < Bins; k++)
            {
                float g0 = _gain[k > 0 ? k - 1 : 0];
                float g1 = _gain[k];
                float g2 = _gain[k < Bins - 1 ? k + 1 : Bins - 1];
                _gainSmooth[k] = 0.25f * g0 + 0.5f * g1 + 0.25f * g2;
            }

            for (int k = 0; k < Bins; k++)
            {
                float g = _gainSmooth[k];

                if (k == 0) g = 1f;                 // постоянную составляющую не трогаем
                if (g < floorGain) g = floorGain;
                if (g > 1f) g = 1f;

                if (firstFrame) g = 1f;             // шум еще не оценен

                _gain[k] = g;
            }

            // 6. Применяем маску и сопряженную симметрию
            for (int k = 0; k < Bins; k++)
            {
                float g = _gain[k];
                double re = _fft[k].Real;
                double im = _fft[k].Imaginary;

                _fft[k] = new Complex(re * g, im * g);

                if (k > 0 && k < N / 2)
                    _fft[N - k] = Complex.Conjugate(_fft[k]);
            }

            _noiseInit = true;

            // 7. Запоминаем для decision-directed следующего кадра
            for (int k = 0; k < Bins; k++)
            {
                _prevPower[k] = _power[k];
                _prevGain[k] = _gain[k];
            }

            // 8. Синтез: IFFT + окно + overlap-add
            Fourier.Inverse(_fft, FourierOptions.Matlab);

            const float norm = 1.0f / 0.75f; // сумма Hann² при 50% перекрытии

            for (int i = 0; i < N; i++)
            {
                float y = (float)_fft[i].Real * _window[i] * norm;
                _outAcc[i] += y;
            }

            // Первые Hop отсчетов готовы
            for (int i = 0; i < Hop; i++)
            {
                float v = _outAcc[i];
                if (v > 1f) v = 1f;
                else if (v < -1f) v = -1f;

                int w = _readyRead + _readyCount;
                if (w >= N) w -= N;
                _ready[w] = v;
                if (_readyCount < N) _readyCount++;
            }

            Array.Copy(_outAcc, Hop, _outAcc, 0, N - Hop);
            Array.Clear(_outAcc, N - Hop, Hop);
        }
    }
}
