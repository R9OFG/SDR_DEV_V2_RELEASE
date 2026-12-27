/*
 * ParamsWindow.xaml.cs
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 14-12-2026
 *
 * Окно параметров SDR (служебные настройки и команды).
 */

using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace SdrWpf
{
    /// <summary>
    /// Отдельное окно с параметрами SDR (блоки «ПАРАМЕТРЫ» и «КОРРЕКЦИИ»).
    /// Сами карточки остаются в MainWindow (их обработчики и имена живут там),
    /// окно лишь временно их hosting-ит — поэтому логика не дублируется.
    /// Размер и положение запоминаются в INI.
    /// </summary>
    public partial class ParamsWindow : Window
    {
        private const string Section = "ParamsWindow";

        public ParamsWindow()
        {
            InitializeComponent();
            RestoreFromIni();
            Closing += ParamsWindow_Closing;

            // F1/F2/F3 работают и когда активно это окно: F2 закроет его.
            PreviewKeyDown += (_, e) =>
            {
                if (Owner is MainWindow mw && mw.HandleHotkey(e.Key))
                    e.Handled = true;
            };
        }

        public StackPanel ContentHost => Host;

        public event Action? SaveSettingsRequested;
        public event Action? LoadSettingsRequested;

        public void SetSettingsButtonsEnabled(bool enabled)
        {
            if (BtnSaveSettings != null) BtnSaveSettings.IsEnabled = enabled;
            if (BtnLoadSettings != null) BtnLoadSettings.IsEnabled = enabled;
        }

        private void BtnSaveSettings_Click(object sender, RoutedEventArgs e)
            => SaveSettingsRequested?.Invoke();

        private void BtnLoadSettings_Click(object sender, RoutedEventArgs e)
            => LoadSettingsRequested?.Invoke();

        private void RestoreFromIni()
        {
            double w = IniFile.GetDouble(Section, "Width", 440);
            double h = IniFile.GetDouble(Section, "Height", 760);
            if (w >= MinWidth) Width = w;
            if (h >= MinHeight) Height = h;

            double left = IniFile.GetDouble(Section, "Left", double.NaN);
            double top = IniFile.GetDouble(Section, "Top", double.NaN);

            if (!double.IsNaN(left) && !double.IsNaN(top))
            {
                // Не даем окну уехать за пределы виртуального экрана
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

        private void ParamsWindow_Closing(object? sender, CancelEventArgs e)
        {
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
