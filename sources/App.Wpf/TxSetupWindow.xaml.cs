/*
 * TxSetupWindow.xaml.cs
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 14-12-2026
 *
 * Окно настройки передачи: мощность, полоса и контроль TX.
 */

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NAudio.CoreAudioApi;

namespace SdrWpf
{
    /// <summary>
    /// Окно настройки передатчика Travel-SDR.
    /// Этап 1: органы управления и обмен с МК; DSP подключается следующим этапом.
    /// </summary>
    public partial class TxSetupWindow : Window
    {
        private const string Section = "TxSetupWindow";

        private readonly Action<string> _sendCommand;
        private readonly Action? _uacSsbManualOn;
        private readonly Func<(bool Enabled, string DeviceId)>? _micBridgeState;
        private readonly Action<bool, string?>? _micBridgeChanged;
        private readonly List<MMDevice> _micDevices = new();
        private bool _micUiUpdating;
        private readonly DispatcherTimer _sendTimer;
        private readonly DispatcherTimer _pollTimer;
        private readonly DispatcherTimer _micVolTimer;
        private bool _micVolUpdating;
        private float _micVolLast = -1f;

        // Индикатор уровня микрофона (работает без передачи).
        private readonly DispatcherTimer _levelTimer;
        private MicLevelMonitor? _micLevel;
        private double _meterLevel;
        private double _meterPeak;
        private int _meterPeakHold;
        private readonly Dictionary<string, string> _pending = new();
        private readonly Dictionary<Slider, DateTime> _sliderEditAt = new();
        private bool _uiUpdating;
        private bool _connected;
        private bool _uiReady;
        private bool _twoToneLevelScaled;

        public TxSetupWindow(Action<string> sendCommand, Action? uacSsbManualOn = null,
                             Func<(bool Enabled, string DeviceId)>? micBridgeState = null,
                             Action<bool, string?>? micBridgeChanged = null)
        {
            InitializeComponent();

            _sendCommand = sendCommand;
            _uacSsbManualOn = uacSsbManualOn;
            _micBridgeState = micBridgeState;
            _micBridgeChanged = micBridgeChanged;

            RestoreFromIni();
            Closing += TxSetupWindow_Closing;
            Closed += (_, _) =>
            {
                _micVolTimer?.Stop();
                _levelTimer?.Stop();
                StopMicLevelMonitor();
                foreach (var d in _micDevices) d.Dispose();
                _micDevices.Clear();
            };

            // F1/F2/F3 работают и когда активно это окно (закрытие — своей же
            // клавишей, без переключения на главное окно).
            PreviewKeyDown += (_, e) =>
            {
                if (Owner is MainWindow mw && mw.HandleHotkey(e.Key))
                    e.Handled = true;
            };

            _sendTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            _sendTimer.Tick += (_, _) => FlushPending();

            _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _pollTimer.Tick += (_, _) =>
            {
                if (_connected) _sendCommand("@GET TXSTAT");
            };

            // Громкость микрофона: раз в 500 мс подтягиваем уровень из системы,
            // чтобы ползунок совпадал с настройкой Windows.
            _micVolTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _micVolTimer.Tick += (_, _) => SyncMicVolumeFromSystem();
            _micVolTimer.Start();

            // Индикатор уровня микрофона: ~30 кадров/с, независимо от PTT.
            _levelTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            _levelTimer.Tick += (_, _) => UpdateMicMeter();
            _levelTimer.Start();

            _uiUpdating = true;
            CmbHilbert.ItemsSource = new[] { "15", "31", "79" };
            CmbHilbert.SelectedIndex = 1;
            _uiUpdating = false;

            // Микрофонный мостик: список устройств записи и галка.
            // Галка при старте приложения всегда сброшена (MainWindow её не
            // запускает), но если окно открыли повторно — показываем факт.
            LoadMicDevices();
            _micUiUpdating = true;
            ChkMicBridge.IsChecked = micBridgeState?.Invoke().Enabled == true;
            _micUiUpdating = false;
            UpdateMicVolumeFromDevice();

            // Клик по дорожке слайдера: ±10 (для EQ/синхронизации Tag="1" — ±1).
            foreach (var slider in new[]
                     {
                         SldTone1Hz, SldTone1Lvl, SldTone2Hz, SldTone2Lvl,
                         SldBwHigh, SldSync, SldVoiceVol, SldEqLow, SldEqMid, SldEqHigh
                     })
            {
                slider.PreviewMouseLeftButtonDown += Slider_PreviewMouseLeftButtonDown;
            }

            _uiReady = true;
            UpdateLabels();
            UpdateTremoloAvailability();
        }

        // ---------------------------------------------------------------
        // Микрофонный мостик (микрофон ПК -> SDR UAC OUT)
        // ---------------------------------------------------------------
        private void LoadMicDevices()
        {
            // Старый захват уровня держит MMDevice, который сейчас заменим.
            StopMicLevelMonitor();

            _micUiUpdating = true;
            try
            {
                using var en = new MMDeviceEnumerator();
                string savedId = _micBridgeState?.Invoke().DeviceId ?? IniFile.Get("Mic", "DeviceId", "");

                // Устройство захвата самого SDR в список микрофонов не берём.
                var list = en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)
                             .Where(d => !d.FriendlyName.Contains("SDR", StringComparison.OrdinalIgnoreCase))
                             .ToList();

                foreach (var d in _micDevices) d.Dispose();
                _micDevices.Clear();
                _micDevices.AddRange(list);

                CmbMic.ItemsSource = list.Select(d => d.FriendlyName).ToList();

                int sel = list.FindIndex(d => d.ID == savedId);
                if (sel < 0)
                {
                    try
                    {
                        var def = en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
                        sel = list.FindIndex(d => d.ID == def.ID);
                    }
                    catch { }
                }
                if (sel < 0 && list.Count > 0) sel = 0;

                CmbMic.SelectedIndex = sel;
                CmbMic.IsEnabled = list.Count > 0;
            }
            catch (Exception ex)
            {
                CmbMic.ItemsSource = new[] { ex.Message };
                CmbMic.SelectedIndex = 0;
                CmbMic.IsEnabled = false;
            }
            finally
            {
                _micUiUpdating = false;
            }

            StartMicLevelMonitor();
        }

        private string? SelectedMicId()
        {
            int i = CmbMic.SelectedIndex;
            return (i >= 0 && i < _micDevices.Count) ? _micDevices[i].ID : null;
        }

        // ---------------------------------------------------------------
        // Индикатор уровня микрофона (без передачи)
        // ---------------------------------------------------------------
        private void StartMicLevelMonitor()
        {
            StopMicLevelMonitor();

            var mic = SelectedMicDevice();
            if (mic == null) return;

            try
            {
                _micLevel = new MicLevelMonitor(mic);
                _micLevel.Start();
            }
            catch
            {
                try { _micLevel?.Dispose(); } catch { }
                _micLevel = null;
            }
        }

        private void StopMicLevelMonitor()
        {
            var mon = _micLevel;
            _micLevel = null;
            if (mon == null) return;
            try { mon.Dispose(); } catch { }
        }

        private void UpdateMicMeter()
        {
            if (MicLevelMeter == null) return;

            var mon = _micLevel;
            float peak = mon?.Peak ?? 0f;
            float rms = mon?.Rms ?? 0f;

            // Шкала dBFS: -60..0 дБ -> 0..1.
            double lin = Math.Max(peak, rms);
            double db = 20.0 * Math.Log10(Math.Max(lin, 1e-6));
            double disp = Math.Clamp((db + 60.0) / 60.0, 0.0, 1.0);

            // Быстрая атака, спад ~150 мс, удержание пика ~400 мс.
            if (disp > _meterLevel) _meterLevel = disp;
            else _meterLevel += (disp - _meterLevel) * 0.20;

            if (disp >= _meterPeak)
            {
                _meterPeak = disp;
                _meterPeakHold = 0;
            }
            else if (++_meterPeakHold > 12)
            {
                _meterPeak = Math.Max(_meterLevel, _meterPeak - 0.015);
            }

            MicLevelMeter.SetLevel(_meterLevel, _meterPeak);
        }

        private void CmbMic_DropDownOpened(object? sender, EventArgs e)
        {
            LoadMicDevices();
            UpdateMicVolumeFromDevice();
        }

        private void CmbMic_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_micUiUpdating) return;

            string? id = SelectedMicId();
            if (!string.IsNullOrEmpty(id)) IniFile.Set("Mic", "DeviceId", id);

            // Если мостик уже включён — сразу переключаем его на новый микрофон.
            if (ChkMicBridge.IsChecked == true)
                _micBridgeChanged?.Invoke(true, id);

            UpdateMicVolumeFromDevice();
            StartMicLevelMonitor();
        }

        private void ChkMicBridge_Changed(object sender, RoutedEventArgs e)
        {
            if (_micUiUpdating) return;
            _micBridgeChanged?.Invoke(ChkMicBridge.IsChecked == true, SelectedMicId());
        }

        /// <summary>Обновить галку мостика после переключения по F1.</summary>
        public void RefreshMicBridgeState()
        {
            if (ChkMicBridge == null) return;
            _micUiUpdating = true;
            ChkMicBridge.IsChecked = _micBridgeState?.Invoke().Enabled == true;
            _micUiUpdating = false;
        }

        // ---------------------------------------------------------------
        // Громкость выбранного микрофона (синхронно с уровнем Windows)
        // ---------------------------------------------------------------
        private MMDevice? SelectedMicDevice()
        {
            int i = CmbMic.SelectedIndex;
            return (i >= 0 && i < _micDevices.Count) ? _micDevices[i] : null;
        }

        private void UpdateMicVolumeFromDevice()
        {
            var dev = SelectedMicDevice();
            if (dev == null)
            {
                SldMicVol.IsEnabled = false;
                TxtMicVol.Text = "—";
                LblMicVol.Text = $"{Loc.Instance.Text("MicVolume")}: —";
                return;
            }

            try
            {
                float v = dev.AudioEndpointVolume.MasterVolumeLevelScalar;
                _micVolLast = v;
                _micVolUpdating = true;
                SldMicVol.Value = Math.Round(v * 100);
                _micVolUpdating = false;
                SldMicVol.IsEnabled = true;
                UpdateMicVolumeText(v);
            }
            catch
            {
                SldMicVol.IsEnabled = false;
                TxtMicVol.Text = "—";
                LblMicVol.Text = $"{Loc.Instance.Text("MicVolume")}: —";
            }
        }

        private void SyncMicVolumeFromSystem()
        {
            if (!IsVisible || _micVolUpdating || SldMicVol.IsMouseCaptureWithin) return;

            var dev = SelectedMicDevice();
            if (dev == null) return;

            try
            {
                float v = dev.AudioEndpointVolume.MasterVolumeLevelScalar;
                if (Math.Abs(v - _micVolLast) > 0.01f)
                {
                    _micVolLast = v;
                    _micVolUpdating = true;
                    SldMicVol.Value = Math.Round(v * 100);
                    _micVolUpdating = false;
                    UpdateMicVolumeText(v);
                }
            }
            catch { }
        }

        private void SldMicVol_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_micVolUpdating || !_uiReady || SldMicVol == null) return;

            var dev = SelectedMicDevice();
            if (dev == null) return;

            try
            {
                float v = (float)(SldMicVol.Value / 100.0);
                dev.AudioEndpointVolume.MasterVolumeLevelScalar = v;
                _micVolLast = v;
                UpdateMicVolumeText(v);
            }
            catch { }
        }

        private void UpdateMicVolumeText(float v)
        {
            TxtMicVol.Text = $"{v * 100:0} %";
            LblMicVol.Text = Loc.Instance.Text("MicVolume");
        }

        /// <summary>Включить/выключить доступ к командам CAT.</summary>
        public void SetConnected(bool connected)
        {
            bool becameConnected = connected && !_connected;
            _connected = connected;
            ControlsHost.IsEnabled = connected;

            if (connected)
            {
                if (becameConnected)
                {
                    _sendCommand("@GET UACMON");
                    _sendCommand("@GET TXSTAT");
                }

                _pollTimer.Start();
            }
            else
            {
                _pollTimer.Stop();
                _sendTimer.Stop();
                _pending.Clear();
            }
        }

        /// <summary>
        /// Пауза опроса и приёма @TXSTAT на время массовой загрузки настроек
        /// (чтобы промежуточные ответы не перебивали поля), затем обновление из МК.
        /// </summary>
        public void SetExternalUpdate(bool active)
        {
            if (active)
            {
                _pollTimer.Stop();
                _sendTimer.Stop();
                _pending.Clear();
            }
            else if (_connected)
            {
                _sliderEditAt.Clear();
                _pollTimer.Start();
                _sendCommand("@GET UACMON");
                _sendCommand("@GET TXSTAT");
            }
        }

        /// <summary>Обработка ответов CAT, относящихся к этому окну.</summary>
        public void HandleCatMessage(string msg)
        {
            if (msg.StartsWith("@UACMON ", StringComparison.Ordinal))
            {
                string value = msg[8..].TrimEnd(';').Trim();
                if (value == "0" || value == "1")
                {
                    _uiUpdating = true;
                    ChkUacRedirect.IsChecked = (value == "1");
                    _uiUpdating = false;
                }
            }
            else if (msg.StartsWith("@TXSTAT ", StringComparison.Ordinal))
            {
                ApplyTxStat(msg[8..].TrimEnd(';'));
            }
        }

        private void ApplyTxStat(string payload)
        {
            if (!_uiReady) return;

            var values = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (string token in payload.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = token.IndexOf('=');
                if (eq <= 0) continue;
                if (int.TryParse(token[(eq + 1)..], out int v))
                    values[token[..eq]] = v;
            }

            int Get(string key, int def) => values.TryGetValue(key, out int v) ? v : def;

            _uiUpdating = true;

            bool uacSsb = Get("UACSB", 0) != 0;
            bool redirectWas = ChkUacRedirect.IsChecked == true;

            bool toneOn    = Get("TON", 0) != 0;
            bool tone2On   = Get("T2", 0) != 0;
            bool tremoloOn = Get("TMA", 0) != 0;

            // Тремоло имеет смысл только для одного тона.
            bool tremoloAllowed = toneOn && !tone2On;

            ChkTone.IsChecked    = toneOn;
            ChkNoise.IsChecked   = Get("NZ", 0) != 0;
            ChkTremolo.IsChecked = tremoloOn && tremoloAllowed;
            ChkTone2.IsChecked   = tone2On;
            ChkUacSsb.IsChecked  = uacSsb;
            ChkPwmTest.IsChecked = Get("PWMAMP", 0) != 0;
            ChkPhaseTest.IsChecked = Get("PHSTEST", 0) != 0;
            ChkRelayTest.IsChecked = Get("RLTEST", 0) != 0;
            if (uacSsb) ChkUacRedirect.IsChecked = false;

            // Не перебиваем слайдер, который пользователь сейчас тянет, и
            // ещё ~1 с после отпускания: иначе команда @SET ещё в очереди,
            // а @TXSTAT возвращает старое значение — ползунок «прыгает назад».
            bool CanApply(Slider s)
            {
                if (s.IsMouseCaptureWithin) return false;
                return !_sliderEditAt.TryGetValue(s, out var t) ||
                       (DateTime.Now - t).TotalMilliseconds > 1000;
            }

            if (CanApply(SldTone1Hz))  SldTone1Hz.Value  = Math.Clamp(Get("THZ", 1000), 100, 2400);
            if (CanApply(SldTone1Lvl)) SldTone1Lvl.Value = Math.Clamp(Get("TLV", 30), 1, 120);
            if (CanApply(SldTone2Hz))  SldTone2Hz.Value  = Math.Clamp(Get("T2HZ", 1900), 100, 2400);
            if (CanApply(SldTone2Lvl)) SldTone2Lvl.Value = Math.Clamp(Get("T2LV", 10), 1, 120);

            int hil = Get("HIL", 31);
            CmbHilbert.SelectedIndex = hil == 15 ? 0 : hil == 79 ? 2 : 1;

            if (CanApply(SldBwHigh)) SldBwHigh.Value = Math.Clamp(Get("BWH", 2800), 500, 3400);
            if (CanApply(SldSync))   SldSync.Value   = Math.Clamp(Get("SYN", 0), -60, 60);

            if (CanApply(SldVoiceVol)) SldVoiceVol.Value = Math.Clamp(Get("UVOL", 10), 0, 100);
            if (CanApply(SldEqLow))    SldEqLow.Value    = Math.Clamp(Get("EQL", 0), -12, 12);
            if (CanApply(SldEqMid))    SldEqMid.Value    = Math.Clamp(Get("EQM", 0), -12, 12);
            if (CanApply(SldEqHigh))   SldEqHigh.Value   = Math.Clamp(Get("EQH", 0), -12, 12);

            int amp  = Get("AMP", 0);
            int peak = Get("PEAK", 0);
            bool over = peak >= 255;   // огибающая упёрлась в потолок 255

            TxtEnvStat.Text = over
                ? $"A={amp}  MAX={peak}  {Loc.Instance.Text("EnvOver")}"
                : $"A={amp}  MAX={peak}";

            if (over)
                TxtEnvStat.Foreground = Brushes.OrangeRed;
            else
                TxtEnvStat.ClearValue(TextBlock.ForegroundProperty);

            _uiUpdating = false;

            // Если на устройстве тремоло осталось включённым при двух тонах —
            // снимаем его: с одним тоном оно снова станет доступным.
            if (tremoloOn && !tremoloAllowed)
                _sendCommand("@SET TMA 0");

            UpdateTremoloAvailability();

            // Вход UAC1 один: если он ушёл в SSB, диагностический ЦАП выключаем.
            if (uacSsb && redirectWas)
                _sendCommand("@SET UACMON 0");

            UpdateLabels();
        }

        private void QueueCommand(string name, int value)
            => QueueCommand(name, value.ToString(CultureInfo.InvariantCulture));

        private void QueueCommand(string name, string value)
        {
            if (!_connected) return;

            _pending[name] = value;
            _sendTimer.Stop();
            _sendTimer.Start();
        }

        private void FlushPending()
        {
            _sendTimer.Stop();
            if (!_connected)
            {
                _pending.Clear();
                return;
            }

            foreach (var pair in _pending)
                _sendCommand($"@SET {pair.Key} {pair.Value}");
            _pending.Clear();
        }

        private void Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            UpdateLabels();

            if (_uiUpdating || !_connected) return;

            if (sender is Slider edited)
                _sliderEditAt[edited] = DateTime.Now;

            if (ReferenceEquals(sender, SldSync))
            {
                QueueCommand("SYN", NumText.FormatInvariant(SldSync.Value / 10.0, "0.0", 1));
                return;
            }

            string? name = null;
            if (ReferenceEquals(sender, SldTone1Hz))       name = "THZ";
            else if (ReferenceEquals(sender, SldTone1Lvl)) name = "TLV";
            else if (ReferenceEquals(sender, SldTone2Hz))  name = "T2HZ";
            else if (ReferenceEquals(sender, SldTone2Lvl)) name = "T2LV";
            else if (ReferenceEquals(sender, SldBwHigh))   name = "BWH";
            else if (ReferenceEquals(sender, SldVoiceVol)) name = "UVOL";
            else if (ReferenceEquals(sender, SldEqLow))    name = "EQL";
            else if (ReferenceEquals(sender, SldEqMid))    name = "EQM";
            else if (ReferenceEquals(sender, SldEqHigh))   name = "EQH";

            if (name != null && sender is Slider slider)
                QueueCommand(name, (int)Math.Round(slider.Value));
        }

        private void UpdateLabels()
        {
            if (!_uiReady || TxtTone1Hz == null) return;

            TxtTone1Hz.Text  = $"{Math.Round(SldTone1Hz.Value)} Гц";
            TxtTone1Lvl.Text = $"{Math.Round(SldTone1Lvl.Value)}";
            TxtTone2Hz.Text  = $"{Math.Round(SldTone2Hz.Value)} Гц";
            TxtTone2Lvl.Text = $"{Math.Round(SldTone2Lvl.Value)}";
            TxtBwHigh.Text   = $"{Math.Round(SldBwHigh.Value)} Гц";
            TxtSync.Text     = NumText.Format(SldSync.Value / 10.0, "+0.0;-0.0;0.0", 1);
            TxtVoiceVol.Text = $"{NumText.Format(SldVoiceVol.Value, "0", 0)} %";
            TxtEqLow.Text    = NumText.Format(SldEqLow.Value, "+0;-0;0", 0);
            TxtEqMid.Text    = NumText.Format(SldEqMid.Value, "+0;-0;0", 0);
            TxtEqHigh.Text   = NumText.Format(SldEqHigh.Value, "+0;-0;0", 0);

            if (LblMicVol != null) LblMicVol.Text = Loc.Instance.Text("MicVolume");
        }

        private void ChkTone_Changed(object sender, RoutedEventArgs e)
        {
            if (_uiUpdating || !_connected) return;

            bool on = ChkTone.IsChecked == true;

            _uiUpdating = true;
            if (on)
            {
                ChkNoise.IsChecked = false;
                ChkUacSsb.IsChecked = false;
            }
            else
            {
                ChkTone2.IsChecked = false;
            }
            _uiUpdating = false;

            _sendCommand($"@SET TON {(on ? 1 : 0)}");
            if (ChkTone2.IsChecked != true) UpdateTwoToneLevel(false);
            UpdateTremoloAvailability();
        }

        private void ChkTone2_Changed(object sender, RoutedEventArgs e)
        {
            if (_uiUpdating || !_connected) return;

            bool on = ChkTone2.IsChecked == true;

            _uiUpdating = true;
            if (on)
            {
                ChkTone.IsChecked = true;
                ChkNoise.IsChecked = false;
                ChkUacSsb.IsChecked = false;
            }
            _uiUpdating = false;

            if (on)
            {
                // Сначала делим уровни, потом включаем второй тон — без всплеска.
                UpdateTwoToneLevel(true);
                _sendCommand("@SET T2 1");
            }
            else
            {
                // Сначала выключаем второй тон, потом возвращаем уровень.
                _sendCommand("@SET T2 0");
                UpdateTwoToneLevel(false);
            }

            UpdateTremoloAvailability();
        }

        // Двухтон: каждый тон получает половину уровня одиночного,
        // чтобы суммарная огибающая не уходила в потолок.
        // При выключении второго тона уровень первого возвращается (×2).
        private void UpdateTwoToneLevel(bool tone2On)
        {
            if (tone2On)
            {
                if (_twoToneLevelScaled) return;

                int half = Math.Max(1, (int)Math.Round(SldTone1Lvl.Value) / 2);
                SetToneLevels(half, half);
                _twoToneLevelScaled = true;
            }
            else if (_twoToneLevelScaled)
            {
                int level = Math.Min(120, (int)Math.Round(SldTone1Lvl.Value) * 2);
                SetToneLevels(level, (int)Math.Round(SldTone2Lvl.Value));
                _twoToneLevelScaled = false;
            }
        }

        // Установить уровни обоих тонов и отправить их в МК.
        private void SetToneLevels(int tone1, int tone2)
        {
            bool wasUpdating = _uiUpdating;
            _uiUpdating = true;
            SldTone1Lvl.Value = Math.Clamp(tone1, 1, 120);
            SldTone2Lvl.Value = Math.Clamp(tone2, 1, 120);
            _uiUpdating = wasUpdating;

            UpdateLabels();

            if (!_connected) return;
            _sendCommand($"@SET TLV {(int)Math.Round(SldTone1Lvl.Value)}");
            _sendCommand($"@SET T2LV {(int)Math.Round(SldTone2Lvl.Value)}");
        }

        private void ChkNoise_Changed(object sender, RoutedEventArgs e)
        {
            if (_uiUpdating || !_connected) return;

            bool on = ChkNoise.IsChecked == true;

            _uiUpdating = true;
            if (on)
            {
                ChkTone.IsChecked = false;
                ChkTone2.IsChecked = false;
                ChkUacSsb.IsChecked = false;
            }
            _uiUpdating = false;

            _sendCommand($"@SET NZ {(on ? 1 : 0)}");
            if (ChkTone2.IsChecked != true) UpdateTwoToneLevel(false);
            UpdateTremoloAvailability();
        }

        private void ChkTremolo_Changed(object sender, RoutedEventArgs e)
        {
            if (_uiUpdating || !_connected) return;
            _sendCommand($"@SET TMA {(ChkTremolo.IsChecked == true ? 1 : 0)}");
        }

        // Тремоло доступно только при одном включённом тоне.
        // Если оно станет недоступным, гасим его и на устройстве.
        private void UpdateTremoloAvailability()
        {
            bool allowed = ChkTone.IsChecked == true && ChkTone2.IsChecked != true;

            bool wasUpdating = _uiUpdating;
            _uiUpdating = true;
            ChkTremolo.IsEnabled = allowed;
            if (!allowed && ChkTremolo.IsChecked == true)
                ChkTremolo.IsChecked = false;
            _uiUpdating = wasUpdating;

            if (!allowed && !wasUpdating && _connected)
                _sendCommand("@SET TMA 0");
        }

        private void ChkUacSsb_Changed(object sender, RoutedEventArgs e)
        {
            if (_uiUpdating || !_connected) return;

            bool on = ChkUacSsb.IsChecked == true;

            _uiUpdating = true;
            if (on)
            {
                ChkTone.IsChecked = false;
                ChkTone2.IsChecked = false;
                ChkNoise.IsChecked = false;
                ChkUacRedirect.IsChecked = false;
            }
            _uiUpdating = false;

            if (ChkTone2.IsChecked != true) UpdateTwoToneLevel(false);

            UpdateTremoloAvailability();

            if (on)
            {
                // Пользователь включил маршрут сам — предупреждение не нужно.
                _uacSsbManualOn?.Invoke();
                _sendCommand("@SET UACSB 1");
                _sendCommand("@SET UACMON 0");
            }
            else
            {
                // Выкл, но автопуск по CAT PTT остаётся разрешённым (как uac3).
                _sendCommand("@SET UACAUTO 1");
            }
        }

        private void ChkUacRedirect_Changed(object sender, RoutedEventArgs e)
        {
            if (_uiUpdating || !_connected) return;

            bool on = ChkUacRedirect.IsChecked == true;

            _uiUpdating = true;
            if (on) ChkUacSsb.IsChecked = false;
            _uiUpdating = false;

            if (on) _sendCommand("@SET UACAUTO 1");
            _sendCommand($"@SET UACMON {(on ? 1 : 0)}");
        }

        private void ChkPwmTest_Changed(object sender, RoutedEventArgs e)
        {
            if (_uiUpdating || !_connected) return;
            _sendCommand($"@SET PWMAMP {(ChkPwmTest.IsChecked == true ? 1 : 0)}");
        }

        private void ChkPhaseTest_Changed(object sender, RoutedEventArgs e)
        {
            if (_uiUpdating || !_connected) return;
            _sendCommand($"@SET PHSTEST {(ChkPhaseTest.IsChecked == true ? 1 : 0)}");
        }

        private void ChkRelayTest_Changed(object sender, RoutedEventArgs e)
        {
            if (_uiUpdating || !_connected) return;
            _sendCommand($"@SET RLTEST {(ChkRelayTest.IsChecked == true ? 1 : 0)}");
        }

        private void CmbHilbert_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_uiUpdating || !_connected) return;
            if (CmbHilbert.SelectedItem is not string taps) return;

            _sendCommand($"@SET HIL {taps}");
        }

        // Клик по дорожке: ±10, для ползунков с Tag="1" (EQ, синхронизация) — ±1.
        private void Slider_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is not Slider slider) return;

            if (IsThumbClick(e.OriginalSource as DependencyObject)) return;

            if (slider.Template.FindName("PART_Track", slider) is not Track track ||
                track.Thumb == null)
                return;

            double span = track.ActualWidth - track.Thumb.ActualWidth;
            if (span <= 0) return;

            double step = 10.0;
            if (slider.Tag is string tag &&
                double.TryParse(tag, System.Globalization.NumberStyles.Any,
                                System.Globalization.CultureInfo.InvariantCulture,
                                out double tagStep) &&
                tagStep > 0.0)
                step = tagStep;

            Point p = e.GetPosition(slider);
            Point thumbTopLeft = track.Thumb.TranslatePoint(default, slider);
            bool toRight = p.X > thumbTopLeft.X + track.Thumb.ActualWidth / 2;

            slider.Value = toRight
                ? Math.Min(slider.Maximum, slider.Value + step)
                : Math.Max(slider.Minimum, slider.Value - step);

            e.Handled = true;
        }

        private static bool IsThumbClick(DependencyObject? d)
        {
            while (d != null)
            {
                if (d is Thumb) return true;
                d = VisualTreeHelper.GetParent(d);
            }

            return false;
        }

        private void RestoreFromIni()
        {
            double w = IniFile.GetDouble(Section, "Width", 460);
            double h = IniFile.GetDouble(Section, "Height", 760);
            if (w >= MinWidth) Width = w;
            if (h >= MinHeight) Height = h;

            double left = IniFile.GetDouble(Section, "Left", double.NaN);
            double top = IniFile.GetDouble(Section, "Top", double.NaN);

            if (!double.IsNaN(left) && !double.IsNaN(top))
            {
                // Не даём окну уехать за пределы виртуального экрана
                double minLeft = SystemParameters.VirtualScreenLeft - Width + 120;
                double maxLeft = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 120;
                double minTop = SystemParameters.VirtualScreenTop;
                double maxTop = SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 80;

                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = Math.Clamp(left, minLeft, maxLeft);
                Top = Math.Clamp(top, minTop, maxTop);
            }

            if (IniFile.Get(Section, "State") == "Maximized")
                WindowState = WindowState.Maximized;
        }

        private void TxSetupWindow_Closing(object? sender, CancelEventArgs e)
        {
            // Не оставлять тестовые сигналы включёнными после закрытия окна.
            if (_connected)
            {
                _sendCommand("@SET PWMAMP 0");
                _sendCommand("@SET PHSTEST 0");
                _sendCommand("@SET RLTEST 0");
            }

            _sendTimer.Stop();
            _pollTimer.Stop();

            Rect b = WindowState == WindowState.Normal
                ? new Rect(Left, Top, Width, Height)
                : RestoreBounds;

            if (b.Width > 0 && b.Height > 0)
            {
                IniFile.Set(Section, "Left", b.Left);
                IniFile.Set(Section, "Top", b.Top);
                IniFile.Set(Section, "Width", b.Width);
                IniFile.Set(Section, "Height", b.Height);
            }

            IniFile.Set(Section, "State", WindowState.ToString());
        }
    }
}
