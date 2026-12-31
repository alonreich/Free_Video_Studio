using System.Diagnostics;
using FvsBuild;
using Xunit;

namespace FreeVideoStudio.Core.Tests;

public sealed class ReleaseUndoTests : IDisposable
{
    private const string Tag = "v2026.12.31.1000";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "release-undo-" + Guid.NewGuid().ToString("N"));
    private readonly string _base;

    public ReleaseUndoTests()
    {
        Directory.CreateDirectory(_root);
        Git("init", "-q", "-b", "main");
        Git("config", "user.name", "Dev User");
        Git("config", "user.email", "dev@example.com");
        Git("config", "core.autocrlf", "false");
        Git("config", "core.hooksPath", ".git/hooks");
        Git("config", "commit.gpgsign", "false");
        Write("version.txt", "1");
        Write("source.txt", "old");
        Git("add", "-A");
        Git("commit", "-q", "-m", "start");
        _base = Git("rev-parse", "HEAD");
    }

    private ReleasePlan Plan => new(Tag[1..], Tag, "main", _base, "");

    private void Undo()
    {
        using var log = new BuildLog(Path.Combine(_root, ".git", "undo.log"));
        ReleaseGate.Undo(Plan, log, _root);
    }

    private bool Push()
    {
        using var log = new BuildLog(Path.Combine(_root, ".git", "push.log"));
        return ReleaseGate.PushRelease(Plan, log, _root);
    }

    public void Dispose()
    {
        foreach (string file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void AFailedReleaseKeepsWorkSavedDuringTheBuild()
    {
        Commit();
        Write("source.txt", "written while the build ran");
        Undo();
        Assert.Equal(_base, Git("rev-parse", "HEAD"));
        Assert.Equal("1", Read("version.txt"));
        Assert.Equal("written while the build ran", Read("source.txt"));
        Assert.Equal("", Git("tag", "--list"));
    }

    [Fact]
    public void AFailedReleaseNeverDropsANewerCommit()
    {
        Commit();
        Write("source.txt", "newer");
        Git("commit", "-q", "-am", "newer work");
        string head = Git("rev-parse", "HEAD");
        Undo();
        Assert.Equal(head, Git("rev-parse", "HEAD"));
        Assert.Equal("newer", Read("source.txt"));
    }

    [Fact]
    public void AReleaseThatWasNeverCommittedOnlyTakesBackTheVersion()
    {
        Write("version.txt", "2");
        Git("add", "version.txt");
        Write("source.txt", "written while the build ran");
        Undo();
        Assert.Equal("1", Read("version.txt"));
        Assert.Equal("written while the build ran", Read("source.txt"));
    }

    [Fact]
    public void APushThatArrivedCountsEvenWhenItReportsAnError()
    {
        string remote = Path.Combine(_root, ".git", "remote.git");
        Git("init", "-q", "--bare", remote);
        Git("remote", "add", "origin", remote);
        Commit();
        Git("remote", "set-url", "--push", "origin", Path.Combine(_root, "missing"));
        Assert.False(Push());
        Git("push", "-q", remote, "HEAD:main", "refs/tags/" + Tag);
        Assert.True(Push());
        Git("commit", "-q", "--allow-empty", "-m", "newer");
        Assert.False(Push());
    }

    private void Commit()
    {
        Write("version.txt", "2");
        Git("commit", "-q", "-am", "release: " + Tag);
        Git("tag", "-a", Tag, "-m", Tag);
    }

    private string Git(params string[] args)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = _root, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        using Process process = Process.Start(info)!;
        Task<string> error = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, string.Join(" ", args) + ": " + error.Result);
        return output.Trim();
    }

    private void Write(string name, string text) => File.WriteAllText(Path.Combine(_root, name), text);

    private string Read(string name) => File.ReadAllText(Path.Combine(_root, name)).Trim();
}
