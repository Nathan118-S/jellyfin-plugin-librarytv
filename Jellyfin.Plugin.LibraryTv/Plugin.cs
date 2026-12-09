using System;
using System.Collections.Generic;
using System.Globalization;
using Jellyfin.Plugin.LibraryTv.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.LibraryTv;

/// <summary>
/// Library TV: turns your movie and TV library into always-on Live TV channels.
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>The plugin's unique id.</summary>
    public const string PluginId = "806e9b56-6458-4510-972e-29b2a56b9436";

    /// <summary>Initializes a new instance of the <see cref="Plugin"/> class.</summary>
    /// <param name="applicationPaths">Application paths.</param>
    /// <param name="xmlSerializer">XML serializer.</param>
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;

        // Every playlist/guide/stream URL carries this key because Jellyfin's own
        // M3U tuner fetches them without authentication.
        if (string.IsNullOrWhiteSpace(Configuration.AccessKey))
        {
            Configuration.AccessKey = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
            SaveConfiguration();
        }
    }

    /// <summary>Gets the running plugin instance.</summary>
    public static Plugin? Instance { get; private set; }

    /// <inheritdoc />
    public override string Name => "Library TV";

    /// <inheritdoc />
    public override Guid Id => Guid.Parse(PluginId);

    /// <inheritdoc />
    public override string Description =>
        "Always-on Live TV channels built from your library: one channel per TV series plus a movie channel.";

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages()
    {
        return new[]
        {
            new PluginPageInfo
            {
                Name = Name,
                EmbeddedResourcePath = GetType().Namespace + ".Configuration.configPage.html"
            }
        };
    }
}
