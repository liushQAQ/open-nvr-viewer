namespace OpenNvrViewer.Core.Recording;

/// <summary>Helpers for the raw video containers returned by NVR recording download APIs.</summary>
public static class ClipFileFormat
{
    /// <summary>
    /// Hikvision's ISAPI download response starts with a private header (usually 64 bytes,
    /// starting with a big-endian length 0x40) followed by a standard MPEG-PS stream whose first
    /// pack header is <c>00 00 01 BA</c>. Returns the offset of the first MPEG-PS pack header
    /// within the first <paramref name="count"/> bytes, or 0 when no marker is present (keep the
    /// bytes untouched so non-PS payloads are not damaged).
    /// </summary>
    public static int FindPsStart(ReadOnlySpan<byte> data)
    {
        int limit = Math.Min(data.Length - 3, 1024);
        for (int i = 0; i < limit; i++)
        {
            if (data[i] == 0x00 && data[i + 1] == 0x00 && data[i + 2] == 0x01 && data[i + 3] == 0xBA)
                return i;
        }
        return 0;
    }
}
