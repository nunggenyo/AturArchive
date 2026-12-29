using AturArchive.Core.Interfaces;
using AturArchive.Infrastructure.ArchiveEngines;
using AturArchive.Infrastructure.Configuration;
using AturArchive.Infrastructure.Logging;
using AturArchive.Infrastructure.Security;
using AturArchive.Infrastructure.Services;
using AturArchive.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace AturArchive.Infrastructure;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddAturInfrastructure(this IServiceCollection services, string? dataRoot = null)
    {
        var paths = new AppPaths(dataRoot);
        var logging = new LoggingConfigurator(paths);
        services.AddSingleton(paths);
        services.AddSingleton(logging);
        services.AddSingleton<ILogLocationProvider>(logging);
        services.AddSingleton<ILogger>(_ => logging.CreateLogger(Core.Enums.LogLevelSetting.Information));
        services.AddSingleton<ISettingsService, SettingsService>();
        services.AddSingleton<IRecentArchivesService, RecentArchivesService>();
        services.AddSingleton<IArchiveFormatDetector, ArchiveFormatDetector>();
        services.AddSingleton<IArchiveSecurityService, ArchiveSecurityService>();
        services.AddSingleton<IArchiveEngine, SharpCompressEngine>();
        services.AddSingleton<IArchiveEngine>(sp => new SevenZipCliEngine(
            sp.GetRequiredService<IArchiveFormatDetector>(), sp.GetRequiredService<IArchiveSecurityService>(),
            sp.GetRequiredService<ILogger>(), () => sp.GetRequiredService<ISettingsService>().Current.SevenZipPath));
        services.AddSingleton<IArchiveService, ArchiveService>();
        services.AddSingleton<IPreviewService, PreviewService>();
        return services;
    }
}
