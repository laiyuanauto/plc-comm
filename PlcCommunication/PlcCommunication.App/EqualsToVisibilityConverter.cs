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

            string valueStr = value.ToString();
            string parameterStr = parameter.ToString();

            if (string.Equals(valueStr, parameterStr, StringComparison.OrdinalIgnoreCase))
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
