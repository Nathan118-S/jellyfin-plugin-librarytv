using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.LibraryTv.Scheduling;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.LiveTv;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.LibraryTv.LiveTv;

/// <summary>
/// Adds the plugin to Jellyfin's Live TV as an M3U tuner plus an XMLTV guide provider,
/// and refreshes the guide whenever the lineup changes.
/// </summary>
public sealed class LiveTvRegistrationService : IHostedService, IDisposable
{
    private const string TunerMarker = "/LibraryTv/channels.m3u";
    private const string GuideMarker = "/LibraryTv/guide.xml";

    private readonly ITunerHostManager _tunerHostManager;
    private readonly IListingsManager _listingsManager;
    private readonly IConfigurationManager _configurationManager;
    private readonly IServerApplicationHost _appHost;
    private readonly ITaskManager _taskManager;
    private readonly LineupService _lineupService;
    private readonly ILogger<LiveTvRegistrationService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _stopping = new();

    /// <summary>Initializes a new instance of the <see cref="LiveTvRegistrationService"/> class.</summary>
    /// <param name="tunerHostManager">Tuner host manager.</param>
    /// <param name="listingsManager">Listings manager.</param>
    /// <param name="configurationManager">Configuration manager.</param>
    /// <param name="appHost">Application host.</param>
    /// <param name="taskManager">Task manager.</param>
    /// <param name="lineupService">Lineup service.</param>
    /// <param name="logger">Logger.</param>
    public LiveTvRegistrationService(
        ITunerHostManager tunerHostManager,
        IListingsManager listingsManager,
        IConfigurationManager configurationManager,
        IServerApplicationHost appHost,
        ITaskManager taskManager,
        LineupService lineupService,
        ILogger<LiveTvRegistrationService> logger)
    {
        _tunerHostManager = tunerHostManager;
        _listingsManager = listingsManager;
        _configurationManager = configurationManager;
        _appHost = appHost;
        _taskManager = taskManager;
        _lineupService = lineupService;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _lineupService.LineupChanged += OnLineupChanged;

        // The tuner is fetched over HTTP, so wait until the server is actually serving.
        _ = Task.Run(
            async () =>
            {
                try
                {
                    while (!_appHost.CoreStartupHasCompleted)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(2), _stopping.Token).ConfigureAwait(false);
                    }

                    await EnsureRegisteredAsync(force: false).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Library TV: could not register with Live TV");
                }
            },
            CancellationToken.None);

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _lineupService.LineupChanged -= OnLineupChanged;
        _stopping.Cancel();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _gate.Dispose();
        _stopping.Dispose();
    }

    /// <summary>Gets the URL Jellyfin uses to reach itself.</summary>
    /// <returns>Base URL without trailing slash.</returns>
    public string GetInternalBaseUrl()
    {
        var overrideUrl = Plugin.Instance?.Configuration.ServerUrlOverride;
        if (!string.IsNullOrWhiteSpace(overrideUrl))
        {
            return overrideUrl.Trim().TrimEnd('/');
        }

        return _appHost.ListenWithHttps && _appHost.HttpPort <= 0
            ? _appHost.GetLocalApiUrl("127.0.0.1", "https", _appHost.HttpsPort).TrimEnd('/')
            : _appHost.GetLocalApiUrl("127.0.0.1", "http", _appHost.HttpPort).TrimEnd('/');
    }

    /// <summary>
    /// Makes sure the tuner and guide provider exist and point at this server, then refreshes the guide.
    /// </summary>
    /// <param name="force">Register even if auto-registration is switched off.</param>
    /// <returns>A task.</returns>
    public async Task EnsureRegisteredAsync(bool force)
    {
        var plugin = Plugin.Instance ?? throw new InvalidOperationException("Plugin not loaded.");
        var config = plugin.Configuration;
        if (!config.AutoRegisterLiveTv && !force)
        {
            QueueGuideRefresh();
            return;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var baseUrl = GetInternalBaseUrl();
            var key = Uri.EscapeDataString(config.AccessKey);
            var m3uUrl = $"{baseUrl}{TunerMarker}?key={key}";
            var guideUrl = $"{baseUrl}{GuideMarker}?key={key}";

            var options = _configurationManager.GetConfiguration<LiveTvOptions>("livetv");

            // ---- Tuner --------------------------------------------------------
            var tuner = options.TunerHosts.FirstOrDefault(t => t.Id == config.TunerHostId && !string.IsNullOrEmpty(t.Id))
                ?? options.TunerHosts.FirstOrDefault(t => t.Url?.Contains(TunerMarker, StringComparison.OrdinalIgnoreCase) == true);

            if (tuner is null || !string.Equals(tuner.Url, m3uUrl, StringComparison.Ordinal))
            {
                var info = new TunerHostInfo
                {
                    Id = tuner?.Id ?? string.Empty,
                    Type = "m3u",
                    Url = m3uUrl,
                    FriendlyName = "Library TV",
                    TunerCount = 0,              // unlimited simultaneous channels
                    AllowStreamSharing = true,   // one encode shared by everyone watching a channel
                    AllowHWTranscoding = true,
                    AllowFmp4TranscodingContainer = tuner?.AllowFmp4TranscodingContainer ?? false,
                    EnableStreamLooping = false,
                    IgnoreDts = false,
                    ReadAtNativeFramerate = false, // the plugin already streams in real time
                    ImportFavoritesOnly = false,
                    Source = string.Empty,
                    UserAgent = tuner?.UserAgent ?? string.Empty,
                    FallbackMaxStreamingBitrate = tuner?.FallbackMaxStreamingBitrate ?? 30_000_000,
                };
                tuner = await _tunerHostManager.SaveTunerHost(info, true).ConfigureAwait(false);
                _logger.LogInformation("Library TV: registered Live TV tuner {Url}", RedactKey(m3uUrl));
            }

            if (tuner is null)
            {
                throw new InvalidOperationException("Jellyfin did not save the Library TV tuner.");
            }

            // ---- Guide --------------------------------------------------------
            options = _configurationManager.GetConfiguration<LiveTvOptions>("livetv");
            var listings = options.ListingProviders.FirstOrDefault(p => p.Id == config.ListingsProviderId && !string.IsNullOrEmpty(p.Id))
                ?? options.ListingProviders.FirstOrDefault(p => p.Path?.Contains(GuideMarker, StringComparison.OrdinalIgnoreCase) == true);

            bool listingsCurrent = listings is not null
                && string.Equals(listings.Path, guideUrl, StringComparison.Ordinal)
                && !listings.EnableAllTuners
                && listings.EnabledTuners.Contains(tuner.Id, StringComparer.Ordinal);

            if (!listingsCurrent)
            {
                var info = new ListingsProviderInfo
                {
                    Id = listings?.Id ?? string.Empty,
                    Type = "xmltv",
                    Path = guideUrl,
                    EnableAllTuners = false,
                    EnabledTuners = new[] { tuner.Id },
                    MovieCategories = new[] { "Movie" },
                    NewsCategories = listings?.NewsCategories ?? new[] { "News" },
                    SportsCategories = listings?.SportsCategories ?? new[] { "Sports" },
                    KidsCategories = listings?.KidsCategories ?? new[] { "Kids", "Family", "Children", "Animation" },
                    ChannelMappings = listings?.ChannelMappings ?? Array.Empty<MediaBrowser.Model.Dto.NameValuePair>(),
                };
                listings = await _listingsManager.SaveListingProvider(info, false, false).ConfigureAwait(false);
                _logger.LogInformation("Library TV: registered Live TV guide {Url}", RedactKey(guideUrl));
            }

            if (listings is null)
            {
                throw new InvalidOperationException("Jellyfin did not save the Library TV guide provider.");
            }

            if (config.TunerHostId != tuner.Id || config.ListingsProviderId != listings.Id)
            {
                config.TunerHostId = tuner.Id;
                config.ListingsProviderId = listings.Id;
                plugin.SaveConfiguration();
            }
        }
        finally
        {
            _gate.Release();
        }

        QueueGuideRefresh();
    }

    /// <summary>Asks Jellyfin to re-read channels and guide data.</summary>
    public void QueueGuideRefresh()
    {
        var worker = _taskManager.ScheduledTasks.FirstOrDefault(
            t => string.Equals(t.ScheduledTask?.Key, "RefreshGuide", StringComparison.OrdinalIgnoreCase));
        if (worker?.ScheduledTask is null)
        {
            _logger.LogWarning("Library TV: Jellyfin's guide refresh task was not found");
            return;
        }

        _taskManager.QueueScheduledTask(worker.ScheduledTask, new TaskOptions());
    }

    private void OnLineupChanged(object? sender, EventArgs e) => QueueGuideRefresh();

    private static string RedactKey(string url)
    {
        int i = url.IndexOf("key=", StringComparison.Ordinal);
        return i < 0 ? url : url[..(i + 4)] + "***";
    }
}
