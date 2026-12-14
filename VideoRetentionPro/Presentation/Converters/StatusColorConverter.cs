using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace VideoRetentionPro.Presentation.Converters;

public class StatusColorConverter : IValueConverter
{
    private static readonly SolidColorBrush GreenBrush = new(Color.FromRgb(22, 163, 74));   // #16A34A
    private static readonly SolidColorBrush RedBrush = new(Color.FromRgb(220, 38, 38));     // #DC2626
    private static readonly SolidColorBrush GrayBrush = new(Color.FromRgb(107, 114, 128));  // #6B7280

    static StatusColorConverter()
    {
        GreenBrush.Freeze();
        RedBrush.Freeze();
        GrayBrush.Freeze();
    }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is bool isOnline)
        {
            return isOnline ? GreenBrush : RedBrush;
        }

        if (value is string statusText)
        {
            if (statusText.Equals("EN LÍNEA", StringComparison.OrdinalIgnoreCase))
                return GreenBrush;
            if (statusText.Equals("FUERA DE LÍNEA", StringComparison.OrdinalIgnoreCase))
                return RedBrush;
        }

        return GrayBrush;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}
