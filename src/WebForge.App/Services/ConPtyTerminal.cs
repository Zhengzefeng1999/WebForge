using System.Runtime.InteropServices;
using System.IO;
using Microsoft.Win32.SafeHandles;

namespace WebForge.App.Services;

/// <summary>
/// Windows ConPTY 伪终端 — 字符级双向通信，支持交互式 CLI。
/// </summary>
public sealed class ConPtyTerminal : IDisposable
{
    private IntPtr _hpc;
    private IntPtr _inputWrite;
    private IntPtr _outputRead;
    private IntPtr _processHandle;
    private FileStream? _inputStream;
    private StreamReader? _outputReader;
    private bool _disposed;

    public event Action<string>? OutputReceived;
    public event Action<int>? ProcessExited;
    public bool IsRunning { get; private set; }

    public void Start(string command, string workingDirectory, int cols = 120, int rows = 40)
    {
        var sa = new Native.SECURITY_ATTRIBUTES
        {
            nLength = Marshal.SizeOf<Native.SECURITY_ATTRIBUTES>(),
            bInheritHandle = true
        };

        if (!Native.CreatePipe(out var inputRead, out _inputWrite, ref sa, 0))
            throw new InvalidOperationException("CreatePipe input failed: " + Marshal.GetLastWin32Error());
        if (!Native.CreatePipe(out _outputRead, out var outputWrite, ref sa, 0))
            throw new InvalidOperationException("CreatePipe output failed: " + Marshal.GetLastWin32Error());

        var coord = new Native.Coord { X = (short)cols, Y = (short)rows };
        int hr = Native.CreatePseudoConsole(coord, inputRead, outputWrite, 0, out _hpc);
        if (hr != 0)
        {
            CleanupHandles(inputRead, outputWrite);
            throw new InvalidOperationException($"CreatePseudoConsole failed: 0x{hr:X8}");
        }

        // PTY 已持有 inputRead/outputWrite，关闭本地引用
        Native.CloseHandle(inputRead);
        Native.CloseHandle(outputWrite);

        // 创建进程
        var siEx = new Native.STARTUPINFOEX();
        siEx.startupInfo.cb = (uint)Marshal.SizeOf<Native.STARTUPINFOEX>();

        var attrSize = IntPtr.Zero;
        Native.InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref attrSize);

        siEx.lpAttributeList = Marshal.AllocHGlobal(attrSize);
        try
        {
            if (!Native.InitializeProcThreadAttributeList(siEx.lpAttributeList, 1, 0, ref attrSize))
                throw new InvalidOperationException("InitAttrList failed: " + Marshal.GetLastWin32Error());

            var ptyPtr = Marshal.AllocHGlobal(IntPtr.Size);
            Marshal.WriteIntPtr(ptyPtr, _hpc);

            try
            {
                const uint PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE = 0x00020016;
                if (!Native.UpdateProcThreadAttribute(
                        siEx.lpAttributeList, 0,
                        (IntPtr)PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE,
                        ptyPtr, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                    throw new InvalidOperationException("UpdateAttr failed: " + Marshal.GetLastWin32Error());

                var pi = new Native.PROCESS_INFORMATION();
                const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000;

                if (!Native.CreateProcess(
                        null, command, IntPtr.Zero, IntPtr.Zero,
                        false, EXTENDED_STARTUPINFO_PRESENT,
                        IntPtr.Zero, workingDirectory,
                        ref siEx, out pi))
                    throw new InvalidOperationException("CreateProcess failed: " + Marshal.GetLastWin32Error());

                _processHandle = pi.hProcess;
                Native.CloseHandle(pi.hThread);
            }
            finally
            {
                Marshal.FreeHGlobal(ptyPtr);
            }
        }
        finally
        {
            Native.DeleteProcThreadAttributeList(siEx.lpAttributeList);
            Marshal.FreeHGlobal(siEx.lpAttributeList);
        }

        _inputStream = new FileStream(
            new Microsoft.Win32.SafeHandles.SafeFileHandle(_inputWrite, ownsHandle: false),
            FileAccess.Write, 4096);
        _outputReader = new StreamReader(
            new FileStream(
                new Microsoft.Win32.SafeHandles.SafeFileHandle(_outputRead, ownsHandle: false),
                FileAccess.Read, 4096));

        IsRunning = true;
        _ = Task.Run(ReadLoop);
        _ = Task.Run(WaitForExit);
    }

    public void Write(string text)
    {
        if (_inputStream != null && IsRunning)
        {
            try
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(text);
                _inputStream.Write(bytes, 0, bytes.Length);
                _inputStream.Flush();
            }
            catch { }
        }
    }

    public void Resize(int cols, int rows)
    {
        if (_hpc != IntPtr.Zero && IsRunning)
            Native.ResizePseudoConsole(_hpc, new Native.Coord { X = (short)cols, Y = (short)rows });
    }

    private async Task ReadLoop()
    {
        try
        {
            var buffer = new char[4096];
            while (IsRunning && _outputReader != null)
            {
                var count = await _outputReader.ReadAsync(buffer, 0, buffer.Length);
                if (count <= 0) break;
                OutputReceived?.Invoke(new string(buffer, 0, count));
            }
        }
        catch { }
    }

    private async Task WaitForExit()
    {
        if (_processHandle != IntPtr.Zero)
        {
            await Task.Run(() => Native.WaitForSingleObject(_processHandle, 0xFFFFFFFF));
            Native.GetExitCodeProcess(_processHandle, out var code);
            IsRunning = false;
            ProcessExited?.Invoke((int)code);
        }
    }

    private void CleanupHandles(IntPtr h1, IntPtr h2)
    {
        Native.CloseHandle(h1);
        Native.CloseHandle(h2);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        IsRunning = false;

        try { _inputStream?.Dispose(); } catch { }
        try { _outputReader?.Dispose(); } catch { }
        if (_inputWrite != IntPtr.Zero) { Native.CloseHandle(_inputWrite); _inputWrite = IntPtr.Zero; }
        if (_outputRead != IntPtr.Zero) { Native.CloseHandle(_outputRead); _outputRead = IntPtr.Zero; }
        if (_processHandle != IntPtr.Zero) { Native.CloseHandle(_processHandle); _processHandle = IntPtr.Zero; }
        if (_hpc != IntPtr.Zero) { Native.ClosePseudoConsole(_hpc); _hpc = IntPtr.Zero; }
    }
}

internal static class Native
{
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool CreatePipe(out IntPtr hRead, out IntPtr hWrite, ref SECURITY_ATTRIBUTES lpSec, int nSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool CreatePipe(out IntPtr hRead, out IntPtr hWrite, IntPtr lpSec, int nSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern int CreatePseudoConsole(Coord size, IntPtr hInput, IntPtr hOutput, uint flags, out IntPtr phPC);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern int ResizePseudoConsole(IntPtr hPC, Coord size);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern void ClosePseudoConsole(IntPtr hPC);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool CreateProcess(
        string? lpApp, string lpCmd, IntPtr lpProcAttr, IntPtr lpThreadAttr,
        bool bInherit, uint dwFlags, IntPtr lpEnv, string? lpDir,
        ref STARTUPINFOEX lpSI, out PROCESS_INFORMATION lpPI);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool InitializeProcThreadAttributeList(
        IntPtr lpList, int dwCount, int dwFlags, ref IntPtr lpSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool UpdateProcThreadAttribute(
        IntPtr lpList, uint dwFlags, IntPtr Attribute,
        IntPtr lpValue, IntPtr cbSize, IntPtr lpPrev, IntPtr lpRetSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern void DeleteProcThreadAttributeList(IntPtr lpList);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern uint WaitForSingleObject(IntPtr hHandle, uint ms);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpCode);

    [StructLayout(LayoutKind.Sequential)]
    public struct Coord { public short X; public short Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct STARTUPINFO
    {
        public uint cb;
        public IntPtr lpReserved;
        public IntPtr lpDesktop;
        public IntPtr lpTitle;
        public uint dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute;
        public uint dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct STARTUPINFOEX
    {
        public STARTUPINFO startupInfo;
        public IntPtr lpAttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        public bool bInheritHandle;
    }
}
