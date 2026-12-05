using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;

namespace WebForge.App.Services;

public static class UpdateInstaller
{
    public const string ApplyArgument = "--webforge-apply-update";
    public const string StartupArgument = "--webforge-update-startup";
    private const string WorkerFile = "ApplyUpdate.exe";
    private const string PackageFile = "download.exe";
    private const string PlanFile = "update.json";
    private const string ReadyFile = "ready";
    private const string FailedFile = "startup-failed.txt";
    private const string WorkerReadyFile = "worker-ready";
    private const string ApplyFile = "apply-approved";
    private static string SessionsRoot => Path.Combine(AppSettingsStore.DataDir, "updates");

    public static async Task<string> PrepareAsync(GitHubUpdateService service, UpdateRelease release, CancellationToken cancellationToken)
    {
        var target = Environment.ProcessPath ?? throw new InvalidOperationException("无法确定当前 WebForge 的安装路径。");
        var directory = Path.GetDirectoryName(target)!;
        var package = release.Package ?? throw new InvalidOperationException("这个版本需要从 GitHub 手动下载安装。");
        VerifyExecutable(target, AppVersion.Text);
        EnsureSingleInstance(target);

        var id = Guid.NewGuid().ToString("N");
        CheckFolderAccess(directory, id);
        var session = Path.Combine(SessionsRoot, id);
        Directory.CreateDirectory(session);
        try
        {
            var packagePath = Path.Combine(session, PackageFile);
            await service.DownloadAsync(package, packagePath, cancellationToken);
            VerifyExecutable(packagePath, release.Version.ToString(3));
            using var current = Process.GetCurrentProcess();
            var plan = new InstallPlan(target, AppVersion.Text, release.Version.ToString(3),
                current.Id, current.StartTime.ToUniversalTime().Ticks, package.Sha256);
            await File.WriteAllTextAsync(Path.Combine(session, PlanFile), JsonSerializer.Serialize(plan), cancellationToken);

            var helper = Path.Combine(session, WorkerFile);
            File.Copy(target, helper, overwrite: false);
            cancellationToken.ThrowIfCancellationRequested();
            return id;
        }
        catch
        {
            RemoveSessionFiles(session, includeWorker: true);
            throw;
        }
    }

    public static async Task StartPreparedAsync(string id, CancellationToken cancellationToken)
    {
        var session = GetSession(id);
        var plan = ReadPlan(session);
        using var current = Process.GetCurrentProcess();
        if (plan.ProcessId != current.Id || plan.ProcessStartUtcTicks != current.StartTime.ToUniversalTime().Ticks ||
            !SamePath(Environment.ProcessPath, plan.TargetPath))
            throw new InvalidOperationException("此次下载不属于当前 WebForge 进程，请重新检查更新。");
        EnsureSingleInstance(plan.TargetPath);
        var acknowledgement = Path.Combine(session, WorkerReadyFile);
        var approval = Path.Combine(session, ApplyFile);
        try
        {
            using var worker = Launch(Path.Combine(session, WorkerFile), ApplyArgument, id);
            var timer = Stopwatch.StartNew();
            while (!File.Exists(acknowledgement) && !worker.HasExited && timer.Elapsed < TimeSpan.FromSeconds(40))
                await Task.Delay(150, cancellationToken);
            if (worker.HasExited || !File.Exists(acknowledgement))
                throw new IOException("更新进程未能就绪。WebForge 仍可使用，请重新检查或下载安装包。");
            cancellationToken.ThrowIfCancellationRequested();
            File.WriteAllText(approval, "");
        }
        catch
        {
            RemoveSessionFiles(session, includeWorker: true);
            throw;
        }
    }

    public static void DiscardPrepared(string id) => RemoveSessionFiles(GetSession(id), includeWorker: true);

    public static async Task RunWorkerAsync(string id)
    {
        var session = GetSession(id);
        if (!SamePath(Environment.ProcessPath, Path.Combine(session, WorkerFile)))
            throw new InvalidOperationException("更新程序必须从本次下载的工作目录启动。");

        var plan = ReadPlan(session);
        if (plan.OriginalVersion != AppVersion.Text || !Version.TryParse(plan.NewVersion, out var next) ||
            next <= AppVersion.Current || !GitHubUpdateService.IsSha256(plan.Sha256))
            throw new InvalidDataException("更新任务的版本或校验信息无效。");

        var parentExited = false;
        var preserveBackup = false;
        var candidate = plan.TargetPath + $".{id}.pending";
        var backup = plan.TargetPath + $".{id}.bak";
        try
        {
            VerifyExecutable(plan.TargetPath, plan.OriginalVersion);
            var approval = Path.Combine(session, ApplyFile);
            File.WriteAllText(Path.Combine(session, WorkerReadyFile), "");
            var authorization = Stopwatch.StartNew();
            while (!File.Exists(approval))
            {
                if (!File.Exists(Path.Combine(session, PlanFile)) || authorization.Elapsed >= TimeSpan.FromSeconds(50))
                    return;
                await Task.Delay(150);
            }
            await WaitForParentAsync(plan);
            parentExited = true;
            VerifyExecutable(plan.TargetPath, plan.OriginalVersion);
            var downloaded = Path.Combine(session, PackageFile);
            VerifyExecutable(downloaded, plan.NewVersion);
            await ReplaceAsync(plan.TargetPath, downloaded, candidate, backup, plan.Sha256);

            using var restarted = Launch(plan.TargetPath, StartupArgument, id);
            preserveBackup = true;
            var ready = await WaitForStartupAsync(restarted, Path.Combine(session, ReadyFile));
            if (!ready)
            {
                if (restarted.HasExited)
                {
                    preserveBackup = false;
                    var failure = Path.Combine(session, FailedFile);
                    throw new InvalidOperationException(File.Exists(failure)
                        ? $"新版启动失败。{File.ReadAllText(failure)}"
                        : "新版进程在界面就绪前退出。");
                }
                throw new InvalidOperationException($"新版进程仍在启动，旧版备份保留在 {backup}");
            }

            TryUpdateInstalledVersion(plan.TargetPath, plan.NewVersion);
            GitHubUpdateService.TryDelete(backup);
            preserveBackup = false;
        }
        catch (Exception error) when (parentExited && !preserveBackup)
        {
            try
            {
                if (File.Exists(backup))
                {
                    VerifyExecutable(backup, plan.OriginalVersion);
                    RestoreBackup(plan.TargetPath, backup);
                }
                VerifyExecutable(plan.TargetPath, plan.OriginalVersion);
                using var restarted = Launch(plan.TargetPath);
            }
            catch (Exception recoveryError)
            {
                throw new InvalidOperationException(
                    $"升级失败，无法自动重新打开 WebForge。请打开原安装目录，或从 GitHub 重新下载安装。\n{error.Message}\n{recoveryError.Message}\n{backup}",
                    recoveryError);
            }
            throw new InvalidOperationException($"升级未完成，已重新打开原版本。\n{error.Message}", error);
        }
        finally
        {
            if (!preserveBackup) RemoveSessionFiles(session, includeWorker: false);
        }
    }

    public static bool ConfirmStartup(string id, string? error = null)
    {
        try
        {
            var session = GetSession(id);
            var plan = ReadPlan(session);
            if (plan.NewVersion != AppVersion.Text || !SamePath(Environment.ProcessPath, plan.TargetPath))
                return false;
            File.WriteAllText(Path.Combine(session, error == null ? ReadyFile : FailedFile), error ?? "");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or JsonException) { }
        return false;
    }

    public static void CleanOldSessions()
    {
        try
        {
            if (!Directory.Exists(SessionsRoot)) return;
            foreach (var session in Directory.EnumerateDirectories(SessionsRoot))
            {
                var info = new DirectoryInfo(session);
                if (Guid.TryParseExact(info.Name, "N", out _) && !info.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
                    info.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1))
                    RemoveSessionFiles(session, includeWorker: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public static async Task ReplaceAsync(string target, string download, string candidate, string backup, string sha256)
    {
        var copied = false;
        try
        {
            await using (var input = File.OpenRead(download))
            await using (var output = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                copied = true;
                await input.CopyToAsync(output);
            }
            await using (var file = File.OpenRead(candidate))
            {
                var digest = await SHA256.HashDataAsync(file);
                if (!string.Equals(Convert.ToHexString(digest), sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("准备替换的程序 SHA-256 校验失败。");
            }
            File.Replace(candidate, target, backup, ignoreMetadataErrors: true);
        }
        finally
        {
            if (copied) GitHubUpdateService.TryDelete(candidate);
        }
    }

    public static void RestoreBackup(string target, string backup)
    {
        // ReplaceFileW may report an error after moving the original to its backup.
        if (File.Exists(target))
            File.Replace(backup, target, null, ignoreMetadataErrors: true);
        else
            File.Move(backup, target);
    }

    private static string GetSession(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw new ArgumentException("更新任务编号无效。", nameof(id));
        var session = Path.Combine(SessionsRoot, id);
        if (File.GetAttributes(session).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("更新工作目录无效。");
        return session;
    }

    private static InstallPlan ReadPlan(string session) =>
        JsonSerializer.Deserialize<InstallPlan>(File.ReadAllText(Path.Combine(session, PlanFile)))
        ?? throw new InvalidDataException("找不到更新任务。");

    private static async Task WaitForParentAsync(InstallPlan plan)
    {
        try
        {
            using var parent = Process.GetProcessById(plan.ProcessId);
            if (parent.StartTime.ToUniversalTime().Ticks != plan.ProcessStartUtcTicks) return;
            if (!SamePath(parent.MainModule?.FileName, plan.TargetPath))
                throw new InvalidOperationException("原 WebForge 进程与更新目标不匹配。");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            try { await parent.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { throw new IOException("原 WebForge 进程未退出，请关闭该窗口后重试。"); }
        }
        catch (ArgumentException) { } // The original process already exited.
        catch (InvalidOperationException) when (!IsRunning(plan.ProcessId)) { }
    }

    private static bool IsRunning(int pid)
    {
        try { using var process = Process.GetProcessById(pid); return !process.HasExited; }
        catch (ArgumentException) { return false; }
    }

    private static async Task<bool> WaitForStartupAsync(Process process, string readyFile)
    {
        var timer = Stopwatch.StartNew();
        while (!File.Exists(readyFile) && !process.HasExited && timer.Elapsed < TimeSpan.FromSeconds(90))
            await Task.Delay(200);
        if (!File.Exists(readyFile) || process.HasExited) return false;
        await Task.Delay(500);
        return !process.HasExited;
    }

    private static Process Launch(string path, params string[] arguments)
    {
        var start = new ProcessStartInfo(path) { WorkingDirectory = Path.GetDirectoryName(path)!, UseShellExecute = false };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return Process.Start(start) ?? throw new IOException("无法启动 WebForge 更新进程。");
    }

    private static void VerifyExecutable(string path, string version)
    {
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("找不到可安全替换的 WebForge 程序文件。");
        var info = FileVersionInfo.GetVersionInfo(path);
        if (info.ProductName != "WebForge" || info.ProductVersion?.Split('+')[0] != version)
            throw new InvalidDataException("更新包或当前程序的产品名称、版本号与发布信息不符。");
    }

    private static void EnsureSingleInstance(string target)
    {
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(target)))
        {
            using (process)
            {
                if (process.Id == Environment.ProcessId) continue;
                string? runningPath;
                try { runningPath = process.MainModule?.FileName; }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { continue; }
                if (SamePath(runningPath, target)) throw new IOException("请关闭其他 WebForge 窗口，再升级此版本。");
            }
        }
    }

    private static void CheckFolderAccess(string directory, string id)
    {
        try
        {
            using var probe = new FileStream(Path.Combine(directory, $".webforge-update-{id}.tmp"),
                FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new IOException("当前安装目录不可写，请从 GitHub 下载新版后手动安装。", ex);
        }
    }

    private static void TryUpdateInstalledVersion(string target, string version)
    {
        try
        {
            using var entry = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Uninstall\WebForge", writable: true);
            if (entry?.GetValue("InstallLocation") is string location &&
                SamePath(target, Path.Combine(location, "WebForge.exe")))
                entry.SetValue("DisplayVersion", version);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException or ArgumentException) { }
    }

    private static bool SamePath(string? first, string second) =>
        first != null && string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase);

    private static void RemoveSessionFiles(string session, bool includeWorker)
    {
        foreach (var file in new[] { PackageFile, ReadyFile, FailedFile, PlanFile, WorkerReadyFile, ApplyFile })
            GitHubUpdateService.TryDelete(Path.Combine(session, file));
        if (includeWorker) GitHubUpdateService.TryDelete(Path.Combine(session, WorkerFile));
        try { Directory.Delete(session); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private sealed record InstallPlan(string TargetPath, string OriginalVersion, string NewVersion,
        int ProcessId, long ProcessStartUtcTicks, string Sha256);
}
