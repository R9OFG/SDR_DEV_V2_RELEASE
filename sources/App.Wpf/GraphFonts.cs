namespace SdrWpf
{
    /// <summary>
    /// Общие настройки шрифта подписей на графиках:
    /// метки статистики в углах и текст «точки курсора».
    /// </summary>
    public static class GraphFonts
    {
        public static bool Large { get; set; }

        public static float InfoSize => Large ? 14f : 10f;

        public static float LineHeight => Large ? 17f : 13f;
    }
}
