using System.IO;
using System.Linq;
using Milieu.Tests.Support;
using Xunit;

namespace Milieu.Tests;

/// <summary>A hook's Original throws once the hook is disposed, and a detour can still be running then (Hook can't be built outside Dalamud, so the source is checked).</summary>
public class HookOriginalTests
{
    private static string[] Code(string path) =>
        File.ReadAllLines(path).Where(l => !l.TrimStart().StartsWith("//")).ToArray();

    [Fact] // [AC-issues-3-6-hardening-1] [EDGE-issues-3-6-hardening-1]
    public void NoHookCallsOriginal_OnlyOriginalDisposeSafe()
    {
        var root = Path.Combine(RepoPaths.Root(), "Milieu");
        var sep = Path.DirectorySeparatorChar;
        var files = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
                             .Where(f => !f.Contains($"{sep}obj{sep}") && !f.Contains($"{sep}bin{sep}")).ToList();
        Assert.NotEmpty(files);
        foreach (var f in files)
            foreach (var line in Code(f))
                Assert.False(line.Contains(".Original("), $"{Path.GetFileName(f)}: '{line.Trim()}' throws after Dispose; use OriginalDisposeSafe");
        Assert.Equal(2, Code(Path.Combine(root, "Interop", "VfxInterop.cs")).Count(l => l.Contains("OriginalDisposeSafe(")));
    }
}
