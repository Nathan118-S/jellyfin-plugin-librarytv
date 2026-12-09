using System;
using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.LibraryTv.Configuration;

/// <summary>
/// Library TV settings.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Gets or sets the secret that must accompany playlist, guide and stream requests.</summary>
    public string AccessKey { get; set; } = string.Empty;

    // ---- Channels -------------------------------------------------------

    /// <summary>Gets or sets a value indicating whether the movie channel is created.</summary>
    public bool EnableMovieChannel { get; set; } = true;

    /// <summary>Gets or sets the movie channel's name.</summary>
    public string MovieChannelName { get; set; } = "Movies";

    /// <summary>Gets or sets the movie channel's number.</summary>
    public int MovieChannelNumber { get; set; } = 1;

    /// <summary>Gets or sets a value indicating whether a channel is created for each series.</summary>
    public bool EnableSeriesChannels { get; set; } = true;

    /// <summary>Gets or sets the minimum number of playable episodes a series needs to get a channel.</summary>
    public int MinimumEpisodes { get; set; } = 1;

    /// <summary>Gets or sets a value indicating whether season 0 (specials) episodes are aired.</summary>
    public bool IncludeSpecials { get; set; }

    /// <summary>Gets or sets a value indicating whether series channels shuffle episodes (otherwise they air in order).</summary>
    public bool ShuffleEpisodes { get; set; }

    /// <summary>Gets or sets the library ids to draw from. Empty means all libraries.</summary>
    public string[] LibraryIds { get; set; } = Array.Empty<string>();

    /// <summary>Gets or sets the ids of series that should not get a channel.</summary>
    public string[] ExcludedSeriesIds { get; set; } = Array.Empty<string>();

    /// <summary>Gets or sets the persisted channel numbers of series channels, so numbers stay stable as the library grows.</summary>
    public ChannelNumberEntry[] ChannelNumbers { get; set; } = Array.Empty<ChannelNumberEntry>();

    /// <summary>Gets or sets the first number handed to series channels.</summary>
    public int FirstSeriesChannelNumber { get; set; } = 2;

    // ---- Schedule / guide ----------------------------------------------

    /// <summary>Gets or sets how many days of guide data are published.</summary>
    public int GuideDays { get; set; } = 3;

    /// <summary>Gets or sets the instant all channel schedules are measured from. Changing it reshuffles what airs when.</summary>
    public DateTime ScheduleAnchorUtc { get; set; } = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    // ---- Encoding --------------------------------------------------------

    /// <summary>Gets or sets the output width.</summary>
    public int VideoWidth { get; set; } = 1920;

    /// <summary>Gets or sets the output height.</summary>
    public int VideoHeight { get; set; } = 1080;

    /// <summary>Gets or sets the output frame rate.</summary>
    public int FrameRate { get; set; } = 30;

    /// <summary>Gets or sets the video bitrate in kbit/s.</summary>
    public int VideoBitrateKbps { get; set; } = 6000;

    /// <summary>Gets or sets the audio bitrate in kbit/s.</summary>
    public int AudioBitrateKbps { get; set; } = 192;

    /// <summary>Gets or sets the ffmpeg video encoder (libx264, h264_nvenc, h264_qsv, h264_videotoolbox, h264_amf).</summary>
    public string VideoEncoder { get; set; } = "libx264";

    /// <summary>Gets or sets the encoder preset (used by libx264, h264_nvenc and h264_qsv). Empty to omit.</summary>
    public string EncoderPreset { get; set; } = "veryfast";

    /// <summary>Gets or sets the preferred audio language (ISO 639-2, e.g. "eng"). Empty uses the file's default track.</summary>
    public string PreferredAudioLanguage { get; set; } = string.Empty;

    // ---- Live TV registration -------------------------------------------

    /// <summary>Gets or sets a value indicating whether the plugin adds itself to Jellyfin's Live TV tuners and guide providers.</summary>
    public bool AutoRegisterLiveTv { get; set; } = true;

    /// <summary>Gets or sets the URL Jellyfin uses to reach itself (e.g. http://127.0.0.1:8096). Empty to detect.</summary>
    public string ServerUrlOverride { get; set; } = string.Empty;

    /// <summary>Gets or sets the id of the M3U tuner the plugin registered.</summary>
    public string TunerHostId { get; set; } = string.Empty;

    /// <summary>Gets or sets the id of the XMLTV guide provider the plugin registered.</summary>
    public string ListingsProviderId { get; set; } = string.Empty;
}

/// <summary>
/// A persisted channel number.
/// </summary>
public class ChannelNumberEntry
{
    /// <summary>Gets or sets the channel key (a series id).</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>Gets or sets the channel number.</summary>
    public int Number { get; set; }
}
