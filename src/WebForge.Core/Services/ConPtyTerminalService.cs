using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace WebForge.Core.Services;

/// <summary>
/// 真实 Windows ConPTY (Pseudo Console) 终端会话。
/// 支持完整 ANSI 色彩、Tab 补全、Ctrl+C、窗口尺寸调整与交互式 CLI（python / node / claude / pi / git 等），
/// 无需任何本地 C++ 原生编译工具链。
/// </summary>
public sealed class ConPtyTerminalSession : IDisposable
{
    private IntPtr _hPC = IntPtr.Zero;
    private SafeFileHandle? _inputWriteSide;
    private SafeFileHandle? _outputReadSide;
    private FileStream? _inputStream;
    private FileStream? _outputStream;
    private IntPtr _processHandle = IntPtr.Zero;
    private IntPtr _threadHandle = IntPtr.Zero;
    private IntPtr _attributeList = IntPtr.Zero;
    private CancellationTokenSource? _cts;
    private bool _disposed;

    public string Shell { get; private set; } = "powershell";
    public string WorkingDirectory { get; private set; } = "";
    public bool IsRunning => !_disposed && _processHandle != IntPtr.Zero;

    public event Action<string>? OutputReceived;
    public event Action<int>? Exited;

    public void Start(string shell, string? workingDir, short cols = 100, short rows = 24)
    {
        Shell = shell is "cmd" or "powershell" or "pwsh" ? shell : "powershell";
        WorkingDirectory = !string.IsNullOrWhiteSpace(workingDir) && Directory.Exists(workingDir)
            ? workingDir
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        cols = Math.Clamp(cols, (short)20, (short)400);
        rows = Math.Clamp(rows, (short)5, (short)120);

        if (!NativeMethods.CreatePipe(out var inputReadSide, out _inputWriteSide, IntPtr.Zero, 0))
            throw new InvalidOperationException($"CreatePipe(input) 失败: {Marshal.GetLastWin32Error()}");

        if (!NativeMethods.CreatePipe(out _outputReadSide, out var outputWriteSide, IntPtr.Zero, 0))
        {
            inputReadSide.Dispose();
            throw new InvalidOperationException($"CreatePipe(output) 失败: {Marshal.GetLastWin32Error()}");
        }

        try
        {
            var size = new COORD { X = cols, Y = rows };
            var hr = NativeMethods.CreatePseudoConsole(size, inputReadSide, outputWriteSide, 0, out _hPC);
            if (hr != 0)
                throw new InvalidOperationException($"CreatePseudoConsole 失败: HRESULT=0x{hr:X8}");
        }
        finally
        {
            // PseudoConsole 已复制所需句柄，立即关闭子进程端句柄避免 EOF 阻塞
            inputReadSide.Dispose();
            outputWriteSide.Dispose();
        }

        var lpSize = IntPtr.Zero;
        NativeMethods.InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref lpSize);
        _attributeList = Marshal.AllocHGlobal(lpSize);

        if (!NativeMethods.InitializeProcThreadAttributeList(_attributeList, 1, 0, ref lpSize))
            throw new InvalidOperationException($"InitializeProcThreadAttributeList 失败: {Marshal.GetLastWin32Error()}");

        // 关键：PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE 的 lpValue 必须是 HPCON 句柄本身而非指向它的指针
        if (!NativeMethods.UpdateProcThreadAttribute(
            _attributeList,
            0,
            (IntPtr)NativeMethods.PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE,
            _hPC,
            (IntPtr)IntPtr.Size,
            IntPtr.Zero,
            IntPtr.Zero))
        {
            throw new InvalidOperationException($"UpdateProcThreadAttribute 失败: {Marshal.GetLastWin32Error()}");
        }

        var siEx = new STARTUPINFOEX
        {
            StartupInfo = new STARTUPINFO
            {
                cb = Marshal.SizeOf<STARTUPINFOEX>(),
                // 显式指定 STARTF_USESTDHANDLES + 空句柄：防止父进程带重定向管道时
                // Windows 把父进程管道继承给子 shell 而绕过 ConPTY（microsoft/terminal 经典坑）
                dwFlags = NativeMethods.STARTF_USESTDHANDLES,
                hStdInput = IntPtr.Zero,
                hStdOutput = IntPtr.Zero,
                hStdError = IntPtr.Zero,
            },
            lpAttributeList = _attributeList,
        };

        var commandLine = ResolveShellCommand(Shell);
        var ok = NativeMethods.CreateProcessW(
            null,
            commandLine,
            IntPtr.Zero,
            IntPtr.Zero,
            false,
            NativeMethods.EXTENDED_STARTUPINFO_PRESENT,
            IntPtr.Zero,
            WorkingDirectory,
            ref siEx,
            out var pi);

        if (!ok)
            throw new InvalidOperationException($"CreateProcessW({commandLine}) 失败: {Marshal.GetLastWin32Error()}");

        _processHandle = pi.hProcess;
        _threadHandle = pi.hThread;

        _inputStream = new FileStream(_inputWriteSide!, FileAccess.Write, 4096, isAsync: false);
        _outputStream = new FileStream(_outputReadSide!, FileAccess.Read, 4096, isAsync: false);
        _cts = new CancellationTokenSource();

        _ = Task.Run(() => ReadLoop(_cts.Token));
        _ = Task.Run(() => WaitExitLoop());
    }

    public void Write(string data)
    {
        if (_disposed || _inputStream == null || string.IsNullOrEmpty(data)) return;
        try
        {
            var bytes = Encoding.UTF8.GetBytes(data);
            lock (_inputStream)
            {
                _inputStream.Write(bytes, 0, bytes.Length);
                _inputStream.Flush();
            }
        }
        catch { }
    }

    public void Resize(short cols, short rows)
    {
        if (_disposed || _hPC == IntPtr.Zero) return;
        cols = Math.Clamp(cols, (short)20, (short)400);
        rows = Math.Clamp(rows, (short)5, (short)120);
        try
        {
            NativeMethods.ResizePseudoConsole(_hPC, new COORD { X = cols, Y = rows });
        }
        catch { }
    }

    public static void LaunchExternal(string shell, string? workingDir)
    {
        var dir = !string.IsNullOrWhiteSpace(workingDir) && Directory.Exists(workingDir)
            ? workingDir
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var fileName = shell == "cmd" ? "cmd.exe" : "powershell.exe";
        var args = shell == "cmd"
            ? $"/k cd /d \"{dir}\""
            : $"-NoLogo -NoExit -Command \"Set-Location -LiteralPath '{dir.Replace("'", "''")}'\"";

        Process.Start(new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = args,
            WorkingDirectory = dir,
            UseShellExecute = true,
        });
    }

    private static string ResolveShellCommand(string shell)
    {
        if (shell == "cmd") return "cmd.exe /k chcp 65001 >nul";
        if (shell == "pwsh")
        {
            var pwsh = FindExecutable("pwsh.exe");
            if (pwsh != null) return $"\"{pwsh}\" -NoLogo";
        }
        // Windows PowerShell 5.1 默认开启 UTF-8 输出，避免中文乱码
        return "powershell.exe -NoLogo -NoExit -Command \"[Console]::InputEncoding=[Console]::OutputEncoding=[System.Text.UTF8Encoding]::new($false)\"";
    }

    private static string? FindExecutable(string exe)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            var candidate = Path.Combine(dir.Trim(), exe);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private void ReadLoop(CancellationToken ct)
    {
        var buf = new byte[4096];
        var decoder = Encoding.UTF8.GetDecoder();
        var chars = new char[4096];
        try
        {
            while (!ct.IsCancellationRequested && _outputStream != null)
            {
                var n = _outputStream.Read(buf, 0, buf.Length);
                if (n <= 0) break;
                var charCount = decoder.GetChars(buf, 0, n, chars, 0, flush: false);
                if (charCount > 0)
                    OutputReceived?.Invoke(new string(chars, 0, charCount));
            }
        }
        catch { }
    }

    private void WaitExitLoop()
    {
        try
        {
            if (_processHandle == IntPtr.Zero) return;
            NativeMethods.WaitForSingleObject(_processHandle, NativeMethods.INFINITE);
            NativeMethods.GetExitCodeProcess(_processHandle, out var code);
            if (!_disposed)
                Exited?.Invoke((int)code);
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { _cts?.Cancel(); } catch { }

        if (_hPC != IntPtr.Zero)
        {
            try { NativeMethods.ClosePseudoConsole(_hPC); } catch { }
            _hPC = IntPtr.Zero;
        }

        if (_processHandle != IntPtr.Zero)
        {
            try
            {
                if (NativeMethods.WaitForSingleObject(_processHandle, 300) != 0)
                    NativeMethods.TerminateProcess(_processHandle, 0);
            }
            catch { }
            NativeMethods.CloseHandle(_processHandle);
            _processHandle = IntPtr.Zero;
        }

        if (_threadHandle != IntPtr.Zero)
        {
            NativeMethods.CloseHandle(_threadHandle);
            _threadHandle = IntPtr.Zero;
        }

        if (_attributeList != IntPtr.Zero)
        {
            NativeMethods.DeleteProcThreadAttributeList(_attributeList);
            Marshal.FreeHGlobal(_attributeList);
            _attributeList = IntPtr.Zero;
        }

        try { _inputStream?.Dispose(); } catch { }
        try { _outputStream?.Dispose(); } catch { }
        try { _inputWriteSide?.Dispose(); } catch { }
        try { _outputReadSide?.Dispose(); } catch { }
        _cts?.Dispose();
    }

    // ═══════ Win32 ConPTY P/Invoke ═══════

    [StructLayout(LayoutKind.Sequential)]
    private struct COORD
    {
        public short X;
        public short Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public IntPtr lpReserved;
        public IntPtr lpDesktop;
        public IntPtr lpTitle;
        public int dwX, dwY, dwXSize, dwYSize;
        public int dwXCountChars, dwYCountChars;
        public int dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STARTUPINFOEX
    {
        public STARTUPINFO StartupInfo;
        public IntPtr lpAttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    private static class NativeMethods
    {
        public const int PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE = 0x00020016;
        public const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000;
        public const int STARTF_USESTDHANDLES = 0x00000100;
        public const uint INFINITE = 0xFFFFFFFF;

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CreatePipe(
            out SafeFileHandle hReadPipe,
            out SafeFileHandle hWritePipe,
            IntPtr lpPipeAttributes,
            int nSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern int CreatePseudoConsole(
            COORD size,
            SafeFileHandle hInput,
            SafeFileHandle hOutput,
            uint dwFlags,
            out IntPtr phPC);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern int ResizePseudoConsole(IntPtr hPC, COORD size);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern void ClosePseudoConsole(IntPtr hPC);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool InitializeProcThreadAttributeList(
            IntPtr lpAttributeList,
            int dwAttributeCount,
            int dwFlags,
            ref IntPtr lpSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool UpdateProcThreadAttribute(
            IntPtr lpAttributeList,
            uint dwFlags,
            IntPtr attribute,
            IntPtr lpValue,
            IntPtr cbSize,
            IntPtr lpPreviousValue,
            IntPtr lpReturnSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern void DeleteProcThreadAttributeList(IntPtr lpAttributeList);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool CreateProcessW(
            string? lpApplicationName,
            string lpCommandLine,
            IntPtr lpProcessAttributes,
            IntPtr lpThreadAttributes,
            bool bInheritHandles,
            uint dwCreationFlags,
            IntPtr lpEnvironment,
            string lpCurrentDirectory,
            ref STARTUPINFOEX lpStartupInfo,
            out PROCESS_INFORMATION lpProcessInformation);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr hObject);
    }
}
