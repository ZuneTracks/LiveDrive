using System;
using LiveDrive.Models;
using Windows.UI.Xaml.Data;

namespace LiveDrive.Helpers
{
    public sealed class FileGlyphConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language)
        {
            return FileTypes.GetGlyph(value as DriveItem);
        }

        public object ConvertBack(object value, Type targetType, object parameter, string language)
        {
            throw new NotSupportedException();
        }
    }
}
