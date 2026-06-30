using System;
using System.Globalization;
using System.IO;
using System.Windows.Data;
using System.Windows.Media.Imaging;

namespace SiteBuilderApp
{
    public class FileFolderIconConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value == null) return null;

            string path = value.ToString();
            string exeFolder = AppDomain.CurrentDomain.BaseDirectory;
            string iconPath;

            if (Directory.Exists(path))
                iconPath = System.IO.Path.Combine(exeFolder, "Resources", "folder.png");
            else if (File.Exists(path))
                iconPath = System.IO.Path.Combine(exeFolder, "Resources", "file.png");
            else
                return null;

            if (!File.Exists(iconPath))
                return null;

            try
            {
                // Создаём новый BitmapImage каждый раз
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad; // загружаем сразу
                bmp.CreateOptions = BitmapCreateOptions.DelayCreation;
                bmp.UriSource = new Uri(iconPath, UriKind.Absolute);
                bmp.EndInit();
                return bmp;
            }
            catch
            {
                return null;
            }
        }





        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}
