using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using JustDownIt.Core.Models;

namespace JustDownIt.Core.Media;

public static partial class YtDlpParser
{
    [GeneratedRegex(
        @"^\[download\]\s+(?<pct>\d+(?:\.\d+)?)%\s+of\s+~?\s*(?<total>\d+(?:\.\d+)?)(?<tunit>[KMGTP]?i?B)(?:\s+in\s+\d{2}:\d{2}(?::\d{2})?)?\s+at\s+(?:(?<speed>\d+(?:\.\d+)?)(?<sunit>[KMGTP]?i?B)/s|Unknown\s*B/s)(?:\s+ETA\s+(?:(?<eta>\d{2}:\d{2}(?::\d{2})?)|Unknown))?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ProgressRegex();

    public static MediaInfo ParseInfoJson(string json, string sourceUrl)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var title = TryGetString(root, "title") ?? "Untitled Media";
        var uploader = TryGetString(root, "uploader") ?? TryGetString(root, "channel");
        var durationSecs = TryGetDouble(root, "duration");
        TimeSpan? duration = durationSecs.HasValue && durationSecs.Value >= 0
            ? TimeSpan.FromSeconds(durationSecs.Value)
            : null;
        var thumbnail = TryGetString(root, "thumbnail");

        var formats = new List<MediaFormatOption>();
        if (root.TryGetProperty("formats", out var fArray) && fArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in fArray.EnumerateArray())
            {
                if (f.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var formatId = TryGetString(f, "format_id") ?? string.Empty;
                if (string.IsNullOrWhiteSpace(formatId))
                {
                    continue;
                }

                var ext = TryGetString(f, "ext") ?? "mp4";
                var vcodec = TryGetString(f, "vcodec");
                var acodec = TryGetString(f, "acodec");

                // Skip storyboard/thumbnail-only mhtml entries that cannot be downloaded as video/audio.
                if (string.Equals(ext, "mhtml", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var width = TryGetInt32(f, "width");
                var height = TryGetInt32(f, "height");
                var fps = TryGetDouble(f, "fps");
                var hdr = TryGetString(f, "dynamic_range");
                var size = TryGetInt64(f, "filesize") ?? TryGetInt64(f, "filesize_approx");
                if (size is null or <= 0 && durationSecs is > 0)
                {
                    var tbr = TryGetDouble(f, "tbr");
                    if (tbr is > 0)
                    {
                        size = (long)Math.Round(tbr.Value * 1000.0 / 8.0 * durationSecs.Value);
                    }
                }

                var formatNote = TryGetString(f, "format_note");
                var protocol = TryGetString(f, "protocol");
                if (string.IsNullOrWhiteSpace(vcodec) &&
                    (height is > 0 || width is > 0) &&
                    !string.IsNullOrWhiteSpace(protocol) &&
                    protocol.Contains("m3u8", StringComparison.OrdinalIgnoreCase))
                {
                    vcodec = "hls";
                }

                var resLabel = height is > 0
                    ? $"{height.Value}p"
                    : (!string.IsNullOrWhiteSpace(formatNote) ? formatNote : "Audio");
                var fpsLabel = fps.HasValue && fps.Value >= 48 ? $"{Math.Round(fps.Value)}fps" : string.Empty;
                var hdrLabel = !string.IsNullOrWhiteSpace(hdr) && !string.Equals(hdr, "SDR", StringComparison.OrdinalIgnoreCase)
                    ? hdr
                    : string.Empty;
                var codecLabel = !string.IsNullOrWhiteSpace(vcodec) && !string.Equals(vcodec, "none", StringComparison.OrdinalIgnoreCase)
                    ? vcodec
                    : (!string.IsNullOrWhiteSpace(acodec) && !string.Equals(acodec, "none", StringComparison.OrdinalIgnoreCase)
                        ? acodec
                        : string.Empty);

                var display = string.Join(" · ", new[] { resLabel, ext.ToUpperInvariant(), fpsLabel, hdrLabel, codecLabel }
                    .Where(static s => !string.IsNullOrWhiteSpace(s) && !string.Equals(s, "none", StringComparison.OrdinalIgnoreCase)));

                formats.Add(new MediaFormatOption(formatId, ext, height, width, fps, vcodec, acodec, hdr, size, display));
            }
        }

        formats.Sort(static (a, b) => (b.Height ?? 0).CompareTo(a.Height ?? 0));

        var subtitles = new List<string>();
        if (root.TryGetProperty("subtitles", out var subObj) && subObj.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in subObj.EnumerateObject())
            {
                subtitles.Add(prop.Name);
            }
        }

        return new MediaInfo(sourceUrl, title, uploader, duration, thumbnail, formats, subtitles);
    }

    private static string? TryGetString(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out var prop))
        {
            return null;
        }

        return prop.ValueKind switch
        {
            JsonValueKind.String => prop.GetString(),
            JsonValueKind.Number => prop.GetRawText(),
            _ => null
        };
    }

    private static int? TryGetInt32(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out var prop))
        {
            return null;
        }

        if (prop.ValueKind == JsonValueKind.Number)
        {
            if (prop.TryGetInt32(out var iv))
            {
                return iv;
            }

            if (prop.TryGetDouble(out var dv) && double.IsFinite(dv))
            {
                return (int)Math.Round(dv);
            }
        }

        return null;
    }

    private static long? TryGetInt64(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out var prop))
        {
            return null;
        }

        if (prop.ValueKind == JsonValueKind.Number)
        {
            if (prop.TryGetInt64(out var lv))
            {
                return lv;
            }

            if (prop.TryGetDouble(out var dv) && double.IsFinite(dv))
            {
                return (long)Math.Round(dv);
            }
        }

        return null;
    }

    private static double? TryGetDouble(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out var prop))
        {
            return null;
        }

        return prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out var dv) && double.IsFinite(dv)
            ? dv
            : null;
    }

    public static bool TryParseProgressLine(string? line, out MediaProgressUpdate? update)
    {
        update = null;
        if (string.IsNullOrWhiteSpace(line))
        {
            return false;
        }

        var match = ProgressRegex().Match(line.Trim());
        if (!match.Success)
        {
            return false;
        }

        if (!double.TryParse(match.Groups["pct"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var pct) ||
            !double.TryParse(match.Groups["total"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var totalVal))
        {
            return false;
        }

        double speedBps = 0;
        if (match.Groups["speed"].Success &&
            double.TryParse(match.Groups["speed"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var speedVal))
        {
            speedBps = speedVal * GetUnitMultiplier(match.Groups["sunit"].Value);
        }

        var totalBytes = (long)Math.Round(totalVal * GetUnitMultiplier(match.Groups["tunit"].Value));
        var downloadedBytes = (long)Math.Round(totalBytes * (Math.Clamp(pct, 0.0, 100.0) / 100.0));

        TimeSpan? eta = null;
        if (match.Groups["eta"].Success)
        {
            var etaText = match.Groups["eta"].Value;
            if (TimeSpan.TryParseExact(
                    etaText,
                    [@"mm\:ss", @"hh\:mm\:ss"],
                    CultureInfo.InvariantCulture,
                    out var parsedEta))
            {
                eta = parsedEta;
            }
        }

        update = new MediaProgressUpdate(pct, totalBytes, downloadedBytes, speedBps, eta);
        return true;
    }

    private static double GetUnitMultiplier(string unit) => unit.ToUpperInvariant() switch
    {
        "B" => 1,
        "KB" => 1_000,
        "KIB" => 1_024,
        "MB" => 1_000_000,
        "MIB" => 1_048_576,
        "GB" => 1_000_000_000,
        "GIB" => 1_073_741_824,
        "TB" => 1_000_000_000_000,
        "TIB" => 1_099_511_627_776,
        _ => 1
    };
}
