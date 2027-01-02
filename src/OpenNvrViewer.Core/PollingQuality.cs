namespace OpenNvrViewer.Core;

/// <summary>
/// Polling (tour) picture quality. Sub streams are sharp in 6/9/16-way grids, but a 1/4-way
/// polling tile is much larger than the sub stream and looks soft. Auto therefore uses the main
/// stream only for 1/4-way pages (at most four streams alive at once) and keeps the sub stream
/// for 6/9/16-way pages; High always uses main, Low always uses sub.
/// </summary>
public static class PollingQuality
{
    public const int Auto = 0;
    public const int High = 1;
    public const int Low = 2;

    public static int Normalize(int quality)
        => quality is High or Low ? quality : Auto;

    /// <summary>True when a polling page of this size should request the main stream.</summary>
    public static bool UseMainStream(int quality, int pageSize)
    {
        return Normalize(quality) switch
        {
            High => true,
            Low => false,
            _ => PollingPlanner.NormalizePageSize(pageSize) <= 4
        };
    }
}
