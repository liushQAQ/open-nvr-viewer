using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using OpenNvrViewer.Core.Playback;
using Tesseract;

namespace OpenNvrViewer.Services;

/// <summary>
/// Reads the recorder/camera OSD timestamp (top-left or top-right) from a playback frame snapshot.
/// Used only to align the playback progress display with the picture the user actually sees.
/// All processing is local; no image ever leaves the machine.
/// </summary>
internal static class OsdClock
{
    private static readonly object EngineGate = new();
    private static TesseractEngine? _engine;
    private static bool _engineTried;
    private static string _engineError = "";

    private enum CropKind { Left, Right }
    private readonly record struct Prep(int Bright, int Dark, int EdgeRadius, int CloseRadius);

    private static readonly Prep[] Preps =
    {
        new(190, 80, 2, 1),
        new(225, 105, 2, 1),
        new(165, 65, 2, 1),
        new(200, 95, 3, 2),
    };

    /// <summary>
    /// Returns the OSD date/time parsed from the snapshot, mapped onto the date nearest <paramref name="near"/>.
    /// Returns null when no trustworthy timestamp could be read. <paramref name="detail"/> carries a short diagnostic.
    /// </summary>
    public static DateTime? TryReadTime(string imagePath, PlaybackProtocol protocol, DateTime near, out string detail)
    {
        detail = "";
        try
        {
            using var src = new Bitmap(imagePath);
            int w = src.Width, h = src.Height;
            if (w < 320 || h < 120)
            {
                detail = $"too small {w}x{h}";
                return null;
            }

            // Hikvision OSD is top-right, Uniview top-left. Always try the expected side first,
            // and fall back to the other side in case a device has custom OSD placement.
            CropKind[] order = protocol switch
            {
                PlaybackProtocol.Hikvision => new[] { CropKind.Right, CropKind.Left },
                // Uniview OSD is always top-left; skipping the opposite crop avoids false 15:xx reads
                // and makes each failed OCR pass faster, so calibration can take more attempts.
                PlaybackProtocol.Uniview => new[] { CropKind.Left },
                _ => new[] { CropKind.Left, CropKind.Right },
            };

            foreach (var kind in order)
            {
                // Uniview cameras with mixed white/black OSD glyphs over a busy background need a tighter
                // crop around the HH:mm:ss part; the broad crop below also contains the Chinese date text.
                if (kind == CropKind.Left)
                {
                    Rectangle tight = new Rectangle(
                        (int)(w * 0.2917), (int)(h * 0.0417),
                        Math.Max(1, (int)(w * 0.125)), Math.Max(1, (int)(h * 0.0602)));
                    if (tight.Width >= 24 && tight.Height >= 10)
                    {
                        foreach (int bright in new[] { 235, 240 })
                        {
                            string png = Path.Combine(Path.GetTempPath(), $"onv_osd_{Guid.NewGuid():N}.png");
                            try
                            {
                                if (!RenderComboMask(src, tight, bright, 50, 2, png))
                                    continue;
                                string? raw = RunOcr(png);
                                if (TryParseCandidate(raw, near, out DateTime cand, out string text))
                                {
                                    detail = $"left-tight {text} -> {cand:HH:mm:ss}";
                                    return cand;
                                }
                            }
                            finally
                            {
                                try { if (File.Exists(png)) File.Delete(png); } catch { }
                            }
                        }
                    }
                }

                Rectangle rc = kind == CropKind.Left
                    ? new Rectangle((int)(w * 0.300), (int)(h * 0.020), (int)(w * 0.200), (int)(h * 0.090))
                    : new Rectangle((int)(w * 0.600), (int)(h * 0.008), w - (int)(w * 0.600), (int)(h * 0.075));
                if (rc.Width < 24 || rc.Height < 10) continue;

                foreach (var prep in Preps)
                {
                    string png = Path.Combine(Path.GetTempPath(), $"onv_osd_{Guid.NewGuid():N}.png");
                    try
                    {
                        if (!RenderMask(src, rc, prep, png))
                            continue;
                        string? raw = RunOcr(png);
                        if (TryParseCandidate(raw, near, out DateTime cand, out string text))
                        {
                            detail = $"{kind} {text} -> {cand:HH:mm:ss}";
                            return cand;
                        }
                    }
                    finally
                    {
                        try { if (File.Exists(png)) File.Delete(png); } catch { }
                    }
                }
            }
            detail = "no time found";
            return null;
        }
        catch (Exception ex)
        {
            detail = ex.GetType().Name + ": " + ex.Message;
            return null;
        }
    }

    private static TesseractEngine? EnsureEngine(out string error)
    {
        error = "";
        lock (EngineGate)
        {
            if (_engine != null) return _engine;
            if (_engineTried)
            {
                error = _engineError;
                return null;
            }
            _engineTried = true;
            try
            {
                string dataDir = Path.Combine(AppContext.BaseDirectory, "tessdata");
                if (!File.Exists(Path.Combine(dataDir, "eng.traineddata")))
                {
                    _engineError = "tessdata/eng.traineddata missing";
                    error = _engineError;
                    return null;
                }
                var eng = new TesseractEngine(dataDir, "eng", EngineMode.LstmOnly);
                eng.SetVariable("tessedit_char_whitelist", "0123456789:");
                eng.DefaultPageSegMode = PageSegMode.RawLine;
                _engine = eng;
                return eng;
            }
            catch (Exception ex)
            {
                _engineError = ex.GetType().Name + ": " + ex.Message;
                error = _engineError;
                return null;
            }
        }
    }

    private static string? RunOcr(string pngPath)
    {
        lock (EngineGate)
        {
            var eng = EnsureEngine(out _);
            if (eng == null) return null;
            using var pix = Pix.LoadFromFile(pngPath);
            using var page = eng.Process(pix);
            return page.GetText();
        }
    }

    private static TimeSpan? ParseTimeOfDay(string raw)
    {
        string s = raw.Replace('：', ':').Replace('\r', ' ').Replace('\n', ' ').Trim();

        // Prefer an explicit HH:mm:ss (or H:mm:ss) group; take the last valid one, which is
        // the clock part in values such as "2027010112:54:11".
        TimeSpan? found = null;
        foreach (Match m in Regex.Matches(s, @"(\d{1,2})\s*:\s*(\d{1,2})\s*:\s*(\d{1,2})"))
        {
            if (int.TryParse(m.Groups[1].Value, out int hh) &&
                int.TryParse(m.Groups[2].Value, out int mm) &&
                int.TryParse(m.Groups[3].Value, out int ss) &&
                hh < 24 && mm < 60 && ss < 60)
                found = new TimeSpan(hh, mm, ss);
        }
        if (found != null) return found;

        // Some reads drop the colons (e.g. "125411" or "20270101125411"); use the trailing 6 digits.
        var digits = new string(s.Where(char.IsDigit).ToArray());
        if (digits.Length >= 6)
        {
            string tail = digits.Substring(digits.Length - 6);
            if (int.TryParse(tail.Substring(0, 2), out int hh) &&
                int.TryParse(tail.Substring(2, 2), out int mm) &&
                int.TryParse(tail.Substring(4, 2), out int ss) &&
                hh < 24 && mm < 60 && ss < 60)
                return new TimeSpan(hh, mm, ss);
        }
        return null;
    }

    private static bool TryParseCandidate(string? raw, DateTime near, out DateTime cand, out string text)
    {
        cand = default;
        text = "";
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var tod = ParseTimeOfDay(raw!);
        if (tod == null) return false;
        cand = near.Date + tod.Value;
        while ((cand - near).TotalHours > 12) cand = cand.AddDays(-1);
        while ((near - cand).TotalHours > 12) cand = cand.AddDays(1);
        text = raw!.Trim();
        return true;
    }

    /// <summary>
    /// Mixed-polarity mask for OSD overlays that draw white glyphs with a dark outline/shadow and,
    /// on some Uniview firmware, individual dark glyphs. Bright pixels are kept directly; dark pixels
    /// are kept only when they are not part of the outline of a nearby bright glyph.
    /// </summary>
    private static bool RenderComboMask(Bitmap src, Rectangle rc, int brightThreshold, int darkThreshold, int protectRadius, string outPng)
    {
        rc.Intersect(new Rectangle(0, 0, src.Width, src.Height));
        if (rc.Width < 16 || rc.Height < 8) return false;

        using var crop = src.Clone(rc, PixelFormat.Format32bppArgb);
        int w = crop.Width, h = crop.Height;
        var data = crop.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        int[] px = new int[w * h];
        try
        {
            for (int y = 0; y < h; y++)
                Marshal.Copy(data.Scan0 + y * data.Stride, px, y * w, w);
        }
        finally
        {
            crop.UnlockBits(data);
        }

        byte[] lum = new byte[w * h];
        for (int i = 0; i < px.Length; i++)
        {
            int p = px[i];
            int b = p & 0xff, g = (p >> 8) & 0xff, r = (p >> 16) & 0xff;
            lum[i] = (byte)((r * 77 + g * 150 + b * 29) >> 8);
        }

        bool[] bright = new bool[w * h];
        for (int i = 0; i < bright.Length; i++) bright[i] = lum[i] >= brightThreshold;
        bool[] mask = new bool[w * h];
        int rad = Math.Max(1, protectRadius);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = y * w + x;
                if (bright[idx]) { mask[idx] = true; continue; }
                if (lum[idx] > darkThreshold) continue;
                bool nearBright = false;
                int y0 = Math.Max(0, y - rad), y1 = Math.Min(h - 1, y + rad);
                int x0 = Math.Max(0, x - rad), x1 = Math.Min(w - 1, x + rad);
                for (int yy = y0; yy <= y1 && !nearBright; yy++)
                {
                    int row = yy * w;
                    for (int xx = x0; xx <= x1; xx++)
                    {
                        if (bright[row + xx]) { nearBright = true; break; }
                    }
                }
                if (!nearBright) mask[idx] = true;
            }
        }

        int scale = Math.Clamp((int)Math.Ceiling(100.0 / h), 2, 6);
        int ow = w * scale, oh = h * scale;
        using var outBmp = new Bitmap(ow, oh, PixelFormat.Format32bppArgb);
        var od = outBmp.LockBits(new Rectangle(0, 0, ow, oh), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        int[] rowBuf = new int[ow];
        try
        {
            for (int y = 0; y < oh; y++)
            {
                int sy = y / scale;
                for (int x = 0; x < ow; x++)
                {
                    int sx = x / scale;
                    rowBuf[x] = mask[sy * w + sx] ? unchecked((int)0xFF000000) : unchecked((int)0xFFFFFFFF);
                }
                Marshal.Copy(rowBuf, 0, od.Scan0 + y * od.Stride, ow);
            }
        }
        finally
        {
            outBmp.UnlockBits(od);
        }
        outBmp.Save(outPng, System.Drawing.Imaging.ImageFormat.Png);
        return true;
    }

    private static bool RenderMask(Bitmap src, Rectangle rc, Prep prep, string outPng)
    {
        rc.Intersect(new Rectangle(0, 0, src.Width, src.Height));
        if (rc.Width < 16 || rc.Height < 8) return false;

        using var crop = src.Clone(rc, PixelFormat.Format32bppArgb);
        int w = crop.Width, h = crop.Height;
        var data = crop.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        int[] px = new int[w * h];
        try
        {
            for (int y = 0; y < h; y++)
                Marshal.Copy(data.Scan0 + y * data.Stride, px, y * w, w);
        }
        finally
        {
            crop.UnlockBits(data);
        }

        byte[] lum = new byte[w * h];
        for (int i = 0; i < px.Length; i++)
        {
            int p = px[i];
            int b = p & 0xff, g = (p >> 8) & 0xff, r = (p >> 16) & 0xff;
            lum[i] = (byte)((r * 77 + g * 150 + b * 29) >> 8);
        }

        bool[] mask = new bool[w * h];
        int rad = Math.Max(1, prep.EdgeRadius);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = y * w + x;
                if (lum[idx] < prep.Bright) continue;
                bool hasDark = false;
                int y0 = Math.Max(0, y - rad), y1 = Math.Min(h - 1, y + rad);
                int x0 = Math.Max(0, x - rad), x1 = Math.Min(w - 1, x + rad);
                for (int yy = y0; yy <= y1 && !hasDark; yy++)
                {
                    int row = yy * w;
                    for (int xx = x0; xx <= x1; xx++)
                    {
                        if (lum[row + xx] <= prep.Dark) { hasDark = true; break; }
                    }
                }
                mask[idx] = hasDark;
            }
        }

        int cr = prep.CloseRadius;
        if (cr > 0)
        {
            // Morphological closing (dilate then erode) fills hollow strokes.
            bool[] dil = new bool[w * h];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    if (!mask[y * w + x]) continue;
                    int y0 = Math.Max(0, y - cr), y1 = Math.Min(h - 1, y + cr);
                    int x0 = Math.Max(0, x - cr), x1 = Math.Min(w - 1, x + cr);
                    for (int yy = y0; yy <= y1; yy++)
                        for (int xx = x0; xx <= x1; xx++)
                            dil[yy * w + xx] = true;
                }
            }
            bool[] ero = new bool[w * h];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    bool all = true;
                    int y0 = Math.Max(0, y - cr), y1 = Math.Min(h - 1, y + cr);
                    int x0 = Math.Max(0, x - cr), x1 = Math.Min(w - 1, x + cr);
                    for (int yy = y0; yy <= y1 && all; yy++)
                        for (int xx = x0; xx <= x1; xx++)
                            if (!dil[yy * w + xx]) { all = false; break; }
                    ero[y * w + x] = all;
                }
            }
            mask = ero;
        }

        int scale = Math.Clamp((int)Math.Ceiling(140.0 / h), 2, 6);
        int ow = w * scale, oh = h * scale;
        using var outBmp = new Bitmap(ow, oh, PixelFormat.Format32bppArgb);
        var od = outBmp.LockBits(new Rectangle(0, 0, ow, oh), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        int[] rowBuf = new int[ow];
        try
        {
            for (int y = 0; y < oh; y++)
            {
                int sy = y / scale;
                for (int x = 0; x < ow; x++)
                {
                    int sx = x / scale;
                    rowBuf[x] = mask[sy * w + sx] ? unchecked((int)0xFF000000) : unchecked((int)0xFFFFFFFF);
                }
                Marshal.Copy(rowBuf, 0, od.Scan0 + y * od.Stride, ow);
            }
        }
        finally
        {
            outBmp.UnlockBits(od);
        }
        outBmp.Save(outPng, System.Drawing.Imaging.ImageFormat.Png);
        return true;
    }
}
