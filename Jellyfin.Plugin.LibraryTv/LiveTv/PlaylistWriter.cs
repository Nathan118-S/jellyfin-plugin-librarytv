using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;
using Jellyfin.Plugin.LibraryTv.Scheduling;

namespace Jellyfin.Plugin.LibraryTv.LiveTv;

/// <summary>
/// Writes the M3U channel list and XMLTV guide that Jellyfin's Live TV consumes.
/// </summary>
public static class PlaylistWriter
{
    /// <summary>The XMLTV channel id (and M3U tvg-id) of a channel.</summary>
    /// <param name="channel">The channel.</param>
    /// <returns>The id.</returns>
    public static string GuideId(LibraryChannel channel) => "librarytv." + channel.Id;

    /// <summary>Writes the M3U playlist.</summary>
    /// <param name="channels">Channels.</param>
    /// <param name="baseUrl">Server base URL (no trailing slash).</param>
    /// <param name="key">Access key.</param>
    /// <returns>The playlist.</returns>
    public static string WriteM3u(IReadOnlyList<LibraryChannel> channels, string baseUrl, string key)
    {
        var sb = new StringBuilder();
        sb.Append("#EXTM3U\n");
        foreach (var channel in channels)
        {
            sb.Append("#EXTINF:-1")
              .Append(" tvg-id=\"").Append(Attr(GuideId(channel))).Append('"')
              .Append(" tvg-chno=\"").Append(channel.Number.ToString(CultureInfo.InvariantCulture)).Append('"')
              .Append(" tvg-name=\"").Append(Attr(channel.Name)).Append('"');
            if (channel.LogoItemId is Guid logo)
            {
                sb.Append(" tvg-logo=\"").Append(Attr(ImageUrl(baseUrl, logo))).Append('"');
            }

            sb.Append(" group-title=\"").Append(channel.Kind == ChannelKind.Movies ? "Movies" : "TV Shows").Append('"')
              .Append(',').Append(channel.Name.Replace('\n', ' ').Replace('\r', ' ')).Append('\n')
              .Append(StreamUrl(baseUrl, channel, key)).Append('\n');
        }

        return sb.ToString();
    }

    /// <summary>Gets the stream URL of a channel.</summary>
    /// <param name="baseUrl">Server base URL.</param>
    /// <param name="channel">Channel.</param>
    /// <param name="key">Access key.</param>
    /// <returns>The URL.</returns>
    public static string StreamUrl(string baseUrl, LibraryChannel channel, string key)
        => $"{baseUrl}/LibraryTv/stream/{Uri.EscapeDataString(channel.Id)}.ts?key={Uri.EscapeDataString(key)}";

    /// <summary>Writes the XMLTV guide.</summary>
    /// <param name="output">Output stream.</param>
    /// <param name="channels">Channels.</param>
    /// <param name="anchorUtc">Schedule anchor.</param>
    /// <param name="fromUtc">Guide start.</param>
    /// <param name="toUtc">Guide end.</param>
    /// <param name="baseUrl">Server base URL.</param>
    public static void WriteXmlTv(
        Stream output,
        IReadOnlyList<LibraryChannel> channels,
        DateTime anchorUtc,
        DateTime fromUtc,
        DateTime toUtc,
        string baseUrl)
    {
        var settings = new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true };
        using var xml = XmlWriter.Create(output, settings);
        xml.WriteStartDocument();
        xml.WriteDocType("tv", null, "xmltv.dtd", null);
        xml.WriteStartElement("tv");
        xml.WriteAttributeString("generator-info-name", "Jellyfin Library TV");

        foreach (var channel in channels)
        {
            xml.WriteStartElement("channel");
            xml.WriteAttributeString("id", GuideId(channel));
            xml.WriteElementString("display-name", channel.Name);
            xml.WriteElementString("display-name", channel.Number.ToString(CultureInfo.InvariantCulture));
            if (channel.LogoItemId is Guid logo)
            {
                xml.WriteStartElement("icon");
                xml.WriteAttributeString("src", ImageUrl(baseUrl, logo));
                xml.WriteEndElement();
            }

            xml.WriteEndElement();
        }

        foreach (var channel in channels)
        {
            foreach (var airing in Scheduler.GetAirings(channel, anchorUtc, fromUtc, toUtc))
            {
                WriteProgramme(xml, channel, airing, baseUrl);
            }
        }

        xml.WriteEndElement();
        xml.WriteEndDocument();
    }

    private static void WriteProgramme(XmlWriter xml, LibraryChannel channel, Airing airing, string baseUrl)
    {
        var item = airing.Item;
        xml.WriteStartElement("programme");
        xml.WriteAttributeString("start", XmlTvTime(airing.StartUtc));
        xml.WriteAttributeString("stop", XmlTvTime(airing.EndUtc));
        xml.WriteAttributeString("channel", GuideId(channel));

        xml.WriteElementString("title", item.Title);
        if (!string.IsNullOrWhiteSpace(item.EpisodeTitle))
        {
            xml.WriteElementString("sub-title", item.EpisodeTitle);
        }

        if (!string.IsNullOrWhiteSpace(item.Overview))
        {
            xml.WriteElementString("desc", item.Overview);
        }

        if (item.Year is int year)
        {
            xml.WriteElementString("date", year.ToString(CultureInfo.InvariantCulture));
        }

        // Jellyfin flags programmes whose category matches its "Movie" category list as movies.
        xml.WriteElementString("category", item.IsMovie ? "Movie" : "Series");
        foreach (var genre in item.Genres)
        {
            xml.WriteElementString("category", genre);
        }

        xml.WriteStartElement("icon");
        xml.WriteAttributeString("src", ImageUrl(baseUrl, item.ImageItemId));
        xml.WriteEndElement();

        if (!item.IsMovie && (item.Season is not null || item.Episode is not null))
        {
            // xmltv_ns is zero-based: "season.episode.part".
            xml.WriteStartElement("episode-num");
            xml.WriteAttributeString("system", "xmltv_ns");
            xml.WriteString(
                (item.Season is int s ? (s - 1).ToString(CultureInfo.InvariantCulture) : string.Empty) + "."
                + (item.Episode is int e ? (e - 1).ToString(CultureInfo.InvariantCulture) : string.Empty) + ".");
            xml.WriteEndElement();

            xml.WriteStartElement("episode-num");
            xml.WriteAttributeString("system", "onscreen");
            xml.WriteString(
                (item.Season is int s2 ? "S" + s2.ToString("00", CultureInfo.InvariantCulture) : string.Empty)
                + (item.Episode is int e2 ? "E" + e2.ToString("00", CultureInfo.InvariantCulture) : string.Empty));
            xml.WriteEndElement();
        }

        // Everything here is a rerun; stops Jellyfin from badging programmes as "New".
        xml.WriteStartElement("previously-shown");
        xml.WriteEndElement();

        if (!string.IsNullOrWhiteSpace(item.OfficialRating))
        {
            xml.WriteStartElement("rating");
            xml.WriteElementString("value", item.OfficialRating);
            xml.WriteEndElement();
        }

        xml.WriteEndElement();
    }

    private static string ImageUrl(string baseUrl, Guid itemId)
        => $"{baseUrl}/Items/{itemId:N}/Images/Primary";

    private static string XmlTvTime(DateTime utc)
        => utc.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + " +0000";

    private static string Attr(string value) => value.Replace("\"", "'", StringComparison.Ordinal);
}
