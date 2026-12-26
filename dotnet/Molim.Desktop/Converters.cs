using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Molim.Desktop;

/// <summary>Hides what is null, empty, zero or false; with the parameter "not" the other way round.</summary>
internal sealed class ShowConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var something = value switch { null => false, bool b => b, string s => s.Length > 0, int n => n > 0, _ => true };
        return something != (parameter is "not") ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>The space around a line in a list, with its indent.</summary>
internal sealed class IndentConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => new Thickness(8 + (double)value!, 5, 8, 5);

    public object ConvertBack(object value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>An image from the bytes of its file; nothing when they are no image.</summary>
internal sealed class ImageConverter : IValueConverter
{
    // Somebody's own cover.jpg can be a very large picture.
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is byte[] file ? Pictures.Decode(file, 600) : null;

    public object ConvertBack(object value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
