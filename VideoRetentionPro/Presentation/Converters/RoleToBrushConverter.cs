using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace VideoRetentionPro.Presentation.Converters;

public class RoleToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush AdminBrush = new((Color)ColorConverter.ConvertFromString("#4F46E5"));
    private static readonly SolidColorBrush OperatorBrush = new((Color)ColorConverter.ConvertFromString("#2563EB"));
    private static readonly SolidColorBrush UserBrush = new((Color)ColorConverter.ConvertFromString("#64748B"));

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var role = value?.ToString() ?? "";
        if (role.Equals("Administrator", StringComparison.OrdinalIgnoreCase))
            return AdminBrush;
        if (role.Equals("Operator", StringComparison.OrdinalIgnoreCase))
            return OperatorBrush;

        return UserBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}
