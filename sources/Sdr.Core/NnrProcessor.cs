/*
 *  NnrProcessor.cs
 *  
 *  Sdr.Core (SDR_DEV_WPF)
 *  Version: 2.0.0 beta
 *  Modified: 02-12-2026
 *  
 *  Autor: R9OFG.RU https://r9ofg.ru/
 *  
 */

using System;
using System.Numerics;
using MathNet.Numerics.IntegralTransforms;

namespace SDR_DEV_APP
{
    /// <summary>
    /// NNR (Neural Noise Reduction, упрощенный speech mask):
    /// STFT 512/256 с окном Ханна, медленная оценка шума/несущих,
    /// винеровское подавление стационарного шума.
    /// Речь (быстро меняющаяся) сохраняется, стационарный шум и несущие
    /// подтягиваются вниз. Работает в реальном времени без аллокаций.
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
            float floorGain = 1f - 0.96f * s;        // 1.0 … 0.04
            float gainExp = 1.0f + 2.2f * s;         // агрессивность винеровской маски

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
                ProcessHop(floorGain, gainExp);
            }
        }

        private void ProcessHop(float floorGain, float gainExp)
        {
            // Сдвигаем кадр на Hop и добавляем новый хоп
            Array.Copy(_frame, Hop, _frame, 0, N - Hop);
            Array.Copy(_inHop, 0, _frame, N - Hop, Hop);

            // Анализ: окно + FFT
            for (int i = 0; i < N; i++)
                _fft[i] = new Complex(_frame[i] * _window[i], 0.0);

            Fourier.Forward(_fft, FourierOptions.Matlab);

            bool firstFrame = !_noiseInit;

            // Оценка шума и винеровская маска по положительным бинам
            for (int k = 0; k < Bins; k++)
            {
                double re = _fft[k].Real;
                double im = _fft[k].Imaginary;
                float power = (float)(re * re + im * im);

                float noise = _noise[k];

                if (!_noiseInit)
                {
                    noise = power;
                }
                else if (power < noise)
                {
                    // быстро вниз — отслеживаем минимум
                    noise = 0.70f * noise + 0.30f * power;
                }
                else
                {
                    // медленно вверх — стационарный шум/несущая «врастают» в шум
                    noise = 0.9995f * noise + 0.0005f * power;
                }

                if (noise < 1e-12f) noise = 1e-12f;
                _noise[k] = noise;

                float snr = power / noise;
                float wiener = snr / (snr + 1.0f);
                float g = MathF.Pow(wiener, gainExp);
                if (g < floorGain) g = floorGain;
                if (g > 1f) g = 1f;

                // Первый кадр пропускаем как есть (шум еще не оценен)
                if (firstFrame) g = 1f;

                // Постоянную составляющую не трогаем
                if (k == 0) g = 1f;

                _fft[k] = new Complex(re * g, im * g);

                // Сопряженная симметрия для вещественного сигнала
                if (k > 0 && k < N / 2)
                    _fft[N - k] = Complex.Conjugate(_fft[k]);
            }

            _noiseInit = true;

            // Синтез: IFFT + окно + overlap-add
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
