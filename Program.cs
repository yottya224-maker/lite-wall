using System.Diagnostics;
using System.IO;
using LiteWall.Services;

namespace LiteWall;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
            {
                ConfigService.LogError("Daemon.UnhandledException", ex);
            }
        };

        // Forward utility / test modes directly to LiteWall.UI.exe
        if (args.Length >= 1 && (
            string.Equals(args[0], "--self-test", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(args[0], "--generate-icon", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(args[0], "--generate-paused-icon", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(args[0], "--warm-cache", StringComparison.OrdinalIgnoreCase)))
        {
            return ForwardToUiProcess(args);
        }

        bool startMinimized = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--minimized", StringComparison.OrdinalIgnoreCase))
            {
                startMinimized = true;
                break;
            }
        }

        using var mutex = new Mutex(initiallyOwned: true, IpcProtocol.DaemonMutexName, out bool createdNew);
        if (!createdNew)
        {
            if (!startMinimized)
            {
                IpcProtocol.SendCommand(IpcProtocol.CmdShowSettings);
            }
            return 0;
        }

        using var host = new DaemonHost();
        return host.Run(openUiOnStart: !startMinimized);
    }

    private static int ForwardToUiProcess(string[] args)
    {
        try
        {
            var uiExe = ConfigService.UiExePath;
            if (!File.Exists(uiExe))
            {
                return 1;
            }

            var psi = new ProcessStartInfo
            {
                FileName = uiExe,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = AppContext.BaseDirectory
            };
            foreach (var arg in args)
            {
                psi.ArgumentList.Add(arg);
            }

            using var proc = Process.Start(psi);
            if (proc == null)
            {
                return 1;
            }

            proc.WaitForExit();
            return proc.ExitCode;
        }
        catch (Exception ex)
        {
            ConfigService.LogError("Daemon.ForwardToUiProcess", ex);
            return 1;
        }
    }
}
