using System.Text.Json.Nodes;

namespace UltimateControlCenter.Services;

public sealed partial class CinemaAndSystemService
{
    // Verify only. Opening frames can decode even when later regions or seek tables are blank.
    // Keep playback and metadata browsing free of the extra disk reads.
    internal static string VideoSampleState(string file, long length, long modifiedTicks,
        JsonArray? frames, int? videoIndex, string diagnostics)
    {
        var source = InspectMediaSource(file, true, CancellationToken.None);
        var current = new FileInfo(file);
        if (!current.Exists || current.Length != length || current.LastWriteTimeUtc.Ticks != modifiedTicks)
            return "file changed";
        if (source.State == "empty regions")
            return $"Check file completeness · {source.Empty} of {source.Checked} regions are blank";
        if (source.State is not ("sampled" or "small file")) return source.State;

        // ffprobe can return success for a poster frame or after a recoverable decode error.
        // It is run with -v error. Do not surface arbitrary decoder text or local paths.
        if (videoIndex is null || frames?.OfType<JsonObject>().Any(frame =>
            frame["media_type"]?.ToString() == "video" &&
            frame["stream_index"]?.GetValue<int>() == videoIndex) != true) return "no-frames";
        return string.IsNullOrWhiteSpace(diagnostics) ? "sample-decoded" : "Check sample · ffprobe reported errors";
    }
}
