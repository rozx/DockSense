using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Runtime.InteropServices;
using DockSense.Core;

namespace DockSense.App.Platform;

/// <summary>
/// Read-only facts for the diagnostic report about a sign-in PIN that Windows refuses with "This sign-in option
/// is disabled because of failed sign-in attempts or repeated shutdowns". That is the TPM's protection against
/// guessing: it counts wrong PINs and power losses without a proper shutdown. DockSense has no part in signing in
/// and never writes to the TPM; these two facts tell which of the two it was, and how often the PC went down hard.
/// </summary>
internal static class SignInDiagnostics
{
    private const uint TBS_CONTEXT_VERSION_TWO = 2;
    private const uint IncludeTpm20 = 4;
    private const uint TBS_COMMAND_LOCALITY_ZERO = 0;
    private const uint TBS_COMMAND_PRIORITY_NORMAL = 200;
    private const int DaysBack = 30;
    private const int MostListed = 5;
    private const int MostCounted = 500;

    /// <summary>The TPM's lockout counter, asked through Windows' TPM Base Services. Needs no admin rights.</summary>
    public static string DescribeTpmLockout()
    {
        var parameters = new TBS_CONTEXT_PARAMS2 { version = TBS_CONTEXT_VERSION_TWO, flags = IncludeTpm20 };
        var result = Tbsi_Context_Create(ref parameters, out var context);
        if (result != 0)
        {
            return $"not read (no TPM 2.0 that Windows lets DockSense ask: 0x{result:X8})";
        }

        try
        {
            var query = TpmLockout.Query;
            var answer = new byte[1024];
            var length = (uint)answer.Length;
            result = Tbsip_Submit_Command(context, TBS_COMMAND_LOCALITY_ZERO, TBS_COMMAND_PRIORITY_NORMAL, query, (uint)query.Length, answer, ref length);
            if (result != 0)
            {
                return $"not read (Windows did not pass the question on: 0x{result:X8})";
            }

            return TpmLockout.Parse(answer.AsSpan(0, (int)Math.Min(length, (uint)answer.Length)), out var why)?.ToString() ?? $"not read ({why})";
        }
        finally
        {
            _ = Tbsip_Context_Close(context);
        }
    }

    /// <summary>
    /// How often Windows found, when it started, that it had not been shut down properly (System log, Kernel-Power
    /// event 41) in the last 30 days, and when the latest of those starts were. Readable without admin rights.
    /// </summary>
    public static string DescribeUnexpectedShutdowns()
    {
        var since = (long)TimeSpan.FromDays(DaysBack).TotalMilliseconds;
        var query = new EventLogQuery(
            "System",
            PathType.LogName,
            $"*[System[Provider[@Name='Microsoft-Windows-Kernel-Power'] and (EventID=41) and TimeCreated[timediff(@SystemTime) <= {since}]]]")
        {
            ReverseDirection = true, // newest first
        };

        List<DateTime> starts = [];
        using (var reader = new EventLogReader(query))
        {
            while (starts.Count < MostCounted && reader.ReadEvent() is { } record)
            {
                using (record)
                {
                    if (record.TimeCreated is { } time)
                    {
                        starts.Add(time);
                    }
                }
            }
        }

        if (starts.Count == 0)
        {
            return $"none in the last {DaysBack} days";
        }

        var latest = string.Join(", ", starts.Take(MostListed).Select(time => time.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)));
        return $"{starts.Count}{(starts.Count == MostCounted ? " or more" : string.Empty)} in the last {DaysBack} days; Windows started after one on {latest}{(starts.Count > MostListed ? ", ..." : string.Empty)}";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TBS_CONTEXT_PARAMS2
    {
        public uint version;
        public uint flags;
    }

    // tbs.dll is not one of the libraries Windows always takes from System32, so say so: never a copy next to
    // DockSense.exe, which may sit in a folder anyone can write to.
    [DllImport("tbs.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint Tbsi_Context_Create(ref TBS_CONTEXT_PARAMS2 parameters, out IntPtr context);

    [DllImport("tbs.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint Tbsip_Context_Close(IntPtr context);

    [DllImport("tbs.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint Tbsip_Submit_Command(
        IntPtr context, uint locality, uint priority, byte[] command, uint commandLength, [Out] byte[] result, ref uint resultLength);
}
