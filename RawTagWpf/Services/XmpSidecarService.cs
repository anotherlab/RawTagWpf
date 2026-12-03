using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using RawTagWpf.Models;

namespace RawTagWpf.Services;

public sealed class XmpSidecarService
{
    public static readonly XNamespace Exif = "http://ns.adobe.com/exif/1.0/";
    public static readonly XNamespace Xmp = "http://ns.adobe.com/xap/1.0/";
    public static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly XNamespace Meta = "adobe:ns:meta/";
    private static readonly XNamespace Photoshop = "http://ns.adobe.com/photoshop/1.0/";
    private static readonly XNamespace ExifEx = "http://cipa.jp/exif/1.0/";

    public (PhotoLocation? Location, DateTime? CaptureTime) Read(string path)
    {
        var document = Load(path);
        var descriptions = PrimaryDescriptions(document).ToArray();
        string? Value(XName name) => descriptions.Select(d => (string?)d.Attribute(name)
            ?? (string?)d.Element(name)).FirstOrDefault(v => v is not null);

        PhotoLocation? location = null;
        if (TryParseCoordinate(Value(Exif + "GPSLatitude"), true, out var latitude)
            && TryParseCoordinate(Value(Exif + "GPSLongitude"), false, out var longitude))
        {
            double? altitude = TryParseRational(Value(Exif + "GPSAltitude"), out var height) ? height : null;
            if (Value(Exif + "GPSAltitudeRef") == "1") altitude = -altitude;
            var candidate = new PhotoLocation(latitude, longitude, altitude);
            if (candidate.IsValid) location = candidate;
        }

        var timeText = Value(Exif + "DateTimeOriginal") ?? Value(Xmp + "CreateDate");
        // Retain the written wall-clock time; never convert it to this PC's timezone.
        DateTime? time = DateTimeOffset.TryParse(timeText, CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var parsed) ? DateTime.SpecifyKind(parsed.DateTime, DateTimeKind.Unspecified) : null;
        return (location, time);
    }

    public DateTime Write(ImageItem image, PhotoLocation location, double timeDifferenceHours = TimeDifference.DefaultHours)
    {
        if (!TimeDifference.IsValid(timeDifferenceHours))
            throw new ArgumentOutOfRangeException(nameof(timeDifferenceHours),
                "Choose a time difference between -24 and +24 hours in 15-minute steps.");
        if (!location.IsValid) throw new InvalidOperationException("The source has no valid EXIF location.");
        if (image.OriginalCaptureTime is not { } original)
            throw new InvalidOperationException("No EXIF capture time is available; no XMP was written.");
        if (!File.Exists(image.FilePath))
            throw new FileNotFoundException("The destination image no longer exists. Refresh the collection.", image.FilePath);

        var corrected = DateTime.SpecifyKind(original, DateTimeKind.Unspecified).AddHours(timeDifferenceHours);
        var path = image.SidecarPath;
        if (string.Equals(path, image.FilePath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("An XMP file cannot be used as a destination image.");

        var document = File.Exists(path) ? Load(path) : new XDocument(
            new XProcessingInstruction("xpacket", "begin=\"\uFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\""),
            new XElement(Meta + "xmpmeta", new XAttribute(XNamespace.Xmlns + "x", Meta),
                new XAttribute(Meta + "xmptk", "RawTag .NET 11"),
                new XElement(Rdf + "RDF", new XAttribute(XNamespace.Xmlns + "rdf", Rdf))),
            new XProcessingInstruction("xpacket", "end=\"w\""));

        var rdf = document.Descendants(Rdf + "RDF").FirstOrDefault()
            ?? throw new InvalidDataException("The existing sidecar is not an RDF XMP document.");
        var descriptions = PrimaryDescriptions(document).ToList();
        if (descriptions.Count == 0)
        {
            var description = new XElement(Rdf + "Description", new XAttribute(Rdf + "about", ""));
            rdf.Add(description);
            descriptions.Add(description);
        }
        var target = descriptions[0];
        target.SetAttributeValue(XNamespace.Xmlns + "exif", Exif);
        target.SetAttributeValue(XNamespace.Xmlns + "xmp", Xmp);
        target.SetAttributeValue(XNamespace.Xmlns + "photoshop", Photoshop);

        void Set(XName name, string? value)
        {
            foreach (var description in descriptions)
            {
                description.Attributes(name).Remove();
                description.Elements(name).Remove();
            }
            if (value is not null) target.Add(new XElement(name, value));
        }

        Set(Exif + "GPSLatitude", FormatCoordinate(location.Latitude, true));
        Set(Exif + "GPSLongitude", FormatCoordinate(location.Longitude, false));
        var altitude = location.Altitude is { } a && double.IsFinite(a) ? a : (double?)null;
        Set(Exif + "GPSAltitude", altitude is { } h
            ? $"{decimal.Round((decimal)Math.Abs(h) * 1000).ToString(CultureInfo.InvariantCulture)}/1000" : null);
        Set(Exif + "GPSAltitudeRef", altitude is { } alt ? (alt < 0 ? "1" : "0") : null);
        Set(Exif + "GPSVersionID", "2.3.0.0");
        Set(Exif + "GPSMapDatum", "WGS-84");
        // An old GPS fix time or EXIF offset would contradict the new approximate location/time.
        Set(Exif + "GPSTimeStamp", null);
        Set(ExifEx + "OffsetTimeOriginal", null);
        Set(ExifEx + "OffsetTimeDigitized", null);
        var timestamp = corrected.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture);
        Set(Exif + "DateTimeOriginal", timestamp);
        Set(Exif + "DateTimeDigitized", timestamp);
        Set(Xmp + "CreateDate", timestamp);
        Set(Photoshop + "DateCreated", timestamp);
        Set(Xmp + "MetadataDate", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));

        // Write in the same directory, then atomically replace the old sidecar only after success.
        var temporaryPath = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var writer = XmlWriter.Create(temporaryPath, new XmlWriterSettings
                   { Encoding = new UTF8Encoding(false), Indent = true, OmitXmlDeclaration = true }))
                document.Save(writer);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
        return corrected;
    }

    private static XDocument Load(string path)
    {
        using var reader = XmlReader.Create(path, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
            MaxCharactersInDocument = 20 * 1024 * 1024
        });
        return XDocument.Load(reader);
    }

    private static IEnumerable<XElement> PrimaryDescriptions(XDocument document) =>
        document.Descendants(Rdf + "RDF").Elements(Rdf + "Description")
            .Where(d => string.IsNullOrEmpty((string?)d.Attribute(Rdf + "about")));

    private static string FormatCoordinate(double coordinate, bool latitude)
    {
        var absolute = Math.Abs(coordinate);
        var degrees = (int)absolute;
        var minutes = Math.Round((absolute - degrees) * 60, 8);
        if (minutes >= 60) { degrees++; minutes = 0; }
        var hemisphere = latitude ? (coordinate < 0 ? 'S' : 'N') : (coordinate < 0 ? 'W' : 'E');
        return string.Create(CultureInfo.InvariantCulture, $"{degrees},{minutes:0.########}{hemisphere}");
    }

    private static bool TryParseCoordinate(string? text, bool latitude, out double coordinate)
    {
        coordinate = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim();
        var hemisphere = char.ToUpperInvariant(text[^1]);
        if (!(latitude ? hemisphere is 'N' or 'S' : hemisphere is 'E' or 'W')) return false;
        var parts = text[..^1].Split(',');
        if (parts.Length is not (2 or 3)
            || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var degrees)
            || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var minutes)
            || degrees < 0 || minutes is < 0 or >= 60) return false;
        var seconds = 0d;
        if (parts.Length == 3 && (!double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out seconds)
            || seconds is < 0 or >= 60)) return false;
        coordinate = (degrees + minutes / 60 + seconds / 3600) * (hemisphere is 'S' or 'W' ? -1 : 1);
        return double.IsFinite(coordinate) && Math.Abs(coordinate) <= (latitude ? 90 : 180);
    }

    private static bool TryParseRational(string? text, out double value)
    {
        value = 0;
        if (text is null) return false;
        var parts = text.Split('/');
        if (parts.Length > 2 || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            return false;
        if (parts.Length == 2)
        {
            if (!double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var denominator)
                || denominator == 0) return false;
            value /= denominator;
        }
        return double.IsFinite(value);
    }
}
