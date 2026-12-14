/*
 * App.xaml.cs
 *
 * Author: R9OFG.RU
 * https://r9ofg.ru
 *
 * Modified: 14-12-2026
 *
 * Точка входа приложения: инициализация и защита от повторного запуска.
 */

using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SdrWpf
{
    public partial class App : Application
    {
        private const string MutexName = @"Global\{SDR_DEV_WPF}";
        private Mutex? _mutex;

        protected override void OnStartup(StartupEventArgs e)
        {
            DispatcherUnhandledException += (s, args) =>
            {
                LogError(args.Exception);
                MessageBox.Show("Ошибка приложения:\n\n" + args.Exception.Message,
                    "SDR-DEV", MessageBoxButton.OK, MessageBoxImage.Error);
                args.Handled = true;
            };

            AppDomain.CurrentDomain.UnhandledException += (s, args) =>
                LogError(args.ExceptionObject as Exception);

            // Запрет второго экземпляра
            _mutex = new Mutex(true, MutexName, out bool createdNew);
            if (!createdNew)
            {
                MessageBox.Show("SDR-DEV уже запущено.", "SDR-DEV",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }

            base.OnStartup(e);

            // скин применяем до создания окна, чтобы не было вспышки темной темы
            Skins.Apply(IniFile.Get("UI", "Skin", "Dark"));

            var window = new MainWindow();
            MainWindow = window;
            window.Show();
        }

        // Ползунки мышью:
        // - колесо: ±SmallChange (по умолчанию 1) за щелчок;
        // - клик по шкале: ±LargeChange (10) — штатное поведение Slider;
        // - перетаскивание бегунка работает штатно.
        private void Slider_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (sender is not Slider slider || !slider.IsEnabled) return;

            double step = slider.SmallChange;
            if (step <= 0) step = 1.0;

            int notches = e.Delta / 120;
            if (notches == 0) notches = e.Delta > 0 ? 1 : -1;

            double value = slider.Value + step * notches;
            slider.Value = Math.Clamp(value, slider.Minimum, slider.Maximum);
            e.Handled = true;
        }

        private static void LogError(Exception? ex)
        {
            if (ex == null) return;
            try
            {
                File.AppendAllText(
                    Path.Combine(AppContext.BaseDirectory, "SDR_DEV_WPF_error.log"),
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\r\n{ex}\r\n\r\n");
            }
            catch { }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { _mutex?.ReleaseMutex(); } catch { }
            _mutex?.Dispose();
            _mutex = null;

            base.OnExit(e);
        }
    }
}
