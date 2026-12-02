using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace DataUi.App.Views;

/// <summary>Resolves an icon resource key (see Styles/Icons.axaml) to its geometry.</summary>
public sealed class ResourceKeyToGeometryConverter : IValueConverter
{
    public static ResourceKeyToGeometryConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string key && Application.Current?.TryGetResource(key, null, out var resource) == true
            ? resource as Geometry
            : null;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
