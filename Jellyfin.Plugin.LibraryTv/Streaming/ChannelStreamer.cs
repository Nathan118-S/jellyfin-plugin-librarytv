using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.LibraryTv.Configuration;
using Jellyfin.Plugin.LibraryTv.Scheduling;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.LibraryTv.Streaming;

/// <summary>
/// Produces a channel's never-ending live stream.
/// </summary>
public sealed class ChannelStreamer
{
    private static readonly TimeSpan MinimumSegment = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan FillerLength = TimeSpan.FromSeconds(10);
    private const int MaxConsecutiveFailures = 5;

    private readonly IMediaEncoder _mediaEncoder;
    private readonly IMediaSourceManager _mediaSourceManager;
    private readonly ILogger<ChannelStreamer> _logger;

    /// <summary>Initializes a new instance of the <see cref="ChannelStreamer"/> class.</summary>
    /// <param name="mediaEncoder">Media encoder (for Jellyfin's ffmpeg path).</param>
    /// <param name="mediaSourceManager">Media source manager.</param>
    /// <param name="logger">Logger.</param>
    public ChannelStreamer(IMediaEncoder mediaEncoder, IMediaSourceManager mediaSourceManager, ILogger<ChannelStreamer> logger)
    {
        _mediaEncoder = mediaEncoder;
        _mediaSourceManager = mediaSourceManager;
        _logger = logger;
    }

    /// <summary>
    /// Streams whatever the schedule says is on, item after item, until the viewer disconnects.
    /// </summary>
    /// <param name="channel">The channel.</param>
    /// <param name="output">Output stream.</param>
    /// <param name="cancellationToken">Cancelled when the viewer goes away.</param>
    /// <returns>A task.</returns>
    public async Task StreamAsync(LibraryChannel channel, Stream output, CancellationToken cancellationToken)
    {
        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var profile = new OutputProfile(
            Even(config.VideoWidth, 1920),
            Even(config.VideoHeight, 1080),
            config.FrameRate > 0 ? config.FrameRate : 30,
            config.VideoBitrateKbps > 0 ? config.VideoBitrateKbps : 6000,
            config.AudioBitrateKbps > 0 ? config.AudioBitrateKbps : 192,
            string.IsNullOrWhiteSpace(config.VideoEncoder) ? "libx264" : config.VideoEncoder.Trim(),
            config.EncoderPreset?.Trim() ?? string.Empty);
        var anchor = DateTime.SpecifyKind(config.ScheduleAnchorUtc, DateTimeKind.Utc);
        var ffmpeg = _mediaEncoder.EncoderPath;

        _logger.LogInformation("Library TV: tuning in to channel {Number} {Name}", channel.Number, channel.Name);

        // Every segment continues the output timeline of the last.
        var timeline = new StreamTimeline();
        DateTime? previousEnd = null;
        int failures = 0;

        while (!cancellationToken.IsCancellationRequested)
        {
            // Normally "now": joining mid-programme and catching up after ffmpeg start-up lag.
            // If the last item finished early (file shorter than its metadata runtime), go
            // straight on to the next item rather than replaying the tail of the last one.
            var now = DateTime.UtcNow;
            var at = previousEnd is DateTime end && end > now ? end : now;
            var airing = Scheduler.GetAiringAt(channel, anchor, at);
            var remaining = airing.EndUtc - at;

            if (remaining < MinimumSegment)
            {
                previousEnd = airing.EndUtc;
                continue;
            }

            bool ok;
            if (failures >= MaxConsecutiveFailures)
            {
                _logger.LogWarning("Library TV: channel {Name} keeps failing; showing a black screen briefly", channel.Name);
                ok = await SegmentRunner.RunAsync(
                    ffmpeg,
                    FfmpegArguments.BuildFiller(FillerLength, timeline.BeginSegment(), profile),
                    output,
                    _logger,
                    cancellationToken).ConfigureAwait(false);
                timeline.EndSegment(FillerLength);
                if (!ok)
                {
                    throw new IOException("ffmpeg cannot produce output for Library TV; check the Jellyfin log.");
                }

                failures = 0;
                previousEnd = null;
                continue;
            }

            var (videoIndex, audioIndex) = PickStreams(airing.Item, config.PreferredAudioLanguage);
            var segment = new Segment(airing.Item.Path, at - airing.StartUtc, remaining, videoIndex, audioIndex, timeline.BeginSegment());

            _logger.LogDebug(
                "Library TV: channel {Name} playing {Title} {Episode} from {Offset}",
                channel.Name,
                airing.Item.Title,
                airing.Item.EpisodeTitle,
                segment.Offset);

            ok = await SegmentRunner.RunAsync(ffmpeg, FfmpegArguments.Build(segment, profile), output, _logger, cancellationToken)
                .ConfigureAwait(false);
            timeline.EndSegment(remaining);

            previousEnd = airing.EndUtc;
            failures = ok ? 0 : failures + 1;
        }
    }

    private (int? Video, int? Audio) PickStreams(ScheduledItem item, string preferredLanguage)
    {
        try
        {
            var streams = _mediaSourceManager.GetMediaStreams(item.ItemId);
            if (streams is null || streams.Count == 0)
            {
                return (null, null); // Not probed yet: let ffmpeg pick.
            }

            var video = streams.FirstOrDefault(s => s.Type == MediaStreamType.Video && !s.IsExternal);
            var audio = streams.Where(s => s.Type == MediaStreamType.Audio && !s.IsExternal).ToList();

            var chosen = (string.IsNullOrWhiteSpace(preferredLanguage)
                    ? null
                    : audio.FirstOrDefault(s => string.Equals(s.Language, preferredLanguage.Trim(), StringComparison.OrdinalIgnoreCase)))
                ?? audio.FirstOrDefault(s => s.IsDefault)
                ?? audio.FirstOrDefault();

            return (video?.Index, chosen?.Index ?? -1);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Library TV: could not read streams of {Path}", item.Path);
            return (null, null);
        }
    }

    private static int Even(int value, int fallback)
    {
        int v = value > 0 ? value : fallback;
        return v - (v % 2);
    }
}
