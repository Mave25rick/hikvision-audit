using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace VideoRetentionPro.Presentation.Converters;

public class BooleanToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool isTrue = value is true;
        var param = parameter?.ToString() ?? "#16A34A|#DC2626";
        var parts = param.Split('|');

        var trueHex = parts.Length > 0 ? parts[0] : "#16A34A";
        var falseHex = parts.Length > 1 ? parts[1] : "#DC2626";

        var chosenHex = isTrue ? trueHex : falseHex;
        try
        {
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(chosenHex));
        }
        catch
        {
            return Brushes.Transparent;
        }
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}
