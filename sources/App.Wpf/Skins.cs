/*
 *  Skins.cs
 *  
 *  SDR_DEV_WPF
 *  Version: 2.0.0 beta
 *  Modified: 02-12-2026
 *  
 *  Autor: R9OFG.RU https://r9ofg.ru/
 *  
 */

using System.Windows;
using System.Windows.Media;

namespace SdrWpf
{
    /// <summary>
    /// Цветовые скины интерфейса (предустановки). Меняют кисти приложения,
    /// которые в разметке подключены через DynamicResource.
    /// </summary>
    internal static class Skins
    {
        public sealed record Skin(
            string Id,
            string NameKey,
            Color Bg,
            Color Panel,
            Color PanelAlt,
            Color Border,
            Color Text,
            Color Muted,
            Color Accent,
            Color AccentDark,
            Color Warn,
            Color RowAlt,
            Color Hover,
            Color Pressed);

        private static Color C(uint rgb)
            => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

        public static readonly Skin[] All =
        {
            new("Light", "SkinLight",
                C(0xF4F6FA), C(0xFFFFFF), C(0xE9EDF5), C(0xC9D2DF),
                C(0x1B2430), C(0x5D6B7E), C(0x189C79), C(0xC9EAE2), C(0xC0392B), C(0xEEF2F8),
                C(0xDDE3EE), C(0xCBD5E4)),

            new("Dark", "SkinDark",
                C(0x0E1015), C(0x151A23), C(0x1B2130), C(0x283044),
                C(0xE8EBF2), C(0x8B94A7), C(0x35D0A5), C(0x1E7F65), C(0xFF7A59), C(0x10141C),
                C(0x242C3D), C(0x2E3850)),

            new("Blue", "SkinBlue",
                C(0x050A18), C(0x0A1226), C(0x101B36), C(0x1D2D52),
                C(0xDCE7FF), C(0x8095C4), C(0x4D8DFF), C(0x1C3D78), C(0xFF7A59), C(0x0C1430),
                C(0x16244A), C(0x1E3160)),

            new("Green", "SkinGreen",
                C(0x021003), C(0x061A08), C(0x0A240E), C(0x13401A),
                C(0xC9FFD2), C(0x6FB77E), C(0x39D96B), C(0x14552A), C(0xFFB13B), C(0x071A0B),
                C(0x0C2E12), C(0x12401A)),
        };

        public static string CurrentId { get; private set; } = "Dark";

        public static Skin Current => Find(CurrentId);

        public static Skin Find(string? id)
            => All.FirstOrDefault(s => s.Id == id)
               ?? All.FirstOrDefault(s => s.Id == "Dark")
               ?? All[0];

        public static void Apply(string? id)
        {
            var skin = Find(id);
            CurrentId = skin.Id;

            var res = Application.Current?.Resources;
            if (res == null) return;

            res["BgColor"] = skin.Bg;
            res["PanelColor"] = skin.Panel;
            res["PanelAltColor"] = skin.PanelAlt;
            res["BorderColor"] = skin.Border;
            res["TextColor"] = skin.Text;
            res["MutedColor"] = skin.Muted;
            res["AccentColor"] = skin.Accent;
            res["AccentDarkColor"] = skin.AccentDark;
            res["WarnColor"] = skin.Warn;
            res["RowAltColor"] = skin.RowAlt;
            res["HoverColor"] = skin.Hover;
            res["PressedColor"] = skin.Pressed;

            res["BgBrush"] = new SolidColorBrush(skin.Bg);
            res["PanelBrush"] = new SolidColorBrush(skin.Panel);
            res["PanelAltBrush"] = new SolidColorBrush(skin.PanelAlt);
            res["BorderBrush"] = new SolidColorBrush(skin.Border);
            res["TextBrush"] = new SolidColorBrush(skin.Text);
            res["MutedBrush"] = new SolidColorBrush(skin.Muted);
            res["AccentBrush"] = new SolidColorBrush(skin.Accent);
            res["AccentDarkBrush"] = new SolidColorBrush(skin.AccentDark);
            res["WarnBrush"] = new SolidColorBrush(skin.Warn);
            res["RowAltBrush"] = new SolidColorBrush(skin.RowAlt);
            res["HoverBrush"] = new SolidColorBrush(skin.Hover);
            res["PressedBrush"] = new SolidColorBrush(skin.Pressed);
        }
    }
}
