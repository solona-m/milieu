using System;
using System.IO;
using System.Linq;
using Milieu.Assets;
using Milieu.Backdrop;
using Milieu.Imaging;
using Milieu.Tests.Support;
using StbImageSharp;
using Xunit;
using Xunit.Abstractions;

namespace Milieu.Tests;

/// <summary>
/// Product-asset tests: they read the committed images in Milieu/DefaultBackdrops (the acknowledged exception to the
/// synthetic-fixture rule, docs/adr/0004).
/// </summary>
public class BundledBackdropsTests(ITestOutputHelper output)
{
    private static readonly string[] NewStems = ["autumn", "christmasstudio", "christmasstudio2", "snow"];
    private static readonly string[] V4Stems = ["farm", "sunflowers"];

    [Fact] // [AC-hdri-backdrop-11] [AC-more-bundled-scenes-6] [EDGE-more-bundled-scenes-1] [AC-farm-sunflowers-5] [AC-farm-sunflowers-6] [EDGE-farm-sunflowers-1]
    public void CommittedImages_ObeyLimitsAndShapes()
    {
        foreach (var pin in BackdropPins.All)
        {
            var path = Path.Combine(RepoPaths.DefaultBackdrops(), pin.Stem + ".jpeg");
            var head = File.ReadAllBytes(path).Take(3).ToArray();
            Assert.Equal(new byte[] { 0xFF, 0xD8, 0xFF }, head);
            var probe = ImageLoader.Probe(path);
            Assert.Equal((8192, 4096), (probe.Width, probe.Height));
            Assert.False(probe.Progressive, pin.Stem);
            Assert.True(DecodeBudget.PredictPeakBytes(probe, 8192) < DecodeBudget.BudgetBytes);
        }
    }

    [Fact, Trait("Speed", "Slow")] // [AC-hdri-backdrop-11] [EDGE-hdri-backdrop-60] [AC-more-bundled-scenes-6] [EDGE-more-bundled-scenes-13] [AC-farm-sunflowers-5] [AC-farm-sunflowers-6] [EDGE-farm-sunflowers-3]
    public void CommittedImages_WrapAround()
    {
        foreach (var pin in BackdropPins.All)
        {
            using var s = File.OpenRead(Path.Combine(RepoPaths.DefaultBackdrops(), pin.Stem + ".jpeg"));
            var img = ImageResult.FromStream(s, ColorComponents.RedGreenBlue);
            Assert.False(SeamDetector.Measure(img.Data, img.Width, img.Height).NoWrap, pin.Stem);
        }
    }

    [Fact] // [AC-hdri-backdrop-11] [AC-more-bundled-scenes-7] [EDGE-more-bundled-scenes-15] [AC-farm-sunflowers-9]
    public void Credits_ListsEveryPinnedStem()
    {
        var credits = File.ReadAllText(Path.Combine(RepoPaths.DefaultBackdrops(), "CREDITS.md"));
        foreach (var pin in BackdropPins.All) Assert.Contains(pin.Stem + ".jpeg", credits);
    }

    [Fact] // [AC-hdri-backdrop-11] [AC-more-bundled-scenes-1] [EDGE-more-bundled-scenes-12] [EDGE-farm-sunflowers-20]
    public void Csproj_DoesNotShipDefaultBackdrops()
    {
        var csproj = File.ReadAllText(Path.Combine(RepoPaths.Root(), "Milieu", "Milieu.csproj"));
        Assert.Contains(@"<None Remove=""DefaultBackdrops\**"" />", csproj);
        Assert.Contains(@"<Content Remove=""DefaultBackdrops\**"" />", csproj);
        var output = Path.GetDirectoryName(typeof(Plugin).Assembly.Location)!;
        Assert.Empty(Directory.GetFiles(output, "*.jpeg", SearchOption.AllDirectories));
    }

    [ReferenceFileFact(ReferenceFiles.HdriSourceDir)] // [EDGE-hdri-backdrop-52]
    public void Lodge_IsByteIdenticalToSource_WhenSourcePresent()
    {
        var src = Path.Combine(ReferenceFiles.Path(ReferenceFiles.HdriSourceDir), "lodge.jpeg");
        Assert.Equal(File.ReadAllBytes(src), File.ReadAllBytes(Path.Combine(RepoPaths.DefaultBackdrops(), "lodge.jpeg")));
    }

    [Fact] // [AC-more-bundled-scenes-6] [AC-more-bundled-scenes-7] [EDGE-more-bundled-scenes-15] [EDGE-farm-sunflowers-2]
    public void NewCommittedJpegs_HaveNoApp1OrApp11Segments()
    {
        foreach (var stem in NewStems.Concat(V4Stems))
        {
            var b = File.ReadAllBytes(Path.Combine(RepoPaths.DefaultBackdrops(), stem + ".jpeg"));
            Assert.Equal(new byte[] { 0xFF, 0xD8 }, b[..2]);
            var i = 2;
            while (true)
            {
                Assert.True(i + 4 <= b.Length && b[i] == 0xFF, $"{stem}: bad marker at {i}");
                var marker = b[i + 1];
                if (marker == 0xDA) break;   // SOS: entropy-coded data follows
                Assert.NotEqual((byte)0xE1, marker);   // APP1: EXIF / XMP
                Assert.NotEqual((byte)0xEB, marker);   // APP11: JUMBF / C2PA
                i += 2 + (b[i + 2] << 8 | b[i + 3]);
            }
        }
    }

    [Fact] // [AC-more-bundled-scenes-7] [EDGE-more-bundled-scenes-15]
    public void Credits_RecordsNewScenesLicenceAndTag()
    {
        var credits = File.ReadAllText(Path.Combine(RepoPaths.DefaultBackdrops(), "CREDITS.md"));
        var intro = credits[..credits.IndexOf("| File |", StringComparison.Ordinal)];
        Assert.Contains("`" + BackdropPins.Tag + "`", intro);
        Assert.DoesNotContain("backdrops-v2", intro);
        Assert.Contains("2026-11-24", intro);
        Assert.Contains("lodge.jpeg is the source file, unchanged", intro);
        Assert.DoesNotContain("The processed files carry no EXIF metadata", intro);
        foreach (var stem in NewStems) Assert.Contains("| " + stem + ".jpeg |", credits);
    }

    [Fact] // [AC-farm-sunflowers-9] [EDGE-farm-sunflowers-17]
    public void Credits_RecordsV4ScenesAndLicenceGate()
    {
        var credits = File.ReadAllText(Path.Combine(RepoPaths.DefaultBackdrops(), "CREDITS.md"));
        var intro = credits[..credits.IndexOf("| File |", StringComparison.Ordinal)];
        Assert.Contains("`backdrops-v4`", intro);
        Assert.Contains("2026-12-12", intro);
        foreach (var stem in V4Stems)
        {
            Assert.Contains(stem, intro);
            Assert.Contains("| " + stem + ".jpeg |", credits);
        }
        Assert.DoesNotContain("upload workflow", credits);
        Assert.Contains("tools/publish-backdrops.ps1", credits);

        // The licence placeholder (tools/check-credits.ps1 refuses to publish while it stands) is the only "[TODO" in the
        // file, so replacing it is all the owner's confirmation takes; no explanatory text may trip the guard.
        var first = credits.IndexOf("[TODO", StringComparison.OrdinalIgnoreCase);
        if (first >= 0)
        {
            Assert.True(first < intro.Length, "the placeholder belongs in the intro");
            var end = credits.IndexOf(']', first);
            Assert.True(end > first);
            var placeholder = credits[first..(end + 1)];
            Assert.Contains("AdobeStock_352487437", placeholder);
            Assert.Contains("AdobeStock_215644927", placeholder);
            Assert.DoesNotContain("[TODO", credits.Remove(first, end + 1 - first), StringComparison.OrdinalIgnoreCase);
        }
        else Assert.Contains("confirmed the same for the two scenes added in `backdrops-v4`", intro);
    }

    [Fact] // [AC-farm-sunflowers-11] [EDGE-farm-sunflowers-19]
    public void AgentsAndAdr_RecordV4PushAndPublishGate()
    {
        var agents = File.ReadAllText(Path.Combine(RepoPaths.Root(), "AGENTS.md"));
        var downloads = agents.Split('\n').Single(l => l.StartsWith("- Downloads (`Milieu/Assets/`)", StringComparison.Ordinal));
        Assert.Contains("`backdrops-v4`", downloads);
        Assert.Contains("published 2026-12-12", downloads);
        Assert.Contains("confirmed the Adobe Stock licences", downloads);
        Assert.Contains("checked both scenes in game after publishing", downloads);
        var adr = File.ReadAllText(Path.Combine(RepoPaths.Root(), "docs", "adr", "0005-pre-converted-bundled-backdrops.md"));
        var amendment = adr[adr.IndexOf("2026-12-12", StringComparison.Ordinal)..];
        Assert.Contains("`backdrops-v4`", amendment);
        Assert.Contains("not pushed", amendment);
        Assert.Contains("check-credits.ps1", amendment);
        Assert.Contains("confirmed the licence", amendment);
        Assert.Contains("the in-game check still\n  comes before the tag", amendment.Replace("\r\n", "\n"));
        Assert.Contains("published on 2026-12-12", amendment);
        Assert.Contains("the in-game check came after publishing", amendment);
    }

    // The sky/ground line of a strip scene: per row, the mean "blueness" B - (R+G)/2 over the given columns; the horizon
    // is the first row, scanning down from the end of the sky window, below the midpoint of the sky and ground levels.
    private static (int Row, double Sky, double Ground) SkyGroundLine(byte[] rgb, int width, (int From, int To)[] cols,
                                                                    (int From, int To) skyRows, (int From, int To) groundRows, int height)
    {
        double RowBlueness(int y)
        {
            double sum = 0; var n = 0;
            foreach (var (from, to) in cols)
                for (var x = from; x < to; x++)
                {
                    var i = ((long)y * width + x) * 3;
                    sum += rgb[i + 2] - (rgb[i] + rgb[i + 1]) / 2.0; n++;
                }
            return sum / n;
        }
        double Mean((int From, int To) rows) => Enumerable.Range(rows.From, rows.To - rows.From).Average(RowBlueness);
        var sky = Mean(skyRows);
        var ground = Mean(groundRows);
        var mid = (sky + ground) / 2;
        for (var y = skyRows.To; y < height; y++)
            if (RowBlueness(y) < mid) return (y, sky, ground);
        return (-1, sky, ground);
    }

    // What this proves: the committed Farm puts the source-centre sky/ground line (the distant hill line, measured in the
    // source with the same blueness definition, row 2167 of 4160 = hf 0.521) at eye level, row 2048, within 24 rows
    // (about 1 degree). It fails on a mistyped or wrong hf (off by more than about 0.017), a PlanStrip placement
    // regression, or a wrongly regenerated image. What it does not prove: the look at the seams, where the source's
    // horizon curves about 3 degrees low and the dirt track meets its mirror. That is the owner's in-game check.
    [Fact] // [AC-farm-sunflowers-6] [EDGE-farm-sunflowers-5] [EDGE-farm-sunflowers-6]
    public void Farm_HorizonAtEyeLevel()
    {
        ImageResult img;
        using (var s = File.OpenRead(Path.Combine(RepoPaths.DefaultBackdrops(), "farm.jpeg")))
            img = ImageResult.FromStream(s, ColorComponents.RedGreenBlue);
        Assert.Equal((8192, 4096), (img.Width, img.Height));
        // Source columns 5700-6299 (the centre) land at output 1946-2149, and their mirror at 6042-6245.
        var (row, sky, ground) = SkyGroundLine(img.Data, img.Width, [(1946, 2150), (6042, 6246)], (1748, 1848), (2249, 2349), img.Height);
        output.WriteLine($"farm: horizon row {row}, sky {sky:0.0}, ground {ground:0.0}");
        Assert.True(sky - ground >= 20, $"sky {sky:0.0} vs ground {ground:0.0}: no clear sky/ground contrast");
        Assert.InRange(row, 2048 - 24, 2048 + 24);
    }

    /// <summary>Farm's hf as tools/PrepareBackdrops declares it (one source of truth, read like PrepareBackdropsAtex_UsesReferenceEncoder).</summary>
    private static double FarmHorizonFraction()
    {
        var program = File.ReadAllText(Path.Combine(RepoPaths.Root(), "tools", "PrepareBackdrops", "Program.cs"));
        var m = System.Text.RegularExpressions.Regex.Match(program, @"new\(""farm\.jpeg"", Mode\.Strip, ([0-9.]+)\)");
        Assert.True(m.Success, "farm plan not found in tools/PrepareBackdrops/Program.cs");
        return double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    // Tolerances: measured on 2026-11-24 (see each test), plus a margin of 0.5 levels (mean) and 4 levels (p99), rounded
    // up. Loosening them is a plan deviation, not a fix.
    [ReferenceFileFact(ReferenceFiles.HdriSourceDir), Trait("Speed", "Slow")] // [AC-more-bundled-scenes-6] [EDGE-more-bundled-scenes-1] [EDGE-more-bundled-scenes-2] [EDGE-farm-sunflowers-7]
    public void ChristmasScenes_AreToneMappedSource_WhenSourcePresent()
    {
        var defaults = new BackdropSettings();
        foreach (var (source, stem) in new[] { ("Christmas Studio.hdr", "christmasstudio"), ("Christmas Studio 2.hdr", "christmasstudio2") })
        {
            ImageResultFloat hdr;
            using (var s = File.OpenRead(Path.Combine(ReferenceFiles.Path(ReferenceFiles.HdriSourceDir), source)))
                hdr = ImageResultFloat.FromStream(s, ColorComponents.RedGreenBlue);
            var expected = ToneMapper.ToSrgb8(hdr.Data, hdr.Width, hdr.Height, defaults.ExposureEv, defaults.ToneMap);
            AssertClose(stem, expected, 3, ChristmasMaxMean, ChristmasMaxP99);
        }
    }

    [ReferenceFileFact(ReferenceFiles.HdriSourceDir), Trait("Speed", "Slow")] // [AC-more-bundled-scenes-6] [AC-farm-sunflowers-5] [EDGE-farm-sunflowers-1]
    public void ResampledScenes_AreResampledSource_WhenSourcePresent()
    {
        foreach (var stem in new[] { "autumn", "snow", "sunflowers" })
        {
            ImageResult src;
            using (var s = File.OpenRead(Path.Combine(ReferenceFiles.Path(ReferenceFiles.HdriSourceDir), stem + ".jpeg")))
                src = ImageResult.FromStream(s, ColorComponents.RedGreenBlue);
            var expected = EquirectResampler.Resample(src.Data, src.Width, src.Height, 8192, 4096);
            AssertClose(stem, expected, 4, ResampledMaxMean, ResampledMaxP99);
        }
    }

    [ReferenceFileFact(ReferenceFiles.HdriSourceDir)] // [AC-farm-sunflowers-6] [EDGE-farm-sunflowers-3] [EDGE-farm-sunflowers-4]
    public void Farm_IsMirroredStripOfSource_WhenSourcePresent()
    {
        ImageResult src;
        using (var s = File.OpenRead(Path.Combine(ReferenceFiles.Path(ReferenceFiles.HdriSourceDir), "farm.jpeg")))
            src = ImageResult.FromStream(s, ColorComponents.RedGreenBlue);
        var p = BackdropSizing.PlanStrip(src.Width, src.Height, FarmHorizonFraction());
        var scaled = EquirectResampler.Resample(src.Data, src.Width, src.Height, p.ScaledWidth, p.ScaledHeight);
        var tiled = BackdropSizing.MirrorTile(scaled, p.ScaledWidth, p.ScaledHeight, 4);
        var expected = new byte[(long)p.OutWidth * p.OutHeight * 4];
        Buffer.BlockCopy(tiled, 0, expected, p.Top * p.OutWidth * 4, tiled.Length);
        BandFill.Fill(expected, p.OutWidth, p.OutHeight, 4, p.Top, p.ScaledHeight, 512);
        AssertClose("farm", expected, 4, FarmMaxMean, FarmMaxP99);
    }

    // Measured: christmasstudio mean 1.134 p99 5, christmasstudio2 mean 0.963 p99 5 (JPEG q92 only).
    private const double ChristmasMaxMean = 1.7, ChristmasMaxP99 = 9;
    // Measured: autumn mean 1.710 p99 8, snow mean 0.747 p99 5, sunflowers (2026-12-12, an upscale) mean 1.448 p99 9.
    private const double ResampledMaxMean = 2.3, ResampledMaxP99 = 12;
    // Measured (2026-12-12): farm mean 0.897 p99 9.
    private const double FarmMaxMean = 1.4, FarmMaxP99 = 13;

    /// <summary>The committed JPEG against the expected 8192x4096 pixels: mean and 99th-percentile absolute difference
    /// per channel, in 8-bit levels.</summary>
    private void AssertClose(string stem, byte[] expected, int channels, double maxMean, double maxP99)
    {
        ImageResult img;
        using (var s = File.OpenRead(Path.Combine(RepoPaths.DefaultBackdrops(), stem + ".jpeg")))
            img = ImageResult.FromStream(s, ColorComponents.RedGreenBlue);
        Assert.Equal((8192, 4096), (img.Width, img.Height));
        var hist = new long[256];
        long sum = 0, n = (long)img.Width * img.Height;
        for (long p = 0; p < n; p++)
            for (var c = 0; c < 3; c++)
            {
                var d = Math.Abs(img.Data[p * 3 + c] - expected[p * channels + c]);
                hist[d]++; sum += d;
            }
        var mean = sum / (3.0 * n);
        long target = (long)Math.Ceiling(3 * n * 0.99), acc = 0;
        var p99 = 0;
        while ((acc += hist[p99]) < target) p99++;
        output.WriteLine($"{stem}: mean {mean:0.000}, p99 {p99}");
        Assert.True(mean <= maxMean, $"{stem}: mean {mean:0.000} > {maxMean}");
        Assert.True(p99 <= maxP99, $"{stem}: p99 {p99} > {maxP99}");
    }
}
