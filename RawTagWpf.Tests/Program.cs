using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;
using MetadataExtractor;
using MetadataExtractor.Formats.Xmp;
using RawTagWpf;
using RawTagWpf.Controls;
using RawTagWpf.Models;
using RawTagWpf.Services;

internal static class Program
{
    private static readonly XmpSidecarService Sidecars = new();
    private static readonly ImageCatalogService Catalog = new();
    private static readonly PhotoLocation Paris = new(48.8566666667, 2.3508333333, -12.345);
    private static readonly DateTime CaptureTime = new DateTime(2025, 7, 10, 22, 30, 12).AddMilliseconds(125);
    private static string _root = "";
    private static int _passed;

    [STAThread]
    public static int Main()
    {
        _root = Path.Combine(Path.GetTempPath(), "RawTagTests", Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(_root);
        var tests = new (string Name, Action Run)[]
        {
            ("Read ARW-style TIFF EXIF, signed altitude, subseconds, and embedded JPEG", ReadRaw),
            ("Read real JPEG EXIF and distinguish missing/placeholder GPS", ReadJpeg),
            ("Track EXIF versus XMP locations, including timestamp-only sidecars and live updates", LocationProvenance),
            ("Build Google Maps pin links with invariant coordinates and reject invalid locations", GoogleMapsLinks),
            ("Read JPEG thumbnails relative to their EXIF segment", JpegThumbnailOffsets),
            ("Fall back from corrupt thumbnails and keep loading unreadable previews", CorruptPreviews),
            ("Write Adobe XMP with GPS and +6-hour midnight rollover", WriteXmp),
            ("Apply zero, negative, and fractional time differences without accumulating adjustments", ConfigurableTimeDifference),
            ("Match source times using GPS state, sidecars, signed offsets, and deterministic ties", SourceTimeMatching),
            ("Enforce inclusive match windows after time correction and offer the requested minute steps", MatchWindowFiltering),
            ("Use invariant GPS and timestamp formats under non-English culture", InvariantCulture),
            ("Preserve Lightroom edits and unrelated RDF subjects", PreserveXmp),
            ("Repeat updates and reload without accumulating the time shift", Idempotent),
            ("Refuse missing timestamps, invalid locations, and deleted images", InvalidInputs),
            ("Preserve malformed existing sidecars on failure", MalformedSidecar),
            ("Remove stale altitude when the source has no altitude", MissingAltitude),
            ("Handle mixed-case globs, sort by capture time, and cancel loading", CatalogPatterns),
            ("Persist inputs and window geometry; recover from corrupt settings", SettingsRoundTrip),
            ("Exercise WPF selection, update buttons, XMP writing, filtering, and rendering", UiWorkflow),
            ("Select and reveal the nearest source while preserving destination multiselection", SourceMatchingUi),
            ("Open map context menus for the clicked image and disable unlocated images", LocationContextMenus),
            ("Bound thumbnail dimensions and release large compressed preview buffers", DetachedThumbnails),
            ("Bound the preview cache and cancel thumbnail requests", ThumbnailCache),
            ("Reuse completed previews when scrolling cancels their original request", CanceledPreviewCache),
            ("Recover previews after rebinding, hiding, unloading, and decoder failure", RecycledPreviewLifecycle),
            ("Keep a 1,200-file destination virtualized and responsive while scrolling and selecting", LargeDestination)
        };
        var failures = 0;
        foreach (var test in tests)
        {
            try { test.Run(); _passed++; Console.WriteLine($"PASS {test.Name}"); }
            catch (Exception ex) { failures++; Console.Error.WriteLine($"FAIL {test.Name}\n{ex}"); }
        }
        Console.WriteLine($"{_passed} passed; {failures} failed. Fixtures: {_root}");
        return failures == 0 ? 0 : 1;
    }

    private static void ReadRaw()
    {
        var path = Fixture("raw/DSC0001.ARW", true);
        var image = Catalog.ReadImage(path, false);
        Equal(CaptureTime, image.OriginalCaptureTime);
        Near(Paris.Latitude, image.ExifLocation!.Latitude);
        Near(Paris.Longitude, image.ExifLocation.Longitude);
        Near(-12.345, image.ExifLocation.Altitude!.Value);
        Check(image.Thumbnail is { IsFrozen: true }, "Embedded RAW preview not decoded/frozen.");
    }

    private static void ReadJpeg()
    {
        var path = Fixture("jpeg/phone.jpg", true, jpeg: true);
        var image = Catalog.ReadImage(path, false);
        Equal(CaptureTime, image.OriginalCaptureTime);
        Check(image.HasLocation && image.Thumbnail is not null, "JPEG metadata/preview unavailable.");
        Check(!Catalog.ReadImage(Fixture("jpeg/missing.arw", false), false).HasLocation, "Missing GPS marked located.");
        Check(!Catalog.ReadImage(Fixture("jpeg/zero.arw", true, zero: true), false).HasLocation, "0,0 placeholder marked located.");
        Check(new PhotoLocation(0, 20, null).IsValid, "Equator coordinate incorrectly rejected.");
        Check(new PhotoLocation(48, 0, null).IsValid, "Prime meridian incorrectly rejected.");
        Check(!new PhotoLocation(double.NaN, 2, null).IsValid && !new PhotoLocation(91, 2, null).IsValid, "Invalid coordinate accepted.");
    }

    private static void WriteXmp()
    {
        var image = Catalog.ReadImage(Fixture("write/DSC0002.arw", false), true);
        var bytes = File.ReadAllBytes(image.FilePath);
        Equal(CaptureTime.AddHours(6), Sidecars.Write(image, Paris));
        var document = XDocument.Load(image.SidecarPath);
        Equal("2025-07-11T04:30:12.125", Property(document, XmpSidecarService.Exif + "DateTimeOriginal"));
        Equal("48,51.4N", Property(document, XmpSidecarService.Exif + "GPSLatitude"));
        Equal("2,21.05E", Property(document, XmpSidecarService.Exif + "GPSLongitude"));
        Equal("12345/1000", Property(document, XmpSidecarService.Exif + "GPSAltitude"));
        Equal("1", Property(document, XmpSidecarService.Exif + "GPSAltitudeRef"));
        var read = Sidecars.Read(image.SidecarPath);
        Near(Paris.Latitude, read.Location!.Latitude);
        Equal(CaptureTime.AddHours(6), read.CaptureTime);
        Check(File.ReadAllBytes(image.FilePath).SequenceEqual(bytes), "Original image changed.");
        // Validate the sidecar using the independent XMP parser bundled with MetadataExtractor.
        var xmp = new XmpReader().Extract(File.ReadAllBytes(image.SidecarPath));
        Check(!xmp.HasError && xmp.XmpMeta is not null, "Independent XMP parser rejected output.");
        Check(!System.IO.Directory.EnumerateFiles(Path.GetDirectoryName(image.FilePath)!, "*.tmp").Any(), "Temporary sidecar left behind.");
    }

    private static void LocationProvenance()
    {
        var exifPath = Fixture("location-source/exif.arw", true);
        var exif = Catalog.ReadImage(exifPath, true, loadThumbnail: false);
        Equal(PhotoLocationSource.Exif, exif.LocationSource);
        Check(exif.IsLocationFromExif && !exif.IsLocationFromXmp, "EXIF GPS must use a globe badge.");
        var unlocatedPath = Fixture("location-source/unlocated.arw", false);
        var unlocated = Catalog.ReadImage(unlocatedPath, true, loadThumbnail: false);
        Equal(PhotoLocationSource.None, unlocated.LocationSource);
        Check(!unlocated.IsLocationFromExif && !unlocated.IsLocationFromXmp, "Unlocated image must not show either badge.");

        const string timeOnly = """
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:exif="http://ns.adobe.com/exif/1.0/">
            <exif:DateTimeOriginal>2025-07-11T04:30:12.125</exif:DateTimeOriginal>
            </rdf:Description></rdf:RDF></x:xmpmeta>
            """;
        File.WriteAllText(exif.SidecarPath, timeOnly);
        var exifWithSidecar = Catalog.ReadImage(exifPath, true, loadThumbnail: false);
        Equal(PhotoLocationSource.Exif, exifWithSidecar.LocationSource);
        Check(exifWithSidecar.IsLocationFromExif && !exifWithSidecar.IsLocationFromXmp,
            "A timestamp-only sidecar must not turn an EXIF globe into an XMP badge.");
        File.WriteAllText(unlocated.SidecarPath, timeOnly);
        Equal(PhotoLocationSource.None, Catalog.ReadImage(unlocatedPath, true, loadThumbnail: false).LocationSource);

        var sidecarLocation = new PhotoLocation(51.5, -0.12, 25);
        var corrected = Sidecars.Write(exifWithSidecar, sidecarLocation);
        exifWithSidecar.SetDisplayedMetadata(sidecarLocation, corrected, true, PhotoLocationSource.Xmp);
        Check(exifWithSidecar.IsLocationFromXmp && !exifWithSidecar.IsLocationFromExif,
            "A live sidecar update must change the effective badge to XMP.");
        var reloaded = Catalog.ReadImage(exifPath, true, loadThumbnail: false);
        Equal(PhotoLocationSource.Xmp, reloaded.LocationSource);
        Near(sidecarLocation.Latitude, reloaded.Location!.Latitude);
        Near(Paris.Latitude, reloaded.ExifLocation!.Latitude);
        Check(reloaded.IsLocationFromXmp && reloaded.LocationSourceText.StartsWith("XMP"), "Sidecar GPS origin not reported.");
        Equal(PhotoLocationSource.Exif, Catalog.ReadImage(exifPath, false, loadThumbnail: false).LocationSource);

        Sidecars.Write(unlocated, sidecarLocation);
        Check(Catalog.ReadImage(unlocatedPath, true, loadThumbnail: false).IsLocationFromXmp,
            "A sidecar-only location must use the XMP badge after refresh.");
        File.WriteAllText(exif.SidecarPath, "<broken");
        Equal(PhotoLocationSource.Exif, Catalog.ReadImage(exifPath, true, loadThumbnail: false).LocationSource);
    }

    private static void JpegThumbnailOffsets()
    {
        var path = Fixture("jpeg-thumbnail/phone.jpg", true, jpeg: true);
        var bytes = File.ReadAllBytes(path);
        var segmentLength = (bytes[4] << 8) | bytes[5];
        // Keep the EXIF segment and its valid thumbnail, but remove the full-size JPEG data.
        // This makes falling back to the full-size image unable to hide a thumbnail offset error.
        using (var stream = File.Create(path))
        {
            stream.Write(bytes.AsSpan(0, 4 + segmentLength));
            stream.Write([0xff, 0xd9]);
        }
        var image = Catalog.ReadImage(path, false);
        Check(image.Thumbnail is { IsFrozen: true }, "Valid EXIF thumbnail not decoded from its JPEG segment.");
        Equal(CaptureTime, image.OriginalCaptureTime);
        Check(image.HasLocation, "JPEG EXIF location lost.");
    }

    private static void ConfigurableTimeDifference()
    {
        var path = Fixture("time-difference/photo.arw", false);
        foreach (var hours in new[] { 0d, -6, 5.5, 6.25, -24, 24 })
        {
            var image = Catalog.ReadImage(path, true, loadThumbnail: false);
            Equal(CaptureTime.AddHours(hours), Sidecars.Write(image, Paris, hours));
            Equal(CaptureTime.AddHours(hours), Sidecars.Read(image.SidecarPath).CaptureTime);
            Equal(CaptureTime, image.OriginalCaptureTime);
        }
        var finalImage = Catalog.ReadImage(path, true, loadThumbnail: false);
        var previousSidecar = File.ReadAllBytes(finalImage.SidecarPath);
        foreach (var hours in new[] { double.NaN, double.PositiveInfinity, -25, 25, 6.1 })
            Throws<ArgumentOutOfRangeException>(() => Sidecars.Write(finalImage, Paris, hours));
        Check(previousSidecar.SequenceEqual(File.ReadAllBytes(finalImage.SidecarPath)), "Invalid time difference changed the sidecar.");
    }

    private static void CorruptPreviews()
    {
        var raw = Fixture("corrupt-preview/broken.arw", true, corruptPreview: true);
        var image = Catalog.ReadImage(raw, false);
        Check(image.Thumbnail is null, "Corrupt preview unexpectedly decoded.");
        Check(image.ReadWarning?.Contains("No preview") == true, "Missing preview warning not reported.");
        Equal(CaptureTime, image.OriginalCaptureTime);
        Check(image.HasLocation, "Bad preview prevented reading GPS.");

        var jpeg = Catalog.ReadImage(Fixture("corrupt-preview/fallback.jpg", true, jpeg: true, corruptPreview: true), false);
        Check(jpeg.Thumbnail is { IsFrozen: true }, "Bad embedded thumbnail prevented full-image fallback.");
        var images = Catalog.Load(Path.GetDirectoryName(raw)!, "*.arw;*.jpg", false, CancellationToken.None);
        Equal(2, images.Count);
    }

    private static void InvariantCulture()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var image = Catalog.ReadImage(Fixture("culture/photo.arw", false), true);
            Sidecars.Write(image, new PhotoLocation(-33.5, -70.75, 0));
            var document = XDocument.Load(image.SidecarPath);
            Equal("33,30S", Property(document, XmpSidecarService.Exif + "GPSLatitude"));
            Equal("70,45W", Property(document, XmpSidecarService.Exif + "GPSLongitude"));
            Equal("2025-07-11T04:30:12.125", Property(document, XmpSidecarService.Xmp + "CreateDate"));
            Near(-33.5, Sidecars.Read(image.SidecarPath).Location!.Latitude);
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    private static void PreserveXmp()
    {
        var image = Catalog.ReadImage(Fixture("preserve/photo.arw", false), true);
        File.WriteAllText(image.SidecarPath, """
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
              <rdf:Description rdf:about="" xmlns:xmp="http://ns.adobe.com/xap/1.0/" xmp:Rating="5"
                xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" crs:Exposure2012="+0.50"
                xmlns:exif="http://ns.adobe.com/exif/1.0/" exif:GPSLatitude="1,0N" exif:GPSAltitude="100/1">
                <exif:GPSTimeStamp>2020-01-01T00:00:00Z</exif:GPSTimeStamp>
              </rdf:Description>
              <rdf:Description rdf:about="" xmlns:exif="http://ns.adobe.com/exif/1.0/">
                <exif:GPSLatitude>2,0N</exif:GPSLatitude>
              </rdf:Description>
              <rdf:Description rdf:about="other" xmlns:exif="http://ns.adobe.com/exif/1.0/" exif:GPSLatitude="3,0N" />
            </rdf:RDF></x:xmpmeta>
            """);
        Sidecars.Write(image, Paris);
        var document = XDocument.Load(image.SidecarPath);
        var descriptions = document.Descendants(XmpSidecarService.Rdf + "Description").ToArray();
        Equal("5", (string?)descriptions[0].Attribute(XmpSidecarService.Xmp + "Rating"));
        Equal("+0.50", (string?)descriptions[0].Attribute(XName.Get("Exposure2012", "http://ns.adobe.com/camera-raw-settings/1.0/")));
        Equal("3,0N", (string?)descriptions[2].Attribute(XmpSidecarService.Exif + "GPSLatitude"));
        Equal(1, descriptions.Take(2).SelectMany(d => d.Elements(XmpSidecarService.Exif + "GPSLatitude")).Count());
        Check(!descriptions.Take(2).SelectMany(d => d.Attributes(XmpSidecarService.Exif + "GPSLatitude")).Any(), "Stale duplicate GPS attribute remains.");
        Check(!document.Descendants(XmpSidecarService.Exif + "GPSTimeStamp").Any(), "Stale GPS fix time retained.");
    }

    private static void Idempotent()
    {
        var path = Fixture("repeat/photo.arw", false);
        var image = Catalog.ReadImage(path, true);
        Sidecars.Write(image, Paris);
        var reloaded = Catalog.ReadImage(path, true);
        Equal(CaptureTime, reloaded.OriginalCaptureTime);
        Equal(CaptureTime.AddHours(6), reloaded.DisplayTime);
        Check(reloaded.HasLocation, "Sidecar GPS not loaded.");
        Equal(CaptureTime.AddHours(6), Sidecars.Write(reloaded, Paris));
        var source = Catalog.ReadImage(path, false);
        Check(!source.HasLocation, "Source donor incorrectly uses sidecar rather than EXIF.");
        Equal(CaptureTime, source.DisplayTime);
    }

    private static void InvalidInputs()
    {
        var path = Fixture("invalid/photo.arw", false);
        var noTime = new ImageItem { FilePath = path };
        Throws<InvalidOperationException>(() => Sidecars.Write(noTime, Paris));
        Check(!File.Exists(noTime.SidecarPath), "Wrote sidecar without EXIF time.");
        var image = Catalog.ReadImage(path, true);
        Throws<InvalidOperationException>(() => Sidecars.Write(image, new PhotoLocation(0, 0, null)));
        var missing = new ImageItem { FilePath = Path.Combine(_root, "absent.arw"), OriginalCaptureTime = CaptureTime };
        Throws<FileNotFoundException>(() => Sidecars.Write(missing, Paris));
    }

    private static void MalformedSidecar()
    {
        var image = Catalog.ReadImage(Fixture("malformed/photo.arw", false), true);
        const string malformed = "<xmp>unfinished";
        File.WriteAllText(image.SidecarPath, malformed);
        Throws<System.Xml.XmlException>(() => Sidecars.Write(image, Paris));
        Equal(malformed, File.ReadAllText(image.SidecarPath));
        Check(Catalog.ReadImage(image.FilePath, true).ReadWarning!.Contains("XMP"), "Unreadable sidecar not reported.");
    }

    private static void MissingAltitude()
    {
        var image = Catalog.ReadImage(Fixture("altitude/photo.arw", false), true);
        Sidecars.Write(image, Paris);
        Sidecars.Write(image, Paris with { Altitude = null });
        var document = XDocument.Load(image.SidecarPath);
        Check(!document.Descendants(XmpSidecarService.Exif + "GPSAltitude").Any()
            && !document.Descendants(XmpSidecarService.Exif + "GPSAltitudeRef").Any(), "Old altitude retained.");
    }

    private static void CatalogPatterns()
    {
        var first = Fixture("patterns/b.ARW", false);
        Fixture("patterns/a.jpg", true, jpeg: true);
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(first)!, "unrelated.xmp"), "ignore me");
        var images = Catalog.Load(Path.GetDirectoryName(first)!, "*.arw;*.jpg", true, CancellationToken.None);
        Equal(2, images.Count);
        Equal("a.jpg", images[0].FileName);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Throws<OperationCanceledException>(() => Catalog.Load(Path.GetDirectoryName(first)!, "*.*", true, canceled.Token));
        Throws<ArgumentException>(() => Catalog.Load(Path.GetDirectoryName(first)!, "../*.jpg", true, CancellationToken.None));
    }

    private static void SettingsRoundTrip()
    {
        var path = Path.Combine(_root, "settings/settings.json");
        var service = new SettingsService(path);
        Equal(6d, service.Load(out _).TimeDifferenceHours);
        Equal(60, service.Load(out _).MatchWindowMinutes);
        Check(service.Load(out _).SelectClosestMatch, "Automatic matching must default to checked.");
        service.Save(new AppSettings { SourceFolder = "C:\\Photos", SourcePattern = "*.heic", DestinationFolder = "D:\\RAW",
            DestinationPattern = "*.ARW", OnlyUnlocated = false, SelectClosestMatch = false, TimeDifferenceHours = -3.5, MatchWindowMinutes = 180,
            Left = 80, Top = 90, Width = 1320, Height = 840, Maximized = true });
        var read = service.Load(out var warning);
        Equal("C:\\Photos", read.SourceFolder); Equal("*.heic", read.SourcePattern);
        Equal("D:\\RAW", read.DestinationFolder); Equal("*.ARW", read.DestinationPattern);
        Check(!read.OnlyUnlocated && read.Maximized && warning is null, "Settings lost.");
        Equal(80d, read.Left); Equal(90d, read.Top); Equal(1320d, read.Width); Equal(840d, read.Height);
        Equal(-3.5, read.TimeDifferenceHours);
        Equal(180, read.MatchWindowMinutes);
        Check(!read.SelectClosestMatch, "Unchecked automatic matching preference did not persist.");
        File.WriteAllText(path, "{\"SourcePattern\":\"*.jpeg\"}");
        Check(service.Load(out _).SelectClosestMatch, "Existing settings without the new option must default to checked.");
        Equal(6d, service.Load(out _).TimeDifferenceHours);
        Equal(60, service.Load(out _).MatchWindowMinutes);
        File.WriteAllText(path, "{\"MatchWindowMinutes\":150}");
        Equal(60, service.Load(out _).MatchWindowMinutes);
        File.WriteAllText(path, "{\"TimeDifferenceHours\":99}");
        Equal(6d, service.Load(out _).TimeDifferenceHours);
        File.WriteAllText(path, "bad json");
        Equal("*.arw", service.Load(out warning).DestinationPattern);
        Check(warning is not null, "Corrupt settings not reported.");
    }

    private static void UiWorkflow()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var sourcePath = Fixture("ui/source/phone.jpg", true, jpeg: true);
        Fixture("ui/source/noGPS.jpg", false, jpeg: true);
        var destinationPath = Fixture("ui/destination/DSC0003.arw", false);
        var secondDestinationPath = Fixture("ui/destination/DSC0004.arw", false);
        var settingsService = new SettingsService(Path.Combine(_root, "ui/settings.json"));
        var window = new MainWindow(settingsService);
        window.ShowInTaskbar = false;
        window.ShowActivated = false;
        window.Settings.SourceFolder = Path.GetDirectoryName(sourcePath)!;
        window.Settings.DestinationFolder = Path.GetDirectoryName(destinationPath)!;
        window.Settings.SourcePattern = "*.jpg";
        window.Settings.DestinationPattern = "*.arw";
        window.OnlyUnlocated = true;
        window.Show();
        PumpUntil(() => window.SourceImages.Count == 2 && window.DestinationImages.Count == 2 && window.IsIdle);
        var source = (ListBox)window.FindName("sourceLocation");
        var destination = (ListBox)window.FindName("destination");
        var timePicker = (ComboBox)window.FindName("timeDifferencePicker");
        var matchPicker = (ComboBox)window.FindName("matchWindowPicker");
        Equal(60, (int)matchPicker.SelectedItem);
        // These original fixtures have identical phone/camera EXIF times, six hours apart
        // after correction. Use the broad window for the general editing workflow test.
        matchPicker.SelectedItem = 480;
        Equal(6d, (double)timePicker.SelectedItem);
        Check(source.SelectionMode == SelectionMode.Single && destination.SelectionMode == SelectionMode.Extended, "Wrong selection modes.");
        Check(!window.CanUpdate, "Update enabled without selection.");
        source.SelectedItem = window.SourceImages.Single(i => !i.HasLocation);
        destination.SelectAll();
        Check(window.SelectedSource?.ExifLocation?.IsValid == true, "Destination selection did not choose a located source.");
        source.SelectedItem = window.SourceImages.Single(i => !i.HasLocation);
        Check(!window.CanUpdate, "Update enabled for a source without GPS.");
        source.SelectedItem = window.SourceImages.Single(i => i.HasLocation);
        PumpUntil(() => window.CanUpdate);
        Descendants<Button>(window).Single(b => Equals(b.Content, "Select none")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!window.CanUpdate && destination.SelectedItems.Count == 0, "Select none did not clear selection.");
        Descendants<Button>(window).Single(b => Equals(b.Content, "Select all")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(window.CanUpdate && destination.SelectedItems.Count == 2, "Select all did not select both images.");
        var update = Descendants<Button>(window).Single(b => Equals(b.Content, "Update Location"));
        update.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        PumpUntil(() => window.IsIdle && File.Exists(Path.ChangeExtension(destinationPath, ".xmp")));
        Check(File.Exists(Path.ChangeExtension(secondDestinationPath, ".xmp")), "Second selected image was not updated.");
        Equal(0, destination.Items.Count);
        Check(!window.CanUpdate, "Update enabled after filter removed updated selection.");
        window.OnlyUnlocated = false;
        Equal(2, destination.Items.Count);
        Check(window.DestinationImages[0].HasLocation, "Globe flag not updated.");
        Check(window.DestinationImages.All(i => i.IsLocationFromXmp && !i.IsLocationFromExif),
            "Sidecar updates did not update destination badge provenance.");
        Equal(CaptureTime.AddHours(6), Sidecars.Read(Path.ChangeExtension(destinationPath, ".xmp")).CaptureTime);
        timePicker.SelectedItem = 6.5d;
        Equal(6.5, window.TimeDifferenceHours);
        Check(window.SidecarSummary.Contains("+6.5"), "Time difference header did not update.");
        destination.SelectAll();
        update.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        PumpUntil(() => window.IsIdle);
        Equal(CaptureTime.AddHours(6.5), Sidecars.Read(Path.ChangeExtension(destinationPath, ".xmp")).CaptureTime);
        Equal(CaptureTime.AddHours(6.5), Sidecars.Read(Path.ChangeExtension(secondDestinationPath, ".xmp")).CaptureTime);
        var embeddedGps = Catalog.ReadImage(Fixture("ui/destination/DSC0005.arw", true), true, loadThumbnail: false);
        window.DestinationImages.Add(embeddedGps);
        destination.SelectedItem = embeddedGps;
        window.UpdateLayout();
        PumpUntil(() => Descendants<ThumbnailImage>(window).Count() == 5
            && Descendants<ThumbnailImage>(window).All(i => i.Source is not null));
        window.UpdateLayout();
        Equal(2, Descendants<Border>(destination).Count(b => b.Name == "XmpLocationBadge" && b.Visibility == Visibility.Visible));
        Equal(1, Descendants<Border>(destination).Count(b => b.Name == "ExifLocationBadge" && b.Visibility == Visibility.Visible));
        Equal(1, Descendants<Border>(source).Count(b => b.Name == "ExifLocationBadge" && b.Visibility == Visibility.Visible));
        Equal(0, Descendants<Border>(source).Count(b => b.Name == "XmpLocationBadge" && b.Visibility == Visibility.Visible));
        CheckPhotoToolTip(source, window.SourceImages.Single(i => i.HasLocation), window.Thumbnails);
        CheckPhotoToolTip(destination, window.DestinationImages.First(i => i.IsLocationFromXmp), window.Thumbnails);
        CheckPhotoToolTip(destination, embeddedGps, window.Thumbnails);
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var screenshot = Path.Combine(_root, "ui-workflow.png");
        using (var stream = File.Create(screenshot)) encoder.Save(stream);
        Console.WriteLine($"UI render: {screenshot}");
        window.Close();
        var saved = settingsService.Load(out var warning);
        Check(warning is null, "UI settings did not save.");
        Equal(window.Settings.SourceFolder, saved.SourceFolder);
        Equal(window.Settings.DestinationFolder, saved.DestinationFolder);
        Equal(6.5, saved.TimeDifferenceHours);
        Equal(480, saved.MatchWindowMinutes);
        Check(saved.Left is not null && saved.Top is not null && saved.Width >= window.MinWidth && saved.Height >= window.MinHeight,
            "Window geometry did not save.");
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T value) yield return value;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    private static void CheckPhotoToolTip(ListBox list, ImageItem image, ThumbnailService cache)
    {
        var card = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(image);
        var owner = Descendants<FrameworkElement>(card).Single(element => element.ToolTip is ToolTip);
        var thumbnail = Descendants<ThumbnailImage>(card).Single();
        var tooltip = (ToolTip)owner.ToolTip;
        var cachedCount = cache.CachedCount;
        try
        {
            tooltip.PlacementTarget = owner;
            tooltip.IsOpen = true;
            PumpUntil(() => Descendants<Image>(tooltip).Any(element => element.Name == "HoverPreviewImage" && element.Source is not null && element.ActualWidth > 0));
            var largePreview = Descendants<Image>(tooltip).Single(element => element.Name == "HoverPreviewImage");
            Check(ReferenceEquals(thumbnail.Source, largePreview.Source), "Hover preview did not reuse the card's bitmap.");
            Check(largePreview.ActualWidth > thumbnail.ActualWidth && largePreview.ActualHeight > thumbnail.ActualHeight,
                "Hover preview is not larger than the thumbnail.");
            var text = Descendants<TextBlock>(tooltip).Select(block => block.Text).ToArray();
            foreach (var expected in new[] { image.FileName, image.CaptureTimeText, image.LocationSourceText, image.FilePath })
                Check(text.Contains(expected), $"Hover tooltip is missing '{expected}'.");
            Equal(cachedCount, cache.CachedCount);
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(tooltip.ActualWidth), (int)Math.Ceiling(tooltip.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(tooltip);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            var path = Path.Combine(_root, image.IsLocationFromXmp ? "hover-xmp.png" : "hover-exif.png");
            using (var stream = File.Create(path)) encoder.Save(stream);
            Console.WriteLine($"Hover render: {path}");
        }
        finally { tooltip.IsOpen = false; }
    }

    private static void GoogleMapsLinks()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            Equal("https://www.google.com/maps/search/?api=1&query=51.5%2C-0.12",
                GoogleMapsService.CreateLocationUri(new PhotoLocation(51.5, -0.12, 25))!.AbsoluteUri);
            Equal("https://www.google.com/maps/search/?api=1&query=-33.5%2C-70.75",
                GoogleMapsService.CreateLocationUri(new PhotoLocation(-33.5, -70.75, null))!.AbsoluteUri);
            Equal("https://www.google.com/maps/search/?api=1&query=0.0000001%2C30",
                GoogleMapsService.CreateLocationUri(new PhotoLocation(0.0000001, 30, null))!.AbsoluteUri);
            Check(GoogleMapsService.CreateLocationUri(new PhotoLocation(0, 20, null)) is not null, "Equator location rejected.");
            Check(GoogleMapsService.CreateLocationUri(new PhotoLocation(48, 0, null)) is not null, "Prime meridian location rejected.");
            foreach (var invalid in new PhotoLocation?[] { null, new(0, 0, null), new(91, 0, null), new(40, -181, null),
                         new(double.NaN, 10, null), new(40, double.PositiveInfinity, null) })
                Check(GoogleMapsService.CreateLocationUri(invalid) is null, "Invalid location produced a map link.");
        }
        finally { CultureInfo.CurrentCulture = originalCulture; }
    }

    private static void LocationContextMenus()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var source = Catalog.ReadImage(Fixture("map-menu/source.jpg", true, jpeg: true), false, loadThumbnail: false);
        var sidecar = Catalog.ReadImage(Fixture("map-menu/sidecar.arw", false), true, loadThumbnail: false);
        sidecar.SetDisplayedMetadata(new PhotoLocation(51.5, -0.12, null), CaptureTime, true, PhotoLocationSource.Xmp);
        var missing = Catalog.ReadImage(Fixture("map-menu/missing.arw", false), true, loadThumbnail: false);
        var opened = new List<Uri>();
        var window = new MainWindow(new SettingsService(Path.Combine(_root, "map-menu/settings.json")), opened.Add)
        {
            ShowActivated = false, ShowInTaskbar = false
        };
        try
        {
            window.SourceImages.ReplaceAll([source]);
            window.DestinationImages.ReplaceAll([sidecar, missing]);
            window.OnlyUnlocated = false;
            window.SelectClosestMatch = false;
            window.Show();
            window.UpdateLayout();
            var sourceList = (ListBox)window.FindName("sourceLocation");
            var destinationList = (ListBox)window.FindName("destination");
            sourceList.SelectedItem = source;
            destinationList.SelectAll();
            CheckMenu(sourceList, source, "https://www.google.com/maps/search/?api=1&query=48.85666667%2C2.35083333");
            CheckMenu(destinationList, sidecar, "https://www.google.com/maps/search/?api=1&query=51.5%2C-0.12");
            CheckMenu(destinationList, missing, null);
            Equal(2, destinationList.SelectedItems.Count);

            var owner = MenuOwner(destinationList, missing);
            var menu = owner.ContextMenu!;
            try
            {
                menu.PlacementTarget = owner;
                menu.IsOpen = true;
                var entry = (MenuItem)menu.Items[0];
                PumpUntil(() => ReferenceEquals(menu.DataContext, missing) && !entry.IsEnabled);
                missing.SetDisplayedMetadata(new PhotoLocation(-33.5, -70.75, null), CaptureTime, true, PhotoLocationSource.Xmp);
                PumpUntil(() => entry.IsEnabled);
                entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Equal("https://www.google.com/maps/search/?api=1&query=-33.5%2C-70.75", opened[^1].AbsoluteUri);
                missing.SetDisplayedMetadata(null, CaptureTime, true, PhotoLocationSource.None);
                PumpUntil(() => !entry.IsEnabled);
            }
            finally { menu.IsOpen = false; }
        }
        finally { window.Close(); }

        void CheckMenu(ListBox list, ImageItem image, string? expectedUri)
        {
            var owner = MenuOwner(list, image);
            var menu = owner.ContextMenu!;
            try
            {
                menu.PlacementTarget = owner;
                menu.IsOpen = true;
                var entry = (MenuItem)menu.Items[0];
                PumpUntil(() => ReferenceEquals(menu.DataContext, image));
                Equal("Show location", (string)entry.Header);
                Equal(expectedUri is not null, entry.IsEnabled);
                var count = opened.Count;
                entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Equal(count + (expectedUri is null ? 0 : 1), opened.Count);
                if (expectedUri is not null) Equal(expectedUri, opened[^1].AbsoluteUri);
            }
            finally { menu.IsOpen = false; }
        }

        static FrameworkElement MenuOwner(ListBox list, ImageItem image) =>
            Descendants<FrameworkElement>((ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(image))
                .Single(element => element.ContextMenu is not null);
    }

    private static ImageItem TimedImage(string path, DateTime? original, bool located,
        DateTime? displayTime = null, bool exifLocation = true)
    {
        var image = new ImageItem
        {
            FilePath = path, OriginalCaptureTime = original,
            ExifLocation = located && exifLocation ? Paris : null
        };
        image.SetDisplayedMetadata(located ? Paris : null, displayTime ?? original, located && !exifLocation,
            !located ? PhotoLocationSource.None : exifLocation ? PhotoLocationSource.Exif : PhotoLocationSource.Xmp);
        return image;
    }

    private static void SourceTimeMatching()
    {
        ImageItem Photo(string name, DateTime? time, bool located = true) =>
            TimedImage(Path.Combine(_root, name + ".jpg"), time, located);
        var raw = Photo("raw", CaptureTime, false);
        var unadjusted = Photo("unadjusted", CaptureTime);
        var adjusted = Photo("adjusted", CaptureTime.AddHours(6).AddMinutes(1));
        var noGps = Photo("without-gps", CaptureTime.AddHours(6), false);
        var noTime = Photo("without-time", null);
        Equal(adjusted, SourceMatchService.FindClosest([unadjusted, noGps, noTime, adjusted], raw, 6));

        // Already located destinations use their existing local time, regardless of the picker.
        var located = Photo("located", CaptureTime);
        Equal(unadjusted, SourceMatchService.FindClosest([adjusted, unadjusted], located, 6));
        var sidecarLocated = TimedImage("sidecar.arw", CaptureTime, true, CaptureTime.AddHours(6), exifLocation: false);
        Equal(adjusted, SourceMatchService.FindClosest([unadjusted, adjusted], sidecarLocated, 6));
        // A time in a sidecar without a location must not be shifted again instead of the original EXIF.
        raw.SetDisplayedMetadata(null, CaptureTime.AddHours(6), true, PhotoLocationSource.None);
        Equal(adjusted, SourceMatchService.FindClosest([unadjusted, adjusted], raw, 6));

        var negative = Photo("negative", CaptureTime.AddHours(-3.5));
        Equal(negative, SourceMatchService.FindClosest([unadjusted, adjusted, negative], raw, -3.5));
        Equal(unadjusted, SourceMatchService.FindClosest([adjusted, unadjusted], raw, 0));
        var earlier = Photo("earlier", CaptureTime.AddHours(6).AddMinutes(-1));
        var later = Photo("later", CaptureTime.AddHours(6).AddMinutes(1));
        Equal(earlier, SourceMatchService.FindClosest([later, earlier], raw, 6));
        var wrongDay = Photo("wrong-day", CaptureTime.AddHours(6).AddDays(-1));
        Equal(adjusted, SourceMatchService.FindClosest([wrongDay, adjusted], raw, 6));
        Check(SourceMatchService.FindClosest([noGps, noTime], raw, 6) is null, "Matched a source without EXIF time/location.");
        Check(SourceMatchService.FindClosest([adjusted], Photo("unknown", null, false), 6) is null, "Guessed a match without a destination time.");
        Check(SourceMatchService.FindClosest([adjusted], Photo("overflow", DateTime.MaxValue, false), 6) is null, "Overflowing time should have no match.");
    }

    private static void SourceMatchingUi()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var path = Fixture("matching-ui/phone.jpg", true, jpeg: true);
        var sources = Enumerable.Range(0, 120).Select(i => TimedImage(path, CaptureTime.AddMinutes(i), true)).ToArray();
        var unlocated = TimedImage(path, CaptureTime.AddMinutes(75).AddHours(-6), false);
        var located = TimedImage(path, CaptureTime.AddMinutes(20), true);
        var corrected = TimedImage(path, CaptureTime.AddMinutes(80).AddHours(-6), true,
            CaptureTime.AddMinutes(80), exifLocation: false);
        var noTime = TimedImage(path, null, false);
        var window = new MainWindow(new SettingsService(Path.Combine(_root, "matching-ui/settings.json")))
        {
            ShowActivated = false, ShowInTaskbar = false
        };
        try
        {
            window.OnlyUnlocated = false;
            window.SourceImages.ReplaceAll(sources.Reverse());
            window.DestinationImages.ReplaceAll([unlocated, located, corrected, noTime]);
            window.Show();
            window.UpdateLayout();
            var sourceList = (ListBox)window.FindName("sourceLocation");
            var destinationList = (ListBox)window.FindName("destination");
            Check(sourceList.ItemContainerGenerator.ContainerFromIndex(75) is null, "Test match should begin offscreen.");

            destinationList.SelectedItem = unlocated;
            Equal(sources[75], window.SelectedSource);
            PumpUntil(() => sourceList.ItemContainerGenerator.ContainerFromIndex(75) is not null);
            window.UpdateLayout();
            Equal(sources[75], (ImageItem)sourceList.SelectedItem);
            var selectedCard = (ListBoxItem)sourceList.ItemContainerGenerator.ContainerFromIndex(75);
            var bounds = selectedCard.TransformToAncestor(sourceList).TransformBounds(new Rect(selectedCard.RenderSize));
            Check(bounds.IntersectsWith(new Rect(sourceList.RenderSize)), "Matched source was selected but not scrolled into view.");
            Check(Descendants<ListBoxItem>(sourceList).Count() < 40, "Matching materialized the entire source list.");

            var closestCheckBox = (CheckBox)window.FindName("selectClosestMatchCheckBox");
            Equal(true, closestCheckBox.IsChecked);
            closestCheckBox.IsChecked = false;
            sourceList.SelectedItem = sources[5];
            destinationList.SelectedItem = located;
            Equal(sources[5], window.SelectedSource);
            window.TimeDifferenceHours = 6.5;
            window.MatchWindowMinutes = 15;
            Equal(sources[5], window.SelectedSource);
            destinationList.SelectedItem = noTime;
            Equal(sources[5], window.SelectedSource);
            Check(!new SettingsService(Path.Combine(_root, "matching-ui/settings.json")).Load(out _).SelectClosestMatch,
                "Checkbox state was not saved immediately.");
            closestCheckBox.IsChecked = true;
            Check(window.SelectedSource is null, "Re-enabling matching did not clear an unmatched manual source.");
            closestCheckBox.IsChecked = false;
            sourceList.SelectedItem = sources[5];
            destinationList.SelectedItem = unlocated;
            window.UpdateLayout();
            var manualCard = (ListBoxItem)destinationList.ItemContainerGenerator.ContainerFromItem(unlocated);
            manualCard.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseUpEvent });
            Equal(sources[5], window.SelectedSource);
            closestCheckBox.IsChecked = true;
            Equal(sources[105], window.SelectedSource);
            window.TimeDifferenceHours = 6;
            window.MatchWindowMinutes = 60;
            Equal(sources[75], window.SelectedSource);

            destinationList.SelectedItems.Add(located);
            Equal(2, destinationList.SelectedItems.Count);
            Equal(sources[20], window.SelectedSource);
            window.UpdateLayout();
            var card = (ListBoxItem)destinationList.ItemContainerGenerator.ContainerFromItem(unlocated);
            // Re-click an existing member of a multiselection without changing that selection.
            card.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseUpEvent });
            Equal(sources[75], window.SelectedSource);
            Equal(2, destinationList.SelectedItems.Count);
            window.TimeDifferenceHours = 6.5;
            Equal(sources[105], window.SelectedSource);
            Equal(2, destinationList.SelectedItems.Count);

            destinationList.SelectedItem = located;
            Equal(sources[20], window.SelectedSource);
            destinationList.SelectedItem = corrected;
            Equal(sources[80], window.SelectedSource);
            destinationList.SelectedItem = noTime;
            Check(window.SelectedSource is null && sourceList.SelectedItem is null, "Missing destination time left a stale source selected.");
            var beyondWindow = TimedImage(path, CaptureTime.AddMinutes(180).AddHours(-window.TimeDifferenceHours), false);
            window.DestinationImages.Add(beyondWindow);
            destinationList.SelectedItem = beyondWindow; // Nearest source is 61 minutes earlier.
            Check(window.SelectedSource is null && sourceList.SelectedItem is null, "Out-of-window image left a stale match.");
            var matchPicker = (ComboBox)window.FindName("matchWindowPicker");
            matchPicker.SelectedItem = 120;
            Equal(sources[119], window.SelectedSource);
            matchPicker.SelectedItem = 60;
            Check(window.SelectedSource is null && sourceList.SelectedItem is null && !window.CanUpdate,
                "Narrowing the match window did not clear the source and disable updating.");
            Equal(beyondWindow, (ImageItem)destinationList.SelectedItem);
            Equal(60, new SettingsService(Path.Combine(_root, "matching-ui/settings.json")).Load(out _).MatchWindowMinutes);
            destinationList.SelectedItem = located;
            window.SourceImages.Clear();
            destinationList.SelectedItem = unlocated;
            Check(window.SelectedSource is null, "Empty source collection left a stale match.");
        }
        finally { window.Close(); }
    }

    private static void MatchWindowFiltering()
    {
        Check(MatchWindow.MinuteOptions.SequenceEqual(new[]
            { 15, 30, 45, 60, 75, 90, 105, 120, 180, 240, 300, 360, 420, 480 }), "Incorrect match-window choices.");
        var unlocated = TimedImage("destination.arw", CaptureTime, false);
        var target = CaptureTime.AddHours(6);
        var before = TimedImage("before.jpg", target.AddMinutes(-15), true);
        var after = TimedImage("after.jpg", target.AddMinutes(15), true);
        Equal(before, SourceMatchService.FindClosest([before], unlocated, 6, 15));
        Equal(after, SourceMatchService.FindClosest([after], unlocated, 6, 15));
        var justOutside = TimedImage("outside.jpg", target.AddMinutes(15).AddTicks(1), true);
        Check(SourceMatchService.FindClosest([justOutside], unlocated, 6, 15) is null, "Accepted a match beyond the exact limit.");
        var tooEarly = TimedImage("too-early.jpg", target.AddMinutes(-15).AddTicks(-1), true);
        Check(SourceMatchService.FindClosest([tooEarly], unlocated, 6, 15) is null, "Accepted a source before the allowed window.");
        var closer = TimedImage("closer.jpg", target.AddMinutes(2), true);
        Equal(closer, SourceMatchService.FindClosest([before, after, closer], unlocated, 6, 15));

        var located = TimedImage("located.arw", CaptureTime, true);
        Check(SourceMatchService.FindClosest([before, after], located, 6, 15) is null, "Applied time correction to a located destination.");
        var corrected = TimedImage("sidecar.arw", CaptureTime, true, target, exifLocation: false);
        Equal(after, SourceMatchService.FindClosest([after], corrected, 6, 15));
        var negative = TimedImage("negative.jpg", CaptureTime.AddHours(-3.5).AddMinutes(15), true);
        Equal(negative, SourceMatchService.FindClosest([negative], unlocated, -3.5, 15));

        var eightHours = TimedImage("eight-hours.jpg", target.AddHours(8), true);
        Equal(eightHours, SourceMatchService.FindClosest([eightHours], unlocated, 6, 480));
        Check(SourceMatchService.FindClosest([eightHours], unlocated, 6, 420) is null, "Ignored a narrowed hourly limit.");
        var beyondEight = TimedImage("beyond-eight.jpg", target.AddHours(8).AddTicks(1), true);
        Check(SourceMatchService.FindClosest([beyondEight], unlocated, 6, 480) is null, "Accepted a match beyond eight hours.");
        foreach (var invalid in new[] { 0, -15, 150, 481 })
            Throws<ArgumentOutOfRangeException>(() => SourceMatchService.FindClosest([closer], unlocated, 6, invalid));
    }

    private static void DetachedThumbnails()
    {
        var path = Fixture("thumbnail-memory/large-preview.arw", true);
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite))
        using (var writer = new BinaryWriter(stream))
        {
            var previewLength = checked((int)stream.Length - 700 + 4 * 1024 * 1024);
            stream.Position = 222; // TIFF thumbnail length field
            writer.Write(previewLength);
            stream.SetLength(700 + previewLength);
        }
        var baseline = GC.GetTotalMemory(forceFullCollection: true);
        var thumbnails = Enumerable.Range(0, 12).Select(_ => Catalog.LoadThumbnail(path)).ToArray();
        var retainedBytes = GC.GetTotalMemory(forceFullCollection: true) - baseline;
        Check(thumbnails.All(t => t is { IsFrozen: true }), "Detached thumbnails were not decoded.");
        Check(retainedBytes < 12 * 1024 * 1024, $"Small thumbnails retained {retainedBytes / 1024 / 1024:N0} MB of compressed preview buffers.");
        GC.KeepAlive(thumbnails);

        var portraitPath = Path.Combine(_root, "thumbnail-memory/portrait.png");
        var portrait = BitmapSource.Create(80, 4000, 96, 96, PixelFormats.Bgr24, null, new byte[80 * 4000 * 3], 80 * 3);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(portrait));
        using (var stream = File.Create(portraitPath)) encoder.Save(stream);
        var thumbnail = Catalog.LoadThumbnail(portraitPath)!;
        Check(thumbnail.PixelWidth <= ImageCatalogService.ThumbnailSize && thumbnail.PixelHeight <= ImageCatalogService.ThumbnailSize,
            "A portrait thumbnail exceeded the pixel budget.");
        Check(Math.Abs((double)thumbnail.PixelWidth / thumbnail.PixelHeight - 80d / 4000) < 0.01, "Portrait aspect ratio changed.");
        Console.WriteLine($"12 thumbnails with 4 MB preview buffers retained {retainedBytes / 1024:N0} KB managed memory.");
    }

    private static void ThumbnailCache()
    {
        using var loader = new ThumbnailService(capacity: 4);
        var firstPath = Fixture("thumbnail-cache/0.arw", false);
        var first = loader.GetAsync(firstPath, CancellationToken.None).GetAwaiter().GetResult();
        Check(ReferenceEquals(first, loader.GetAsync(firstPath, CancellationToken.None).GetAwaiter().GetResult()), "Cached preview was decoded twice.");
        for (var i = 1; i <= 8; i++)
        {
            var path = Path.Combine(Path.GetDirectoryName(firstPath)!, $"{i}.arw");
            File.Copy(firstPath, path);
            Check(loader.GetAsync(path, CancellationToken.None).GetAwaiter().GetResult() is not null, "Preview did not load.");
            Check(loader.CachedCount <= loader.Capacity, "Preview cache exceeded its limit.");
        }
        Check(!ReferenceEquals(first, loader.GetAsync(firstPath, CancellationToken.None).GetAwaiter().GetResult()), "Oldest preview was not evicted.");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Throws<OperationCanceledException>(() => loader.GetAsync(firstPath, cancellation.Token).GetAwaiter().GetResult());
        loader.Clear();
        Equal(0, loader.CachedCount);
    }

    private static void LargeDestination()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var path = Fixture("large-destination/photos/DSC0000.arw", false);
        var folder = Path.GetDirectoryName(path)!;
        var bytes = File.ReadAllBytes(path);
        for (var i = 1; i < 1200; i++) File.WriteAllBytes(Path.Combine(folder, $"DSC{i:D4}.arw"), bytes);

        var window = new MainWindow(new SettingsService(Path.Combine(_root, "large-destination/settings.json")))
        {
            ShowActivated = false, ShowInTaskbar = false
        };
        window.Settings.DestinationFolder = folder;
        window.Settings.DestinationPattern = "*.arw";
        window.OnlyUnlocated = true;
        var elapsed = Stopwatch.StartNew();
        var heartbeat = Stopwatch.StartNew();
        var maximumGap = TimeSpan.Zero;
        var ticks = 0;
        var timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) =>
        {
            if (heartbeat.Elapsed > maximumGap) maximumGap = heartbeat.Elapsed;
            heartbeat.Restart();
            ticks++;
        };
        try
        {
            timer.Start();
            window.Show();
            PumpUntil(() => window.DestinationImages.Count == 1200 && window.IsIdle);
            var loadTime = elapsed.Elapsed;
            var list = (ListBox)window.FindName("destination");
            window.UpdateLayout();
            Equal(1200, list.Items.Count);
            Check(window.DestinationImages.All(i => i.Thumbnail is null), "Folder scan eagerly retained previews for every file.");
            var realized = Descendants<ListBoxItem>(list).Count();
            Check(realized is > 0 and < 100, $"Grid realized {realized} cards for 1,200 files.");
            PumpUntil(() => Descendants<ThumbnailImage>(list).All(i => i.Source is not null));

            var firstCard = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
            var hoveredOwner = Descendants<FrameworkElement>(firstCard).Single(element => element.ToolTip is ToolTip);
            var hoveredTip = (ToolTip)hoveredOwner.ToolTip;
            hoveredTip.PlacementTarget = hoveredOwner;
            hoveredTip.IsOpen = true;
            PumpUntil(() => Descendants<Image>(hoveredTip).Any(image => image.Name == "HoverPreviewImage" && image.Source is not null));
            var hoveredMenu = hoveredOwner.ContextMenu!;
            hoveredMenu.PlacementTarget = hoveredOwner;
            hoveredMenu.IsOpen = true;
            list.ScrollIntoView(list.Items[100]);
            window.UpdateLayout();
            PumpUntil(() => !hoveredTip.IsOpen && !hoveredMenu.IsOpen);

            for (var index = 0; index < 1200; index += 100)
            {
                var target = list.Items[index];
                list.ScrollIntoView(target);
                window.UpdateLayout();
                PumpUntil(() => list.ItemContainerGenerator.ContainerFromItem(target) is not null);
                PumpUntil(() => Descendants<ThumbnailImage>(list).All(i => i.Source is not null));
                Check(Descendants<ListBoxItem>(list).Count() < 100, "Scrolling accumulated offscreen image cards.");
                Check(window.Thumbnails.CachedCount <= window.Thumbnails.Capacity, "Scrolling accumulated unlimited previews.");
            }
            // Recycle without waiting for individual previews; refreshes simulate the list
            // rebuilding after XMP updates. All final cards must finish after scrolling stops.
            for (var step = 0; step < 90; step++)
            {
                list.ScrollIntoView(list.Items[step * 137 % list.Items.Count]);
                if (step % 7 == 0) window.DestinationView.Refresh();
                window.UpdateLayout();
                if (step % 3 == 0)
                {
                    var frame = new DispatcherFrame();
                    Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
                    Dispatcher.PushFrame(frame);
                }
            }
            window.UpdateLayout();
            PumpUntil(() => Descendants<ThumbnailImage>(list).Any()
                && Descendants<ThumbnailImage>(list).All(image => image.Source is not null));
            Check(window.Thumbnails.CachedCount <= window.Thumbnails.Capacity, "Rapid scrolling exceeded the cache limit.");
            list.ScrollIntoView(list.Items[^1]);
            window.UpdateLayout();
            PumpUntil(() => list.ItemContainerGenerator.ContainerFromIndex(1199) is not null);
            list.SelectAll();
            Equal(1200, list.SelectedItems.Count);
            Check(Descendants<ListBoxItem>(list).Count() < 100, "Select all materialized the entire list.");
            list.UnselectAll();
            Equal(0, list.SelectedItems.Count);
            window.OnlyUnlocated = false;
            Equal(1200, list.Items.Count);
            Check(ticks > 0, "Dispatcher heartbeat did not run during the large-folder test.");
            Check(maximumGap < TimeSpan.FromSeconds(2), $"UI stalled for {maximumGap.TotalSeconds:F2} seconds.");
            Console.WriteLine($"1,200 files loaded in {loadTime.TotalSeconds:F2}s; {realized} initial cards; "
                + $"{window.Thumbnails.CachedCount}/{window.Thumbnails.Capacity} cached previews; max UI heartbeat gap {maximumGap.TotalMilliseconds:F0}ms.");
        }
        finally { timer.Stop(); window.Close(); }
    }

    private static BitmapSource PreviewPixel(byte blue, byte green, byte red)
    {
        var image = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { blue, green, red, 255 }, 4);
        image.Freeze();
        return image;
    }

    private static void CanceledPreviewCache()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var bitmap = PreviewPixel(255, 0, 0);
        var decodes = 0;
        using var loader = new ThumbnailService(capacity: 4, decode: _ =>
        {
            Interlocked.Increment(ref decodes);
            entered.Set();
            Check(release.Wait(TimeSpan.FromSeconds(5)), "Test decoder was not released.");
            return bitmap;
        });
        using var cancellation = new CancellationTokenSource();
        var original = loader.GetAsync("active.arw", cancellation.Token);
        try
        {
            Check(entered.Wait(TimeSpan.FromSeconds(5)), "Thumbnail decoder did not start.");
            using var queuedCancellation = new CancellationTokenSource();
            var queued = loader.GetAsync("queued.arw", queuedCancellation.Token);
            queuedCancellation.Cancel();
            Throws<OperationCanceledException>(() => queued.GetAwaiter().GetResult());
            cancellation.Cancel();
        }
        finally { release.Set(); }
        Throws<OperationCanceledException>(() => original.GetAwaiter().GetResult());
        Equal(1, decodes);
        Check(ReferenceEquals(bitmap, loader.GetAsync("active.arw", CancellationToken.None).GetAwaiter().GetResult()),
            "Completed decode was discarded when the original card scrolled away.");
        Equal(1, decodes);
        Equal(1, loader.CachedCount);
    }

    private static void RecycledPreviewLifecycle()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var first = PreviewPixel(255, 0, 0);
        var second = PreviewPixel(0, 255, 0);
        using var loader = new ThumbnailService(decode: path =>
        {
            if (path == "first.arw")
            {
                entered.Set();
                Check(release.Wait(TimeSpan.FromSeconds(10)), "Test decoder was not released.");
                return first;
            }
            if (path == "broken.arw") throw new IOException("Simulated decoder failure.");
            return second;
        });
        var grid = new Grid();
        ThumbnailImage.SetLoader(grid, loader);
        var preview = new ThumbnailImage { Width = 148, Height = 108, Item = new ImageItem { FilePath = "first.arw" } };
        grid.Children.Add(preview);
        var window = new Window
        {
            Content = grid, Width = 320, Height = 240, ShowActivated = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000
        };
        try
        {
            window.Show();
            PumpUntil(() => entered.IsSet);
            Check(ReferenceEquals(loader, preview.Loader), "Preview did not inherit the shared loader.");
            var newItem = new ImageItem { FilePath = "second.arw" };
            preview.Item = newItem;
            preview.Visibility = Visibility.Collapsed;
            grid.Children.Remove(preview);
            window.UpdateLayout();
            grid.Children.Add(preview);
            preview.Visibility = Visibility.Visible;
            release.Set();
            PumpUntil(() => ReferenceEquals(second, preview.Source));
            Equal("", preview.PreviewStatus);
            preview.Item = null;
            preview.Item = newItem;
            PumpUntil(() => ReferenceEquals(second, preview.Source));
            ThumbnailImage.SetLoader(grid, null);
            PumpUntil(() => preview.Source is null && preview.PreviewStatus == "Preview unavailable");
            ThumbnailImage.SetLoader(grid, loader);
            PumpUntil(() => ReferenceEquals(second, preview.Source));
            window.Hide();
            Check(preview.Source is null, "Hidden card retained a displayed preview.");
            window.Show();
            PumpUntil(() => ReferenceEquals(second, preview.Source));
            preview.Item = new ImageItem { FilePath = "broken.arw" };
            PumpUntil(() => preview.PreviewStatus == "Preview unavailable");
            Check(preview.Source is null, "Failed decoder left an old image visible.");
            preview.Item = newItem;
            PumpUntil(() => ReferenceEquals(second, preview.Source));
        }
        finally { release.Set(); window.Close(); }
    }

    private static void PumpUntil(Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        while (!condition())
        {
            if (timer.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException("WPF operation did not complete.");
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            Thread.Sleep(5);
        }
    }

    private static string Fixture(string name, bool gps, bool jpeg = false, bool zero = false, bool corruptPreview = false)
    {
        var path = Path.Combine(_root, name.Replace('/', Path.DirectorySeparatorChar));
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var pixels = Enumerable.Repeat((byte)155, 12 * 8 * 3).ToArray();
        var bitmap = BitmapSource.Create(12, 8, 96, 96, PixelFormats.Bgr24, null, pixels, 12 * 3);
        var encoder = new JpegBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var previewStream = new MemoryStream();
        encoder.Save(previewStream);
        var preview = previewStream.ToArray();
        using var tiff = new MemoryStream(new byte[700 + preview.Length]);
        using var writer = new BinaryWriter(tiff, Encoding.ASCII, leaveOpen: true);
        writer.Write((ushort)0x4949); writer.Write((ushort)42); writer.Write(8u);
        writer.Write((ushort)(gps ? 3 : 2));
        Entry(0x0112, 3, 1, 1); // orientation
        Entry(0x8769, 4, 1, 64); // EXIF sub-IFD
        if (gps) Entry(0x8825, 4, 1, 100);
        writer.Write(200u); // thumbnail IFD
        tiff.Position = 64; writer.Write((ushort)2);
        Entry(0x9003, 2, 20, 300); // original capture time
        Entry(0x9291, 2, 4, 0x00353231); // subseconds 125
        writer.Write(0u);
        if (gps)
        {
            tiff.Position = 100; writer.Write((ushort)6);
            Entry(1, 2, 2, (uint)'N'); Entry(2, 5, 3, 340);
            Entry(3, 2, 2, (uint)'E'); Entry(4, 5, 3, 364);
            Entry(5, 1, 1, 1); Entry(6, 5, 1, 388); writer.Write(0u);
            tiff.Position = 340;
            foreach (var value in zero ? new uint[] { 0, 0, 0, 0, 0, 0 } : [48u, 51u, 24u, 2u, 21u, 3u])
            { writer.Write(value); writer.Write(1u); }
            writer.Write(12345u); writer.Write(1000u);
        }
        tiff.Position = 200; writer.Write((ushort)2);
        Entry(0x0201, 4, 1, 700); Entry(0x0202, 4, 1, (uint)preview.Length); writer.Write(0u);
        tiff.Position = 300; writer.Write(Encoding.ASCII.GetBytes("2025:07:10 22:30:12\0"));
        tiff.Position = 700;
        // Retain the JPEG signature but corrupt its contents to exercise WPF decoder exceptions.
        writer.Write(corruptPreview ? [0xff, 0xd8, 0xff, .. new byte[preview.Length - 3]] : preview);
        var bytes = tiff.ToArray();
        if (jpeg)
        {
            using var file = File.Create(path);
            file.Write(preview.AsSpan(0, 2));
            var size = bytes.Length + 8;
            file.Write([0xff, 0xe1, (byte)(size >> 8), (byte)size, (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0]);
            file.Write(bytes);
            file.Write(preview.AsSpan(2));
        }
        else File.WriteAllBytes(path, bytes);
        return path;

        void Entry(ushort tag, ushort type, uint count, uint value)
        { writer.Write(tag); writer.Write(type); writer.Write(count); writer.Write(value); }
    }

    private static string? Property(XDocument document, XName name) => (string?)document.Descendants(name).FirstOrDefault();
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private static void Equal<T>(T expected, T actual) => Check(EqualityComparer<T>.Default.Equals(expected, actual), $"Expected '{expected}', got '{actual}'.");
    private static void Near(double expected, double actual) => Check(Math.Abs(expected - actual) < 0.0000001, $"Expected {expected}, got {actual}.");
    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); } catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}.");
    }
}

