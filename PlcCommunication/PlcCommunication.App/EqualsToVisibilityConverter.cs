using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace PlcCommunication.App
{
    public class EqualsToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value == null || parameter == null)
            {
                return Visibility.Collapsed;
            }

            string valueStr = value.ToString() ?? string.Empty;
            string parameterStr = parameter.ToString() ?? string.Empty;

            var parameters = parameterStr
                .Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Trim());

            if (parameters.Any(p => string.Equals(valueStr, p, StringComparison.OrdinalIgnoreCase)))
            {
                return Visibility.Visible;
            }

            return Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}
