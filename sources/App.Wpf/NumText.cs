using System.Globalization;

namespace SdrWpf
{
    /// <summary>
    /// Форматирование чисел для интерфейса без «-0»: если значение после
    /// округления равно нулю, знак не выводится.
    /// </summary>
    internal static class NumText
    {
        public static string Format(double value, string format, int decimals,
                                    IFormatProvider? provider = null)
        {
            if (!double.IsNaN(value) && !double.IsInfinity(value))
            {
                double rounded = Math.Round(value, decimals, MidpointRounding.AwayFromZero);
                if (rounded == 0) value = 0.0;
            }

            string text = value.ToString(format, provider ?? CultureInfo.CurrentCulture);
            return StripZeroSign(text);
        }

        public static string FormatInvariant(double value, string format, int decimals)
            => Format(value, format, decimals, CultureInfo.InvariantCulture);

        private static string StripZeroSign(string text)
        {
            int i = 0;
            while (i < text.Length && (text[i] == ' ' || text[i] == '\u00A0')) i++;
            if (i >= text.Length) return text;

            char sign = text[i];
            if (sign != '-' && sign != '+' && sign != '\u2212') return text;

            bool sawDigit = false;
            for (int j = i + 1; j < text.Length; j++)
            {
                char c = text[j];
                if (c >= '0' && c <= '9')
                {
                    sawDigit = true;
                    if (c != '0') return text;
                }
                else if (c == '.' || c == ',' || c == ' ' || c == '\u00A0')
                {
                    sawDigit = true;
                }
                else
                {
                    break; // единицы измерения / суффикс
                }
            }

            return sawDigit ? text.Remove(i, 1) : text;
        }
    }
}
