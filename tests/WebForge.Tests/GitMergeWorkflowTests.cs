using System.IO;
using LibGit2Sharp;
using WebForge.Core.Services;
using Xunit;

namespace WebForge.Tests;

public sealed class GitMergeWorkflowTests : IDisposable
{
    private const string ConflictFile = "conflict.html";
    private const string TrackedFile = "tracked.html";
    private const string DraftFile = "untracked.html";
    private const string IncomingFile = "incoming.html";
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"WebForge-git-tests-{Guid.NewGuid():N}");
    private readonly Signature _author = new("WebForge Test", "test@example.invalid", DateTimeOffset.UtcNow);
    private readonly Repository _repository;

    public GitMergeWorkflowTests()
    {
        Directory.CreateDirectory(_root);
        Repository.Init(_root);
        _repository = new Repository(_root);
        Write(TrackedFile, "base tracked");
        Commit(ConflictFile, "base conflict");
    }

    [Fact]
    public void AbortMerge_PreservesUnrelatedTrackedAndUntrackedWork()
    {
        StartConflictingMerge();
        using var service = new GitSyncService(_root);

        var result = service.AbortMerge();

        Assert.True(result.Success, result.Message);
        Assert.Equal(CurrentOperation.None, _repository.Info.CurrentOperation);
        Assert.Equal("ours", Read(ConflictFile));
        Assert.Equal("existing tracked edit", Read(TrackedFile));
        Assert.Equal("existing untracked draft", Read(DraftFile));
        Assert.False(File.Exists(Path.Combine(_root, IncomingFile)));
    }

    [Fact]
    public void AbortMerge_RejectsRepositoryWithoutMergeInProgress()
    {
        Write(TrackedFile, "existing tracked edit");
        Write(DraftFile, "existing untracked draft");
        using var service = new GitSyncService(_root);

        var result = service.AbortMerge();

        Assert.False(result.Success);
        Assert.Equal("existing tracked edit", Read(TrackedFile));
        Assert.Equal("existing untracked draft", Read(DraftFile));
    }

    [Fact]
    public async Task AutomaticAndManualCommit_LeaveUnresolvedMergeUntouched()
    {
        StartConflictingMerge();
        using var service = new GitSyncService(_root);
        var originalHead = _repository.Head.Tip.Sha;
        var automaticCommit = new TaskCompletionSource<SyncResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.AutoCommitCompleted += result => automaticCommit.TrySetResult(result);

        service.StartAutoCommit(2);
        service.MarkDirty();
        await Task.WhenAny(automaticCommit.Task, Task.Delay(TimeSpan.FromSeconds(3)));
        service.StopAutoCommit();

        Assert.False(automaticCommit.Task.IsCompleted);
        Assert.False(service.Commit("unresolved").Success);
        Assert.Equal(originalHead, _repository.Head.Tip.Sha);
        Assert.Equal(CurrentOperation.Merge, _repository.Info.CurrentOperation);
        Assert.Contains("<<<<<<<", Read(ConflictFile));
        Assert.True(service.HasConflicts());
    }

    [Fact]
    public void ResolveConflict_StagesOnlyTheConfirmedFileAndAllowsMergeCommit()
    {
        StartConflictingMerge();
        using var service = new GitSyncService(_root);

        Assert.False(service.ResolveMergeConflict(TrackedFile).Success);
        Assert.False(service.ResolveMergeConflict(ConflictFile).Success);
        Write(ConflictFile, "\nresolved content");
        var resolved = service.ResolveMergeConflict(ConflictFile);
        Assert.True(resolved.Success, resolved.Message);
        var overview = service.GetOverview();
        Assert.True(overview.MergeInProgress);
        Assert.False(overview.HasConflicts);
        Assert.True(overview.Changes.Single(change => change.FilePath == ConflictFile).IsStaged);
        Write(ConflictFile, "subsequent unstaged edit");
        var stagedDiff = service.GetWorkingFileDiff(ConflictFile);
        Assert.Contains("+resolved content", stagedDiff);
        Assert.DoesNotContain("subsequent unstaged edit", stagedDiff);

        var committed = service.Commit("Complete merge");

        Assert.True(committed.Success, committed.Message);
        var mergeCommit = _repository.Head.Tip;
        Assert.Equal(2, mergeCommit.Parents.Count());
        Assert.Equal("resolved content", ((Blob)mergeCommit[ConflictFile].Target).GetContentText().Trim());
        Assert.Equal("base tracked", ((Blob)mergeCommit[TrackedFile].Target).GetContentText().Trim());
        Assert.Null(mergeCommit[DraftFile]);
        Assert.Equal("existing tracked edit", Read(TrackedFile));
        Assert.Equal("existing untracked draft", Read(DraftFile));
        Assert.Equal("subsequent unstaged edit", Read(ConflictFile));
    }

    [Fact]
    public void Commit_DetectsMarkersStagedOutsideWebForgeAfterABlankLine()
    {
        StartConflictingMerge();
        using var service = new GitSyncService(_root);
        Write(ConflictFile, "\n" + Read(ConflictFile));
        Commands.Stage(_repository, ConflictFile);
        Assert.False(service.HasConflicts());
        var originalHead = _repository.Head.Tip.Sha;

        var committed = service.Commit("Unresolved external staging");

        Assert.False(committed.Success);
        Assert.Equal(originalHead, _repository.Head.Tip.Sha);
        Assert.Equal(CurrentOperation.Merge, _repository.Info.CurrentOperation);
    }

    [Fact]
    public void AbortMerge_LeavesChangesWhenItCannotSafelyDistinguishThem()
    {
        StartConflictingMerge();
        using var service = new GitSyncService(_root);
        Commands.Stage(_repository, TrackedFile);

        var result = service.AbortMerge();

        Assert.False(result.Success);
        Assert.Equal(CurrentOperation.Merge, _repository.Info.CurrentOperation);
        Assert.Contains("<<<<<<<", Read(ConflictFile));
        Assert.Equal("existing tracked edit", Read(TrackedFile));
        Assert.Equal("existing untracked draft", Read(DraftFile));
    }

    [Fact]
    public void AbortMerge_LeavesUntrackedDraftInsideAnObstructingDirectory()
    {
        StartConflictingMerge();
        using var service = new GitSyncService(_root);
        var conflictPath = Path.Combine(_root, ConflictFile);
        File.Delete(conflictPath);
        Directory.CreateDirectory(conflictPath);
        var newDraft = Path.Combine(conflictPath, DraftFile);
        File.WriteAllText(newDraft, "nested local draft");

        var result = service.AbortMerge();

        Assert.False(result.Success);
        Assert.Equal("nested local draft", File.ReadAllText(newDraft));
        Assert.Equal(CurrentOperation.Merge, _repository.Info.CurrentOperation);
    }

    private void StartConflictingMerge()
    {
        var main = _repository.Head;
        var other = _repository.CreateBranch("other");
        Commands.Checkout(_repository, other);
        Write(IncomingFile, "added by the incoming branch");
        var incoming = Commit(ConflictFile, "theirs");
        Commands.Checkout(_repository, main);
        Commit(ConflictFile, "ours");
        Write(TrackedFile, "existing tracked edit");
        Write(DraftFile, "existing untracked draft");
        Assert.Equal(MergeStatus.Conflicts, _repository.Merge(incoming, _author).Status);
    }

    private Commit Commit(string path, string content)
    {
        Write(path, content);
        Commands.Stage(_repository, "*");
        return _repository.Commit(content, _author, _author);
    }

    private string Read(string path) => File.ReadAllText(Path.Combine(_root, path)).TrimEnd('\r', '\n');
    private void Write(string path, string content) => File.WriteAllText(Path.Combine(_root, path), content + "\n");

    public void Dispose()
    {
        _repository.Dispose();
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_root, recursive: true);
    }
}
