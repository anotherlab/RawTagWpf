using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;

namespace RawTagWpf.Models;

public sealed class ImageItem : INotifyPropertyChanged
{
    private PhotoLocation? _location;
    private DateTime? _displayTime;
    private bool _hasSidecar;
    private PhotoLocationSource _locationSource;

    public required string FilePath { get; init; }
    public string FileName => Path.GetFileName(FilePath);
    public string SidecarPath => Path.ChangeExtension(FilePath, ".xmp");
    public DateTime? OriginalCaptureTime { get; init; }
    public PhotoLocation? ExifLocation { get; init; }
    public BitmapSource? Thumbnail { get; init; }
    public string? ReadWarning { get; init; }
    public bool HasLocation => Location?.IsValid == true;
    public PhotoLocationSource LocationSource => _locationSource;
    public bool IsLocationFromExif => HasLocation && LocationSource == PhotoLocationSource.Exif;
    public bool IsLocationFromXmp => HasLocation && LocationSource == PhotoLocationSource.Xmp;
    public PhotoLocation? Location => _location;
    public DateTime? DisplayTime => _displayTime;
    public string CaptureTimeText => DisplayTime?.ToString("yyyy-MM-dd  HH:mm:ss", CultureInfo.CurrentCulture)
        ?? "No EXIF capture time";
    public string LocationText => HasLocation ? Location!.ToString() : "No location";
    public string LocationSourceText => LocationSource switch
    {
        PhotoLocationSource.Exif => $"EXIF location: {LocationText}",
        PhotoLocationSource.Xmp => $"XMP sidecar location: {LocationText}",
        _ => "No location"
    };
    public string SidecarText => _hasSidecar ? "XMP sidecar" : "";
    public string Details => $"{FilePath}\n{CaptureTimeText}\n{LocationSourceText}"
        + (string.IsNullOrEmpty(ReadWarning) ? "" : $"\n{ReadWarning}");

    public void SetDisplayedMetadata(PhotoLocation? location, DateTime? time, bool hasSidecar,
        PhotoLocationSource locationSource)
    {
        _location = location;
        _displayTime = time;
        _hasSidecar = hasSidecar;
        _locationSource = location?.IsValid == true ? locationSource : PhotoLocationSource.None;
        foreach (var name in new[] { nameof(Location), nameof(HasLocation), nameof(DisplayTime),
                     nameof(CaptureTimeText), nameof(LocationText), nameof(SidecarText), nameof(Details),
                     nameof(LocationSource), nameof(IsLocationFromExif), nameof(IsLocationFromXmp), nameof(LocationSourceText) })
            OnPropertyChanged(name);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
