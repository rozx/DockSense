using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DockSense.App.Platform;

/// <summary>How the PC goes down so that a stored iGPU memory size is in effect when it next starts.</summary>
public enum PowerCycle
{
    Restart,

    /// <summary>A full shutdown: the PC stays off until the user turns it on.</summary>
    ShutDown,
}

/// <summary>Restarting Windows or shutting it down, only ever on the user's request.</summary>
internal static class SystemPower
{
    /// <summary>ERROR_SHUTDOWN_IN_PROGRESS: Windows is going down already, on someone else's request.</summary>
    private const int ShutdownInProgress = 1115;
    private const int SM_SHUTTINGDOWN = 0x2000;

    /// <summary>shutdown.exe answers within a fraction of a second; this is the most the UI thread waits for it.</summary>
    private static readonly TimeSpan AnswerWait = TimeSpan.FromSeconds(3);

    /// <summary>True once Windows has begun to end this session (a restart, a shutdown or a sign-out).</summary>
    public static bool IsShuttingDown => GetSystemMetrics(SM_SHUTTINGDOWN) != 0;

    /// <summary>
    /// Asks Windows to restart or shut down right away. Returns false when the request could not be made or Windows
    /// turned it down.
    /// </summary>
    public static bool Request(PowerCycle cycle)
    {
        var what = cycle == PowerCycle.ShutDown ? "Shutdown" : "Restart";
        try
        {
            // No /f: Windows still asks apps with unsaved work first. /s without /hybrid is a full shutdown, not
            // the hibernated one of Fast Startup, so the firmware starts from cold the next time.
            var arguments = cycle == PowerCycle.ShutDown ? "/s /t 0" : "/r /t 0";
            using var process = Process.Start(new ProcessStartInfo("shutdown.exe", arguments) { UseShellExecute = false, CreateNoWindow = true });
            Log.Info($"{what} requested.");
            if (process is null || !process.WaitForExit(AnswerWait))
            {
                return true;
            }

            switch (process.ExitCode)
            {
                case 0:
                    return true;
                case ShutdownInProgress:
                    // Worth knowing after a size went through the AMD driver, which may restart the PC by itself:
                    // then the PC restarts even when a shutdown was asked for here.
                    Log.Warn($"{what}: Windows was already shutting down or restarting on another program's request, which decides what happens.");
                    return true;
                default:
                    Log.Warn($"{what}: Windows turned the request down (shutdown.exe exit code {process.ExitCode}: {new Win32Exception(process.ExitCode).Message}).");
                    return false;
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Log.Warn($"Could not {(cycle == PowerCycle.ShutDown ? "shut down" : "restart")}: {ex.Message}");
            return false;
        }
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
