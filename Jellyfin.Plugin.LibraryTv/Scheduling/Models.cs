using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.LibraryTv.Scheduling;

/// <summary>What a channel is built from.</summary>
public enum ChannelKind
{
    /// <summary>The all-movies channel.</summary>
    Movies,

    /// <summary>A single TV series.</summary>
    Series
}

/// <summary>
/// One playable library item on a channel's rotation.
/// </summary>
public sealed class ScheduledItem
{
    /// <summary>Gets the library item id.</summary>
    public required Guid ItemId { get; init; }

    /// <summary>Gets the media file path.</summary>
    public required string Path { get; init; }

    /// <summary>Gets the runtime in ticks (the slot length in the schedule).</summary>
    public required long DurationTicks { get; init; }

    /// <summary>Gets the programme title (movie name, or series name for episodes).</summary>
    public required string Title { get; init; }

    /// <summary>Gets the episode title, if this is an episode.</summary>
    public string? EpisodeTitle { get; init; }

    /// <summary>Gets the season number.</summary>
    public int? Season { get; init; }

    /// <summary>Gets the episode number.</summary>
    public int? Episode { get; init; }

    /// <summary>Gets the overview.</summary>
    public string? Overview { get; init; }

    /// <summary>Gets the production year.</summary>
    public int? Year { get; init; }

    /// <summary>Gets the official rating (e.g. PG-13).</summary>
    public string? OfficialRating { get; init; }

    /// <summary>Gets the genres.</summary>
    public IReadOnlyList<string> Genres { get; init; } = Array.Empty<string>();

    /// <summary>Gets a value indicating whether this is a movie.</summary>
    public bool IsMovie { get; init; }

    /// <summary>Gets the item whose primary image represents this programme.</summary>
    public Guid ImageItemId { get; init; }

    /// <summary>Gets the duration.</summary>
    public TimeSpan Duration => TimeSpan.FromTicks(DurationTicks);
}

/// <summary>
/// A Live TV channel built from the library.
/// </summary>
public sealed class LibraryChannel
{
    /// <summary>Gets the stable channel id ("movies" or the series id).</summary>
    public required string Id { get; init; }

    /// <summary>Gets the channel number.</summary>
    public required int Number { get; init; }

    /// <summary>Gets the channel name.</summary>
    public required string Name { get; init; }

    /// <summary>Gets the channel kind.</summary>
    public required ChannelKind Kind { get; init; }

    /// <summary>Gets the item whose image is the channel logo, if any.</summary>
    public Guid? LogoItemId { get; init; }

    /// <summary>Gets a value indicating whether the rotation is reshuffled every time it loops.</summary>
    public bool Shuffle { get; init; }

    /// <summary>Gets the rotation, in base order.</summary>
    public required IReadOnlyList<ScheduledItem> Items { get; init; }

    /// <summary>Gets the length of one full loop of the rotation.</summary>
    public long CycleTicks { get; init; }
}

/// <summary>
/// One scheduled airing of an item on a channel.
/// </summary>
/// <param name="Item">The item.</param>
/// <param name="StartUtc">When it starts.</param>
/// <param name="EndUtc">When it ends.</param>
public readonly record struct Airing(ScheduledItem Item, DateTime StartUtc, DateTime EndUtc);
