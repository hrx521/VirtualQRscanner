using System.Diagnostics;

namespace VScan.Injection;

/// <summary>读取前台窗口信息。仅用于记录与排障，不做任何注入决策。</summary>
public static class ForegroundWindow
{
    public static ForegroundWindowInfo? GetCurrent()
    {
        nint handle = NativeMethods.GetForegroundWindow();
        if (handle == nint.Zero)
        {
            return null;
        }

        NativeMethods.GetWindowThreadProcessId(handle, out uint processId);

        string title = ReadTitle(handle);
        string processName = ReadProcessName(processId);
        bool elevated = IsProcessElevated(processId);

        return new ForegroundWindowInfo(handle, (int)processId, processName, title, elevated);
    }

    private static string ReadTitle(nint handle)
    {
        var buffer = new char[512];
        int length = NativeMethods.GetWindowTextW(handle, buffer, buffer.Length);
        return length <= 0 ? string.Empty : new string(buffer, 0, length);
    }

    private static string ReadProcessName(uint processId)
    {
        try
        {
            using var process = Process.GetProcessById((int)processId);
            return process.ProcessName;
        }
        catch
        {
            return "?";
        }
    }

    private static bool IsProcessElevated(uint processId)
    {
        nint process = NativeMethods.OpenProcess(NativeMethods.ProcessQueryLimitedInformation, false, processId);
        if (process == nint.Zero)
        {
            return false;
        }

        try
        {
            if (!NativeMethods.OpenProcessToken(process, NativeMethods.TokenQuery, out nint token))
            {
                return false;
            }

            try
            {
                return NativeMethods.GetTokenInformation(
                           token,
                           NativeMethods.TokenElevation,
                           out uint elevated,
                           sizeof(uint),
                           out _)
                       && elevated != 0;
            }
            finally
            {
                NativeMethods.CloseHandle(token);
            }
        }
        finally
        {
            NativeMethods.CloseHandle(process);
        }
    }
}
