using System;
using System.Globalization;
using System.Windows.Data;

namespace VideoRetentionPro.Presentation.Converters;

public class BooleanToStringConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool isTrue = value is true;
        var param = parameter?.ToString() ?? "Sí|No";
        var parts = param.Split('|');

        var trueStr = parts.Length > 0 ? parts[0] : "Sí";
        var falseStr = parts.Length > 1 ? parts[1] : "No";

        return isTrue ? trueStr : falseStr;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}
