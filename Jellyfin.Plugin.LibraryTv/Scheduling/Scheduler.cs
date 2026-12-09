using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.LibraryTv.Scheduling;

/// <summary>
/// Deterministic, stateless channel scheduling.
/// </summary>
/// <remarks>
/// A channel's rotation loops forever starting at a fixed anchor instant. What is on
/// at any moment is a pure function of (anchor, rotation, time), so the published guide
/// and the live stream always agree, and every viewer of a channel sees the same thing
/// without the server keeping any playback state.
/// </remarks>
public static class Scheduler
{
    /// <summary>Gets the airing that covers <paramref name="atUtc"/>.</summary>
    /// <param name="channel">The channel.</param>
    /// <param name="anchorUtc">The schedule anchor.</param>
    /// <param name="atUtc">The instant.</param>
    /// <returns>The airing whose [start, end) range contains the instant.</returns>
    public static Airing GetAiringAt(LibraryChannel channel, DateTime anchorUtc, DateTime atUtc)
    {
        if (channel.Items.Count == 0 || channel.CycleTicks <= 0)
        {
            throw new InvalidOperationException($"Channel '{channel.Name}' has nothing to air.");
        }

        long elapsed = atUtc.Ticks - anchorUtc.Ticks;
        long cycle = FloorDiv(elapsed, channel.CycleTicks);
        long within = elapsed - (cycle * channel.CycleTicks);
        long cycleStart = anchorUtc.Ticks + (cycle * channel.CycleTicks);

        long position = 0;
        foreach (var item in GetOrder(channel, cycle))
        {
            if (within < position + item.DurationTicks)
            {
                var start = new DateTime(cycleStart + position, DateTimeKind.Utc);
                return new Airing(item, start, start.AddTicks(item.DurationTicks));
            }

            position += item.DurationTicks;
        }

        // Unreachable while CycleTicks equals the sum of durations.
        throw new InvalidOperationException("Schedule position out of range.");
    }

    /// <summary>Lists every airing that overlaps [<paramref name="fromUtc"/>, <paramref name="toUtc"/>).</summary>
    /// <param name="channel">The channel.</param>
    /// <param name="anchorUtc">The schedule anchor.</param>
    /// <param name="fromUtc">Range start.</param>
    /// <param name="toUtc">Range end.</param>
    /// <returns>The airings, in order.</returns>
    public static IEnumerable<Airing> GetAirings(LibraryChannel channel, DateTime anchorUtc, DateTime fromUtc, DateTime toUtc)
    {
        if (channel.Items.Count == 0 || channel.CycleTicks <= 0)
        {
            yield break;
        }

        var first = GetAiringAt(channel, anchorUtc, fromUtc);
        long cycle = FloorDiv(first.StartUtc.Ticks - anchorUtc.Ticks, channel.CycleTicks);
        var order = GetOrder(channel, cycle);
        int index = IndexOf(order, first.Item);
        var start = first.StartUtc;

        while (start < toUtc)
        {
            var item = order[index];
            var end = start.AddTicks(item.DurationTicks);
            yield return new Airing(item, start, end);
            start = end;

            if (++index == order.Count)
            {
                index = 0;
                cycle++;
                order = GetOrder(channel, cycle);
            }
        }
    }

    /// <summary>Gets the play order of a channel for one loop of its rotation.</summary>
    /// <param name="channel">The channel.</param>
    /// <param name="cycle">The loop number since the anchor.</param>
    /// <returns>The order.</returns>
    public static IReadOnlyList<ScheduledItem> GetOrder(LibraryChannel channel, long cycle)
    {
        if (!channel.Shuffle || channel.Items.Count < 2)
        {
            return channel.Items;
        }

        // Fresh shuffle every loop, seeded only by stable inputs so it is reproducible
        // across restarts. (string.GetHashCode is randomized per process, so hash by hand.)
        var items = channel.Items.ToArray();
        var rng = new Random(unchecked((int)(StableHash(channel.Id) ^ (ulong)cycle * 0x9E3779B97F4A7C15UL)));
        rng.Shuffle(items);

        // Avoid airing the same thing twice in a row across a loop boundary.
        var previous = GetLastOfPreviousCycle(channel, cycle);
        if (previous is not null && items[0].ItemId == previous.ItemId)
        {
            (items[0], items[1]) = (items[1], items[0]);
        }

        return items;
    }

    private static ScheduledItem? GetLastOfPreviousCycle(LibraryChannel channel, long cycle)
    {
        // The boundary fix only ever touches positions 0 and 1, so a loop's last item is
        // exactly the last item of its raw shuffle.
        var items = channel.Items.ToArray();
        var rng = new Random(unchecked((int)(StableHash(channel.Id) ^ (ulong)(cycle - 1) * 0x9E3779B97F4A7C15UL)));
        rng.Shuffle(items);
        return items[^1];
    }

    private static int IndexOf(IReadOnlyList<ScheduledItem> order, ScheduledItem item)
    {
        for (int i = 0; i < order.Count; i++)
        {
            if (ReferenceEquals(order[i], item))
            {
                return i;
            }
        }

        throw new InvalidOperationException("Item not found in its own rotation.");
    }

    private static long FloorDiv(long a, long b)
    {
        long q = a / b;
        return (a % b != 0 && ((a < 0) != (b < 0))) ? q - 1 : q;
    }

    private static ulong StableHash(string value)
    {
        // FNV-1a, 64 bit.
        ulong hash = 14695981039346656037UL;
        foreach (char c in value)
        {
            hash ^= c;
            hash *= 1099511628211UL;
        }

        return hash;
    }
}
