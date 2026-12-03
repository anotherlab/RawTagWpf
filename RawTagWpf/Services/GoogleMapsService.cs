using System.Diagnostics;
using System.Globalization;
using RawTagWpf.Models;

namespace RawTagWpf.Services;

public static class GoogleMapsService
{
    public static Uri? CreateLocationUri(PhotoLocation? location)
    {
        if (location?.IsValid != true) return null;
        var coordinates = string.Create(CultureInfo.InvariantCulture, $"{location.Latitude:0.########},{location.Longitude:0.########}");
        return new Uri($"https://www.google.com/maps/search/?api=1&query={Uri.EscapeDataString(coordinates)}");
    }

    public static void OpenInDefaultBrowser(Uri uri)
    {
        using var process = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }
}
