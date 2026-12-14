using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using VideoRetentionPro.Domain.DTOs;

namespace VideoRetentionPro.Presentation.Converters;

public class AnalysisStatusColorConverter : IValueConverter
{
    private static readonly SolidColorBrush GreenBrush = new(Color.FromRgb(22, 163, 74));   // #16A34A
    private static readonly SolidColorBrush BlueBrush = new(Color.FromRgb(37, 99, 235));    // #2563EB
    private static readonly SolidColorBrush RedBrush = new(Color.FromRgb(220, 38, 38));     // #DC2626
    private static readonly SolidColorBrush OrangeBrush = new(Color.FromRgb(217, 119, 6));  // #D97706
    private static readonly SolidColorBrush GrayBrush = new(Color.FromRgb(107, 114, 128));  // #6B7280

    static AnalysisStatusColorConverter()
    {
        GreenBrush.Freeze();
        BlueBrush.Freeze();
        RedBrush.Freeze();
        OrangeBrush.Freeze();
        GrayBrush.Freeze();
    }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is AnalysisStatus status)
        {
            return status switch
            {
                AnalysisStatus.Completed => GreenBrush,
                AnalysisStatus.Running => BlueBrush,
                AnalysisStatus.Failed => RedBrush,
                AnalysisStatus.Cancelled => OrangeBrush,
                _ => GrayBrush
            };
        }

        return GrayBrush;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}
