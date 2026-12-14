/*
 * MicLevelMonitor.cs
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 14-12-2026
 *
 * Индикатор уровня микрофона без передачи.
 */

using System;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace SdrWpf
{
    /// <summary>
    /// Захват выбранного микрофона ТОЛЬКО для индикатора уровня.
    /// Ничего не отдаёт в SDR и работает без передачи (PTT), чтобы можно
    /// было выставить уровень микрофона по голосу заранее.
    ///
    /// Формат — моно float 48 кГц (WASAPI сам конвертирует), как у мостика.
    /// </summary>
    public sealed class MicLevelMonitor : IDisposable
    {
        private readonly WasapiCapture _capture;
        private float[] _buf = new float[4800];

        private volatile float _peak;
        private volatile float _rms;

        /// <summary>Пиковый уровень последнего блока (0..1 линейно).</summary>
        public float Peak => _peak;

        /// <summary>RMS последнего блока (0..1 линейно).</summary>
        public float Rms => _rms;

        public MicLevelMonitor(MMDevice mic)
        {
            var format = WaveFormat.CreateIeeeFloatWaveFormat(48000, 1);
            _capture = new WasapiCapture(mic) { WaveFormat = format };
            _capture.DataAvailable += OnData;
        }

        private void OnData(object? sender, WaveInEventArgs e)
        {
            int n = e.BytesRecorded / 4;
            if (n <= 0) return;

            if (_buf.Length < n) _buf = new float[n];
            Buffer.BlockCopy(e.Buffer, 0, _buf, 0, n * 4);

            float peak = 0f;
            double sum = 0.0;
            for (int i = 0; i < n; i++)
            {
                float v = _buf[i];
                float a = v < 0f ? -v : v;
                if (a > peak) peak = a;
                sum += (double)v * v;
            }

            _peak = peak;
            _rms = (float)Math.Sqrt(sum / n);
        }

        public void Start()
        {
            try { _capture.StartRecording(); } catch { }
        }

        public void Stop()
        {
            try { _capture.StopRecording(); } catch { }
        }

        public void Dispose()
        {
            try { _capture.DataAvailable -= OnData; } catch { }
            try { _capture.Dispose(); } catch { }
            _peak = 0f;
            _rms = 0f;
        }
    }
}
