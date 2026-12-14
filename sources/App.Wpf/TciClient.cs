/*
 * TciClient.cs
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 14-12-2026
 *
 * TCI-клиент: приём IQ-потока по WebSocket.
 */

using System;
using System.Buffers.Binary;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SdrWpf
{
    /// <summary>
    /// TCI-клиент: подключается к внешнему TCI-серверу по WebSocket,
    /// подписывается на IQ-поток (IQ_START) и отдаёт комплексные отсчёты
    /// в тракт приложения. Пока только IQ — без VFO/DDS и без управления.
    ///
    /// Формат бинарного кадра TCI: 64-байтный заголовок
    ///   receiver, sample_rate, format, codec, crc, length, type, channels,
    ///   count, reserv[7]
    /// затем данные: interleaved I/Q, комплексных = length / channels.
    /// </summary>
    public sealed class TciClient : IDisposable
    {
        private ClientWebSocket? _ws;
        private CancellationTokenSource? _cts;
        private readonly StringBuilder _rx = new();
        private float[] _i = Array.Empty<float>();
        private float[] _q = Array.Empty<float>();

        /// <summary>Статус подключения/ошибки.</summary>
        public event Action<string>? Status;

        /// <summary>Ошибка подключения (для окна/статуса).</summary>
        public event Action<string>? Error;

        /// <summary>Текстовый обмен TCI (← / →).</summary>
        public event Action<string>? Log;

        /// <summary>Блок IQ: i, q, частота дискретизации (Гц).</summary>
        public event Action<float[], float[], int>? Iq;

        public bool IsConnected => _ws?.State == WebSocketState.Open;
        public string Host { get; private set; } = "";
        public int Port { get; private set; }

        public async Task ConnectAsync(string host, int port)
        {
            Disconnect();

            var cts = new CancellationTokenSource();
            var ws = new ClientWebSocket();
            _ws = ws;
            _cts = cts;
            Host = host;
            Port = port;

            try
            {
                await ws.ConnectAsync(new Uri($"ws://{host}:{port}"), cts.Token)
                        .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Status?.Invoke(string.Format(Loc.Instance.Text("TciConnectFailedShort"),
                                             host, port, ex.Message));
                Error?.Invoke(ex.Message);
                Disconnect();
                return;
            }

            Status?.Invoke(string.Format(Loc.Instance.Text("TciConnectedTo"), host, port));
            _ = ReceiveLoopAsync(ws, cts.Token);

            await SendTextAsync("START;", cts.Token).ConfigureAwait(false);
            await SendTextAsync("IQ_START:0;", cts.Token).ConfigureAwait(false);
        }

        public void Disconnect()
        {
            var ws = _ws;
            var cts = _cts;
            _ws = null;
            _cts = null;

            try { cts?.Cancel(); } catch { }
            try { ws?.Abort(); } catch { }
            try { ws?.Dispose(); } catch { }
            try { cts?.Dispose(); } catch { }
        }

        public void Dispose() => Disconnect();

        private async Task SendTextAsync(string text, CancellationToken ct)
        {
            var ws = _ws;
            if (ws == null || ws.State != WebSocketState.Open) return;

            byte[] data = Encoding.ASCII.GetBytes(text);
            await ws.SendAsync(data, WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
            Log?.Invoke($"→ {text}");
        }

        private async Task ReceiveLoopAsync(ClientWebSocket ws, CancellationToken ct)
        {
            var buffer = new byte[64 * 1024];
            var message = new MemoryStream();

            try
            {
                while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
                {
                    var result = await ws.ReceiveAsync(buffer.AsMemory(0, buffer.Length), ct)
                                         .ConfigureAwait(false);

                    if (result.MessageType == WebSocketMessageType.Close)
                        break;

                    message.Write(buffer, 0, result.Count);
                    if (!result.EndOfMessage)
                        continue;

                    byte[] data = message.ToArray();
                    message.SetLength(0);
                    message.Position = 0;

                    if (result.MessageType == WebSocketMessageType.Binary)
                        ProcessBinary(data);
                    else
                        ProcessText(Encoding.ASCII.GetString(data));
                }
            }
            catch
            {
            }
            finally
            {
                Status?.Invoke(Loc.Instance.Text("TciDisconnected"));
                if (ReferenceEquals(_ws, ws)) Disconnect();
            }
        }

        private void ProcessText(string text)
        {
            _rx.Append(text);

            while (true)
            {
                string all = _rx.ToString();
                int semi = all.IndexOf(';');
                if (semi < 0) break;

                string cmd = all[..(semi + 1)];
                _rx.Remove(0, semi + 1);

                Log?.Invoke($"← {cmd}");

                // Пока только IQ. VFO/DDS/MODULATION не используем.
            }
        }

        private void ProcessBinary(byte[] data)
        {
            int pos = 0;

            while (data.Length - pos >= 64)
            {
                ReadOnlySpan<byte> hdr = data.AsSpan(pos);

                uint sampleRate = BinaryPrimitives.ReadUInt32LittleEndian(hdr[4..]);
                uint format     = BinaryPrimitives.ReadUInt32LittleEndian(hdr[8..]);
                uint length     = BinaryPrimitives.ReadUInt32LittleEndian(hdr[20..]);
                uint type       = BinaryPrimitives.ReadUInt32LittleEndian(hdr[24..]);
                uint channels   = BinaryPrimitives.ReadUInt32LittleEndian(hdr[28..]);

                int bytesPer = format switch
                {
                    0 => 2,   // INT16
                    1 => 3,   // INT24
                    2 => 4,   // INT32
                    3 => 4,   // FLOAT32
                    _ => 4
                };

                long dataBytes = (long)length * bytesPer;
                if (dataBytes <= 0 || dataBytes > int.MaxValue) break;
                if (pos + 64L + dataBytes > data.Length) break;

                if (type == 0 && channels >= 2 && length >= 2)   // IQ_STREAM
                {
                    DecodeIq(data.AsSpan(pos + 64, (int)dataBytes),
                             (int)format, (int)channels, (int)length, (int)sampleRate);
                }

                pos += 64 + (int)dataBytes;
            }
        }

        private void DecodeIq(ReadOnlySpan<byte> payload, int format, int channels,
                              int length, int sampleRate)
        {
            int complexCount = length / channels;
            if (complexCount <= 0) return;

            if (_i.Length < complexCount)
            {
                _i = new float[complexCount];
                _q = new float[complexCount];
            }

            int pos = 0;
            for (int k = 0; k < complexCount; k++)
            {
                _i[k] = ReadSample(payload, ref pos, format);
                _q[k] = ReadSample(payload, ref pos, format);

                // Лишние каналы (если их больше двух) пропускаем.
                for (int c = 2; c < channels; c++)
                    ReadSample(payload, ref pos, format);
            }

            try { Iq?.Invoke(_i, _q, sampleRate); } catch { }
        }

        private static float ReadSample(ReadOnlySpan<byte> data, ref int pos, int format)
        {
            switch (format)
            {
                case 0: // INT16
                {
                    short v = BinaryPrimitives.ReadInt16LittleEndian(data[pos..]);
                    pos += 2;
                    return v / 32768f;
                }

                case 1: // INT24
                {
                    int v = data[pos] | (data[pos + 1] << 8) | (data[pos + 2] << 16);
                    if ((v & 0x800000) != 0) v |= unchecked((int)0xFF000000);
                    pos += 3;
                    return v / 8388608f;
                }

                case 2: // INT32
                {
                    int v = BinaryPrimitives.ReadInt32LittleEndian(data[pos..]);
                    pos += 4;
                    return (float)(v / 2147483648.0);
                }

                default: // FLOAT32
                {
                    float v = BinaryPrimitives.ReadSingleLittleEndian(data[pos..]);
                    pos += 4;
                    return v;
                }
            }
        }
    }
}
