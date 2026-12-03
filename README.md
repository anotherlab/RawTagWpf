# RawTag
![screenshot 01](images/screenshot01.jpg)
This screenshot shows a single image in the source list being used to supply the location for four images selected in the destination list.

RawTag is a open-source Windows desktop application built with C# and .NET 11. It helps add
approximate GPS locations and correct capture times for photographs by writing
Adobe XMP sidecar files alongside the original images.

It was created for a common travel photography problem: a camera stays set to
its home time zone while a phone records the correct local time and location.
RawTag lets you match camera photos to nearby phone photos by capture time, then
copy their location and apply a configurable time correction. Sony RAW (`.arw`),
JPEG, and DNG files are supported workflows. Other raw file formats should work, but I only have the Sony files to test with.

This app was built to provide sidecar files RAW files. It's not limited to the RAW formats, you can use it for JPG, PNG, etc.

**Original image files are left unchanged.** For example, updating `DSC01234.arw`
creates or updates `DSC01234.xmp` in the same folder.

## Why I build this app ##
I use a Sony A6400 as my camera and shoot in RAW+JPEG. I use the [Sony Imaging Edge Mobile](https://play.google.com/store/apps/details?id=com.sony.playmemories.mobile&hl=en_US) app on my phone and when it's connected with the camera, it supplies the current local time and geolocation to the camera. 

I use Android and if I haven't used the Imaging Edge app for while, Android takes away it's ability to run in the background. That breaks the connection to the camera. I was on vacation recently and discovered that about a quarter of my pictures had not been geo-tagged.

I tend to take a few shots from my phone when I'm using the camera. It gives me something to share immediately. Those pictures will be geotagged as well. Before I learned that Imaging Edge could be used to geotag camera images, that was how I could tag the images that I was shooting on the camera.

This app is designed to make the process easier. I decided on writing xmp sidecar files for a couple of reasons. First, I don't have to worry about wonky code writing bad data back to a RAW file. Second, I could roll back the changes by editing or deleting the .xmp file.

## XMP ##
XMP is ISO standard file format, [created by Adobe](https://developer.adobe.com/xmp/docs/xmp-specifications/). Many image viewing and manipulation apps will read an XMP file, if it exists.  It's XML, so it's easy to parse.  Here is a sample .xmp file:

```xml
<?xpacket begin="" id="W5M0MpCehiHzreSzNTczkc9d"?>
<x:xmpmeta xmlns:x="adobe:ns:meta/" x:xmptk="RawTag .NET 11">
  <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
    <rdf:Description rdf:about="" xmlns:exif="http://ns.adobe.com/exif/1.0/" xmlns:xmp="http://ns.adobe.com/xap/1.0/" xmlns:photoshop="http://ns.adobe.com/photoshop/1.0/">
      <exif:GPSLatitude>52,22.524636N</exif:GPSLatitude>
      <exif:GPSLongitude>4,54.007698E</exif:GPSLongitude>
      <exif:GPSAltitude>51000/1000</exif:GPSAltitude>
      <exif:GPSAltitudeRef>0</exif:GPSAltitudeRef>
      <exif:GPSVersionID>2.3.0.0</exif:GPSVersionID>
      <exif:GPSMapDatum>WGS-84</exif:GPSMapDatum>
      <exif:DateTimeOriginal>2026-11-01T15:03:44</exif:DateTimeOriginal>
      <exif:DateTimeDigitized>2026-11-01T15:03:44</exif:DateTimeDigitized>
      <xmp:CreateDate>2026-11-01T15:03:44</xmp:CreateDate>
      <photoshop:DateCreated>2026-11-01T15:03:44</photoshop:DateCreated>
      <xmp:MetadataDate>2026-12-01T04:35:41.2670348+00:00</xmp:MetadataDate>
    </rdf:Description>
  </rdf:RDF>
</x:xmpmeta>
<?xpacket end="w"?>
```
The attribute with ```id="W5M0MpCehiHzreSzNTczkc9d"``` is a magic cookie. This makes it easy for apps that are scanning .xmp files to quickly see that this is sidecar file.

This block is where we set the geolocation for the image
```xml
      <exif:GPSLatitude>52,22.524636N</exif:GPSLatitude>
      <exif:GPSLongitude>4,54.007698E</exif:GPSLongitude>
      <exif:GPSAltitude>51000/1000</exif:GPSAltitude>
      <exif:GPSAltitudeRef>0</exif:GPSAltitudeRef>
      <exif:GPSVersionID>2.3.0.0</exif:GPSVersionID>
      <exif:GPSMapDatum>WGS-84</exif:GPSMapDatum>
```

And we override the timestamp with
```xml
      <exif:DateTimeOriginal>2026-11-01T15:03:44</exif:DateTimeOriginal>
```

RawTag writes out these fields. I used Adobe Lightroom Classic and [FastRawViewer](https://www.fastrawviewer.com/) to validate the sidecar files were being written out correctly.

Lightroom only reads the .xmp files when you import an image. If you have already imported the image, you will need to import it again. You will want to tag the locations before importing the images.

## Download and install — Windows x64

Download packaged builds from [GitHub Releases](https://github.com/anotherlab/RawTagWpf/releases).
The current packages are published as
[v1.0.1 (prerelease)](https://github.com/anotherlab/RawTagWpf/releases/tag/v1.0.1):

| Package | Download | How to use it |
| --- | --- | --- |
| Windows x64 installer | [RawTagWPF-win-Setup.exe](https://github.com/anotherlab/RawTagWpf/releases/download/v1.0.1/RawTagWPF-win-Setup.exe) | Run the installer, then launch the installed application. |
| Windows x64 portable ZIP | [RawTagWPF-win-Portable.zip](https://github.com/anotherlab/RawTagWpf/releases/download/v1.0.1/RawTagWPF-win-Portable.zip) | Extract the entire ZIP to a folder, then run **Raw Tag.exe** from that folder. |

The packaged Windows x64 builds include the .NET 11 desktop runtime. You do not
need the .NET SDK, a separate .NET installation, or Git to use these downloads.

For the portable edition, keep **Raw Tag.exe**, the **current** folder, and the
other extracted files together. Use the launcher at the top level of the
extracted folder. See [Releases](https://github.com/anotherlab/RawTagWpf/releases)
for release notes and newer downloads.

## Features

- Two thumbnail collections: a single-selection **Source location** list and a
  multiselection **Destination** list.
- Capture dates and times below each image, with a globe corner overlay for EXIF
  locations and an **xmp** corner badge when the displayed location comes from
  an XMP sidecar. A sidecar containing only a timestamp does not change an EXIF
  globe; valid sidecar coordinates take precedence when both sources exist.
- Hover over a photo in either collection for a larger thumbnail, filename,
  capture time, location source and coordinates, and full file path. Hover
  previews reuse the cached thumbnail and close when their card is recycled.
- Right-click a photo and choose **Show location** to open Google Maps in your
  default browser with a pin at its displayed EXIF or XMP coordinates. The menu
  item is disabled when the photo has no valid location.
- Folder pickers and editable file-pattern lists, including `*.jpg`, `*.dng`,
  and `*.arw`. Combine patterns with semicolons, such as `*.jpg;*.jpeg;*.heic`.
- An **Only show unlocated images** filter for destinations, including location
  information already saved in XMP sidecars.
- Automatic selection and scrolling to the closest eligible source photo when
  you select a destination photo, controlled by the **Select closest match**
  checkbox (checked by default).
- A saved time-zone difference picker and a maximum time gap for matching.
- Background preview loading, recycled image cards, and a bounded thumbnail
  cache for browsing large folders.
- Saved folders, patterns, filters, matching settings, and window position,
  size, and maximized state.

## Build from source

### Requirements

- Windows, because the application uses WPF.
- The [.NET 11 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/11.0) to
  build and run from source. The SDK includes the desktop runtime.
- Git to clone the repository.

The SDK is required for development. If you distribute a framework-dependent
build produced by the commands below, its users need the .NET 11 **Desktop
Runtime** from the same download page. The packaged releases above already
include that runtime.

### Build and run

In PowerShell:

```powershell
git clone https://github.com/anotherlab/RawTagWpf.git
cd RawTagWpf
dotnet restore RawTagWpf.slnx
dotnet build RawTagWpf.slnx --configuration Release --no-restore
dotnet run --project RawTagWpf --configuration Release --no-build
```

After building, the executable is at
`RawTagWpf\bin\Release\net11.0-windows\RawTagWpf.exe`.

## Using RawTag

1. In **Source location**, choose the folder containing your reference photos,
   select a file pattern, and click **Refresh**. Phone photos with correct local
   capture times and EXIF GPS coordinates make useful references.
2. In **Destination**, choose the camera-photo folder and pattern, then click
   **Refresh**. Leave **Only show unlocated images** checked to focus on photos
   that need a location. Scans cover the chosen folder, excluding subfolders.
3. Set **Time zone difference (hours)** to the amount to add to the camera's
   recorded time. The default is **+6 hours**. Negative values subtract time;
   choices run from -24 to +24 hours in 15-minute increments.
4. Set **Match within (minutes)** to the largest acceptable time gap between a
   destination and a source. The default is **60 minutes**. Choices are 15, 30,
   45, 60, 75, 90, 105, 120, 180, 240, 300, 360, 420, and 480 minutes.
5. Leave **Select closest match** checked and select a destination photo.
   RawTag selects and reveals the closest source photo with a capture time and
   valid EXIF location, provided it is within the chosen time window. If there
   is no match, the source selection is cleared.
   Clear **Select closest match** to choose a source manually and keep that
   selection while choosing destinations. This preference is saved between
   sessions.
6. Use Ctrl+click, Shift+click, **Select all**, or **Select none** to manage the
   destination selection. Check the selected source, then click
   **Update Location**.

**Each update uses one source location for every selected destination.** Selecting
multiple destinations does not assign a different source location to each one.
The update button requires a source with valid EXIF GPS coordinates and at least
one selected destination.

Updated photos acquire an **xmp** badge and disappear from the destination view
while **Only show unlocated images** is enabled. Uncheck the filter to see them
again. The status area reports successful sidecar writes and failures.

To inspect a photo before updating it, hover over its thumbnail for a larger
preview and its filename, date, location, and full path. The location line
identifies whether the coordinates come from EXIF or an XMP sidecar.
Right-click the photo and choose **Show location** to view those coordinates
as a pin in Google Maps using your default browser. Photos without a valid
location have this menu item disabled. With multiple photos selected, the menu
uses the photo you right-clicked.

## How time matching works

For an **unlocated destination**, RawTag compares its original EXIF capture time
plus the selected time difference against source capture times. For a destination
that already has a valid location, it compares the displayed time directly. This
includes corrected times read from existing XMP sidecars.

For example, with a +6-hour difference, a camera photo recorded at 08:00 is
matched against reference photos around 14:00. A reference at 14:07 qualifies
with a 15-minute match window; one at 14:16 does not. The window applies before
and after the adjusted time, including its exact boundary.

While **Select closest match** is checked, changing either matching setting
immediately rechecks the active destination. Rechecking the checkbox matches the
currently active destination. Turning it off preserves your chosen source while
you select destinations or adjust the matching settings.

Equal-distance matches favor the earlier source photo. Photos without a usable
capture time cannot be matched automatically. Coordinates of `(0, 0)` are treated
as missing GPS data.

The time difference is a fixed adjustment you choose. RawTag does not infer time
zones or daylight-saving rules from coordinates.

## What is written to XMP

**Update Location** writes the selected source's latitude, longitude, and altitude
when available. Each destination's capture timestamp is calculated as:

```text
Original destination EXIF capture time + selected time difference
```

This calculation also applies when updating a destination that already has a
location. Repeating an update or changing the offset always starts from the
original image's EXIF time, so adjustments do not accumulate.

The sidecar contains GPS metadata and synchronized capture-time fields, including
`exif:DateTimeOriginal`, `exif:DateTimeDigitized`, `xmp:CreateDate`, and
`photoshop:DateCreated`. Existing unrelated XMP properties, such as ratings and
editing settings, are preserved. Sidecars are written to a temporary file and
replaced after a successful write. An unreadable existing sidecar is reported
instead of overwritten.

A destination without a usable EXIF timestamp is reported as a failure. If
selected images with different extensions would share the same sidecar name,
RawTag asks you to select only one image for each name.

Support for reading external XMP sidecars depends on your photo editor and image
format.

## Previews and settings

RAW previews use embedded JPEG thumbnails. Other previews depend on the image
format and available Windows codecs. An unavailable thumbnail does not prevent
RawTag from reading the image's EXIF metadata.

The installed and portable editions both store preferences in
`%LOCALAPPDATA%\RawTag\settings.json`. This includes the image folders, patterns,
**Only show unlocated images**, **Select closest match**, time difference,
matching window, and window position and size. Existing folders are automatically
reloaded when the application starts.

## Development and tests

The solution contains the WPF application in `RawTagWpf` and an executable
regression-test harness in `RawTagWpf.Tests`. Run the tests on Windows:

```powershell
dotnet run --project RawTagWpf.Tests --configuration Release
```

The harness covers EXIF reading, time matching and limits, settings persistence,
XMP preservation and repeated updates, EXIF/XMP location badges, enlarged hover
previews, Google Maps context menus, thumbnail cancellation and recycling, and
browsing a generated 1,200-image collection. Map-opening tests capture the URL
instead of launching a browser. The harness exits with a nonzero status if a
test fails.

Key dependencies:

- [MetadataExtractor](https://github.com/drewnoakes/metadata-extractor-dotnet)
  reads image metadata; licensed under Apache-2.0.
- [VirtualizingWrapPanel](https://github.com/sbaeumlisberger/VirtualizingWrapPanel)
  provides the virtualized thumbnail grid; licensed under MIT.
- [Velopack](https://github.com/velopack/velopack) provides Windows application
  packaging and install/update/uninstall lifecycle hooks; licensed under MIT.

## License

RawTag is licensed under the [MIT License](LICENSE).
Third-party dependencies retain their respective licenses.
