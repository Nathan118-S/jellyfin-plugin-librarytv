using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.LibraryTv.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.LibraryTv.Scheduling;

/// <summary>
/// Builds the channel lineup from the library and keeps it current.
/// </summary>
public sealed class LineupService : IDisposable
{
    /// <summary>The id of the movie channel.</summary>
    public const string MovieChannelId = "movies";

    private static readonly TimeSpan RebuildDelay = TimeSpan.FromMinutes(1);

    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<LineupService> _logger;
    private readonly object _lock = new();
    private readonly Timer _debounce;
    private Lineup? _lineup;

    /// <summary>Initializes a new instance of the <see cref="LineupService"/> class.</summary>
    /// <param name="libraryManager">Library manager.</param>
    /// <param name="logger">Logger.</param>
    public LineupService(ILibraryManager libraryManager, ILogger<LineupService> logger)
    {
        _libraryManager = libraryManager;
        _logger = logger;
        _debounce = new Timer(_ => OnDebounceElapsed(), null, Timeout.Infinite, Timeout.Infinite);

        _libraryManager.ItemAdded += OnLibraryChanged;
        _libraryManager.ItemRemoved += OnLibraryChanged;
        _libraryManager.ItemUpdated += OnLibraryChanged;
    }

    /// <summary>Raised (debounced) after library changes have altered the lineup.</summary>
    public event EventHandler? LineupChanged;

    /// <summary>Gets the current lineup, building it if needed.</summary>
    /// <returns>The lineup.</returns>
    public Lineup GetLineup()
    {
        lock (_lock)
        {
            return _lineup ??= Build();
        }
    }

    /// <summary>Gets a channel by id.</summary>
    /// <param name="channelId">The channel id.</param>
    /// <returns>The channel, or null.</returns>
    public LibraryChannel? GetChannel(string channelId)
        => GetLineup().Channels.FirstOrDefault(c => string.Equals(c.Id, channelId, StringComparison.OrdinalIgnoreCase));

    /// <summary>Drops the cached lineup so the next request rebuilds it.</summary>
    public void Invalidate()
    {
        lock (_lock)
        {
            _lineup = null;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _libraryManager.ItemAdded -= OnLibraryChanged;
        _libraryManager.ItemRemoved -= OnLibraryChanged;
        _libraryManager.ItemUpdated -= OnLibraryChanged;
        _debounce.Dispose();
    }

    private void OnLibraryChanged(object? sender, ItemChangeEventArgs e)
    {
        if (e.Item is Movie or Episode or Series)
        {
            // Library scans fire thousands of events; rebuild once things go quiet.
            _debounce.Change(RebuildDelay, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnDebounceElapsed()
    {
        try
        {
            string before;
            lock (_lock)
            {
                before = _lineup?.Fingerprint ?? string.Empty;
                _lineup = Build();
                if (_lineup.Fingerprint == before)
                {
                    return;
                }
            }

            _logger.LogInformation("Library changed; Library TV lineup rebuilt ({Count} channels)", _lineup.Channels.Count);
            LineupChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to rebuild the Library TV lineup");
        }
    }

    private Lineup Build()
    {
        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var libraryIds = config.LibraryIds
            .Select(id => Guid.TryParse(id, out var g) ? g : Guid.Empty)
            .Where(g => g != Guid.Empty)
            .ToArray();

        var channels = new List<LibraryChannel>();
        var availableSeries = new List<SeriesSummary>();

        if (config.EnableMovieChannel)
        {
            var movies = Query(BaseItemKind.Movie, libraryIds)
                .OfType<Movie>()
                .Where(IsPlayable)
                .OrderBy(m => m.Id)
                .Select(m => new ScheduledItem
                {
                    ItemId = m.Id,
                    Path = m.Path,
                    DurationTicks = m.RunTimeTicks!.Value,
                    Title = m.Name,
                    Overview = m.Overview,
                    Year = m.ProductionYear,
                    OfficialRating = m.OfficialRating,
                    Genres = m.Genres ?? Array.Empty<string>(),
                    IsMovie = true,
                    ImageItemId = m.Id
                })
                .ToList();

            if (movies.Count > 0)
            {
                channels.Add(new LibraryChannel
                {
                    Id = MovieChannelId,
                    Number = config.MovieChannelNumber,
                    Name = string.IsNullOrWhiteSpace(config.MovieChannelName) ? "Movies" : config.MovieChannelName,
                    Kind = ChannelKind.Movies,
                    Shuffle = true,
                    Items = movies,
                    CycleTicks = movies.Sum(m => m.DurationTicks)
                });
            }
        }

        if (config.EnableSeriesChannels)
        {
            var excluded = new HashSet<string>(config.ExcludedSeriesIds, StringComparer.OrdinalIgnoreCase);
            var episodesBySeries = Query(BaseItemKind.Episode, libraryIds)
                .OfType<Episode>()
                .Where(IsPlayable)
                .Where(e => config.IncludeSpecials || e.ParentIndexNumber != 0)
                .Where(e => !e.SeriesId.Equals(Guid.Empty))
                .GroupBy(e => e.SeriesId);

            var seriesChannels = new List<(Guid SeriesId, string Name, List<ScheduledItem> Items)>();
            foreach (var group in episodesBySeries)
            {
                var ordered = group
                    .OrderBy(e => e.ParentIndexNumber ?? int.MaxValue)
                    .ThenBy(e => e.IndexNumber ?? int.MaxValue)
                    .ThenBy(e => e.PremiereDate ?? DateTime.MaxValue)
                    .ThenBy(e => e.SortName, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var seriesName = ordered[0].SeriesName ?? "Unknown series";
                var key = group.Key.ToString("N", CultureInfo.InvariantCulture);
                availableSeries.Add(new SeriesSummary(key, seriesName, ordered.Count, excluded.Contains(key)));

                if (ordered.Count < Math.Max(1, config.MinimumEpisodes) || excluded.Contains(key))
                {
                    continue;
                }

                var items = ordered.Select(e => new ScheduledItem
                {
                    ItemId = e.Id,
                    Path = e.Path,
                    DurationTicks = e.RunTimeTicks!.Value,
                    Title = seriesName,
                    EpisodeTitle = e.Name,
                    Season = e.ParentIndexNumber,
                    Episode = e.IndexNumber,
                    Overview = e.Overview,
                    Year = e.ProductionYear,
                    OfficialRating = e.OfficialRating ?? e.Series?.OfficialRating,
                    Genres = e.Series?.Genres ?? e.Genres ?? Array.Empty<string>(),
                    IsMovie = false,
                    ImageItemId = e.HasImage(ImageType.Primary) ? e.Id : group.Key
                }).ToList();

                seriesChannels.Add((group.Key, seriesName, items));
            }

            var numbers = AssignChannelNumbers(config, seriesChannels.Select(s => (s.SeriesId, s.Name)).ToList());
            foreach (var (seriesId, name, items) in seriesChannels)
            {
                channels.Add(new LibraryChannel
                {
                    Id = seriesId.ToString("N", CultureInfo.InvariantCulture),
                    Number = numbers[seriesId],
                    Name = name,
                    Kind = ChannelKind.Series,
                    LogoItemId = seriesId,
                    Shuffle = config.ShuffleEpisodes,
                    Items = items,
                    CycleTicks = items.Sum(i => i.DurationTicks)
                });
            }
        }

        channels.Sort((a, b) => a.Number.CompareTo(b.Number));
        availableSeries.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

        _logger.LogDebug("Built Library TV lineup with {Count} channels", channels.Count);
        return new Lineup(channels, availableSeries);
    }

    private IReadOnlyList<BaseItem> Query(BaseItemKind kind, Guid[] libraryIds)
    {
        var query = new InternalItemsQuery
        {
            IncludeItemTypes = new[] { kind },
            Recursive = true,
            IsVirtualItem = false,
        };

        if (libraryIds.Length > 0)
        {
            query.AncestorIds = libraryIds;
        }

        return _libraryManager.GetItemList(query);
    }

    private static bool IsPlayable(Video video)
    {
        return video.RunTimeTicks is > 0
            && !string.IsNullOrEmpty(video.Path)
            && !video.IsShortcut
            && video.VideoType == VideoType.VideoFile
            && video.ExtraType is null
            && System.IO.File.Exists(video.Path);
    }

    /// <summary>
    /// Gives each series a channel number that stays the same for as long as the series exists,
    /// so adding a show never renumbers the ones you already know.
    /// </summary>
    private Dictionary<Guid, int> AssignChannelNumbers(PluginConfiguration config, List<(Guid SeriesId, string Name)> series)
    {
        var known = config.ChannelNumbers
            .Where(e => Guid.TryParse(e.Key, out _))
            .GroupBy(e => Guid.Parse(e.Key))
            .ToDictionary(g => g.Key, g => g.First().Number);

        var result = new Dictionary<Guid, int>();
        var used = new HashSet<int>();
        if (config.EnableMovieChannel)
        {
            used.Add(config.MovieChannelNumber);
        }

        foreach (var (seriesId, _) in series)
        {
            if (known.TryGetValue(seriesId, out var number) && used.Add(number))
            {
                result[seriesId] = number;
            }
        }

        bool changed = false;
        int next = Math.Max(1, config.FirstSeriesChannelNumber);
        foreach (var (seriesId, _) in series.Where(s => !result.ContainsKey(s.SeriesId)).OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
        {
            while (used.Contains(next))
            {
                next++;
            }

            result[seriesId] = next;
            known[seriesId] = next;
            used.Add(next);
            changed = true;
        }

        if (changed && Plugin.Instance is not null)
        {
            // Keep numbers of series that are temporarily gone (e.g. a drive offline) too.
            config.ChannelNumbers = known
                .OrderBy(kv => kv.Value)
                .Select(kv => new ChannelNumberEntry { Key = kv.Key.ToString("N", CultureInfo.InvariantCulture), Number = kv.Value })
                .ToArray();
            Plugin.Instance.SaveConfiguration();
        }

        return result;
    }
}

/// <summary>A series that could have a channel.</summary>
/// <param name="Id">Series id.</param>
/// <param name="Name">Series name.</param>
/// <param name="EpisodeCount">Playable episodes.</param>
/// <param name="Excluded">Whether the user switched its channel off.</param>
public sealed record SeriesSummary(string Id, string Name, int EpisodeCount, bool Excluded);

/// <summary>
/// A snapshot of all channels.
/// </summary>
public sealed class Lineup
{
    /// <summary>Initializes a new instance of the <see cref="Lineup"/> class.</summary>
    /// <param name="channels">Channels.</param>
    /// <param name="availableSeries">Every series considered.</param>
    public Lineup(IReadOnlyList<LibraryChannel> channels, IReadOnlyList<SeriesSummary> availableSeries)
    {
        Channels = channels;
        AvailableSeries = availableSeries;
        Fingerprint = string.Join(
            "|",
            channels.Select(c => c.Id + ":" + c.Number + ":" + c.Name + ":" + c.CycleTicks + ":"
                + c.Items.Aggregate(17L, (h, i) => unchecked((h * 31) + i.ItemId.GetHashCode()))));
    }

    /// <summary>Gets the channels, ordered by number.</summary>
    public IReadOnlyList<LibraryChannel> Channels { get; }

    /// <summary>Gets every series considered, including ones without a channel.</summary>
    public IReadOnlyList<SeriesSummary> AvailableSeries { get; }

    /// <summary>Gets a string that changes whenever the schedule would.</summary>
    public string Fingerprint { get; }
}
