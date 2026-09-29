using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace WebForge.App.ViewModels;

public class TerminalSegment
{
    public string Text { get; set; } = "";
    public SolidColorBrush? Foreground { get; set; }
    public bool IsBold { get; set; }
}

/// <summary>
/// 终端 ViewModel — Process 重定向方案 + 交互命令弹外部窗口。
/// </summary>
public class TerminalViewModel : ViewModelBase
{
    private Process? _process;
    private readonly Dispatcher _dispatcher = Application.Current.Dispatcher;
    private readonly List<string> _history = [];
    private int _historyIndex = -1;
    private bool _isPowerShell;
    private readonly System.Text.StringBuilder _ansiBuffer = new();

    private bool _isVisible;
    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            if (SetProperty(ref _isVisible, value) && value)
                EnsureStarted();
        }
    }

    private string _shellLabel = "cmd";
    public string ShellLabel
    {
        get => _shellLabel;
        private set => SetProperty(ref _shellLabel, value);
    }

    private string? _workingDirectory;
    public string? WorkingDirectory
    {
        get => _workingDirectory;
        set
        {
            if (SetProperty(ref _workingDirectory, value) && _process != null && !_process.HasExited)
                // cmd 用 cd /d，PowerShell 不认 /d，必须分开给
                RunCommand(_isPowerShell
                    ? $"Set-Location -LiteralPath '{value}'"
                    : $"cd /d \"{value}\"");
        }
    }

    private ObservableCollection<TerminalSegment> _segments = [];
    public ObservableCollection<TerminalSegment> Segments
    {
        get => _segments;
        set => SetProperty(ref _segments, value);
    }

    public event Action? OutputChanged;

    public void NotifyOutputChanged() => OutputChanged?.Invoke();

    public TerminalViewModel() => ShellLabel = "cmd";

    public void Start(string? workingDir = null)
    {
        Kill();
        _workingDirectory = workingDir;
        _segments.Clear();

        try
        {
            var dir = workingDir ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var shell = _isPowerShell ? "powershell.exe" : "cmd.exe";
            var oemEnc = System.Text.Encoding.GetEncoding(
                System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage);

            var si = new ProcessStartInfo
            {
                FileName = shell,
                WorkingDirectory = dir,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = oemEnc,
                StandardErrorEncoding = oemEnc,
            };

            _process = new Process { StartInfo = si, EnableRaisingEvents = true };
            var proc = _process;
            _process.OutputDataReceived += OnLine;
            _process.ErrorDataReceived += OnLine;
            _process.Exited += (_, _) =>
                _dispatcher.Invoke(() =>
                    AppendLine($"[进程已退出，代码: {proc.ExitCode}]",
                        new SolidColorBrush(Color.FromRgb(0xf7, 0x76, 0x8e))));

            _process.Start();
            if (!_isPowerShell) _process.StandardInput.WriteLine("@echo off");
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();
        }
        catch (Exception ex)
        {
            AppendLine($"终端启动失败: {ex.Message}", ErrorBrush);
        }
    }

    public void ToggleShell()
    {
        _isPowerShell = !_isPowerShell;
        ShellLabel = _isPowerShell ? "pwsh" : "cmd";
        _history.Clear();
        _historyIndex = -1;
        Start(_workingDirectory);
    }

    public void RunCommand(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return;
        _history.Add(command);
        _historyIndex = _history.Count;

        if (_process == null || _process.HasExited)
        {
            AppendLine("终端未启动", ErrorBrush);
            return;
        }

        try { _process.StandardInput.WriteLine(command); _process.StandardInput.Flush(); }
        catch (Exception ex) { AppendLine($"发送失败: {ex.Message}", ErrorBrush); }
    }

    public string? NavigateHistory(int direction)
    {
        if (_history.Count == 0) return null;
        _historyIndex = Math.Clamp(_historyIndex + direction, 0, _history.Count);
        return _historyIndex < _history.Count ? _history[_historyIndex] : "";
    }

    public void ResetHistoryIndex() => _historyIndex = _history.Count;

    public void Clear()
    {
        _dispatcher.Invoke(() =>
        {
            Segments.Clear();
            // 也要通知视图：视图是靠"数量变少"来判定需要清空 RichTextBox 的，
            // 不发事件的话面板会一直显示旧内容直到下一条输出
            OutputChanged?.Invoke();
        });
        try { _process?.StandardInput.WriteLine(_isPowerShell ? "Clear-Host" : "cls"); }
        catch { }
    }

    public void Kill()
    {
        var p = _process;
        _process = null;
        if (p == null) return;

        try
        {
            p.OutputDataReceived -= OnLine;
            p.ErrorDataReceived -= OnLine;

            if (!p.HasExited)
            {
                // 先取消异步读，防止死锁
                p.CancelOutputRead();
                p.CancelErrorRead();
                p.Kill();
            }
        }
        catch { }

        try { p.Dispose(); } catch { }
    }

    /// <summary>
    /// 检测是否为交互式命令，如果是则弹外部终端窗口。
    /// </summary>
    public bool IsInteractive(string command)
    {
        var interactive = new[] { "pi", "claude", "python", "node", "npx", "npm init", "ssh", "vim", "nano" };
        var lower = command.Trim().ToLowerInvariant();
        return interactive.Any(i => lower == i || lower.StartsWith(i + " "));
    }

    /// <summary>
    /// 在外部 cmd 窗口中运行交互命令。
    /// </summary>
    public void RunExternal(string command)
    {
        var dir = _workingDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                // 目录必须加引号：C:\Users\John Smith\Vault 这种带空格的路径
                // 不加引号会在这里断掉，后面的命令根本执行不到
                Arguments = $"/k \"cd /d \"\"{dir}\"\" && {command}\"",
                WorkingDirectory = dir,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            AppendLine($"启动失败: {ex.Message}", ErrorBrush);
        }
    }

    private void OnLine(object sender, DataReceivedEventArgs e)
    {
        if (e.Data == null) return;
        _dispatcher.Invoke(() =>
        {
            AppendLine(e.Data + "\n");
        });
    }

    private void AppendLine(string text, SolidColorBrush? fg = null)
    {
        Segments.Add(new TerminalSegment { Text = text, Foreground = fg });
        while (Segments.Count > 5000) Segments.RemoveAt(0);
        OutputChanged?.Invoke();
    }

    private void EnsureStarted()
    {
        if (_process == null || _process.HasExited) Start(_workingDirectory);
    }

    private static readonly SolidColorBrush ErrorBrush = new(Color.FromRgb(0xf7, 0x76, 0x8e));
}
