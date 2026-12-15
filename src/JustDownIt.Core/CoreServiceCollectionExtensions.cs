using JustDownIt.Core.Abstractions;
using JustDownIt.Core.Automation;
using JustDownIt.Core.Eco;
using JustDownIt.Core.Engine;
using JustDownIt.Core.Media;
using JustDownIt.Core.Models;
using JustDownIt.Core.Protocols;
using JustDownIt.Core.Torrent;
using JustDownIt.Core.Updates;
using Microsoft.Extensions.DependencyInjection;

namespace JustDownIt.Core;

public static class CoreServiceCollectionExtensions
{
    public static IServiceCollection AddJustDownItCore(
        this IServiceCollection services,
        PortableSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton(settings ?? new PortableSettings());
        services.AddSingleton<ISystemPowerStatusProvider, Win32PowerStatusProvider>();
        services.AddSingleton<IEcoQoSController, Win32EcoQoSController>();
        services.AddSingleton<ISystemAwakeService, Win32SystemAwakeService>();
        services.AddSingleton<ISystemWorkloadDetector, Win32SystemWorkloadDetector>();
        services.AddSingleton<IEcoPowerService, EcoPowerService>();
        services.AddSingleton<IBandwidthLimiter, TokenBucketBandwidthLimiter>();
        services.AddSingleton(sp =>
        {
            var cfg = sp.GetRequiredService<PortableSettings>();
            return new DiskBackpressureController(Math.Clamp(cfg.MaxWriteBufferRamMb, 16, 1024) * 1_048_576L);
        });
        services.AddSingleton<IHashVerifier, HashVerifier>();
        services.AddSingleton<IRemoteZipService, RemoteZipService>();
        services.AddSingleton<IHostResolverService, HostResolverService>();
        services.AddSingleton<ISiteRulesService, SiteRulesService>();
        services.AddSingleton<ITlsImpersonationService, TlsImpersonationService>();
        services.AddSingleton<IDebridService, DebridService>();
        services.AddSingleton<IDownloadProtocolHandler, HttpProtocolHandler>();
        services.AddSingleton<IDownloadProtocolHandler, FtpProtocolHandler>();
        services.AddSingleton<IDownloadProtocolHandler, SftpProtocolHandler>();
        services.AddSingleton<IDownloadEngine, DownloadEngine>();
        services.AddSingleton<IHttpPartPreviewServer, HttpPartPreviewServer>();

        services.AddSingleton<ICategorizationService, CategorizationService>();
        services.AddSingleton<IBatchUrlExpander, BatchUrlExpander>();
        services.AddSingleton<IPostProcessor, PostProcessor>();
        services.AddSingleton<ISystemPowerActionExecutor, WindowsPowerActionExecutor>();
        services.AddSingleton<IQueueManager, QueueManager>();
        services.AddSingleton<ISchedulerService, SchedulerService>();
        services.AddSingleton<IMediaEngine>(sp => new YtDlpMediaEngine(
            sp.GetRequiredService<IDownloadRepository>(),
            postProcessor: sp.GetRequiredService<IPostProcessor>(),
            settings: sp.GetRequiredService<PortableSettings>()));
        services.AddSingleton<IMediaConverterService, MediaConverterService>();
        services.AddSingleton<IMediaToolUpdater, MediaToolUpdaterService>();
        services.AddSingleton<IAppUpdater, GitHubAppUpdater>();
        services.AddSingleton<ITorrentEngine, MonoTorrentEngine>();

        return services;
    }
}
