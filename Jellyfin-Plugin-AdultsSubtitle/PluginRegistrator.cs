#if !__EMBY__
using Jellyfin_Plugin_AdultsSubtitle.Thunder;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Controller.Subtitles;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin_Plugin_AdultsSubtitle
{
    public class PluginRegistrator : IPluginServiceRegistrator
    { 
        public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
        {           
            serviceCollection.AddSingleton<ISubtitleProvider, AdultsSubtitleProvider>();

            // 迅雷看看字幕源（移植自 91270/MeiamSubtitles），仅支持中文、srt/ass/ssa。
            serviceCollection.AddSingleton<ISubtitleProvider, ThunderSubtitleProvider>();
        }
    }
}
#endif
