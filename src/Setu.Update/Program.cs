using System;
using System.Diagnostics;
using System.IO;
using System.ServiceProcess;
using System.Threading;
using System.Threading.Tasks;
using Setu.Core;

namespace Setu.Update;

// A Windows service, because installing software needs more rights than a student has.
// It listens to nobody: it connects out, only to the console that the installer named, and it
// reads and writes only inside Program Files, where students cannot change anything.
sealed class UpdateService : ServiceBase
{
    static readonly string Agent = AppContext.BaseDirectory;                    // ...\Setu\Agent\
    static readonly string Work = Path.GetFullPath(Path.Combine(Agent, "..", "Update"));
    static readonly string System32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
    readonly CancellationTokenSource _stop = new();
    Task _run = Task.CompletedTask;

    static void Main() => Run(new UpdateService());

    UpdateService() { ServiceName = "SetuUpdate"; AutoLog = false; CanShutdown = true; }

    protected override void OnStart(string[] args) => _run = Task.Run(WorkAsync);
    protected override void OnShutdown() => OnStop();
    protected override void OnStop()
    {
        _stop.Cancel();
        try { _run.Wait(5000); } catch (AggregateException) { }
    }

    async Task WorkAsync()
    {
        try
        {
            Directory.CreateDirectory(Work);
            var log = new FileInfo(Path.Combine(Work, "update-log.txt"));
            if (log.Exists && log.Length > 1_000_000) log.Delete();
            var cfg = SetuConfig.LoadInstalled(Path.Combine(Agent, "setu.json"));
            var client = new UpdateClient(cfg, Environment.MachineName, Protocol.AppVersion, Work, InstallAsync, Log);
            if (client.AfterInstall) StartAgents();
            await client.RunAsync(_stop.Token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log("stopped: " + ex); }
        catch (OperationCanceledException) { }
    }

    // The installer stops and replaces this service while it runs, and then starts the new one.
    static async Task<string?> InstallAsync(string msi, CancellationToken stop)
    {
        var p = new ProcessStartInfo(Path.Combine(System32, "msiexec.exe")) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = System32 };
        foreach (var a in new[] { "/i", msi, "/qn", "/norestart", "/l*", Path.Combine(Work, "install.log"), "SETUSERVICE=1" }) p.ArgumentList.Add(a);
        using var run = Process.Start(p)!;
        await run.WaitForExitAsync(stop);
        if (run.ExitCode is 0 or 1641 or 3010) return null;
        StartAgents();   // the installer had closed them
        return run.ExitCode switch
        {
            1618 => "another installation was running, try again",
            1638 => "another version is already installed",
            _ => $"Windows Installer error {run.ExitCode}, see install.log on that PC"
        };
    }

    static void StartAgents()
    {
        try { foreach (var s in Sessions.Start(Path.Combine(Agent, "SetuAgent.exe"), "--hidden")) Log(s); }
        catch (Exception ex) { Log("could not start the agent: " + ex.Message); }
    }

    static void Log(string m)
    {
        try { File.AppendAllText(Path.Combine(Work, "update-log.txt"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {m}{Environment.NewLine}"); } catch { }
    }
}
