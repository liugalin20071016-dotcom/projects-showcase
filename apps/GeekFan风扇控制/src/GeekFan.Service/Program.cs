using System.Runtime.Loader;
using System.ServiceProcess;
using GeekFan.Hardware;
using GeekFan.Service;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

// Third-party DLLs shipped next to the exe but missing from deps.json are still loadable.
AssemblyLoadContext.Default.Resolving += (context, name) =>
{
    var path = Path.Combine(AppContext.BaseDirectory, name.Name + ".dll");
    return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
};

if (args.Length > 0 && args[0] == "--watchdog")
    return WatchdogMode.Run(args);

if (args.Contains("--check-sensors"))
{
    // Build-time check that runs under the real host: loads the sensor library and its dependencies.
    try
    {
        using var sensors = new LhmSensorSource();
        var reading = sensors.Read();
        Console.WriteLine($"OK cpu={reading.CpuTempC?.ToString("0.0") ?? "-"} gpu={reading.GpuTempC?.ToString("0.0") ?? "-"}");
        return 0;
    }
    catch (Exception ex)
    {
        Console.WriteLine("FAILED " + ex.GetBaseException().Message);
        return 1;
    }
}

if (args.Contains("--restore"))
{
    // Emergency command for scripts: hand the fans back to the firmware and exit.
    try
    {
        new EcFanBackend().RestoreAutomatic();
        Console.WriteLine("已交还固件风扇控制。");
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine("交还固件控制失败：" + ex.Message);
        return 1;
    }
}

using var singleInstance = new Mutex(false, @"Global\GeekFan.Service");
var owned = false;
try
{
    try { owned = singleInstance.WaitOne(TimeSpan.Zero); } catch (AbandonedMutexException) { owned = true; }
    if (!owned)
    {
        Console.Error.WriteLine("GeekFan 服务已经在运行。");
        return 4;
    }

    ServicePaths.EnsureDirectories();
    var builder = Host.CreateApplicationBuilder(args);
    builder.Logging.ClearProviders();
    builder.Services.AddWindowsService(options => options.ServiceName = "GeekFan");
    builder.Services.AddSingleton(new ServiceOptions(ForceDryRun: args.Contains("--dry-run")));
    builder.Services.AddSingleton(_ => new FileLog("service.log"));
    builder.Services.AddSingleton<ConfigStore>();
    builder.Services.AddSingleton<ControllerHost>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<ControllerHost>());
    builder.Services.AddHostedService<PipeServer>();
    if (WindowsServiceHelpers.IsWindowsService())
        builder.Services.AddSingleton<IHostLifetime, GeekFanServiceLifetime>();

    builder.Build().Run();
    return 0;
}
finally
{
    if (owned)
        singleInstance.ReleaseMutex();
}

/// <summary>Adds power and shutdown handling to the standard service lifetime.</summary>
internal sealed class GeekFanServiceLifetime : WindowsServiceLifetime
{
    private readonly ControllerHost _host;

    public GeekFanServiceLifetime(
        IHostEnvironment environment,
        IHostApplicationLifetime applicationLifetime,
        ILoggerFactory loggerFactory,
        IOptions<HostOptions> optionsAccessor,
        IOptions<WindowsServiceLifetimeOptions> windowsServiceOptionsAccessor,
        ControllerHost host)
        : base(environment, applicationLifetime, loggerFactory, optionsAccessor, windowsServiceOptionsAccessor)
    {
        _host = host;
        CanHandlePowerEvent = true;
        CanShutdown = true;
    }

    protected override bool OnPowerEvent(PowerBroadcastStatus powerStatus)
    {
        switch (powerStatus)
        {
            case PowerBroadcastStatus.Suspend:
                _host.Suspend();
                break;
            case PowerBroadcastStatus.ResumeSuspend:
            case PowerBroadcastStatus.ResumeAutomatic:
                _host.Resume();
                break;
        }
        return true;
    }

    protected override void OnShutdown()
    {
        _host.Shutdown("系统关机");
        base.OnShutdown();
    }
}
