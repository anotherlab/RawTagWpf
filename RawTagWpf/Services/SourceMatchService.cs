using RawTagWpf.Models;

namespace RawTagWpf.Services;

public static class SourceMatchService
{
    public static ImageItem? FindClosest(IEnumerable<ImageItem> sources, ImageItem destination,
        double timeDifferenceHours, int maximumDifferenceMinutes = MatchWindow.DefaultMinutes)
    {
        if (!TimeDifference.IsValid(timeDifferenceHours))
            throw new ArgumentOutOfRangeException(nameof(timeDifferenceHours));
        if (!MatchWindow.IsValid(maximumDifferenceMinutes))
            throw new ArgumentOutOfRangeException(nameof(maximumDifferenceMinutes));
        var maximumGap = TimeSpan.FromMinutes(maximumDifferenceMinutes).Ticks;

        // Located images (including corrected XMP sidecars) already display the local time.
        // Unlocated images still need the camera-clock correction, based on their original EXIF.
        var targetTime = destination.HasLocation
            ? destination.DisplayTime ?? destination.OriginalCaptureTime
            : destination.OriginalCaptureTime ?? destination.DisplayTime;
        if (targetTime is not { } target) return null;
        if (!destination.HasLocation)
        {
            try { target = target.AddHours(timeDifferenceHours); }
            catch (ArgumentOutOfRangeException) { return null; }
        }

        ImageItem? closest = null;
        var smallestGap = long.MaxValue;
        var closestTime = DateTime.MaxValue;
        foreach (var source in sources)
        {
            if (source.ExifLocation?.IsValid != true || (source.DisplayTime ?? source.OriginalCaptureTime) is not { } time)
                continue;
            var gap = Math.Abs(time.Ticks - target.Ticks);
            if (gap > maximumGap) continue;
            // Resolve equal distances toward the earlier photograph, independent of list order.
            if (gap < smallestGap || (gap == smallestGap && time < closestTime))
            {
                closest = source;
                smallestGap = gap;
                closestTime = time;
            }
        }
        return closest;
    }
}
