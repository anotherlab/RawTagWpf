using System.Globalization;

namespace RawTagWpf.Models;

public sealed record PhotoLocation(double Latitude, double Longitude, double? Altitude)
{
    // Cameras commonly use 0,0 as a placeholder when no GPS fix was obtained.
    public bool IsValid => double.IsFinite(Latitude) && double.IsFinite(Longitude)
        && Latitude is >= -90 and <= 90 && Longitude is >= -180 and <= 180
        && (Latitude != 0 || Longitude != 0);

    public override string ToString() => string.Create(CultureInfo.InvariantCulture,
        $"{Latitude:F6}, {Longitude:F6}{(Altitude is { } altitude ? $" · {altitude:F1} m" : "")}");
}
