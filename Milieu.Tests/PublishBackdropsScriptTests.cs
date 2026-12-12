using System.IO;
using Milieu.Tests.Support;
using Xunit;

namespace Milieu.Tests;

public class PublishBackdropsScriptTests
{
    [Fact] // [EDGE-hdri-backdrop-50]
    public void Guards_present()
    {
        var script = File.ReadAllText(Path.Combine(RepoPaths.Root(), "tools", "publish-backdrops.ps1"));
        foreach (var required in new[]
                 {
                     "'^backdrops-v\\d+\\z'",
                     "git rev-parse \"$Tag^{commit}\"",
                     "git rev-parse HEAD",
                     "git diff --quiet HEAD -- Milieu/Assets/BackdropPins.cs",
                     "git ls-remote --exit-code --tags origin",
                     "gh release view",
                     "exit 1",
                     "-- verify",
                     "--tag $Tag",
                     "gh release create",
                     "--verify-tag",
                     "--latest=false",
                     "-Filter *.atex",
                     "trap { Write-Error $_; exit 1 }",
                     "Set-Location (Split-Path -Parent $PSScriptRoot)",
                 })
            Assert.Contains(required, script);
        Assert.DoesNotContain(".jpeg", script);
        Assert.False(File.Exists(Path.Combine(RepoPaths.Root(), ".github", "workflows", "upload-backdrops.yml")));
    }

    [Fact] // [AC-farm-sunflowers-9] [EDGE-farm-sunflowers-14]
    public void CreditsCheck_RunsOnTheTag_AfterTagIsHead_BeforeAnyNetworkStep()
    {
        var root = RepoPaths.Root();
        Assert.True(File.Exists(Path.Combine(root, "tools", "check-credits.ps1")));
        var script = File.ReadAllText(Path.Combine(root, "tools", "publish-backdrops.ps1"));
        const string call = "& \"$PSScriptRoot/check-credits.ps1\" -Rev $Tag";
        var at = script.IndexOf(call, System.StringComparison.Ordinal);
        Assert.True(at >= 0, "check-credits.ps1 is not called with the tag");
        var next = script.IndexOf('\n', at);
        var check = script.IndexOf("if ($LASTEXITCODE -ne 0) { Fail", next, System.StringComparison.Ordinal);
        Assert.Equal(next + 1, check);   // the very next line fails on a non-zero exit
        Assert.True(script.IndexOf("$head = (git rev-parse HEAD)", System.StringComparison.Ordinal) < at);
        Assert.True(at < script.IndexOf("git ls-remote", System.StringComparison.Ordinal));
        Assert.True(at < script.IndexOf("gh release view", System.StringComparison.Ordinal));
        Assert.True(at < script.IndexOf("gh release create", System.StringComparison.Ordinal));
    }
}
