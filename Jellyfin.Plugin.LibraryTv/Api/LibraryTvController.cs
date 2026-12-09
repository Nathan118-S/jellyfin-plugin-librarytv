using System;
using System.Linq;
using System.Net.Mime;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Jellyfin.Plugin.LibraryTv.LiveTv;
using Jellyfin.Plugin.LibraryTv.Scheduling;
using Jellyfin.Plugin.LibraryTv.Streaming;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.LibraryTv.Api;

/// <summary>
/// Library TV endpoints: the M3U, XMLTV and stream URLs Jellyfin's Live TV reads,
/// plus admin endpoints for the settings page.
/// </summary>
[ApiController]
[Route("LibraryTv")]
public class LibraryTvController : ControllerBase
{
    private readonly LineupService _lineupService;
    private readonly ChannelStreamer _streamer;
    private readonly LiveTvRegistrationService _registration;
    private readonly ILogger<LibraryTvController> _logger;

    /// <summary>Initializes a new instance of the <see cref="LibraryTvController"/> class.</summary>
    /// <param name="lineupService">Lineup service.</param>
    /// <param name="streamer">Channel streamer.</param>
    /// <param name="registration">Live TV registration.</param>
    /// <param name="logger">Logger.</param>
    public LibraryTvController(
        LineupService lineupService,
        ChannelStreamer streamer,
        LiveTvRegistrationService registration,
        ILogger<LibraryTvController> logger)
    {
        _lineupService = lineupService;
        _streamer = streamer;
        _registration = registration;
        _logger = logger;
    }

    /// <summary>The M3U channel list for Jellyfin's M3U tuner.</summary>
    /// <param name="key">Access key.</param>
    /// <returns>The playlist.</returns>
    [HttpGet("channels.m3u")]
    [AllowAnonymous]
    [Produces("audio/x-mpegurl")]
    public ActionResult GetPlaylist([FromQuery] string? key)
    {
        if (!IsAuthorized(key))
        {
            return NotFound();
        }

        var config = Plugin.Instance!.Configuration;
        var m3u = PlaylistWriter.WriteM3u(_lineupService.GetLineup().Channels, RequestBaseUrl(), config.AccessKey);
        return Content(m3u, "audio/x-mpegurl", Encoding.UTF8);
    }

    /// <summary>The XMLTV guide.</summary>
    /// <param name="key">Access key.</param>
    /// <returns>The guide.</returns>
    [HttpGet("guide.xml")]
    [AllowAnonymous]
    [Produces(MediaTypeNames.Application.Xml)]
    public IActionResult GetGuide([FromQuery] string? key)
    {
        if (!IsAuthorized(key))
        {
            return NotFound();
        }

        var config = Plugin.Instance!.Configuration;
        var now = DateTime.UtcNow;
        var from = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0, DateTimeKind.Utc).AddHours(-2);
        var to = now.AddDays(Math.Clamp(config.GuideDays, 1, 14));
        var anchor = DateTime.SpecifyKind(config.ScheduleAnchorUtc, DateTimeKind.Utc);
        var channels = _lineupService.GetLineup().Channels;
        var baseUrl = RequestBaseUrl();

        return new FileCallbackResult(
            MediaTypeNames.Application.Xml,
            output => Task.Run(() => PlaylistWriter.WriteXmlTv(output, channels, anchor, from, to, baseUrl)));
    }

    /// <summary>A channel's live MPEG-TS stream. Never ends while someone is watching.</summary>
    /// <param name="channelId">Channel id.</param>
    /// <param name="key">Access key.</param>
    /// <returns>The stream.</returns>
    [HttpGet("stream/{channelId}.ts")]
    [HttpHead("stream/{channelId}.ts")]
    [AllowAnonymous]
    public async Task<ActionResult> GetStream([FromRoute] string channelId, [FromQuery] string? key)
    {
        if (!IsAuthorized(key))
        {
            return NotFound();
        }

        var channel = _lineupService.GetChannel(channelId);
        if (channel is null || channel.Items.Count == 0)
        {
            return NotFound();
        }

        Response.ContentType = "video/mp2t";
        Response.Headers.CacheControl = "no-cache, no-store";
        if (HttpMethods.IsHead(Request.Method))
        {
            return new EmptyResult();
        }

        HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        await Response.StartAsync(HttpContext.RequestAborted).ConfigureAwait(false);

        try
        {
            await _streamer.StreamAsync(channel, Response.Body, HttpContext.RequestAborted).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Viewer left.
        }
        catch (Exception ex) when (HttpContext.RequestAborted.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "Library TV: viewer left channel {Name}", channel.Name);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Library TV: stream for channel {Name} stopped", channel.Name);
        }

        _logger.LogInformation("Library TV: stopped streaming channel {Number} {Name}", channel.Number, channel.Name);
        return new EmptyResult();
    }

    /// <summary>Lineup and now-playing information for the settings page.</summary>
    /// <returns>Status.</returns>
    [HttpGet("Status")]
    [Authorize(Policy = "RequiresElevation")]
    [Produces(MediaTypeNames.Application.Json)]
    public ActionResult GetStatus()
    {
        var config = Plugin.Instance!.Configuration;
        var lineup = _lineupService.GetLineup();
        var anchor = DateTime.SpecifyKind(config.ScheduleAnchorUtc, DateTimeKind.Utc);
        var now = DateTime.UtcNow;
        var key = Uri.EscapeDataString(config.AccessKey);
        var baseUrl = RequestBaseUrl();

        return Ok(new
        {
            PlaylistUrl = $"{baseUrl}/LibraryTv/channels.m3u?key={key}",
            GuideUrl = $"{baseUrl}/LibraryTv/guide.xml?key={key}",
            InternalBaseUrl = _registration.GetInternalBaseUrl(),
            Channels = lineup.Channels.Select(c =>
            {
                var airing = Scheduler.GetAiringAt(c, anchor, now);
                return new
                {
                    c.Id,
                    c.Number,
                    c.Name,
                    Kind = c.Kind.ToString(),
                    ItemCount = c.Items.Count,
                    LoopHours = Math.Round(TimeSpan.FromTicks(c.CycleTicks).TotalHours, 1),
                    NowPlaying = new
                    {
                        airing.Item.Title,
                        airing.Item.EpisodeTitle,
                        airing.Item.Season,
                        airing.Item.Episode,
                        Start = airing.StartUtc,
                        End = airing.EndUtc,
                    },
                };
            }),
            Series = lineup.AvailableSeries,
        });
    }

    /// <summary>Rebuilds the lineup, (re)registers with Live TV and refreshes the guide.</summary>
    /// <returns>No content.</returns>
    [HttpPost("Register")]
    [Authorize(Policy = "RequiresElevation")]
    public async Task<ActionResult> Register()
    {
        _lineupService.Invalidate();
        await _registration.EnsureRegisteredAsync(force: true).ConfigureAwait(false);
        return NoContent();
    }

    private static bool IsAuthorized(string? key)
    {
        var expected = Plugin.Instance?.Configuration.AccessKey;
        if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(key))
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(expected));
    }

    private string RequestBaseUrl() => $"{Request.Scheme}://{Request.Host}{Request.PathBase}".TrimEnd('/');
}
