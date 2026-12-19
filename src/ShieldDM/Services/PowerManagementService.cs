using System.Runtime.InteropServices;

namespace ShieldDM.Services;

/// <summary>
/// Prevents Windows from entering sleep mode while active downloads are in progress.
/// </summary>
public sealed class PowerManagementService
{
    private const uint ES_CONTINUOUS = 0x80000000;
    private const uint ES_SYSTEM_REQUIRED = 0x00000001;

    private bool _isPreventingSleep;

    public void UpdateSleepPrevention(bool preventSleepEnabled, int activeDownloadCount)
    {
        if (!OperatingSystem.IsWindows()) return;

        bool shouldPrevent = preventSleepEnabled && activeDownloadCount > 0;
        if (shouldPrevent == _isPreventingSleep) return;

        try
        {
            uint flags = shouldPrevent ? (ES_CONTINUOUS | ES_SYSTEM_REQUIRED) : ES_CONTINUOUS;
            SetThreadExecutionState(flags);
            _isPreventingSleep = shouldPrevent;
        }
        catch
        {
            // Non-fatal if OS rejects execution state change
        }
    }

    public void Release()
    {
        if (!OperatingSystem.IsWindows() || !_isPreventingSleep) return;
        try
        {
            SetThreadExecutionState(ES_CONTINUOUS);
            _isPreventingSleep = false;
        }
        catch
        {
            // Ignore
        }
    }

    public void SleepSystem()
    {
        if (!OperatingSystem.IsWindows()) return;
        Release();
        try
        {
            SetSuspendState(hibernate: false, forceCritical: false, disableWakeEvent: false);
        }
        catch
        {
            // Ignore if OS blocks sleep
        }
    }

    public void ShutdownSystem(int delaySeconds = 10)
    {
        if (!OperatingSystem.IsWindows()) return;
        Release();
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "shutdown.exe",
                Arguments = $"/s /t {Math.Clamp(delaySeconds, 0, 300)}",
                UseShellExecute = false,
                CreateNoWindow = true
            });
        }
        catch
        {
            // Ignore if OS blocks shutdown
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint esFlags);

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);
}
