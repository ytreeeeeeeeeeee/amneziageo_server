using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AmneziaGeo.Server.Api.Updates;

internal static class UpdateOperation
{
    private const int ExclusiveNonblocking = 2 | 4;
    private const int WouldBlock = 11;

    public static bool IsBusy(string data)
    {
        if (!OperatingSystem.IsLinux() || !File.Exists(LockPath(data)))
        {
            return false;
        }

        try
        {
            using var held = Enter(data);
            return false;
        }
        catch (UpdateBusyException)
        {
            return true;
        }
    }

    public static IDisposable? Enter(string data)
    {
        if (!OperatingSystem.IsLinux())
        {
            return null;
        }

        var path = LockPath(data);
        if (new FileInfo(path).LinkTarget is not null)
        {
            throw new IOException("the update lock is a symbolic link");
        }

        var file = Open(path);
        if (Flock(file, ExclusiveNonblocking) == 0)
        {
            return file;
        }

        var error = Marshal.GetLastPInvokeError();
        file.Dispose();
        throw error == WouldBlock
            ? new UpdateBusyException()
            : new IOException($"the update lock could not be taken (errno {error})");
    }

    private static SafeFileHandle Open(string path)
    {
        try
        {
            return File.OpenHandle(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
        }
        catch (IOException ex) when (ex.HResult == WouldBlock)
        {
            throw new UpdateBusyException(ex);
        }
    }

    private static string LockPath(string data) => Path.Combine(data, ".update-operation.lock");

    [DllImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static extern int Flock(SafeFileHandle fd, int operation);
}

internal sealed class UpdateBusyException(Exception? inner = null) : IOException("the panel is busy with an update or rollback", inner);
