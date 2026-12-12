using System.Diagnostics;
using System.IO;
using Milieu.Tests.Support;
using Xunit;

namespace Milieu.Tests;

/// <summary>
/// Runs tools/check-credits.ps1 (the licence guard before publishing bundled backdrops, ADR 0005 amendment 2026-12-12)
/// under Windows PowerShell 5.1 against temporary git repositories, so its fail-closed behaviour is tested rather than
/// its text.
/// </summary>
public sealed class CreditsCheckScriptTests : System.IDisposable
{
    private readonly TempDir dir = new();
    public void Dispose()
    {
        // git writes read-only object files; clear the flag so the temp folder can be removed.
        foreach (var f in Directory.EnumerateFiles(dir.Path, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        dir.Dispose();
    }

    private static string Script => Path.Combine(RepoPaths.Root(), "tools", "check-credits.ps1");
    private string CreditsPath => Path.Combine(dir.Path, "Milieu", "DefaultBackdrops", "CREDITS.md");

    private const string Placeholder =
        "# Bundled backdrop credits\n\n[TODO: owner to confirm the Adobe Stock licences of farm.jpeg (AdobeStock_352487437) and " +
        "sunflowers.jpeg (AdobeStock_215644927) permit redistribution, and whether attribution is required]\n";
    private const string Confirmed =
        "# Bundled backdrop credits\n\nOn 2026-12-13 the owner confirmed the same for the two scenes added in `backdrops-v4`.\n";

    private static (int Code, string Output) Exec(string file, string workDir, params string[] args)
    {
        var psi = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workDir,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        return (p.ExitCode, stdout.Result + stderr.Result);
    }

    // Independent of this machine's git setup: identity, signing and hooks are set per command.
    private void Git(params string[] args)
    {
        var all = new[] { "-c", "user.name=t", "-c", "user.email=t@t", "-c", "commit.gpgsign=false", "-c", "core.hooksPath=",
                          "-c", "init.defaultBranch=main", "-c", "core.autocrlf=false" };
        var (code, output) = Exec("git", dir.Path, [.. all, .. args]);
        Assert.True(code == 0, output);
    }

    private void CommitRepo(string? credits)
    {
        Git("init", "-q");
        if (credits != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CreditsPath)!);
            File.WriteAllText(CreditsPath, credits);
        }
        else File.WriteAllText(Path.Combine(dir.Path, "README.md"), "x");
        Git("add", "-A");
        Git("commit", "-q", "-m", "c");
    }

    private (int Code, string Output) Check(string rev = "HEAD") =>
        Exec("powershell.exe", dir.Path, "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Script,
             "-Rev", rev, "-Repo", dir.Path);

    [Fact] // [AC-farm-sunflowers-9] [EDGE-farm-sunflowers-14]
    public void Placeholder_Fails()
    {
        CommitRepo(Placeholder);
        var (code, output) = Check();
        Assert.Equal(1, code);
        Assert.Contains("check-credits: placeholder", output);
    }

    [Fact] // [AC-farm-sunflowers-9] [EDGE-farm-sunflowers-14]
    public void Placeholder_AnyCase_Fails()
    {
        CommitRepo("# Bundled backdrop credits\n\n[todo: confirm the licence]\n");
        var (code, output) = Check();
        Assert.Equal(1, code);
        Assert.Contains("check-credits: placeholder", output);
    }

    [Fact] // [AC-farm-sunflowers-9]
    public void Confirmed_Passes()
    {
        CommitRepo(Confirmed);
        var (code, output) = Check();
        Assert.True(code == 0, output);
    }

    [Fact] // [AC-farm-sunflowers-9] [EDGE-farm-sunflowers-15]
    public void MissingFileOrUnknownRev_Fails()
    {
        CommitRepo(null);
        var (code, output) = Check();
        Assert.Equal(1, code);
        Assert.Contains("check-credits: git", output);
        (code, output) = Check("nosuchrev");
        Assert.Equal(1, code);
        Assert.Contains("check-credits: git", output);
    }

    [Fact] // [AC-farm-sunflowers-9] [EDGE-farm-sunflowers-16]
    public void EmptyFile_Fails()
    {
        CommitRepo(" \n");
        var (code, output) = Check();
        Assert.Equal(1, code);
        Assert.Contains("check-credits: empty", output);
    }

    [Fact] // [AC-farm-sunflowers-9] [EDGE-farm-sunflowers-18]
    public void ReadsCommittedRev_NotWorkingTree()
    {
        CommitRepo(Placeholder);
        File.WriteAllText(CreditsPath, Confirmed);   // fixed only in the working tree: still refused
        var (code, output) = Check();
        Assert.Equal(1, code);
        Assert.Contains("check-credits: placeholder", output);
    }
}
