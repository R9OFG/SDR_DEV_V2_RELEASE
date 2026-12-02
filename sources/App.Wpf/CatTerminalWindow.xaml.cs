/*
 *  CatTerminalWindow.xaml.cs
 *  
 *  SDR_DEV_WPF
 *  Version: 2.0.0 beta
 *  Modified: 02-12-2026
 *  
 *  Autor: R9OFG.RU https://r9ofg.ru/
 *  
 */

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SdrWpf
{
    public partial class CatTerminalWindow : Window
    {
        public Func<string, bool>? SendCommand { get; set; }

        private static readonly char[] WordDelimiters =
            { ' ', '\t', '\r', '\n', '[', ']', '>', ':', '(', ')', '{', '}', '=', '/', '\\', ';', ',' };

        public CatTerminalWindow()
        {
            InitializeComponent();

            RestoreWindowBounds();

            var menu = new ContextMenu();

            var clear = new MenuItem { Header = Loc.Instance.Text("Clear") };
            clear.Click += (s, e) => TxtLog.Clear();

            var copy = new MenuItem { Header = Loc.Instance.Text("Copy") };
            copy.Click += (s, e) =>
            {
                if (!string.IsNullOrEmpty(TxtLog.SelectedText))
                    Clipboard.SetText(TxtLog.SelectedText);
            };

            menu.Items.Add(clear);
            menu.Items.Add(new Separator());
            menu.Items.Add(copy);

            menu.Opened += (s, e) => copy.IsEnabled = TxtLog.SelectionLength > 0;
            TxtLog.ContextMenu = menu;

            Closed += (s, e) => SaveWindowBounds();
        }

        public void SetLines(IEnumerable<string> lines)
        {
            TxtLog.Text = string.Join(Environment.NewLine, lines);
            TxtLog.ScrollToEnd();
        }

        public void Append(string line)
        {
            TxtLog.AppendText(line + Environment.NewLine);
            TxtLog.ScrollToEnd();
        }

        // Выделение слова под курсором, как в WinForms; двойной клик ещё и копирует
        private void TxtLog_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            // клики по полосе прокрутки не перехватываем
            if (IsScrollBarClick(e.OriginalSource as DependencyObject)) return;

            SelectWordAtPoint(e.GetPosition(TxtLog));

            if (e.ClickCount >= 2 && !string.IsNullOrEmpty(TxtLog.SelectedText))
                Clipboard.SetText(TxtLog.SelectedText);

            e.Handled = true;
        }

        private static bool IsScrollBarClick(DependencyObject? d)
        {
            while (d != null)
            {
                if (d is System.Windows.Controls.Primitives.ScrollBar) return true;
                d = System.Windows.Media.VisualTreeHelper.GetParent(d);
            }

            return false;
        }

        private void SelectWordAtPoint(Point point)
        {
            string text = TxtLog.Text;
            if (string.IsNullOrEmpty(text)) return;

            int index = TxtLog.GetCharacterIndexFromPoint(point, snapToText: true);
            if (index < 0 || index >= text.Length) return;

            int start = index;
            int end = index;

            while (start > 0 && Array.IndexOf(WordDelimiters, text[start - 1]) < 0) start--;
            while (end < text.Length && Array.IndexOf(WordDelimiters, text[end]) < 0) end++;

            if (end > start) TxtLog.Select(start, end - start);
        }

        private void TxtCommand_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;

            SendCurrentCommand();
            e.Handled = true;
        }

        private void BtnSend_Click(object sender, RoutedEventArgs e) => SendCurrentCommand();

        private void SendCurrentCommand()
        {
            string cmd = (TxtCommand.Text ?? "").Trim();
            if (cmd.Length == 0) return;

            bool ok = SendCommand?.Invoke(cmd) ?? false;

            if (!ok)
            {
                Append($"{DateTime.Now:HH:mm:ss}  {Loc.Instance.Text("NotConnected")}");
                return;
            }

            Append($"{DateTime.Now:HH:mm:ss}  → {cmd}");
            TxtCommand.Clear();
            TxtCommand.Focus();
        }

        // Положение и размер окна терминала — в INI
        private void RestoreWindowBounds()
        {
            double w = IniFile.GetDouble("Window", "TermWidth", 720);
            double h = IniFile.GetDouble("Window", "TermHeight", 440);
            double x = IniFile.GetDouble("Window", "TermLeft", double.NaN);
            double y = IniFile.GetDouble("Window", "TermTop", double.NaN);

            Width = Math.Max(MinWidth, w);
            Height = Math.Max(MinHeight, h);

            if (double.IsNaN(x) || double.IsNaN(y)) return;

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

            IniFile.Set("Window", "TermLeft", bounds.Left);
            IniFile.Set("Window", "TermTop", bounds.Top);
            IniFile.Set("Window", "TermWidth", bounds.Width);
            IniFile.Set("Window", "TermHeight", bounds.Height);
        }
    }
}
