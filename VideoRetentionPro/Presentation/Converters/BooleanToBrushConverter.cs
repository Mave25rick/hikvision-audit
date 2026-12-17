using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace VideoRetentionPro.Presentation.Converters;

public class BooleanToBrushConverter : IValueConverter
{
    private static readonly ConcurrentDictionary<string, SolidColorBrush> BrushCache = new(StringComparer.OrdinalIgnoreCase);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool isTrue = value is true;
        var param = parameter?.ToString() ?? "#16A34A|#DC2626";
        var sepIndex = param.IndexOf('|');

        var trueHex = sepIndex >= 0 ? param[..sepIndex] : param;
        var falseHex = sepIndex >= 0 && sepIndex + 1 < param.Length ? param[(sepIndex + 1)..] : "#DC2626";

        var chosenHex = isTrue ? trueHex : falseHex;
        if (string.IsNullOrWhiteSpace(chosenHex))
            return Brushes.Transparent;

        return BrushCache.GetOrAdd(chosenHex, static hex =>
        {
            try
            {
                var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
                brush.Freeze();
                return brush;
            }
            catch
            {
                return Brushes.Transparent;
            }
        });
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}
