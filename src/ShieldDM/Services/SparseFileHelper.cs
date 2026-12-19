using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ShieldDM.Services;

/// <summary>
/// Marks pre-allocated .part files as NTFS sparse files on Windows (FSCTL_SET_SPARSE)
/// so large multi-GB allocations complete instantly without zero-filling SSD blocks.
/// </summary>
public static class SparseFileHelper
{
    private const uint FSCTL_SET_SPARSE = 0x000900C4;

    public static bool TryMarkSparse(SafeFileHandle handle)
    {
        if (!OperatingSystem.IsWindows() || handle.IsInvalid || handle.IsClosed)
            return false;

        try
        {
            return DeviceIoControl(
                handle,
                FSCTL_SET_SPARSE,
                IntPtr.Zero,
                0,
                IntPtr.Zero,
                0,
                out _,
                IntPtr.Zero);
        }
        catch
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        IntPtr lpInBuffer,
        int nInBufferSize,
        IntPtr lpOutBuffer,
        int nOutBufferSize,
        out int lpBytesReturned,
        IntPtr lpOverlapped);
}
