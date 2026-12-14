/*
 * CAT.cs
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 14-12-2026
 *
 * CAT-протокол трансивера (TS-2000/Kenwood).
 */

using System.Globalization;
using System.IO.Ports;
using System.Text;

namespace SDR_DEV_APP
{
    public class CAT
    {
        private SerialPort? _serialPort;
        private bool _isConnected;
        private volatile bool _pongReceived;
        private volatile bool _idReceived;
        private readonly StringBuilder _frameBuffer = new();

        public event Action<string>? MessageReceived;
        public event Action<bool>? ConnectionStateChanged;

        public bool IsConnected => _isConnected;

        /// <summary>Порт открылся, но устройство не ответило как SDR_DEV.</summary>
        public bool NotOurDevice { get; private set; }

        public void Connect(string portName, int baudRate = 115200)
        {
            if (_isConnected) Disconnect();

            NotOurDevice = false;
            _frameBuffer.Clear();

            try
            {
                _serialPort = new SerialPort(portName, baudRate, Parity.None, 8, StopBits.One)
                {
                    ReadTimeout = 200,
                    WriteTimeout = 1000,
                    DtrEnable = true,
                    RtsEnable = true
                };
                _serialPort.DataReceived += SerialPort_DataReceived;
                _serialPort.Open();

                System.Threading.Thread.Sleep(100);

                ReadAllAvailable();

                _isConnected = true;
                ConnectionStateChanged?.Invoke(true);

                // Проверка связи: устройство должно ответить @PONG на @PING
                _pongReceived = false;
                SendCommand("@PING");

                DateTime deadline = DateTime.UtcNow.AddSeconds(1.5);
                while (!_pongReceived && _isConnected && DateTime.UtcNow < deadline)
                    System.Threading.Thread.Sleep(20);

                if (!_pongReceived)
                {
                    NotOurDevice = true;
                    MessageReceived?.Invoke($"[CAT Error] {portName}: STM32 не отвечает (нет @PONG). Проверьте порт и питание.");
                    Disconnect();
                    return;
                }

                // Проверяем, что на порту именно наше устройство
                _idReceived = false;
                SendCommand("@ID");

                deadline = DateTime.UtcNow.AddSeconds(1.5);
                while (!_idReceived && _isConnected && DateTime.UtcNow < deadline)
                    System.Threading.Thread.Sleep(20);

                if (!_idReceived)
                {
                    NotOurDevice = true;
                    MessageReceived?.Invoke($"[CAT Error] {portName}: это не SDR_DEV (нет @ID SDR_DEV).");
                    Disconnect();
                    return;
                }

                // Запрос начального состояния устройства
                RequestInitialStates();
            }
            catch (UnauthorizedAccessException)
            {
                ClosePortQuietly();
                _isConnected = false;
                MessageReceived?.Invoke($"[CAT Error] Port {portName} is busy.");
                ConnectionStateChanged?.Invoke(false);
            }
            catch (IOException ex)
            {
                ClosePortQuietly();
                _isConnected = false;
                MessageReceived?.Invoke($"[CAT Error] STM32 not responding on {portName}: {ex.Message}");
                ConnectionStateChanged?.Invoke(false);
            }
            catch (Exception ex)
            {
                ClosePortQuietly();
                _isConnected = false;
                MessageReceived?.Invoke($"[CAT Error] {ex.Message}");
                ConnectionStateChanged?.Invoke(false);
            }
        }

        public void Disconnect()
        {
            ClosePortQuietly();
            _isConnected = false;
            ConnectionStateChanged?.Invoke(false);
        }

        // Закрытие порта без исключений
        private void ClosePortQuietly()
        {
            try
            {
                if (_serialPort != null)
                {
                    _serialPort.DataReceived -= SerialPort_DataReceived;
                    if (_serialPort.IsOpen) _serialPort.Close();
                }
            }
            catch { }

            try { _serialPort?.Dispose(); } catch { }

            _serialPort = null;
            _frameBuffer.Clear();
        }

        /// <summary>
        /// Отправляет сырую CAT/сервисную команду. Завершающий ';' добавляется автоматически.
        /// </summary>
        public void SendCommand(string cmd)
        {
            if (!_isConnected || _serialPort == null) return;
            if (string.IsNullOrWhiteSpace(cmd)) return;

            try
            {
                string frame = cmd.Trim();
                if (!frame.EndsWith(';')) frame += ";";

                byte[] data = Encoding.ASCII.GetBytes(frame);
                _serialPort.Write(data, 0, data.Length);
            }
            catch (Exception ex)
            {
                MessageReceived?.Invoke($"[TX Error] {ex.Message}");

                // Порт потерян (устройство перезагрузилось/отключилось) — закрываем соединение,
                // чтобы не сыпать ошибками в лог
                Disconnect();
            }
        }

        private void ReadAllAvailable()
        {
            if (_serialPort == null || !_serialPort.IsOpen) return;
            try
            {
                var start = DateTime.Now;
                var timeout = TimeSpan.FromMilliseconds(200);

                while (_serialPort.BytesToRead > 0 || (DateTime.Now - start) < timeout)
                {
                    if (_serialPort.BytesToRead > 0)
                    {
                        byte b = (byte)_serialPort.ReadByte();
                        ProcessByte(b);
                        start = DateTime.Now;
                    }
                    else
                    {
                        System.Threading.Thread.Sleep(5);
                    }
                }
            }
            catch { }
        }

        private void SerialPort_DataReceived(object sender, SerialDataReceivedEventArgs e)
        {
            if (_serialPort == null) return;
            try
            {
                while (_serialPort.BytesToRead > 0)
                {
                    byte b = (byte)_serialPort.ReadByte();
                    ProcessByte(b);
                }
            }
            catch { }
        }

        private void ProcessByte(byte b)
        {
            if (b == (byte)';')
            {
                if (_frameBuffer.Length > 0)
                {
                    string frame = _frameBuffer.ToString();
                    _frameBuffer.Clear();

                    // Признак жизни устройства
                    if (frame == "@PONG") _pongReceived = true;
                    else if (frame.StartsWith("@ID SDR_DEV", StringComparison.Ordinal)) _idReceived = true;

                    MessageReceived?.Invoke(frame);
                }
            }
            else if (b != 13 && b != 10) // Игнорируем CR/LF между кадрами
            {
                _frameBuffer.Append((char)b);
            }
        }

        #region Команды устройства (обертки)

        public void CmdTim8Pwm(bool on) => SendCommand($"@SET TIM8 {(on ? 1 : 0)}");
        public void CmdTim15Pwm(bool on) => SendCommand($"@SET TIM15 {(on ? 1 : 0)}");
        public void CmdSwapIQUAC(bool on) => SendCommand($"@SET SWAPIQ {(on ? 1 : 0)}");
        public void CmdSwapRotateENC(bool on) => SendCommand($"@SET SWAPENC {(on ? 1 : 0)}");
        public void CmdDcCorrection(bool on) => SendCommand($"@SET DC {(on ? 1 : 0)}");
        public void CmdAmpCorrection(bool on) => SendCommand($"@SET AMPC {(on ? 1 : 0)}");
        public void CmdAmpSet(float ratio) => SendCommand($"@SET AMP {ratio.ToString("F3", CultureInfo.InvariantCulture)}");
        public void CmdPhaseCorrection(bool on) => SendCommand($"@SET PHC {(on ? 1 : 0)}");
        public void CmdPhaseSet(float deg) => SendCommand($"@SET PH {deg.ToString("F4", CultureInfo.InvariantCulture)}");
        public void CmdAgcOutput(bool on) => SendCommand($"@SET AGC {(on ? 1 : 0)}");
        public void CmdNotch(bool on) => SendCommand($"@SET NOTCH {(on ? 1 : 0)}");
        public void CmdFreeTune(bool on) => SendCommand($"@SET FREE {(on ? 1 : 0)}");
        public void CmdPtt(bool on)
        {
            // @SET PTT сам включает/выключает TX и аренду надзора в прошивке,
            // поэтому отдельная команда TX;/RX; не нужна
            SendCommand(on ? "@SET PTT 1" : "@SET PTT 0");
        }
        public void CmdXtallFreqSet(uint hz) => SendCommand($"@SET XTAL {hz}");
        public void CmdSiDriverSet(uint value) => SendCommand($"@SET DRV 0x{value:X}");
        public void CmdLoFreqSet(uint hz) => SendCommand($"FA{hz:D11}");
        public void CmdModeSet(string mode)
        {
            string code = mode.ToUpperInvariant() switch
            {
                "LSB" => "1",
                "USB" => "2",
                "CW"  => "3",
                "FM"  => "4",
                "AM"  => "5",
                _     => "2"
            };
            SendCommand($"MD{code}");
        }
        public void CmdStatus(string type) => SendCommand($"@GET {type.ToUpperInvariant()}");
        public void CmdStat() => SendCommand("@STAT");
        public void CmdBandSet(int band) => SendCommand($"@SET BAND {band}");

        /// <summary>
        /// Запрашивает начальное состояние устройства.
        /// @STAT уже содержит частоту, моду и TX, поэтому отдельные FA;/MD;/IF; не нужны.
        /// </summary>
        public void RequestInitialStates()
        {
            SendCommand("@ID");
            SendCommand("@VER");
            SendCommand("@STAT");
        }

        #endregion
    }
}
