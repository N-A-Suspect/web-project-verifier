using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Markup; // Нужно добавить это

namespace SiteBuilderApp
{
    // Добавляем наследование от MarkupExtension
    public class HeaderWidthConverter : MarkupExtension, IValueConverter
    {
        // Этот метод позволяет использовать класс напрямую в {local:HeaderWidthConverter}
        public override object ProvideValue(IServiceProvider serviceProvider)
        {
            return this;
        }

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is double width)
            {
                // Вычитаем примерно 40-50 пикселей для кнопок справа
                double result = width - 45;
                return result > 0 ? result : 0;
            }
            return 200.0;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return null;
        }
    }
}