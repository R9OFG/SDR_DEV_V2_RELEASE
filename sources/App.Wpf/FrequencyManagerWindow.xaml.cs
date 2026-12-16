/*
 * FrequencyManagerWindow.xaml.cs
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 14-12-2026
 *
 * Менеджер частот: списки, импорт myfreq.csv и EiBi.
 */

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace SdrWpf
{
    /// <summary>
    /// Менеджер частот: вкладка «Свои частоты» (myfreq.csv) и вкладка EiBi
    /// (сезонный файл расписаний eibispace.de). Двойной клик настраивает приемник.
    /// </summary>
    public partial class FrequencyManagerWindow : Window
    {
        public Func<uint, string, bool>? TuneRequested { get; set; }

        /// <summary>Текущая настройка приемника: частота на дисплее (кГц) и мода.</summary>
        public Func<(double FreqKhz, string Mode)>? CurrentState { get; set; }

        private sealed class MyFreqRow
        {
            public double FreqKhz { get; set; }
            public string Mode { get; set; } = "USB";
            public string Comment { get; set; } = "";
        }

        private sealed class EiBiRow : INotifyPropertyChanged
        {
            private bool _onAir;

            public double FreqKhz { get; init; }
            public string Time { get; init; } = "";
            public string Days { get; init; } = "";
            public string Itu { get; init; } = "";
            public string Station { get; init; } = "";
            public string Lang { get; init; } = "";

            public bool OnAir
            {
                get => _onAir;
                set
                {
                    if (_onAir == value) return;
                    _onAir = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(OnAir)));
                }
            }

            public event PropertyChangedEventHandler? PropertyChanged;
        }

        private readonly ObservableCollection<MyFreqRow> _my = new();
        private readonly ObservableCollection<EiBiRow> _eibi = new();
        private readonly ICollectionView _myView;
        private readonly ICollectionView _eibiView;
        private readonly DispatcherTimer _timer;
        private readonly DispatcherTimer _liveTimer;

        // Живое обновление полей «Свои частоты» без перезаписи ручного ввода.
        private bool _liveInit;
        private double _lastLiveKhz;
        private string _lastLiveMode = "";

        private readonly string _myCsv;
        private readonly string _eiBiCsv;
        private string _allLanguages = "";
        private string _mySearch = "";
        private bool _loading = true;

        public FrequencyManagerWindow()
        {
            InitializeComponent();

            // F1/F2/F3/ESC работают и здесь, не требуя фокуса главного окна.
            PreviewKeyDown += (_, e) =>
            {
                if (Owner is MainWindow mw && mw.HandleHotkey(e.Key))
                    e.Handled = true;
            };

            _myCsv = Path.Combine(AppContext.BaseDirectory, "myfreq.csv");
            _eiBiCsv = Path.Combine(AppContext.BaseDirectory, "eibi.csv");

            CmbMyMode.ItemsSource = new[] { "LSB", "USB", "CW", "AM", "FM" };
            CmbMyMode.SelectedIndex = 1;

            CmbEiBiHours.ItemsSource = new[] { 0, 1, 2, 3, 4, 6, 12 };
            CmbEiBiHours.SelectedIndex = 0;
            CmbEiBiHours.IsEnabled = false;

            _myView = CollectionViewSource.GetDefaultView(_my);
            _myView.Filter = FilterMyFreq;
            GridMy.ItemsSource = _myView;

            _eibiView = CollectionViewSource.GetDefaultView(_eibi);
            _eibiView.Filter = FilterEiBi;
            GridEiBi.ItemsSource = _eibiView;

            ApplyTexts();
            LoadMyFreq();
            LoadEiBiFromDisk(showErrors: false);

            RestoreWindowBounds();
            RestoreTab();
            RestoreFilters();

            _timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            _timer.Tick += (s, e) => UpdateOnAir();
            _timer.Start();

            // Частота и мода на вкладке «Свои частоты» меняются на лету.
            _liveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _liveTimer.Tick += (s, e) => LiveTick();
            _liveTimer.Start();

            Loc.Instance.PropertyChanged += OnLocChanged;
            Closed += (s, e) =>
            {
                SaveWindowBounds();
                _timer.Stop();
                _liveTimer.Stop();
                Loc.Instance.PropertyChanged -= OnLocChanged;
            };
        }

        /// <summary>
        /// Подставить в поля «Свои частоты» текущую настройку приемника:
        /// частоту с дисплея и моду. Вызывается при открытии менеджера.
        /// </summary>
        public void PrefillFromReceiver()
        {
            if (CurrentState == null) return;

            var (khz, mode) = CurrentState();
            _lastLiveKhz = khz;
            _lastLiveMode = mode;
            _liveInit = true;

            ApplyReceiverState(khz, mode, updateFreq: true, updateMode: true);
        }

        /// <summary>
        /// Живое обновление: если настройка/мода приемника изменились —
        /// подставляем их. Ручной ввод в поле не перебиваем.
        /// </summary>
        private void LiveTick()
        {
            if (CurrentState == null || !IsVisible) return;

            var (khz, mode) = CurrentState();

            bool freqChanged = !_liveInit || Math.Abs(khz - _lastLiveKhz) > 0.0005;
            bool modeChanged = !_liveInit ||
                !string.Equals(mode, _lastLiveMode, StringComparison.OrdinalIgnoreCase);

            bool freqEditing = TxtMyFreq.IsKeyboardFocusWithin;
            bool modeEditing = CmbMyMode.IsKeyboardFocusWithin || CmbMyMode.IsDropDownOpen;

            bool doFreq = freqChanged && !freqEditing;
            bool doMode = modeChanged && !modeEditing;

            if (doFreq) _lastLiveKhz = khz;
            if (doMode) _lastLiveMode = mode;

            ApplyReceiverState(khz, mode, doFreq, doMode);
            _liveInit = true;
        }

        private void ApplyReceiverState(double khz, string mode, bool updateFreq, bool updateMode)
        {
            if (updateFreq && khz >= 1000.0 && khz <= 29999.999)
                TxtMyFreq.Text = khz.ToString("0.###", CultureInfo.InvariantCulture);

            if (updateMode && !string.IsNullOrEmpty(mode))
            {
                for (int i = 0; i < CmbMyMode.Items.Count; i++)
                {
                    if (string.Equals(CmbMyMode.Items[i] as string, mode,
                                      StringComparison.OrdinalIgnoreCase))
                    {
                        CmbMyMode.SelectedIndex = i;
                        break;
                    }
                }
            }
        }

        // Какая вкладка была открыта — в INI
        private void RestoreTab()
        {
            int tab = Math.Clamp(IniFile.GetInt("FreqManager", "Tab", 0), 0, 1);
            Tabs.SelectedIndex = tab;
        }

        private void Tabs_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (_loading || Tabs == null) return;
            IniFile.Set("FreqManager", "Tab", Tabs.SelectedIndex);
        }

        // Ссылка на источник расписания
        private void ScheduleLink_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri)
                {
                    UseShellExecute = true
                });
            }
            catch
            {
                // нет браузера по умолчанию — молча игнорируем
            }

            e.Handled = true;
        }

        // Выбранный язык и «Сейчас ±» — в INI
        private void RestoreFilters()
        {
            string language = IniFile.Get("FreqManager", "Language", "");
            bool now = IniFile.GetInt("FreqManager", "NowOnly", 0) != 0;
            int hours = IniFile.GetInt("FreqManager", "NowHours", 0);

            ChkEiBiNow.IsChecked = now;
            CmbEiBiHours.IsEnabled = now;

            int hoursIndex = CmbEiBiHours.Items.IndexOf(hours);
            if (hoursIndex >= 0) CmbEiBiHours.SelectedIndex = hoursIndex;

            if (!string.IsNullOrEmpty(language))
            {
                int index = CmbEiBiLang.Items.IndexOf(language);
                if (index >= 0) CmbEiBiLang.SelectedIndex = index;
            }

            _loading = false;
            _eibiView.Refresh();
            UpdateOnAir();
        }

        // Положение и размер окна менеджера частот — в INI
        private void RestoreWindowBounds()
        {
            double w = IniFile.GetDouble("Window", "FreqMgrWidth", 940);
            double h = IniFile.GetDouble("Window", "FreqMgrHeight", 620);
            double x = IniFile.GetDouble("Window", "FreqMgrLeft", double.NaN);
            double y = IniFile.GetDouble("Window", "FreqMgrTop", double.NaN);

            Width = Math.Max(MinWidth, w);
            Height = Math.Max(MinHeight, h);

            if (double.IsNaN(x) || double.IsNaN(y)) return;

            // Не открываем окно за пределами экрана (например, после смены монитора)
            double vl = SystemParameters.VirtualScreenLeft;
            double vt = SystemParameters.VirtualScreenTop;
            double vr = vl + SystemParameters.VirtualScreenWidth;
            double vb = vt + SystemParameters.VirtualScreenHeight;

            double cx = x + Width / 2;
            double cy = y + 30;

            if (cx < vl || cx > vr || cy < vt || cy > vb) return;

            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = x;
            Top = y;
        }

        private void SaveWindowBounds()
        {
            Rect bounds = WindowState == WindowState.Normal
                ? new Rect(Left, Top, Width, Height)
                : RestoreBounds;

            if (double.IsNaN(bounds.Left) || double.IsNaN(bounds.Top)) return;

            IniFile.Set("Window", "FreqMgrLeft", bounds.Left);
            IniFile.Set("Window", "FreqMgrTop", bounds.Top);
            IniFile.Set("Window", "FreqMgrWidth", bounds.Width);
            IniFile.Set("Window", "FreqMgrHeight", bounds.Height);
        }

        private void OnLocChanged(object? sender, PropertyChangedEventArgs e) => ApplyTexts();

        private void ApplyTexts()
        {
            bool wasLoading = _loading;
            _loading = true;

            try
            {
                ColMyFreq.Header = Loc.Instance.Text("FreqKhz");
                ColMyMode.Header = Loc.Instance.Text("Mode");
                ColMyComment.Header = Loc.Instance.Text("Comment");

                ColEFreq.Header = Loc.Instance.Text("FreqKhz");
                ColETime.Header = Loc.Instance.Text("TimeUtc");
                ColEDays.Header = Loc.Instance.Text("Days");
                ColEItu.Header = Loc.Instance.Text("Itu");
                ColEStation.Header = Loc.Instance.Text("Station");
                ColELang.Header = Loc.Instance.Text("Language");

                string previous = CmbEiBiLang.SelectedItem as string ?? "";
                bool wasAll = previous.Length == 0 || previous == _allLanguages;

                _allLanguages = Loc.Instance.Text("AllLanguages");

                int index = CmbEiBiLang.SelectedIndex;
                CmbEiBiLang.Items.Remove(_allLanguages);
                CmbEiBiLang.Items.Insert(0, _allLanguages);

                if (wasAll) CmbEiBiLang.SelectedIndex = 0;
                else if (index >= 0 && index < CmbEiBiLang.Items.Count) CmbEiBiLang.SelectedIndex = index;
            }
            finally
            {
                _loading = wasLoading;
            }
        }

        // ==================================================================
        // Свои частоты
        // ==================================================================
        private void LoadMyFreq()
        {
            _my.Clear();

            try
            {
                if (!File.Exists(_myCsv))
                {
                    SeedDefaultMyFreq();
                    SaveMyFreq();
                    return;
                }

                foreach (string line in File.ReadAllLines(_myCsv))
                {
                    string[] parts = line.Split(';');

                    // как в STEP-2: ровно три поля, лишние — от ';' в комментарии
                    if (parts.Length < 3) continue;
                    if (!TryParseKhz(parts[0], out double khz)) continue;
                    if (!InRange(khz)) continue;

                    _my.Add(new MyFreqRow
                    {
                        FreqKhz = khz,
                        Mode = parts[1].Trim(),
                        Comment = parts[2].Trim()
                    });
                }
            }
            catch (Exception ex)
            {
                ShowError(ex);
            }
        }

        private void SeedDefaultMyFreq()
        {
            (double Khz, string Mode, string Comment)[] defaults =
            {
                (1840, "USB", "160m FT8"),
                (3573, "USB", "80m FT8"),
                (7074, "USB", "40m FT8"),
                (10136, "USB", "30m FT8"),
                (14074, "USB", "20m FT8"),
                (18100, "USB", "17m FT8"),
                (21074, "USB", "15m FT8"),
                (24915, "USB", "12m FT8"),
                (28074, "USB", "10m FT8"),
            };

            foreach (var (khz, mode, comment) in defaults)
                _my.Add(new MyFreqRow { FreqKhz = khz, Mode = mode, Comment = comment });
        }

        private void SaveMyFreq()
        {
            try
            {
                var sb = new StringBuilder();

                foreach (var row in _my)
                {
                    sb.Append(row.FreqKhz.ToString("0.###", CultureInfo.InvariantCulture))
                      .Append(';').Append(row.Mode)
                      .Append(';').Append(row.Comment)
                      .Append('\n');
                }

                File.WriteAllText(_myCsv, sb.ToString(), new UTF8Encoding(true));
            }
            catch (Exception ex)
            {
                ShowError(ex);
            }
        }

        private void BtnAddMy_Click(object sender, RoutedEventArgs e)
        {
            if (!TryParseKhz(TxtMyFreq.Text, out double khz) || !InRange(khz))
            {
                MessageBox.Show(this, Loc.Instance.Text("FmNeedFreq"), Loc.Instance.Text("FreqManager"),
                                MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string comment = (TxtMyComment.Text ?? "").Replace(';', ',').Replace('\r', ' ').Replace('\n', ' ').Trim();

            if (comment.Length == 0)
            {
                MessageBox.Show(this, Loc.Instance.Text("FmNeedComment"), Loc.Instance.Text("FreqManager"),
                                MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string mode = CmbMyMode.SelectedItem as string ?? "USB";

            _my.Add(new MyFreqRow { FreqKhz = khz, Mode = mode, Comment = comment });
            SaveMyFreq();

            TxtMyFreq.Text = "";
            TxtMyComment.Text = "";
            // Снова подставляем текущую частоту/моду — удобно добавлять подряд.
            PrefillFromReceiver();
        }

        private void GridMy_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            DependencyObject? d = e.OriginalSource as DependencyObject;
            while (d != null && d is not DataGridRow)
                d = VisualTreeHelper.GetParent(d);

            if (d is DataGridRow row)
            {
                row.IsSelected = true;
                GridMy.SelectedItem = row.Item;
            }
        }

        private void GridMy_Delete_Click(object sender, RoutedEventArgs e)
        {
            if (GridMy.SelectedItem is not MyFreqRow row) return;

            var answer = MessageBox.Show(this, Loc.Instance.Text("FmDeleteAsk"), Loc.Instance.Text("FreqManager"),
                                         MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (answer != MessageBoxResult.Yes) return;

            _my.Remove(row);
            SaveMyFreq();
        }

        private void GridMy_MoveUp_Click(object sender, RoutedEventArgs e) => MoveMyRow(-1);

        private void GridMy_MoveDown_Click(object sender, RoutedEventArgs e) => MoveMyRow(+1);

        private void MoveMyRow(int delta)
        {
            if (GridMy.SelectedItem is not MyFreqRow row) return;

            int index = _my.IndexOf(row);
            int target = index + delta;
            if (index < 0 || target < 0 || target >= _my.Count) return;

            _my.Move(index, target);
            SaveMyFreq();

            GridMy.SelectedItem = row;
            GridMy.ScrollIntoView(row);
        }

        private void TxtMySearch_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            _mySearch = (TxtMySearch.Text ?? "").Trim();
            _myView.Refresh();
        }

        private bool FilterMyFreq(object item)
        {
            if (item is not MyFreqRow row) return false;
            if (_mySearch.Length == 0) return true;

            return row.FreqKhz.ToString("0.###", CultureInfo.InvariantCulture)
                       .IndexOf(_mySearch, StringComparison.CurrentCultureIgnoreCase) >= 0
                || row.Mode.IndexOf(_mySearch, StringComparison.CurrentCultureIgnoreCase) >= 0
                || row.Comment.IndexOf(_mySearch, StringComparison.CurrentCultureIgnoreCase) >= 0;
        }

        private void GridMy_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (GridMy.SelectedItem is not MyFreqRow row) return;
            Tune(row.FreqKhz, row.Mode);
        }

        // ==================================================================
        // EiBi
        // ==================================================================
        private void LoadEiBiFromDisk(bool showErrors)
        {
            if (!File.Exists(_eiBiCsv))
            {
                if (showErrors)
                {
                    MessageBox.Show(this, Loc.Instance.Text("FmNoFile"), Loc.Instance.Text("FreqManager"),
                                    MessageBoxButton.OK, MessageBoxImage.Warning);
                }

                LblEiBiStatus.Text = "";
                return;
            }

            try
            {
                var rows = new List<EiBiRow>();
                var languages = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);

                string[] lines = File.ReadAllLines(_eiBiCsv);

                for (int i = 1; i < lines.Length; i++)
                {
                    string[] cells = lines[i].Split(';');
                    if (cells.Length < 6) continue;

                    if (!TryParseKhz(cells[0], out double khz)) continue;
                    if (khz < 1000.0 || khz > 30000.0) continue;

                    string lang = cells[5].Trim();

                    rows.Add(new EiBiRow
                    {
                        FreqKhz = khz,
                        Time = cells[1].Trim(),
                        Days = cells[2].Trim(),
                        Itu = cells[3].Trim(),
                        Station = cells[4].Trim(),
                        Lang = lang
                    });

                    if (lang.Length > 0) languages.Add(lang);
                }

                _eibi.Clear();
                foreach (var row in rows) _eibi.Add(row);

                FillLanguages(languages);
                UpdateOnAir();
                _eibiView.Refresh();

                LblEiBiStatus.Text = _eibi.Count.ToString(CultureInfo.CurrentCulture);
            }
            catch (Exception ex)
            {
                ShowError(ex);
            }
        }

        private void FillLanguages(IEnumerable<string> languages)
        {
            string previous = CmbEiBiLang.SelectedItem as string ?? "";

            CmbEiBiLang.SelectionChanged -= CmbEiBiLang_SelectionChanged;
            CmbEiBiLang.Items.Clear();
            CmbEiBiLang.Items.Add(_allLanguages);

            foreach (string lang in languages) CmbEiBiLang.Items.Add(lang);

            int index = CmbEiBiLang.Items.IndexOf(previous);
            CmbEiBiLang.SelectedIndex = index >= 0 ? index : 0;
            CmbEiBiLang.SelectionChanged += CmbEiBiLang_SelectionChanged;
        }

        private void CmbEiBiLang_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (!_loading)
            {
                string language = CmbEiBiLang.SelectedItem as string ?? "";
                IniFile.Set("FreqManager", "Language", language == _allLanguages ? "" : language);
            }

            _eibiView.Refresh();
            UpdateOnAir();
        }

        private void ChkEiBiNow_Changed(object sender, RoutedEventArgs e)
        {
            CmbEiBiHours.IsEnabled = ChkEiBiNow.IsChecked == true;

            if (!_loading)
                IniFile.Set("FreqManager", "NowOnly", ChkEiBiNow.IsChecked == true ? 1 : 0);

            _eibiView.Refresh();
        }

        private void CmbEiBiHours_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (!_loading && CmbEiBiHours.SelectedItem is int hours)
                IniFile.Set("FreqManager", "NowHours", hours);

            if (_eibiView != null) _eibiView.Refresh();
        }

        private bool FilterEiBi(object item)
        {
            if (item is not EiBiRow row) return false;

            string language = CmbEiBiLang?.SelectedItem as string ?? "";
            if (language.Length > 0 && language != _allLanguages &&
                !row.Lang.StartsWith(language, StringComparison.CurrentCultureIgnoreCase))
            {
                return false;
            }

            if (ChkEiBiNow?.IsChecked == true)
            {
                DateTime utc = DateTime.UtcNow;
                int now = utc.Hour * 60 + utc.Minute;
                int range = CmbEiBiHours?.SelectedItem is int hours ? hours : 0;

                bool hit = false;

                for (int offset = -range; offset <= range && !hit; offset++)
                {
                    int minute = ((now + offset * 60) % 1440 + 1440) % 1440;
                    hit = TimeInRange(row.Time, minute);
                }

                if (!hit) return false;
            }

            return true;
        }

        private void UpdateOnAir()
        {
            DateTime utc = DateTime.UtcNow;
            int now = utc.Hour * 60 + utc.Minute;

            foreach (var row in _eibi)
                row.OnAir = TimeInRange(row.Time, now) && DayMatches(row.Days, utc.DayOfWeek);
        }

        private async void BtnEiBiDownload_Click(object sender, RoutedEventArgs e)
        {
            BtnEiBiDownload.IsEnabled = false;
            LblEiBiStatus.Text = Loc.Instance.Text("FmDownloading");

            try
            {
                using var handler = new HttpClientHandler { CheckCertificateRevocationList = false };
                using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };

                byte[]? data = null;

                foreach (string url in EiBiCandidates())
                {
                    try
                    {
                        using var response = await http.GetAsync(url);
                        if (!response.IsSuccessStatusCode) continue;

                        data = await response.Content.ReadAsByteArrayAsync();
                        break;
                    }
                    catch
                    {
                        // пробуем следующий сезонный файл
                    }
                }

                if (data == null)
                {
                    MessageBox.Show(this, Loc.Instance.Text("FmNoServer"), Loc.Instance.Text("FreqManager"),
                                    MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                await File.WriteAllBytesAsync(_eiBiCsv, data);
                LoadEiBiFromDisk(showErrors: true);
            }
            catch (Exception ex)
            {
                ShowError(ex);
            }
            finally
            {
                BtnEiBiDownload.IsEnabled = true;
            }
        }

        private void BtnEiBiLocal_Click(object sender, RoutedEventArgs e) => LoadEiBiFromDisk(showErrors: true);

        private void GridEiBi_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (GridEiBi.SelectedItem is not EiBiRow row) return;

            // вещательные станции — AM; мода не меняется, если ее нет в списке
            Tune(row.FreqKhz, "");
        }

        // Адреса сезонных файлов EiBi: "a" — лето, "b" — зима (как в STEP-2)
        private static IEnumerable<string> EiBiCandidates()
        {
            DateTime now = DateTime.Now;
            int month = now.Month;

            bool winter = month >= 11 || month <= 3;
            int seasonYear = winter ? (month <= 3 ? now.Year - 1 : now.Year) : now.Year;

            string y0 = (seasonYear % 100).ToString("00", CultureInfo.InvariantCulture);
            string y1 = ((seasonYear - 1 + 100) % 100).ToString("00", CultureInfo.InvariantCulture);
            string y2 = ((seasonYear - 2 + 100) % 100).ToString("00", CultureInfo.InvariantCulture);

            string[] names = winter
                ? new[] { "b" + y0, "a" + y0, "b" + y1, "a" + y1 }
                : new[] { "a" + y0, "b" + y1, "a" + y1, "b" + y2 };

            foreach (string name in names)
            {
                yield return "https://eibispace.de/dx/sked-" + name + ".csv";
                yield return "http://eibispace.de/dx/sked-" + name + ".csv";
            }
        }

        // ==================================================================
        // Общее
        // ==================================================================
        private void Tune(double freqKhz, string mode)
        {
            uint hz = (uint)Math.Round(freqKhz * 1000.0);

            bool ok = TuneRequested?.Invoke(hz, mode) ?? false;

            if (!ok)
            {
                MessageBox.Show(this, Loc.Instance.Text("FmNoCat"), Loc.Instance.Text("FreqManager"),
                                MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private static bool TryParseKhz(string? text, out double khz)
        {
            khz = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;

            text = text.Trim().Replace(',', '.');

            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out khz) && khz > 0;
        }

        private static bool InRange(double khz) => khz >= 1000.0 && khz <= 29999.999;

        private static bool TimeInRange(string text, int nowMinutes)
        {
            if (string.IsNullOrEmpty(text)) return false;

            string[] parts = text.Trim().Split('-');
            if (parts.Length != 2) return false;

            if (!TryParseHHMM(parts[0], out int start)) return false;
            if (!TryParseHHMM(parts[1], out int stop)) return false;

            if (stop <= start) return nowMinutes >= start || nowMinutes < stop;

            return nowMinutes >= start && nowMinutes < stop;
        }

        private static bool TryParseHHMM(string text, out int minutes)
        {
            minutes = 0;
            text = text.Trim();

            if (text.Length != 4) return false;
            if (!int.TryParse(text.Substring(0, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out int h)) return false;
            if (!int.TryParse(text.Substring(2, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out int m)) return false;

            minutes = h * 60 + m;
            return true;
        }

        // Дни EiBi: пусто (ежедневно), "Mo-Fr", "SaSu", "Tu,Fr", "156", "irr"
        private static bool DayMatches(string days, DayOfWeek today)
        {
            if (string.IsNullOrEmpty(days)) return true;

            int day = today == DayOfWeek.Sunday ? 7 : (int)today;
            string[] names = { "Mo", "Tu", "We", "Th", "Fr", "Sa", "Su" };

            foreach (string rawPart in days.Split(','))
            {
                string part = rawPart.Trim();
                if (part.Length == 0) continue;

                int dash = part.IndexOf('-');

                if (dash > 0)
                {
                    int a = DayByName(part[..dash].Trim(), names);
                    int b = DayByName(part[(dash + 1)..].Trim(), names);

                    if (a > 0 && b > 0)
                    {
                        for (int x = a; ; x = (x % 7) + 1)
                        {
                            if (x == day) return true;
                            if (x == b) break;
                        }

                        continue;
                    }
                }

                int single = DayByName(part, names);
                if (single > 0)
                {
                    if (single == day) return true;
                    continue;
                }

                for (int i = 0; i + 1 < part.Length; i += 2)
                {
                    if (DayByName(part.Substring(i, 2), names) == day) return true;
                }

                foreach (char c in part)
                {
                    if (c >= '1' && c <= '7' && c - '0' == day) return true;
                }
            }

            return false;
        }

        private static int DayByName(string token, string[] names)
        {
            for (int i = 0; i < names.Length; i++)
            {
                if (string.Equals(token, names[i], StringComparison.OrdinalIgnoreCase)) return i + 1;
            }

            return 0;
        }

        private void ShowError(Exception ex)
        {
            MessageBox.Show(this, ex.Message, Loc.Instance.Text("FmErrors"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
