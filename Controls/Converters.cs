using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace PictureCurator.Controls
{
    /// <summary>
    /// Width of a filmstrip thumbnail at a fixed height, keeping the photo's aspect ratio.
    /// Until the thumbnail has loaded the cell uses a 3:2 landscape width.
    /// ConverterParameter = cell height in DIPs.
    /// </summary>
    public sealed class ThumbWidthConverter : IValueConverter
    {
        public const double MinWidth = 36, MaxWidthFactor = 2.2;

        public static double WidthFor(ImageSource img, double height)
        {
            if (img == null || img.Height <= 0 || img.Width <= 0) return Math.Round(height * 1.5);
            double w = height * img.Width / img.Height;
            return Math.Round(Math.Clamp(w, MinWidth, height * MaxWidthFactor));
        }

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            double h = 64;
            if (parameter != null) double.TryParse(parameter.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out h);
            return WidthFor(value as ImageSource, h);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    /// <summary>Helpers for drawing shortcuts as key caps.</summary>
    public static class KeyCaps
    {
        static readonly string[] Modifiers = { "Ctrl+", "Shift+", "Alt+", "Win+" };

        /// <summary>
        /// "Ctrl+Z" → { "Ctrl", "Z" }. Only the leading modifiers are split off (the order Gesture.Display writes
        /// them), so key names that contain a plus, such as "Num +" or "+", stay whole.
        /// </summary>
        public static string[] Split(string display)
        {
            if (string.IsNullOrWhiteSpace(display)) return new[] { "—" };
            var caps = new System.Collections.Generic.List<string>();
            string rest = display;
            bool found;
            do
            {
                found = false;
                foreach (var m in Modifiers)
                {
                    if (rest.Length > m.Length && rest.StartsWith(m, StringComparison.Ordinal))
                    {
                        caps.Add(m.Substring(0, m.Length - 1));
                        rest = rest.Substring(m.Length);
                        found = true;
                    }
                }
            } while (found);
            caps.Add(rest.Trim().Length > 0 ? rest.Trim() : rest);
            return caps.ToArray();
        }
    }
}
