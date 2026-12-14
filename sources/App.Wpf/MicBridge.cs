/*
 * MicBridge.cs
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 14-12-2026
 *
 * Мостик «микрофон ПК → SDR» для TX.
 */

using System;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace SdrWpf
{
    /// <summary>
    /// Мостик «микрофон ПК → SDR»: захватывает выбранный микрофон и отдаёт
    /// его на устройство вывода SDR (UAC1 OUT, моно 48 кГц).
    ///
    /// Захват идёт сразу в моно float 48 кГц (WASAPI AutoConvertPcm), чтобы
    /// этот же поток можно было отдать в приложение для монитора TX-аудио.
    /// </summary>
    public sealed class MicBridge : IDisposable
    {
        private readonly WasapiCapture _capture;
        private readonly WasapiOut _output;
        private readonly BufferedWaveProvider _buffer;
        private readonly MMDevice _mic;
        private readonly MMDevice _sdrRender;
        private float[] _monBuf = new float[4800];

        public string MicName { get; }
        public string OutputName { get; }

        /// <summary>Моно float 48 кГц для монитора аудио в приложении.</summary>
        public event Action<float[], int>? SamplesAvailable;

        public MicBridge(MMDevice mic, MMDevice sdrRender)
        {
            MicName = mic.FriendlyName;
            OutputName = sdrRender.FriendlyName;
            _mic = mic;
            _sdrRender = sdrRender;

            WasapiCapture? capture = null;
            WasapiOut? output = null;
            BufferedWaveProvider? buffer = null;

            try
            {
                var format = WaveFormat.CreateIeeeFloatWaveFormat(48000, 1);

                capture = new WasapiCapture(mic) { WaveFormat = format };

                buffer = new BufferedWaveProvider(format)
                {
                    BufferLength = format.AverageBytesPerSecond / 2,   // 500 мс
                    DiscardOnBufferOverflow = true
                };

                capture.DataAvailable += OnData;

                output = new WasapiOut(sdrRender, AudioClientShareMode.Shared, false, 50);
                output.Init(buffer);
            }
            catch
            {
                try { capture?.Dispose(); } catch { }
                try { output?.Dispose(); } catch { }
                throw;
            }

            _capture = capture!;
            _output = output!;
            _buffer = buffer!;
        }

        private void OnData(object? sender, WaveInEventArgs e)
        {
            if (e.BytesRecorded <= 0) return;

            _buffer.AddSamples(e.Buffer, 0, e.BytesRecorded);

            // Тот же поток — в монитор приложения (моно float 48 кГц).
            int n = e.BytesRecorded / 4;
            if (n > _monBuf.Length) _monBuf = new float[n];
            Buffer.BlockCopy(e.Buffer, 0, _monBuf, 0, n * 4);
            SamplesAvailable?.Invoke(_monBuf, n);
        }

        public void Start()
        {
            _output.Play();
            _capture.StartRecording();
        }

        public void Stop()
        {
            try { _capture.StopRecording(); } catch { }
            try { _output.Stop(); } catch { }
        }

        public void Dispose()
        {
            try { _capture.DataAvailable -= OnData; } catch { }
            try { _capture.Dispose(); } catch { }
            try { _output.Dispose(); } catch { }
            try { _mic.Dispose(); } catch { }
            try { _sdrRender.Dispose(); } catch { }
        }
    }
}
