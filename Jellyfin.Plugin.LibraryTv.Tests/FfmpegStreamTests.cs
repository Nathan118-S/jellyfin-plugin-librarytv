using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Jellyfin.Plugin.LibraryTv.Streaming;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.LibraryTv.Tests;

/// <summary>
/// Runs real ffmpeg: mismatched inputs must join into one continuous, uniform MPEG-TS stream.
/// </summary>
public class FfmpegStreamTests : IDisposable
{
    private const string Ffmpeg = "ffmpeg";
    private readonly string _dir = Directory.CreateTempSubdirectory("librarytv-test").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private static string Run(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, $"{exe} failed: {stderr}");
        return stdout.Result;
    }

    private string MakeClip(string name, string video, string? audio, int seconds)
    {
        var path = Path.Combine(_dir, name);
        var args = new List<string> { "-y", "-loglevel", "error", "-f", "lavfi", "-i", video };
        if (audio is not null)
        {
            args.AddRange(new[] { "-f", "lavfi", "-i", audio });
        }

        args.AddRange(new[] { "-t", seconds.ToString(CultureInfo.InvariantCulture), "-c:v", "libx264", "-preset", "ultrafast" });
        if (audio is not null)
        {
            args.AddRange(new[] { "-c:a", "aac" });
        }

        args.Add(path);
        Run(Ffmpeg, args.ToArray());
        return path;
    }

    [Fact]
    public async Task Mismatched_segments_join_into_one_continuous_stream()
    {
        var a = MakeClip("a.mkv", "testsrc=s=1280x720:r=24", "sine=f=440:r=44100", 6);
        var b = MakeClip("b.mp4", "testsrc2=s=640x480:r=25", null, 3);                                    // 4:3, no audio
        var c = MakeClip("c.mkv", "smptebars=s=1920x800:r=30000/1001", "sine=f=220:r=48000,pan=5.1|c0=c0|c1=c0|c2=c0|c3=c0|c4=c0|c5=c0", 3); // scope, 5.1

        var profile = new OutputProfile(1280, 720, 30, 2000, 128, "libx264", "ultrafast");
        var output = Path.Combine(_dir, "channel.ts");
        var clock = Stopwatch.StartNew();
        var timeline = new StreamTimeline();
        await using (var fs = File.Create(output))
        {
            // Join the first clip 2s in, like a viewer tuning in mid-programme.
            foreach (var seg in new[]
            {
                new Segment(a, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), null, null, TimeSpan.Zero),
                new Segment(b, TimeSpan.Zero, TimeSpan.FromSeconds(3), null, -1, TimeSpan.Zero),
                new Segment(c, TimeSpan.Zero, TimeSpan.FromSeconds(3), null, null, TimeSpan.Zero),
            })
            {
                var timed = seg with { StreamTimeOffset = timeline.BeginSegment() };
                Assert.True(await SegmentRunner.RunAsync(Ffmpeg, FfmpegArguments.Build(timed, profile), fs, NullLogger.Instance, CancellationToken.None));
                timeline.EndSegment(seg.Duration);
            }
        }

        // Real-time pacing (-re): ~10s of content takes ~10s, less ffmpeg's small initial burst per segment.
        Assert.InRange(clock.Elapsed.TotalSeconds, 8, 20);

        var json = JsonDocument.Parse(Run("ffprobe", "-v", "error", "-show_streams", "-show_format", "-of", "json", output));
        var streams = json.RootElement.GetProperty("streams").EnumerateArray().ToList();
        Assert.Equal(2, streams.Count); // one video + one audio PID across all three segments
        var video = streams.Single(s => s.GetProperty("codec_type").GetString() == "video");
        var audio = streams.Single(s => s.GetProperty("codec_type").GetString() == "audio");
        Assert.Equal("h264", video.GetProperty("codec_name").GetString());
        Assert.Equal(1280, video.GetProperty("width").GetInt32());
        Assert.Equal(720, video.GetProperty("height").GetInt32());
        Assert.Equal("aac", audio.GetProperty("codec_name").GetString());
        Assert.Equal(2, audio.GetProperty("channels").GetInt32());

        var duration = double.Parse(json.RootElement.GetProperty("format").GetProperty("duration").GetString()!, CultureInfo.InvariantCulture);
        Assert.InRange(duration, 9.5, 13);

        // Video timestamps must only move forward, with no large jumps between segments.
        var pts = Run("ffprobe", "-v", "error", "-select_streams", "v:0", "-show_entries", "packet=pts_time", "-of", "csv=p=0", output)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim().TrimEnd(','))
            .Where(s => s.Length > 0 && s != "N/A")
            .Select(s => double.Parse(s, CultureInfo.InvariantCulture))
            .OrderBy(x => x)
            .ToList();
        var maxGap = pts.Zip(pts.Skip(1), (x, y) => y - x).Max();
        Assert.True(maxGap < 1.5, $"timeline gap of {maxGap:0.00}s between segments");

        // ...and must not overlap: in file order, each packet's pts beyond B-frame reordering
        // never steps back by more than a frame or two.
        var filePts = Run("ffprobe", "-v", "error", "-select_streams", "v:0", "-show_entries", "packet=pts_time", "-of", "csv=p=0", output)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim().TrimEnd(','))
            .Where(s => s.Length > 0 && s != "N/A")
            .Select(s => double.Parse(s, CultureInfo.InvariantCulture))
            .ToList();
        double highest = double.MinValue;
        foreach (var p in filePts)
        {
            Assert.True(p > highest - 0.2, $"timestamps step back from {highest:0.000}s to {p:0.000}s");
            highest = Math.Max(highest, p);
        }
    }

    [Fact]
    public async Task Cancelling_kills_ffmpeg_promptly()
    {
        var a = MakeClip("long.mkv", "testsrc=s=320x240:r=24", "sine", 30);
        var profile = new OutputProfile(320, 240, 24, 500, 64, "libx264", "ultrafast");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var sw = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SegmentRunner.RunAsync(
            Ffmpeg,
            FfmpegArguments.Build(new Segment(a, TimeSpan.Zero, TimeSpan.FromSeconds(30), null, null, TimeSpan.Zero), profile),
            Stream.Null,
            NullLogger.Instance,
            cts.Token));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5));
    }
}
