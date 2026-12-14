/*
 * TciServer.cs
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 14-12-2026
 *
 * TCI-сервер (WebSocket): управление частотой и модой.
 */

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SdrWpf
{
    /// <summary>
    /// Минимальный TCI-сервер (TCI 2.1, только управление).
    ///
    /// TCI работает поверх **WebSocket** (RFC 6455): при подключении клиент
    /// присылает HTTP Upgrade, сервер отвечает 101 Switching Protocols, далее
    /// команды идут текстовыми WebSocket-кадрами.
    ///
    /// Отдаём клиентам частоту и моду (VFO / MODULATION), синхронизируя все
    /// подключения. Аудио/IQ-потоки не передаются.
    /// </summary>
    public sealed class TciServer : IDisposable
    {
        private const string WsGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

        private readonly object _sync = new();
        private readonly List<Client> _clients = new();

        private TcpListener? _listener;
        private CancellationTokenSource? _cts;
        private ulong _freq;
        private string _mode = "USB";

        /// <summary>Важные события: старт, подключение/отключение клиента.</summary>
        public event Action<string>? Status;

        /// <summary>Полный обмен (TCI → / ←) — для отладки.</summary>
        public event Action<string>? Log;

        /// <summary>Клиент просит установить частоту (если AllowControl).</summary>
        public event Action<ulong>? FrequencySet;

        /// <summary>Клиент просит установить моду (если AllowControl).</summary>
        public event Action<string>? ModeSet;

        public int Port { get; private set; } = 50001;

        /// <summary>Адрес прослушивания (например, 127.0.0.1 или 192.168.x.x).</summary>
        public string BindAddress { get; private set; } = "127.0.0.1";

        /// <summary>Число трансиверов TCI (TRX_COUNT), на которые дублируется состояние.</summary>
        public int TrxCount { get; set; } = 2;

        /// <summary>Разрешить клиентам менять частоту/моду.</summary>
        public bool AllowControl { get; set; }

        public bool IsRunning
        {
            get { lock (_sync) return _listener != null; }
        }

        public ulong Frequency
        {
            get { lock (_sync) return _freq; }
        }

        public string Mode
        {
            get { lock (_sync) return _mode; }
        }

        public int ClientCount
        {
            get { lock (_sync) return _clients.Count; }
        }

        public void Start(int port, string bindAddress)
        {
            Stop();

            Port = port;
            BindAddress = bindAddress;

            IPAddress addr = IPAddress.TryParse(bindAddress, out IPAddress? parsed) && parsed != null
                ? parsed
                : IPAddress.Loopback;

            _cts = new CancellationTokenSource();
            _listener = new TcpListener(addr, port);
            _listener.Start();

            string shown = addr.Equals(IPAddress.Any) ? "0.0.0.0" : addr.ToString();
            Status?.Invoke(string.Format(Loc.Instance.Text("TciListening"), shown, port));
            _ = AcceptLoopAsync(_cts.Token);
        }

        public void Stop()
        {
            var cts = _cts;
            var listener = _listener;
            _cts = null;
            _listener = null;

            try { cts?.Cancel(); } catch { }
            try { listener?.Stop(); } catch { }

            lock (_sync)
            {
                foreach (var c in _clients) c.Close();
                _clients.Clear();
            }

            try { cts?.Dispose(); } catch { }
        }

        /// <summary>Обновить состояние; изменения рассылаются всем клиентам.</summary>
        public void SetState(ulong freq, string mode)
        {
            bool freqChanged;
            bool modeChanged;

            lock (_sync)
            {
                freqChanged = _freq != freq;
                modeChanged = !string.Equals(_mode, mode, StringComparison.OrdinalIgnoreCase);
                _freq = freq;
                _mode = mode;
            }

            if (freqChanged)
            {
                for (int trx = 0; trx < Math.Max(1, TrxCount); trx++)
                    Broadcast($"VFO:{trx},0,{freq};");
            }

            if (modeChanged)
            {
                for (int trx = 0; trx < Math.Max(1, TrxCount); trx++)
                    Broadcast($"MODULATION:{trx},{mode};");
            }
        }

        public void Dispose() => Stop();

        private void Broadcast(string line)
        {
            Client[] copy;
            lock (_sync) copy = _clients.ToArray();

            foreach (var c in copy) c.Send(line);
        }

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient? tcp = null;
                try
                {
                    tcp = await _listener!.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                }
                catch
                {
                    break;
                }

                if (tcp == null) break;

                var client = new Client(tcp, this);
                lock (_sync) _clients.Add(client);

                Status?.Invoke(string.Format(Loc.Instance.Text("TciClientConnected"),
                                             tcp.Client.RemoteEndPoint));
                _ = client.RunAsync(ct);
            }
        }

        internal void RemoveClient(Client client)
        {
            lock (_sync) _clients.Remove(client);
            Status?.Invoke(Loc.Instance.Text("TciClientDisconnected"));
        }

        internal void OnCommand(Client client, string cmd)
        {
            cmd = cmd.Trim();
            if (cmd.Length == 0) return;

            Log?.Invoke($"← {cmd}");

            string body = cmd.TrimEnd(';').Trim();
            if (body.Length == 0) return;

            string name = body.Split(':', 2)[0].Trim().ToUpperInvariant();

            switch (name)
            {
                case "START":
                    // После START клиенту нужен только статус. Повторную
                    // инициализацию с READY не шлём — иначе LogHX снова
                    // присылает START и получается шторм.
                    SendState(client);
                    return;

                case "STOP":
                    return;

                case "VFO":
                    HandleVfo(client, cmd);
                    return;

                case "MODULATION":
                    HandleModulation(client, cmd);
                    return;

                // TRX, SPLIT_ENABLE, AUDIO_*, TUNE и прочее пока не поддерживаем.
                default:
                    return;
            }
        }

        private void HandleVfo(Client client, string cmd)
        {
            string[] args = cmd.Split(':', 2);
            if (args.Length < 2) return;

            string[] p = args[1].TrimEnd(';').Split(',');

            int trx = 0;
            int ch = 0;
            if (p.Length > 0) int.TryParse(p[0], out trx);
            if (p.Length > 1) int.TryParse(p[1], out ch);

            if (p.Length == 2)                 // чтение: VFO:0,0;
            {
                SendFreq(client, trx, ch);
            }
            else if (p.Length >= 3 && ulong.TryParse(p[2], out ulong hz))
            {
                if (AllowControl && FrequencySet != null)
                {
                    FrequencySet.Invoke(hz);
                }
                else
                {
                    // Управление выключено — возвращаем клиенту нашу частоту.
                    SendFreq(client, trx, ch);
                }
            }
        }

        private void HandleModulation(Client client, string cmd)
        {
            string[] args = cmd.Split(':', 2);
            if (args.Length < 2) return;

            string[] p = args[1].TrimEnd(';').Split(',');

            int trx = 0;
            if (p.Length > 0) int.TryParse(p[0], out trx);

            if (p.Length == 1)                 // чтение: MODULATION:0;
            {
                SendMode(client, trx);
            }
            else if (p.Length >= 2)
            {
                if (AllowControl && ModeSet != null)
                {
                    ModeSet.Invoke(p[1].Trim());
                }
                else
                {
                    SendMode(client, trx);
                }
            }
        }

        private void SendFreq(Client client, int trx = 0, int ch = 0)
        {
            ulong f;
            lock (_sync) f = _freq;
            client.Send($"VFO:{trx},{ch},{f};");
        }

        private void SendMode(Client client, int trx = 0)
        {
            string m;
            lock (_sync) m = _mode;
            client.Send($"MODULATION:{trx},{m};");
        }

        private void SendSnapshot(Client client)
        {
            SendInit(client);
            SendState(client);
        }

        private void SendInit(Client client)
        {
            // Инициализация TCI 2.1 (см. TCI Protocol 2.1, §4.1).
            client.Send("VFO_LIMITS:1000000,30000000;");
            client.Send("IF_LIMITS:-48000,48000;");
            client.Send($"TRX_COUNT:{Math.Max(1, TrxCount)};");
            client.Send("CHANNELS_COUNT:1;");
            client.Send("DEVICE:Travel-SDR;");
            client.Send("RECEIVE_ONLY:false;");
            client.Send("MODULATIONS_LIST:LSB,USB,CW,AM,FM,NFM;");
            client.Send("PROTOCOL:ExpertSDR3,2.1;");
            client.Send("READY;");
        }

        private void SendState(Client client)
        {
            int count = Math.Max(1, TrxCount);
            for (int trx = 0; trx < count; trx++)
            {
                SendFreq(client, trx, 0);
                SendMode(client, trx);
                client.Send($"TRX:{trx},false;");
                client.Send($"SPLIT_ENABLE:{trx},false;");
            }
        }

        internal sealed class Client
        {
            private readonly TcpClient _tcp;
            private readonly TciServer _server;
            private readonly NetworkStream _stream;
            private readonly object _writeSync = new();
            private readonly StringBuilder _rx = new();
            private readonly List<byte> _framePayload = new();

            private volatile bool _ws;

            public Client(TcpClient tcp, TciServer server)
            {
                _tcp = tcp;
                _server = server;
                _stream = tcp.GetStream();
            }

            public void Send(string line)
            {
                if (!_ws) return;

                try
                {
                    byte[] data = Encoding.ASCII.GetBytes(line);
                    SendWsFrame(0x1, data);
                    _server.Log?.Invoke($"→ {line}");
                }
                catch
                {
                    // клиент отвалился — чтение это заметит и удалит его
                }
            }

            private void SendWsFrame(byte opcode, byte[] payload)
            {
                var header = new List<byte>(10);
                header.Add((byte)(0x80 | opcode));   // FIN + opcode

                int len = payload.Length;
                if (len < 126)
                {
                    header.Add((byte)len);
                }
                else if (len <= 0xFFFF)
                {
                    header.Add(126);
                    header.Add((byte)(len >> 8));
                    header.Add((byte)(len & 0xFF));
                }
                else
                {
                    header.Add(127);
                    for (int i = 7; i >= 0; i--)
                        header.Add((byte)((long)len >> (8 * i)));
                }

                lock (_writeSync)
                {
                    byte[] h = header.ToArray();
                    _stream.Write(h, 0, h.Length);
                    if (len > 0) _stream.Write(payload, 0, len);
                }
            }

            public async Task RunAsync(CancellationToken ct)
            {
                try
                {
                    // Ждём HTTP Upgrade (LogHX/JTDX и т.п. — WebSocket-клиенты).
                    using var hsCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    hsCts.CancelAfter(TimeSpan.FromSeconds(5));

                    string? request = await ReadHttpRequestAsync(hsCts.Token).ConfigureAwait(false);
                    if (request == null || !DoHandshake(request))
                        return;

                    _ws = true;
                    _server.SendSnapshot(this);

                    while (!ct.IsCancellationRequested)
                    {
                        if (!await ReadFrameAsync(ct).ConfigureAwait(false))
                            break;
                    }
                }
                catch
                {
                }
                finally
                {
                    Close();
                    _server.RemoveClient(this);
                }
            }

            private async Task<string?> ReadHttpRequestAsync(CancellationToken ct)
            {
                var bytes = new List<byte>(512);
                byte[] one = new byte[1];

                while (bytes.Count < 8192)
                {
                    int n = await _stream.ReadAsync(one.AsMemory(0, 1), ct).ConfigureAwait(false);
                    if (n <= 0) return null;

                    bytes.Add(one[0]);

                    int c = bytes.Count;
                    if (c >= 4 &&
                        bytes[c - 4] == (byte)'\r' && bytes[c - 3] == (byte)'\n' &&
                        bytes[c - 2] == (byte)'\r' && bytes[c - 1] == (byte)'\n')
                        break;
                }

                return Encoding.ASCII.GetString(bytes.ToArray());
            }

            private bool DoHandshake(string request)
            {
                if (!request.StartsWith("GET ", StringComparison.OrdinalIgnoreCase))
                    return false;

                string? key = null;
                foreach (string line in request.Replace("\r\n", "\n").Split('\n'))
                {
                    int colon = line.IndexOf(':');
                    if (colon <= 0) continue;

                    if (line[..colon].Trim().Equals("Sec-WebSocket-Key", StringComparison.OrdinalIgnoreCase))
                    {
                        key = line[(colon + 1)..].Trim();
                        break;
                    }
                }

                if (string.IsNullOrEmpty(key))
                    return false;

                using var sha1 = SHA1.Create();
                string accept = Convert.ToBase64String(
                    sha1.ComputeHash(Encoding.ASCII.GetBytes(key + WsGuid)));

                string response =
                    "HTTP/1.1 101 Switching Protocols\r\n" +
                    "Upgrade: websocket\r\n" +
                    "Connection: Upgrade\r\n" +
                    "Sec-WebSocket-Accept: " + accept + "\r\n\r\n";

                byte[] data = Encoding.ASCII.GetBytes(response);
                lock (_writeSync) _stream.Write(data, 0, data.Length);
                return true;
            }

            private async Task<bool> ReadFrameAsync(CancellationToken ct)
            {
                byte[] h = new byte[2];
                if (!await ReadExactAsync(h, 2, ct).ConfigureAwait(false)) return false;

                bool fin = (h[0] & 0x80) != 0;
                int opcode = h[0] & 0x0F;
                bool masked = (h[1] & 0x80) != 0;
                long len = h[1] & 0x7F;

                if (len == 126)
                {
                    byte[] e = new byte[2];
                    if (!await ReadExactAsync(e, 2, ct).ConfigureAwait(false)) return false;
                    len = (e[0] << 8) | e[1];
                }
                else if (len == 127)
                {
                    byte[] e = new byte[8];
                    if (!await ReadExactAsync(e, 8, ct).ConfigureAwait(false)) return false;
                    len = 0;
                    for (int i = 0; i < 8; i++) len = (len << 8) | e[i];
                }

                if (len < 0 || len > 8 * 1024 * 1024) return false;

                byte[] mask = new byte[4];
                if (masked && !await ReadExactAsync(mask, 4, ct).ConfigureAwait(false)) return false;

                byte[] payload = new byte[(int)len];
                if (len > 0 && !await ReadExactAsync(payload, (int)len, ct).ConfigureAwait(false))
                    return false;

                if (masked)
                {
                    for (int i = 0; i < payload.Length; i++)
                        payload[i] ^= mask[i & 3];
                }

                switch (opcode)
                {
                    case 0x1: // text
                    case 0x0: // continuation
                        _framePayload.AddRange(payload);
                        if (fin)
                        {
                            string text = Encoding.ASCII.GetString(_framePayload.ToArray());
                            _framePayload.Clear();
                            _rx.Append(text);

                            while (true)
                            {
                                string all = _rx.ToString();
                                int semi = all.IndexOf(';');
                                if (semi < 0) break;

                                string cmd = all[..(semi + 1)];
                                _rx.Remove(0, semi + 1);
                                _server.OnCommand(this, cmd);
                            }
                        }
                        break;

                    case 0x8: // close
                        return false;

                    case 0x9: // ping -> pong
                        SendWsFrame(0xA, payload);
                        break;

                    default:
                        // pong / binary (аудио) — игнорируем
                        break;
                }

                return true;
            }

            private async Task<bool> ReadExactAsync(byte[] buf, int count, CancellationToken ct)
            {
                int off = 0;
                while (off < count)
                {
                    int n = await _stream.ReadAsync(buf.AsMemory(off, count - off), ct)
                                         .ConfigureAwait(false);
                    if (n <= 0) return false;
                    off += n;
                }
                return true;
            }

            public void Close()
            {
                try { _stream.Dispose(); } catch { }
                try { _tcp.Dispose(); } catch { }
            }
        }
    }
}
