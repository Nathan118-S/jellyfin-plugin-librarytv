using Jellyfin.Plugin.LibraryTv.LiveTv;
using Jellyfin.Plugin.LibraryTv.Scheduling;
using Jellyfin.Plugin.LibraryTv.Streaming;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.LibraryTv;

/// <summary>
/// Registers the plugin's services with Jellyfin.
/// </summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<LineupService>();
        serviceCollection.AddSingleton<ChannelStreamer>();
        serviceCollection.AddSingleton<LiveTvRegistrationService>();
        serviceCollection.AddHostedService(sp => sp.GetRequiredService<LiveTvRegistrationService>());
    }
}
