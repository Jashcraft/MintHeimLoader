using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia.Data.Converters;

namespace MintHeimLoader.App.Converters;

/// <summary>True when a profile list row's name is the profile currently linked into Valheim.</summary>
public sealed class ActiveProfileConverter : IMultiValueConverter
{
    public static readonly ActiveProfileConverter Instance = new();

    /// <param name="values">The row's profile name, then the active profile's name.</param>
    public object Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture) =>
        values is [string name, string active] && name.Length > 0
        && string.Equals(name, active, StringComparison.Ordinal);
}
