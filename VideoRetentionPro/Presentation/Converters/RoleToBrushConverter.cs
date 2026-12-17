using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace VideoRetentionPro.Presentation.Converters;

public class RoleToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush AdminBrush = CreateFrozenBrush("#4F46E5");
    private static readonly SolidColorBrush OperatorBrush = CreateFrozenBrush("#2563EB");
    private static readonly SolidColorBrush UserBrush = CreateFrozenBrush("#64748B");

    private static SolidColorBrush CreateFrozenBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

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
