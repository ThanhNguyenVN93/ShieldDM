using System.Runtime.InteropServices;

namespace ShieldDM.Services;

/// <summary>
/// Detects Windows metered network connections (4G/5G/Hotspot) via COM INetworkCostManager
/// so ShieldDM can pause active downloads when Options.PauseWhenMetered is enabled.
/// </summary>
public static class NetworkMeteredService
{
    private const uint NLM_CONNECTION_COST_FIXED = 0x02;
    private const uint NLM_CONNECTION_COST_VARIABLE = 0x04;
    private const uint NLM_CONNECTION_COST_OVERDATALIMIT = 0x10000;
    private const uint NLM_CONNECTION_COST_CONGESTED = 0x20000;
    private const uint NLM_CONNECTION_COST_ROAMING = 0x40000;

    private const uint MeteredMask =
        NLM_CONNECTION_COST_FIXED |
        NLM_CONNECTION_COST_VARIABLE |
        NLM_CONNECTION_COST_OVERDATALIMIT |
        NLM_CONNECTION_COST_CONGESTED |
        NLM_CONNECTION_COST_ROAMING;

    public static bool IsMeteredConnection()
    {
        if (!OperatingSystem.IsWindows()) return false;

        object? nlm = null;
        try
        {
            var clsid = new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"); // CLSID_NetworkListManager
            var type = Type.GetTypeFromCLSID(clsid);
            if (type is null) return false;

            nlm = Activator.CreateInstance(type);
            if (nlm is INetworkCostManager costMgr)
            {
                int hr = costMgr.GetCost(out uint cost, IntPtr.Zero);
                if (hr == 0)
                {
                    return (cost & MeteredMask) != 0;
                }
            }
        }
        catch
        {
            // Fallback: assume non-metered if COM unavailable
        }
        finally
        {
            if (nlm is not null && Marshal.IsComObject(nlm))
            {
                try { Marshal.ReleaseComObject(nlm); } catch { }
            }
        }

        return false;
    }

    [ComImport]
    [Guid("DCB00008-570F-4A9B-8D69-199FDBA5723B")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface INetworkCostManager
    {
        [PreserveSig]
        int GetCost(out uint pCost, IntPtr pDestIPAddr);
    }
}
