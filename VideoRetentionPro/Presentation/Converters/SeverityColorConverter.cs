using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace VideoRetentionPro.Presentation.Converters;

public class SeverityColorConverter : IValueConverter
{
    private static readonly SolidColorBrush HighBrush = new(Color.FromRgb(220, 38, 38));      // Red #DC2626
    private static readonly SolidColorBrush MediumBrush = new(Color.FromRgb(217, 119, 6));    // Amber #D97706
    private static readonly SolidColorBrush LowBrush = new(Color.FromRgb(107, 114, 128));     // Gray #6B7280

    static SeverityColorConverter()
    {
        HighBrush.Freeze();
        MediumBrush.Freeze();
        LowBrush.Freeze();
    }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is string severity)
        {
            if (severity.Equals("Alta", StringComparison.OrdinalIgnoreCase))
                return HighBrush;
            if (severity.Equals("Media", StringComparison.OrdinalIgnoreCase))
                return MediumBrush;
        }

        return LowBrush;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}
