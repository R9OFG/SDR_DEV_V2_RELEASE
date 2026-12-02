/*
 *  IniFile.cs
 *  
 *  SDR_DEV_WPF
 *  Version: 2.0.0 beta
 *  Modified: 02-12-2026
 *  
 *  Autor: R9OFG.RU https://r9ofg.ru/
 *  
 */

using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace SdrWpf
{
    /// <summary>Простой INI-файл рядом с приложением (SDR_DEV_WPF.ini).</summary>
    internal static class IniFile
    {
        private static readonly string FilePath =
            Path.Combine(AppContext.BaseDirectory, "SDR_DEV_WPF.ini");

        // INI должен быть Unicode (UTF-16 с BOM), иначе кириллица в именах устройств теряется.
        // ВАЖНО: файл никогда не удаляется — при другой кодировке содержимое перекодируется.
        static IniFile()
        {
            try
            {
                if (!File.Exists(FilePath))
                {
                    File.WriteAllText(FilePath, string.Empty, new UnicodeEncoding(false, true));
                    return;
                }

                byte[] bytes = File.ReadAllBytes(FilePath);
                bool hasBom = bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE;
                if (hasBom) return;

                string text = DecodeLegacy(bytes);

                // страховочная копия исходного файла
                try { File.Copy(FilePath, FilePath + ".bak", overwrite: true); } catch { }

                File.WriteAllText(FilePath, text, new UnicodeEncoding(false, true));
            }
            catch { }
        }

        // Чтение INI в "старой" кодировке без потери содержимого
        private static string DecodeLegacy(byte[] bytes)
        {
            // UTF-8 с BOM
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);

            // строгий UTF-8 (без BOM)
            try
            {
                return new UTF8Encoding(false, true).GetString(bytes);
            }
            catch { }

            // ANSI (в русской Windows — CP1251), если доступна
            try
            {
                return Encoding.GetEncoding(1251).GetString(bytes);
            }
            catch { }

            // в крайнем случае — байт-в-байт (Latin-1)
            return Encoding.Latin1.GetString(bytes);
        }

        [DllImport("kernel32", CharSet = CharSet.Unicode)]
        private static extern int GetPrivateProfileString(
            string section, string key, string def, StringBuilder retVal, int size, string filePath);

        [DllImport("kernel32", CharSet = CharSet.Unicode)]
        private static extern long WritePrivateProfileString(
            string section, string key, string val, string filePath);

        public static string Get(string section, string key, string def = "")
        {
            var sb = new StringBuilder(1024);
            GetPrivateProfileString(section, key, def, sb, sb.Capacity, FilePath);
            return sb.ToString();
        }

        public static int GetInt(string section, string key, int def)
            => int.TryParse(Get(section, key, def.ToString(CultureInfo.InvariantCulture)),
                NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : def;

        public static double GetDouble(string section, string key, double def)
            => double.TryParse(Get(section, key, def.ToString(CultureInfo.InvariantCulture)),
                NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : def;

        public static void Set(string section, string key, string value)
            => WritePrivateProfileString(section, key, value ?? string.Empty, FilePath);

        public static void Set(string section, string key, int value)
            => Set(section, key, value.ToString(CultureInfo.InvariantCulture));

        public static void Set(string section, string key, double value)
            => Set(section, key, value.ToString("0.###", CultureInfo.InvariantCulture));
    }
}
