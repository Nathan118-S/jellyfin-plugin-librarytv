using System;
using System.Collections.Generic;
using System.Globalization;

namespace Jellyfin.Plugin.LibraryTv.Streaming;

/// <summary>
/// Output format every segment is normalized to, so back-to-back items join into one
/// continuous MPEG-TS stream regardless of their source codecs, sizes or frame rates.
/// </summary>
/// <param name="Width">Width.</param>
/// <param name="Height">Height.</param>
/// <param name="FrameRate">Frame rate.</param>
/// <param name="VideoBitrateKbps">Video bitrate.</param>
/// <param name="AudioBitrateKbps">Audio bitrate.</param>
/// <param name="VideoEncoder">ffmpeg video encoder name.</param>
/// <param name="EncoderPreset">Encoder preset, or empty.</param>
public sealed record OutputProfile(
    int Width,
    int Height,
    int FrameRate,
    int VideoBitrateKbps,
    int AudioBitrateKbps,
    string VideoEncoder,
    string EncoderPreset);

/// <summary>
/// One piece of a channel stream: part of a file, played in real time.
/// </summary>
/// <param name="Path">Input file.</param>
/// <param name="Offset">Where to start in the file.</param>
/// <param name="Duration">How long to play.</param>
/// <param name="VideoStreamIndex">Absolute index of the video stream, or null for the first one.</param>
/// <param name="AudioStreamIndex">Absolute index of the audio stream, null for the first, or -1 when the file has none.</param>
/// <param name="StreamTimeOffset">Where this segment sits on the connection's output timeline.</param>
public sealed record Segment(
    string Path,
    TimeSpan Offset,
    TimeSpan Duration,
    int? VideoStreamIndex,
    int? AudioStreamIndex,
    TimeSpan StreamTimeOffset);

/// <summary>
/// Builds ffmpeg command lines.
/// </summary>
public static class FfmpegArguments
{
    /// <summary>Builds the arguments that play one segment to stdout as MPEG-TS.</summary>
    /// <param name="segment">The segment.</param>
    /// <param name="profile">The output profile.</param>
    /// <returns>The argument list (not shell-quoted).</returns>
    public static IReadOnlyList<string> Build(Segment segment, OutputProfile profile)
    {
        var args = new List<string>
        {
            "-hide_banner", "-nostdin", "-loglevel", "error",
            "-fflags", "+genpts+discardcorrupt",
            "-re",
        };

        if (segment.Offset > TimeSpan.Zero)
        {
            args.AddRange(new[] { "-ss", Seconds(segment.Offset) });
        }

        args.AddRange(new[] { "-i", segment.Path });

        bool silentAudio = segment.AudioStreamIndex == -1;
        if (silentAudio)
        {
            // Keep an audio track for files without one, so the stream layout never changes.
            args.AddRange(new[] { "-f", "lavfi", "-i", "anullsrc=channel_layout=stereo:sample_rate=48000" });
        }

        args.AddRange(new[] { "-t", Seconds(segment.Duration) });

        args.AddRange(new[] { "-map", segment.VideoStreamIndex is int v ? $"0:{v}" : "0:V:0" });
        args.AddRange(new[]
        {
            "-map",
            silentAudio ? "1:a:0" : segment.AudioStreamIndex is int a ? $"0:{a}" : "0:a:0"
        });
        args.Add("-sn");
        args.Add("-dn");

        int w = profile.Width, h = profile.Height, fps = profile.FrameRate;
        string pixelFormat = profile.VideoEncoder.Contains("qsv", StringComparison.OrdinalIgnoreCase) ? "nv12" : "yuv420p";
        args.AddRange(new[]
        {
            "-vf",
            $"scale={w}:{h}:force_original_aspect_ratio=decrease:force_divisible_by=2,"
            + $"pad={w}:{h}:(ow-iw)/2:(oh-ih)/2:color=black,setsar=1,fps={fps},format={pixelFormat}"
        });

        int kbps = profile.VideoBitrateKbps;
        args.AddRange(new[] { "-c:v", profile.VideoEncoder });
        if (!string.IsNullOrWhiteSpace(profile.EncoderPreset) && SupportsPreset(profile.VideoEncoder))
        {
            args.AddRange(new[] { "-preset", profile.EncoderPreset });
        }

        args.AddRange(new[]
        {
            "-b:v", $"{kbps}k", "-maxrate", $"{kbps}k", "-bufsize", $"{kbps * 2}k",
            "-g", (fps * 2).ToString(CultureInfo.InvariantCulture),
        });

        if (profile.VideoEncoder.Equals("libx264", StringComparison.OrdinalIgnoreCase))
        {
            args.AddRange(new[] { "-profile:v", "high", "-sc_threshold", "0" });
        }

        args.AddRange(new[]
        {
            "-c:a", "aac", "-b:a", $"{profile.AudioBitrateKbps}k", "-ac", "2", "-ar", "48000",
            "-af", "aresample=async=1:first_pts=0",
            // Continue the previous segment's timeline so consumers see one unbroken stream.
            "-output_ts_offset", Seconds(segment.StreamTimeOffset),
            "-f", "mpegts", "-mpegts_flags", "+resend_headers", "-flush_packets", "1",
            "pipe:1"
        });

        return args;
    }

    /// <summary>Builds arguments for a black, silent filler (used when the channel has a gap).</summary>
    /// <param name="duration">Duration.</param>
    /// <param name="streamTimeOffset">Timeline offset.</param>
    /// <param name="profile">The output profile.</param>
    /// <returns>The argument list.</returns>
    public static IReadOnlyList<string> BuildFiller(TimeSpan duration, TimeSpan streamTimeOffset, OutputProfile profile)
    {
        int kbps = profile.VideoBitrateKbps;
        return new List<string>
        {
            "-hide_banner", "-nostdin", "-loglevel", "error", "-re",
            "-f", "lavfi", "-i", $"color=c=black:s={profile.Width}x{profile.Height}:r={profile.FrameRate}",
            "-f", "lavfi", "-i", "anullsrc=channel_layout=stereo:sample_rate=48000",
            "-t", Seconds(duration),
            "-map", "0:v:0", "-map", "1:a:0",
            "-vf", "format=" + (profile.VideoEncoder.Contains("qsv", StringComparison.OrdinalIgnoreCase) ? "nv12" : "yuv420p"),
            "-c:v", profile.VideoEncoder, "-b:v", $"{kbps}k", "-g", (profile.FrameRate * 2).ToString(CultureInfo.InvariantCulture),
            "-c:a", "aac", "-b:a", $"{profile.AudioBitrateKbps}k", "-ac", "2", "-ar", "48000",
            "-output_ts_offset", Seconds(streamTimeOffset),
            "-f", "mpegts", "-mpegts_flags", "+resend_headers", "-flush_packets", "1",
            "pipe:1"
        };
    }

    private static bool SupportsPreset(string encoder)
        => encoder.Equals("libx264", StringComparison.OrdinalIgnoreCase)
           || encoder.Contains("nvenc", StringComparison.OrdinalIgnoreCase)
           || encoder.Contains("qsv", StringComparison.OrdinalIgnoreCase);

    private static string Seconds(TimeSpan value)
        => Math.Max(0, value.TotalSeconds).ToString("0.000", CultureInfo.InvariantCulture);
}
