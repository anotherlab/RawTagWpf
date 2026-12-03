using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.Jpeg;
using MetadataExtractor.IO;
using RawTagWpf.Models;
using MetadataDirectory = MetadataExtractor.Directory;

namespace RawTagWpf.Services;

public sealed class ImageCatalogService
{
    public const int ThumbnailSize = 280;
    private static readonly HashSet<string> RawExtensions =
    [
        with(StringComparer.OrdinalIgnoreCase),
        ".arw", ".dng", ".nef", ".cr2", ".cr3", ".raf", ".rw2"
    ];
    private static readonly HashSet<string> Extensions =
    [
        with(StringComparer.OrdinalIgnoreCase),
        ".jpg", ".jpeg", ".arw", ".dng", ".heic", ".heif", ".tif", ".tiff", ".png",
        ".nef", ".cr2", ".cr3", ".raf", ".rw2", ".webp", ".bmp", ".gif"
    ];
    private readonly XmpSidecarService _sidecars = new();

    public IReadOnlyList<ImageItem> Load(string folder, string pattern, bool readSidecars,
        CancellationToken cancellationToken, IProgress<string>? progress = null)
    {
        if (string.IsNullOrWhiteSpace(folder) || !System.IO.Directory.Exists(folder))
            throw new DirectoryNotFoundException("Choose an existing image folder.");
        var patterns = pattern.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (patterns.Length == 0 || patterns.Any(p => p.IndexOfAny(['/', '\\', ':']) >= 0))
            throw new ArgumentException("Enter a file pattern such as *.jpg, *.dng, or *.arw (separate patterns with ;).");

        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var searchPattern in patterns)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var path in System.IO.Directory.EnumerateFiles(folder, searchPattern, SearchOption.TopDirectoryOnly))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Extensions.Contains(Path.GetExtension(path))) paths.Add(path);
            }
        }
        var images = new List<ImageItem>(paths.Count);
        var progressTimer = Stopwatch.StartNew();
        foreach (var path in paths.Order(StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (images.Count == 0 || progressTimer.ElapsedMilliseconds >= 100 || images.Count == paths.Count - 1)
            {
                progress?.Report($"Reading metadata {images.Count + 1:N0} of {paths.Count:N0} · {Path.GetFileName(path)}");
                progressTimer.Restart();
            }
            // Catalogs hold metadata only. Visible cards request their previews separately.
            images.Add(ReadImage(path, readSidecars, loadThumbnail: false));
        }
        return [.. images.OrderBy(i => i.DisplayTime ?? DateTime.MaxValue).ThenBy(i => i.FileName, StringComparer.OrdinalIgnoreCase)];
    }

    public ImageItem ReadImage(string path, bool readSidecars, bool loadThumbnail = true)
    {
        IReadOnlyList<MetadataDirectory> directories = [];
        var warnings = new List<string>();
        try { directories = ImageMetadataReader.ReadMetadata(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ImageProcessingException
                                   or MetadataException or ArgumentException)
        {
            warnings.Add($"EXIF could not be read: {ex.Message}");
        }

        var time = ReadCaptureTime(directories);
        PhotoLocation? exifLocation = null;
        foreach (var gps in directories.OfType<GpsDirectory>())
        {
            try
            {
                var latitudeRef = gps.GetString(GpsDirectory.TagLatitudeRef)?.TrimEnd('\0').ToUpperInvariant();
                var longitudeRef = gps.GetString(GpsDirectory.TagLongitudeRef)?.TrimEnd('\0').ToUpperInvariant();
                if (latitudeRef is not ("N" or "S") || longitudeRef is not ("E" or "W")) continue;
                var coordinates = gps.GetGeoLocation();
                if (coordinates is not { } point) continue;
                double? altitude = gps.TryGetRational(GpsDirectory.TagAltitude, out var height)
                    && double.IsFinite(height.ToDouble()) && height.ToDouble() >= 0 ? height.ToDouble() : null;
                if (gps.TryGetInt32(GpsDirectory.TagAltitudeRef, out var reference) && reference == 1)
                    altitude = -altitude;
                var candidate = new PhotoLocation(point.Latitude, point.Longitude, altitude);
                if (candidate.IsValid) { exifLocation = candidate; break; }
            }
            catch (MetadataException) { /* An invalid GPS block does not make the image unreadable. */ }
        }

        var location = exifLocation;
        var locationSource = exifLocation is not null ? PhotoLocationSource.Exif : PhotoLocationSource.None;
        var displayTime = time;
        var hasSidecar = readSidecars && File.Exists(Path.ChangeExtension(path, ".xmp"));
        if (hasSidecar)
        {
            try
            {
                var (Location, CaptureTime) = _sidecars.Read(Path.ChangeExtension(path, ".xmp"));
                if (Location is { IsValid: true })
                {
                    location = Location;
                    locationSource = PhotoLocationSource.Xmp;
                }
                displayTime = CaptureTime ?? displayTime;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
            {
                warnings.Add($"XMP could not be read: {ex.Message}");
            }
        }

        var thumbnail = loadThumbnail ? ReadThumbnail(path, directories) : null;
        if (loadThumbnail && thumbnail is null) warnings.Add("No preview is available for this image.");
        var item = new ImageItem
        {
            FilePath = Path.GetFullPath(path), OriginalCaptureTime = time, ExifLocation = exifLocation,
            Thumbnail = thumbnail, ReadWarning = warnings.Count > 0 ? string.Join("\n", warnings) : null
        };
        item.SetDisplayedMetadata(location, displayTime, hasSidecar, locationSource);
        return item;
    }

    public BitmapSource? LoadThumbnail(string path)
    {
        try { return ReadThumbnail(path, ImageMetadataReader.ReadMetadata(path)); }
        catch (Exception ex) when (IsPreviewError(ex)) { return null; }
    }

    private static DateTime? ReadCaptureTime(IReadOnlyList<MetadataDirectory> directories)
    {
        foreach (var tag in new[] { ExifDirectoryBase.TagDateTimeOriginal, ExifDirectoryBase.TagDateTimeDigitized,
                     ExifDirectoryBase.TagDateTime })
        foreach (var directory in directories.OfType<ExifDirectoryBase>().Where(d => d is not GpsDirectory))
        {
            if (!directory.TryGetDateTime(tag, out var value)) continue;
            value = DateTime.SpecifyKind(value, DateTimeKind.Unspecified);
            var subsecondTag = tag == ExifDirectoryBase.TagDateTimeOriginal ? ExifDirectoryBase.TagSubsecondTimeOriginal
                : tag == ExifDirectoryBase.TagDateTimeDigitized ? ExifDirectoryBase.TagSubsecondTimeDigitized
                : ExifDirectoryBase.TagSubsecondTime;
            var subsecond = directory.GetString(subsecondTag)?.Trim().TrimEnd('\0');
            if (!string.IsNullOrEmpty(subsecond) && subsecond.All(char.IsAsciiDigit)
                && long.TryParse(subsecond[..Math.Min(7, subsecond.Length)].PadRight(7, '0'), out var ticks))
                value = value.AddTicks(ticks);
            return value;
        }
        return null;
    }

    private static BitmapSource? ReadThumbnail(string path, IReadOnlyList<MetadataDirectory> directories)
    {
        var orientation = directories.OfType<ExifIfd0Directory>().FirstOrDefault()
            is { } ifd && ifd.TryGetInt32(ExifDirectoryBase.TagOrientation, out var o) ? o : 1;
        try
        {
            using var file = File.OpenRead(path);
            var signature = new byte[4];
            var signatureLength = file.ReadAtLeast(signature, signature.Length, throwOnEndOfStream: false);
            file.Position = 0;
            if (signatureLength >= 2 && signature[0] == 0xff && signature[1] == 0xd8)
            {
                try
                {
                    foreach (var segment in JpegSegmentReader.ReadSegments(new SequentialStreamReader(file), [JpegSegmentType.App1]))
                    {
                        if (!ExifReader.StartsWithJpegExifPreamble(segment.Bytes)) continue;
                        // JPEG EXIF offsets are relative to this APP1 segment, not the image file.
                        var exif = new ExifReader().Extract(
                            new ByteArrayReader(segment.Bytes, baseOffset: ExifReader.JpegSegmentPreambleLength),
                            ExifReader.JpegSegmentPreambleLength);
                        using var segmentStream = new MemoryStream(segment.Bytes, writable: false);
                        var thumbnail = ReadEmbeddedThumbnail(segmentStream, exif, orientation, ExifReader.JpegSegmentPreambleLength);
                        if (thumbnail is not null) return thumbnail;
                    }
                }
                catch (Exception ex) when (IsPreviewError(ex)) { /* Try the full image below. */ }
            }
            else if (signature.AsSpan().SequenceEqual("II*\0"u8) || signature.AsSpan().SequenceEqual("MM\0*"u8)
                     || signature.AsSpan().SequenceEqual("II+\0"u8) || signature.AsSpan().SequenceEqual("MM\0+"u8))
            {
                // Sony ARW and DNG store their EXIF JPEG previews within the TIFF file itself.
                var thumbnail = ReadEmbeddedThumbnail(file, directories, orientation);
                if (thumbnail is not null) return thumbnail;
            }

            // Avoid invoking a full sensor-image RAW decoder just to show a small card.
            if (RawExtensions.Contains(Path.GetExtension(path))) return null;
            file.Position = 0;
            return Decode(file, orientation);
        }
        catch (Exception ex) when (IsPreviewError(ex)) { return null; }
    }

    private static BitmapSource? ReadEmbeddedThumbnail(Stream stream, IReadOnlyList<MetadataDirectory> directories,
        int orientation, int tiffOffset = 0)
    {
        foreach (var directory in directories.OfType<ExifDirectoryBase>())
        {
            long? offset = directory is ExifThumbnailDirectory thumb ? thumb.AdjustedThumbnailOffset
                : directory.TryGetInt64(ExifThumbnailDirectory.TagThumbnailOffset, out var start) ? start + tiffOffset : null;
            if (offset is not >= 0 || !directory.TryGetInt32(ExifThumbnailDirectory.TagThumbnailLength, out var length)
                || length is <= 0 or > 32 * 1024 * 1024) continue;
            try
            {
                if (offset > stream.Length - length) continue;
                stream.Position = offset.Value;
                var bytes = new byte[length];
                stream.ReadExactly(bytes);
                // These EXIF tags describe JPEG data. Skip invalid offsets and other encodings.
                if (!bytes.AsSpan().StartsWith(new byte[] { 0xff, 0xd8, 0xff })) continue;
                using var preview = new MemoryStream(bytes);
                return Decode(preview, orientation);
            }
            catch (Exception ex) when (IsPreviewError(ex)) { }
        }
        return null;
    }

    // WPF's FileFormatException derives from FormatException rather than IOException.
    private static bool IsPreviewError(Exception ex) => ex is FileFormatException or IOException or UnauthorizedAccessException
        or NotSupportedException or ArgumentException or InvalidOperationException or COMException
        or ImageProcessingException or MetadataException;

    private static BitmapSource Decode(Stream stream, int orientation)
    {
        var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        var width = frame.PixelWidth;
        var height = frame.PixelHeight;
        stream.Position = 0;
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        if (Math.Max(width, height) > ThumbnailSize)
        {
            if (width >= height) bitmap.DecodePixelWidth = ThumbnailSize;
            else bitmap.DecodePixelHeight = ThumbnailSize;
        }
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        var matrix = orientation switch
        {
            2 => new Matrix(-1, 0, 0, 1, 0, 0),
            3 => new Matrix(-1, 0, 0, -1, 0, 0),
            4 => new Matrix(1, 0, 0, -1, 0, 0),
            5 => new Matrix(0, 1, 1, 0, 0, 0),
            6 => new Matrix(0, 1, -1, 0, 0, 0),
            7 => new Matrix(0, -1, -1, 0, 0, 0),
            8 => new Matrix(0, -1, 1, 0, 0, 0),
            _ => Matrix.Identity
        };
        BitmapSource transformed = matrix.IsIdentity ? bitmap
            : new TransformedBitmap(bitmap, new MatrixTransform(matrix));
        var pixels = new FormatConvertedBitmap(transformed, PixelFormats.Pbgra32, null, 0);
        var stride = checked(pixels.PixelWidth * 4);
        var buffer = new byte[checked(stride * pixels.PixelHeight)];
        pixels.CopyPixels(buffer, stride, 0);
        // A BitmapImage retains its StreamSource, including a potentially large compressed
        // RAW preview buffer. Return independent thumbnail pixels instead of that object graph.
        var detached = BitmapSource.Create(pixels.PixelWidth, pixels.PixelHeight, 96, 96,
            PixelFormats.Pbgra32, null, buffer, stride);
        detached.Freeze();
        return detached;
    }
}
