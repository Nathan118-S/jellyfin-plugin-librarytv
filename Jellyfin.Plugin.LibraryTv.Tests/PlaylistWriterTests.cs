using System.Xml.Linq;
using Jellyfin.Plugin.LibraryTv.LiveTv;
using Jellyfin.Plugin.LibraryTv.Scheduling;
using Xunit;

namespace Jellyfin.Plugin.LibraryTv.Tests;

public class PlaylistWriterTests
{
    private static LibraryChannel SeriesChannel()
    {
        var seriesId = Guid.NewGuid();
        var items = Enumerable.Range(1, 3).Select(e => new ScheduledItem
        {
            ItemId = Guid.NewGuid(),
            Path = $"/tv/show/S01E0{e}.mkv",
            DurationTicks = TimeSpan.FromMinutes(22).Ticks,
            Title = "My \"Show\" & Co",
            EpisodeTitle = $"Episode {e}",
            Season = 1,
            Episode = e,
            Genres = new[] { "Comedy" },
            ImageItemId = seriesId,
        }).ToList();
        return new LibraryChannel
        {
            Id = seriesId.ToString("N"),
            Number = 7,
            Name = "My \"Show\" & Co",
            Kind = ChannelKind.Series,
            LogoItemId = seriesId,
            Items = items,
            CycleTicks = items.Sum(i => i.DurationTicks),
        };
    }

    [Fact]
    public void M3u_lists_each_channel_with_guide_id_number_and_stream_url()
    {
        var ch = SeriesChannel();
        var m3u = PlaylistWriter.WriteM3u(new[] { ch }, "http://127.0.0.1:8096", "secret");
        var lines = m3u.Split('\n');

        Assert.Equal("#EXTM3U", lines[0]);
        Assert.Contains($"tvg-id=\"librarytv.{ch.Id}\"", lines[1]);
        Assert.Contains("tvg-chno=\"7\"", lines[1]);
        Assert.Contains("tvg-name=\"My 'Show' & Co\"", lines[1]);
        Assert.Equal($"http://127.0.0.1:8096/LibraryTv/stream/{ch.Id}.ts?key=secret", lines[2]);
    }

    [Fact]
    public void XmlTv_is_valid_and_describes_episodes()
    {
        var ch = SeriesChannel();
        var anchor = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        using var ms = new MemoryStream();
        PlaylistWriter.WriteXmlTv(ms, new[] { ch }, anchor, anchor, anchor.AddHours(2), "http://x");

        ms.Position = 0;
        var doc = XDocument.Load(ms);
        var channel = doc.Root!.Element("channel")!;
        Assert.Equal($"librarytv.{ch.Id}", channel.Attribute("id")!.Value);

        var programmes = doc.Root.Elements("programme").ToList();
        Assert.Equal(6, programmes.Count); // 2h of 22-minute episodes
        var first = programmes[0];
        Assert.Equal("20250101000000 +0000", first.Attribute("start")!.Value);
        Assert.Equal("20250101002200 +0000", first.Attribute("stop")!.Value);
        Assert.Equal("My \"Show\" & Co", first.Element("title")!.Value);
        Assert.Equal("Episode 1", first.Element("sub-title")!.Value);
        Assert.Equal("0.0.", first.Elements("episode-num").First(e => (string?)e.Attribute("system") == "xmltv_ns").Value);
        Assert.Contains(first.Elements("category"), c => c.Value == "Series");
        Assert.Equal("Episode 1", programmes[3].Element("sub-title")!.Value); // looped
    }
}
