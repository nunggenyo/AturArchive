using AturArchive.Core.Enums;
using AturArchive.Core.Interfaces;
using AturArchive.Infrastructure.Storage;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace AturArchive.Infrastructure.Logging;

public sealed class LoggingConfigurator : ILogLocationProvider
{
    private readonly LoggingLevelSwitch _switch = new(LogEventLevel.Information);
    public string LogDirectory { get; }

    public LoggingConfigurator(AppPaths paths) => LogDirectory = paths.LogDirectory;

    public ILogger CreateLogger(LogLevelSetting level)
    {
        SetLevel(level);
        Directory.CreateDirectory(LogDirectory);
        return new LoggerConfiguration()
            .MinimumLevel.ControlledBy(_switch)
            .Enrich.WithProperty("App", "AturArchive")
            .WriteTo.File(Path.Combine(LogDirectory, "atur-.log"), rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14, shared: true,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
            .CreateLogger();
    }

    public void SetLevel(LogLevelSetting level) => _switch.MinimumLevel = level switch
    {
        LogLevelSetting.Debug => LogEventLevel.Debug,
        LogLevelSetting.Warning => LogEventLevel.Warning,
        LogLevelSetting.Error => LogEventLevel.Error,
        _ => LogEventLevel.Information
    };
}
