using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace MintHeimLoader.Core.Profiles;

/// <summary>
/// Folder links into the game directory. Linux uses a symlink. Windows only lets administrators (or users with
/// Developer Mode on) create symlinks, but a junction does the same job for folders and needs no privilege.
/// </summary>
internal static class DirectoryLink
{
    public static void Create(string link, string target)
    {
        if (OperatingSystem.IsWindows()) CreateJunction(link, target);
        else Directory.CreateSymbolicLink(link, target);
    }

    /// <summary>Removes a link made by <see cref="Create"/> without touching what it points at.</summary>
    public static void Remove(string link)
    {
        if (OperatingSystem.IsWindows() && Directory.Exists(link)) Directory.Delete(link, recursive: false);
        else File.Delete(link);
    }

    /// <summary>Where a link points, or null if the path is not a link. Junctions are reported like symlinks.</summary>
    public static string? TargetOf(string path)
    {
        var target = new FileInfo(path).LinkTarget ?? new DirectoryInfo(path).LinkTarget;
        // A junction's target can come back in its raw NT form, \??\C:\...
        return target is not null && target.StartsWith(@"\??\", StringComparison.Ordinal) ? target[4..] : target;
    }

    private const uint GenericWrite = 0x40000000;
    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000;
    private const uint OpenReparsePoint = 0x00200000;
    private const uint FsctlSetReparsePoint = 0x000900A4;
    private const uint IoReparseTagMountPoint = 0xA0000003;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFile(
        string fileName, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle device, uint code, byte[] input, int inputSize, IntPtr output, int outputSize,
        out int returned, IntPtr overlapped);

    [SupportedOSPlatform("windows")]
    private static void CreateJunction(string link, string target)
    {
        var substitute = @"\??\" + Path.GetFullPath(target).TrimEnd('\\');
        var name = System.Text.Encoding.Unicode.GetBytes(substitute);

        // REPARSE_DATA_BUFFER for a mount point: tag, data length, reserved, then four name offsets/lengths and
        // the path buffer (substitute name and an empty print name, each NUL-terminated).
        var data = new byte[16 + name.Length + 2 + 2];
        BitConverter.GetBytes(IoReparseTagMountPoint).CopyTo(data, 0);
        BitConverter.GetBytes((ushort)(data.Length - 8)).CopyTo(data, 4);
        BitConverter.GetBytes((ushort)0).CopyTo(data, 8);                          // substitute name offset
        BitConverter.GetBytes((ushort)name.Length).CopyTo(data, 10);               // substitute name length
        BitConverter.GetBytes((ushort)(name.Length + 2)).CopyTo(data, 12);         // print name offset
        BitConverter.GetBytes((ushort)0).CopyTo(data, 14);                         // print name length
        name.CopyTo(data, 16);

        Directory.CreateDirectory(link);
        try
        {
            using var handle = CreateFile(link, GenericWrite, 0, IntPtr.Zero, OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
            if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());

            if (!DeviceIoControl(handle, FsctlSetReparsePoint, data, data.Length, IntPtr.Zero, 0, out _, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        catch
        {
            try { Directory.Delete(link); } catch (IOException) { }
            throw;
        }
    }
}
