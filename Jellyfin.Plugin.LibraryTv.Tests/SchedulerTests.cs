using Jellyfin.Plugin.LibraryTv.Scheduling;
using Xunit;

namespace Jellyfin.Plugin.LibraryTv.Tests;

public class SchedulerTests
{
    private static readonly DateTime Anchor = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    internal static LibraryChannel Channel(bool shuffle, params int[] minutes)
    {
        var items = minutes.Select((m, i) => new ScheduledItem
        {
            ItemId = new Guid(i + 1, 0, 0, new byte[8]),
            Path = $"/media/{i}.mkv",
            DurationTicks = TimeSpan.FromMinutes(m).Ticks,
            Title = $"Item {i}",
        }).ToList();
        return new LibraryChannel
        {
            Id = "test",
            Number = 1,
            Name = "Test",
            Kind = ChannelKind.Movies,
            Shuffle = shuffle,
            Items = items,
            CycleTicks = items.Sum(i => i.DurationTicks),
        };
    }

    [Fact]
    public void Sequential_channel_plays_items_in_order_and_loops()
    {
        var ch = Channel(false, 30, 60, 90); // 3h loop

        Assert.Equal("Item 0", Scheduler.GetAiringAt(ch, Anchor, Anchor).Item.Title);
        Assert.Equal("Item 1", Scheduler.GetAiringAt(ch, Anchor, Anchor.AddMinutes(30)).Item.Title);
        Assert.Equal("Item 2", Scheduler.GetAiringAt(ch, Anchor, Anchor.AddMinutes(179)).Item.Title);
        Assert.Equal("Item 0", Scheduler.GetAiringAt(ch, Anchor, Anchor.AddMinutes(180)).Item.Title);

        var airing = Scheduler.GetAiringAt(ch, Anchor, Anchor.AddDays(10).AddMinutes(45));
        Assert.Equal("Item 1", airing.Item.Title);
        Assert.Equal(Anchor.AddDays(10).AddMinutes(30), airing.StartUtc);
        Assert.Equal(Anchor.AddDays(10).AddMinutes(90), airing.EndUtc);
    }

    [Fact]
    public void Times_before_the_anchor_still_resolve()
    {
        var ch = Channel(false, 30, 60, 90);
        var airing = Scheduler.GetAiringAt(ch, Anchor, Anchor.AddMinutes(-10));
        Assert.Equal("Item 2", airing.Item.Title);
        Assert.Equal(Anchor, airing.EndUtc);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Guide_is_gapless_and_agrees_with_point_lookups(bool shuffle)
    {
        var ch = Channel(shuffle, 22, 45, 30, 95, 120, 23, 41, 88);
        var from = new DateTime(2026, 12, 9, 13, 17, 0, DateTimeKind.Utc);
        var airings = Scheduler.GetAirings(ch, Anchor, from, from.AddDays(7)).ToList();

        Assert.True(airings[0].StartUtc <= from && airings[0].EndUtc > from);
        Assert.True(airings[^1].EndUtc >= from.AddDays(7));
        for (int i = 1; i < airings.Count; i++)
        {
            Assert.Equal(airings[i - 1].EndUtc, airings[i].StartUtc);
            var mid = airings[i].StartUtc.AddTicks(airings[i].Item.DurationTicks / 2);
            Assert.Same(airings[i].Item, Scheduler.GetAiringAt(ch, Anchor, mid).Item);
        }
    }

    [Fact]
    public void Shuffle_airs_every_item_once_per_loop_and_varies_between_loops()
    {
        var ch = Channel(true, Enumerable.Repeat(10, 20).ToArray());
        var loop0 = Scheduler.GetOrder(ch, 0).Select(i => i.ItemId).ToList();
        var loop1 = Scheduler.GetOrder(ch, 1).Select(i => i.ItemId).ToList();

        Assert.Equal(20, loop0.Distinct().Count());
        Assert.Equal(loop0.OrderBy(x => x), loop1.OrderBy(x => x));
        Assert.NotEqual(loop0, loop1);
        Assert.Equal(loop0, Scheduler.GetOrder(ch, 0).Select(i => i.ItemId)); // reproducible
    }

    [Fact]
    public void Shuffle_never_repeats_an_item_across_a_loop_boundary()
    {
        var ch = Channel(true, 10, 10, 10);
        for (long cycle = 1; cycle < 500; cycle++)
        {
            Assert.NotEqual(Scheduler.GetOrder(ch, cycle - 1)[^1].ItemId, Scheduler.GetOrder(ch, cycle)[0].ItemId);
        }
    }
}
