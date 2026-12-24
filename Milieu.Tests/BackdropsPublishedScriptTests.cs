using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Milieu.Assets;
using Milieu.Tests.Support;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Milieu.Tests;

/// <summary>
/// Runs tools/check-backdrops.ps1 (the release workflows' guard that the pinned scenes are published, ADR 0007) under
/// Windows PowerShell 5.1 against a loopback server: never the network.
/// </summary>
public sealed class BackdropsPublishedScriptTests : System.IDisposable
{
    private readonly TempDir dir = new();
    public void Dispose() => dir.Dispose();

    private static string Script => Path.Combine(RepoPaths.Root(), "tools", "check-backdrops.ps1");

    private static (int Code, string Output) Run(string apiBase, string? pins = null, string? token = null, string shell = "powershell.exe")
    {
        var psi = new ProcessStartInfo(shell)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Script, "-ApiBase", apiBase })
            psi.ArgumentList.Add(a);
        if (pins != null) { psi.ArgumentList.Add("-Pins"); psi.ArgumentList.Add(pins); }
        psi.Environment.Remove("GITHUB_TOKEN");
        if (token != null) psi.Environment["GITHUB_TOKEN"] = token;
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        return (p.ExitCode, stdout.Result + stderr.Result);
    }

    /// <summary>GitHub's answer for a complete release, plus one asset nobody pins.</summary>
    private static JObject Release()
    {
        var assets = new JArray(BackdropPins.All.Select(p => new JObject
        {
            ["name"] = p.FileName, ["state"] = "uploaded", ["size"] = p.Bytes, ["digest"] = "sha256:" + p.Sha256,
        }));
        assets.Add(new JObject { ["name"] = "extra.txt", ["state"] = "uploaded", ["size"] = 1, ["digest"] = null });
        return new JObject { ["tag_name"] = BackdropPins.Tag, ["draft"] = false, ["assets"] = assets };
    }

    private static void AssertPasses((int Code, string Output) r)
    {
        Assert.True(r.Code == 0, r.Output);
        Assert.Contains($"check-backdrops: OK - {BackdropPins.Tag}, {BackdropPins.Count} scenes", r.Output);
    }

    private static void AssertFails((int Code, string Output) r, string check)
    {
        Assert.True(r.Code == 1, $"exit {r.Code}: {r.Output}");
        Assert.Contains($"check-backdrops: {check} - ", r.Output);
        Assert.DoesNotContain("OK -", r.Output);
    }

    [Fact] // [AC-issues-3-6-hardening-3] [EDGE-issues-3-6-hardening-8]
    public void AllPublished_Passes_AndCountsEveryPin()
    {
        using var server = new LoopbackHttpServer(200, Release().ToString());
        AssertPasses(Run(server.BaseUrl));
        Assert.StartsWith($"GET /{BackdropPins.Tag} ", Assert.Single(server.Requests)[0]);
    }

    [Fact] // [AC-issues-3-6-hardening-2] [EDGE-issues-3-6-hardening-2]
    public void ReleaseMissing_Fails_NamingTheTag()
    {
        using var server = new LoopbackHttpServer(404, "{\"message\":\"Not Found\"}");
        var r = Run(server.BaseUrl);
        AssertFails(r, "release");
        Assert.Contains(BackdropPins.Tag, r.Output);
        Assert.Single(r.Output.Trim().Split('\n'));
    }

    [Theory] // [AC-issues-3-6-hardening-2] [EDGE-issues-3-6-hardening-3]
    [InlineData("missing")]
    [InlineData("size")]
    [InlineData("size-text")]
    [InlineData("size-absent")]
    [InlineData("digest")]
    [InlineData("digest-null")]
    [InlineData("state")]
    public void BadAsset_Fails_NamingIt(string variant)
    {
        var release = Release();
        var asset = (JObject)release["assets"]![3]!;
        var name = (string)asset["name"]!;
        switch (variant)
        {
            case "missing": asset.Remove(); break;
            case "size": asset["size"] = 5; break;
            case "size-text": asset["size"] = "lots"; break;
            case "size-absent": asset.Remove("size"); break;
            case "digest": asset["digest"] = "sha256:" + new string('0', 64); break;
            case "digest-null": asset["digest"] = null; break;
            default: asset["state"] = "starter"; break;
        }
        using var server = new LoopbackHttpServer(200, release.ToString());
        var r = Run(server.BaseUrl);
        AssertFails(r, "assets");
        Assert.Contains(name, r.Output);
        Assert.DoesNotContain(BackdropPins.All[0].FileName, r.Output);   // only the bad one is named
    }

    [Theory] // [EDGE-issues-3-6-hardening-4]
    [InlineData("500")]
    [InlineData("html")]
    [InlineData("empty")]
    [InlineData("closed")]
    public void ApiErrorOrGarbage_Fails(string variant)
    {
        using var server = variant switch
        {
            "500" => new LoopbackHttpServer(500, "{}"),
            "html" => new LoopbackHttpServer(200, "<html><body>hi</body></html>", "text/html"),
            _ => new LoopbackHttpServer(200, "{}"),
        };
        if (variant == "closed") server.Dispose();
        AssertFails(Run(server.BaseUrl), "release");
    }

    [Theory] // [EDGE-issues-3-6-hardening-5]
    [InlineData("missing")]
    [InlineData("no-tag")]
    [InlineData("no-rows")]
    [InlineData("reformatted")]
    public void UnreadablePins_Fail_WithoutARequest(string variant)
    {
        const string tag = "    public const string Tag = \"backdrops-v4\";\n";
        var row = $"        new(\"autumn\", \"Autumn\", 5L, \"{new string('a', 64)}\"),\n";
        var path = Path.Combine(dir.Path, "Pins.cs");
        if (variant != "missing")
            File.WriteAllText(path, variant switch
            {
                "no-tag" => row,
                "no-rows" => tag,
                _ => tag + row + row.Replace("5L", "5_000L"),
            });
        using var server = new LoopbackHttpServer(200, Release().ToString());
        AssertFails(Run(server.BaseUrl, path), "pins");
        Assert.Empty(server.Requests);
    }

    [Fact] // [EDGE-issues-3-6-hardening-6]
    public void DraftRelease_Fails()
    {
        var release = Release();
        release["draft"] = true;
        using var server = new LoopbackHttpServer(200, release.ToString());
        AssertFails(Run(server.BaseUrl), "release");
    }

    [Fact] // [EDGE-issues-3-6-hardening-7]
    public void Token_SentWhenSet_NeverPrinted()
    {
        const string token = "ghs_notarealtoken";
        using var server = new LoopbackHttpServer(200, Release().ToString());
        var with = Run(server.BaseUrl, token: token);
        AssertPasses(with);
        Assert.DoesNotContain(token, with.Output);
        AssertPasses(Run(server.BaseUrl));
        List<string>[] requests = [.. server.Requests];
        Assert.Contains("Authorization: Bearer " + token, requests[0]);
        Assert.DoesNotContain(requests[1], l => l.StartsWith("Authorization", System.StringComparison.OrdinalIgnoreCase));
    }

    [Fact] // [EDGE-issues-3-6-hardening-9]
    public void Defaults_PointAtTheRepoAndPins()
    {
        var text = File.ReadAllText(Script);
        Assert.Contains($"'https://api.github.com/repos/{MilieuAssets.Repo}/releases/tags/'", text);
        Assert.Contains("\"$PSScriptRoot/../Milieu/Assets/BackdropPins.cs\"", text);
        Assert.True(File.Exists(Path.Combine(RepoPaths.Root(), "Milieu", "Assets", "BackdropPins.cs")));
    }

    // The workflows run the script under pwsh; so does this when pwsh is installed (it is on windows-latest).
    [PwshFact] // [AC-issues-3-6-hardening-2] [AC-issues-3-6-hardening-3]
    public void Pwsh_PassAndMissing()
    {
        using (var server = new LoopbackHttpServer(200, Release().ToString())) AssertPasses(Run(server.BaseUrl, shell: "pwsh"));
        using (var server = new LoopbackHttpServer(404, "{}")) AssertFails(Run(server.BaseUrl, shell: "pwsh"), "release");
    }
}
