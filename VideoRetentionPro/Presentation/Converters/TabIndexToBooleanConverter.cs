using System;
using System.Globalization;
using System.Windows.Data;

namespace VideoRetentionPro.Presentation.Converters;

/// <summary>
/// Convierte entre SelectedTabIndex (int) y el estado IsChecked (bool) de los RadioButtons del Sidebar.
/// </summary>
public class TabIndexToBooleanConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is int currentIndex && parameter != null && int.TryParse(parameter.ToString(), out var targetIndex))
        {
            return currentIndex == targetIndex;
        }
        return false;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is bool isChecked && isChecked && parameter != null && int.TryParse(parameter.ToString(), out var targetIndex))
        {
            return targetIndex;
        }
        return Binding.DoNothing;
    }
}
