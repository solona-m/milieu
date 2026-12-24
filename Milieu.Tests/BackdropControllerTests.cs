using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Milieu.Backdrop;
using Milieu.GameFiles;
using Milieu.Tests.Support;
using Xunit;

namespace Milieu.Tests;

public sealed class BackdropControllerTests : IDisposable
{
    private readonly TempDir dir = new();
    private readonly FakeSpawner spawner = new();
    private readonly FakePenumbra penumbra = new();
    private readonly FakeGame game = new();
    private readonly FakeLog log = new();
    private readonly CacheStore cache;
    private readonly FakePreparer preparer;
    private readonly Configuration config = new();
    private DateTime now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private readonly BackdropController c;

    public BackdropControllerTests()
    {
        cache = new CacheStore(dir.File("cache"));
        preparer = new FakePreparer(cache);
        config.ImagePath = dir.File("pano.jpg");
        config.Room.Bottom = DomeBottom.ImageFloor;   // the image-floor tests; the open bottom (the room default) sets it per test
        spawner.Clock = () => now;
        c = new BackdropController(spawner, penumbra, game, preparer, cache, config, log, run: f => f(), utcNow: () => now);
    }

    public void Dispose() => dir.Dispose();

    private void Ticks(int n) { for (var i = 0; i < n; i++) c.Tick(); }

    /// <summary>Show, let the job complete, register, resolve and spawn.</summary>
    private VfxHandle ShowAndSpawn()
    {
        c.Show();
        c.Tick();   // job done → registered
        c.Tick();   // resolved → spawned
        Assert.Equal(BackdropState.Shown, c.State);
        return spawner.Spawns[^1].Handle;
    }

    [Fact] // [AC-hdri-backdrop-1]
    public void Show_HappyPath_RegistersBothFilesThenSpawnsAfterRedirectResolves()
    {
        penumbra.ResolveWorks = false;
        c.Show();
        Assert.Equal(1, preparer.Calls);
        c.Tick();
        var set = Assert.Single(penumbra.Sets);
        Assert.Equal(2, set.Count);
        Assert.Contains(set, kv => kv.Key.EndsWith("/sky.atex") && kv.Value == cache.TextureDiskPath("00112233445566ff"));
        var avfx = set.Single(kv => kv.Key.EndsWith("/dome.avfx"));
        Assert.Matches("^vfx/milieu/[0-9a-f]{16}/dome\\.avfx$", avfx.Key);
        Assert.True(File.Exists(avfx.Value));
        AvfxChunkReader.Parse(File.ReadAllBytes(avfx.Value));
        Ticks(5);
        Assert.Empty(spawner.Spawns);                       // not before Penumbra resolves both
        Assert.Equal(BackdropState.AwaitingRedirect, c.State);

        penumbra.ResolveWorks = true;
        c.Tick();
        var spawn = Assert.Single(spawner.Spawns);
        Assert.Equal(avfx.Key, spawn.Path);
        Assert.Equal(game.PlayerPosition!.Value + new Vector3(0, config.Sky.HeightOffset, 0), spawn.Pos);
        Assert.Equal(BackdropState.Shown, c.State);
        var vm = new Gui.BackdropViewModel(c.Status, c.Blocker(), config);
        Assert.Equal(BackdropState.Shown, vm.Status.Key == MessageKey.None ? c.State : BackdropState.Hidden);
    }

    [Fact] // [AC-hdri-backdrop-2]
    public void Mode_SelectsPresetForAvfxAndSpawnPosition()
    {
        config.Mode = DomeMode.Room;
        ShowAndSpawn();
        var avfx = AvfxChunkReader.Parse(File.ReadAllBytes(penumbra.Current!.Values.Single(v => v.EndsWith(".avfx"))));
        Assert.Equal(10f, avfx.Need("Ptcl").Need("Scl").Need("X").CurveValue());
        Assert.Equal(DomeAvfxBuilder.DrawModeOpacity, avfx.Need("Ptcl").Need("RMT").AsInt());   // a Room dome is opaque
        Assert.Equal(game.PlayerPosition!.Value.Y + 1.6f, spawner.Spawns[^1].Pos.Y, 4);

        config.Room.Radius = 25;
        Assert.Equal(20000f, config.Sky.Radius);
        config.Mode = DomeMode.Sky;
        c.ApplyRebuild();
        c.Tick();
        var sky = AvfxChunkReader.Parse(File.ReadAllBytes(penumbra.Current!.Values.Single(v => v.EndsWith(".avfx"))));
        Assert.Equal(20000f, sky.Need("Ptcl").Need("Scl").Need("X").CurveValue());
        Assert.Equal(DomeAvfxBuilder.DrawModeOpacity, sky.Need("Ptcl").Need("RMT").AsInt());   // outdoors a Sky dome keeps Opacity
    }

    private int ShownDrawMode() =>
        AvfxChunkReader.Parse(File.ReadAllBytes(penumbra.Current!.Values.Single(v => v.EndsWith(".avfx")))).Need("Ptcl").Need("RMT").AsInt();

    [Fact]
    public void SkyDome_Indoors_DrawsInScreenMode()
    {
        game.IsIndoors = true;
        ShowAndSpawn();
        Assert.Equal(DomeAvfxBuilder.DrawModeScreen, ShownDrawMode());
    }

    [Fact]
    public void ModeChanged_Indoors_RebuildsOnceWithThatModesDrawMode()
    {
        game.IsIndoors = true;
        config.Mode = DomeMode.Room;
        ShowAndSpawn();
        Assert.Equal(DomeAvfxBuilder.DrawModeOpacity, ShownDrawMode());
        foreach (var (mode, draw) in new[] { (DomeMode.Sky, DomeAvfxBuilder.DrawModeScreen), (DomeMode.Room, DomeAvfxBuilder.DrawModeOpacity) })
        {
            var sets = penumbra.Sets.Count;
            config.Mode = mode;
            c.ApplyRebuild();
            Ticks(20);
            Assert.Equal(sets + 1, penumbra.Sets.Count);
            Assert.Equal(draw, ShownDrawMode());
        }
    }

    [Fact]
    public void RoomDome_StaysOpaque_AndIsNotRebuilt_WhenIndoorsChanges()
    {
        config.Mode = DomeMode.Room;
        ShowAndSpawn();
        var sets = penumbra.Sets.Count;
        game.BetweenAreas = true;
        c.Tick();
        game.BetweenAreas = false;
        game.IsIndoors = true;
        Ticks(BackdropController.RespawnDelayFrames);
        Assert.Equal(BackdropState.Shown, c.State);
        Assert.Equal(sets, penumbra.Sets.Count);   // the same file respawns
        c.ApplyRebuild();
        c.Tick();
        Assert.Equal(DomeAvfxBuilder.DrawModeOpacity, ShownDrawMode());   // and a build made indoors is opaque too
    }

    [Theory] // [EDGE-issues-3-6-hardening-14]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void ZoneChange_IndoorsChanged_RebuildsWithTheOtherDrawMode(bool before, bool after)
    {
        game.IsIndoors = before;
        var h = ShowAndSpawn();
        var firstAvfx = penumbra.Current!.Keys.Single(k => k.EndsWith(".avfx"));
        game.BetweenAreas = true;
        c.Tick();
        Assert.True(h.IsDead);
        game.BetweenAreas = false;
        game.IsIndoors = after;
        Ticks(BackdropController.RespawnDelayFrames + 2);
        Assert.Equal(BackdropState.Shown, c.State);
        Assert.NotEqual(firstAvfx, penumbra.Current!.Keys.Single(k => k.EndsWith(".avfx")));
        Assert.Equal(after ? DomeAvfxBuilder.DrawModeScreen : DomeAvfxBuilder.DrawModeOpacity, ShownDrawMode());
        Assert.Equal(2, spawner.Spawns.Count);
    }

    [Fact]
    public void ZoneChange_IndoorsChanged_RebuildFails_NoRetryStorm()
    {
        ShowAndSpawn();
        game.BetweenAreas = true;
        c.Tick();
        game.BetweenAreas = false;
        game.IsIndoors = true;
        penumbra.SetSucceeds = false;
        var sets = penumbra.Calls.Count(x => x == "Set");
        Ticks(BackdropController.RespawnDelayFrames * 4);
        Assert.Equal(sets + 1, penumbra.Calls.Count(x => x == "Set"));   // one attempt, not one per tick
    }

    [Fact]
    public void ZoneChange_IndoorsUnchanged_RespawnsTheSameFile()
    {
        game.IsIndoors = true;
        ShowAndSpawn();
        var sets = penumbra.Sets.Count;
        game.BetweenAreas = true;
        c.Tick();
        game.BetweenAreas = false;
        Ticks(BackdropController.RespawnDelayFrames);
        Assert.Equal(BackdropState.Shown, c.State);
        Assert.Equal(sets, penumbra.Sets.Count);   // nothing re-registered
    }

    [Fact] // [AC-hdri-backdrop-3]
    public void ApplyPlacement_SpawnsNewBeforeRemovingOld_SameAvfx()
    {
        config.Sky.GroundProjection = false;   // a sphere respawns at the live height; a half dome at its built one (EDGE-half-dome-22)
        var h = ShowAndSpawn();
        var sets = penumbra.Sets.Count;
        var avfx = spawner.Spawns[0].Path;
        config.Sky.YawDegrees = 90;
        config.Sky.HeightOffset = 5;
        spawner.Calls.Clear();
        c.ApplyPlacement();
        // Respawned at the new placement (new first, then the old removed); never just moved.
        Assert.Equal(new[] { "Spawn", "Remove" }, spawner.Calls);
        Assert.Empty(spawner.Moves);
        var spawn = spawner.Spawns[^1];
        Assert.Equal(avfx, spawn.Path);
        Assert.Equal(MathF.PI / 2, spawn.Yaw, 4);
        Assert.Equal(game.PlayerPosition!.Value.Y + 5, spawn.Pos.Y, 4);
        Assert.True(h.IsDead);
        Assert.Equal(sets, penumbra.Sets.Count);   // no new files, no IPC
        Assert.Equal(1, preparer.Calls);
    }

    [Fact] // [AC-hdri-backdrop-3] [EDGE-hdri-backdrop-23]
    public void RadiusChange_RebuildsAvfxAndSwapsWithoutReconverting()
    {
        var old = ShowAndSpawn();
        var oldSet = penumbra.Current!;
        config.Sky.Radius = 5000;
        c.ApplyRebuild();
        Assert.Equal(BackdropState.AwaitingRedirect, c.State);
        var newSet = penumbra.Current!;
        Assert.Equal(oldSet.Keys.Single(k => k.EndsWith(".atex")), newSet.Keys.Single(k => k.EndsWith(".atex")));
        Assert.NotEqual(oldSet.Keys.Single(k => k.EndsWith(".avfx")), newSet.Keys.Single(k => k.EndsWith(".avfx")));
        c.Tick();
        Assert.Equal(new[] { "Spawn", "Spawn", "Remove" }, spawner.Calls);   // new one spawned before the old one goes
        Assert.Same(old, spawner.Removes.Single());
        Assert.Equal(1, preparer.Calls);
    }

    [Fact] // [AC-hdri-backdrop-6]
    public void Conversion_RunsOffTick_ProgressReported()
    {
        preparer.Gate = new TaskCompletionSource<PreparedTexture>();
        var asyncController = new BackdropController(spawner, penumbra, game, preparer, cache, config, log);
        asyncController.Show();
        Assert.True(Eventually.Holds(() => preparer.Calls == 1));
        Assert.NotEqual(Environment.CurrentManagedThreadId, preparer.Threads.Single());   // on a worker, not the caller
        asyncController.Tick();
        asyncController.Tick();
        Assert.Equal(1, preparer.Calls);                     // Tick never calls the preparer itself
        preparer.LastProgress!.Report(0.4f);
        Assert.Equal("Converting pano.jpg… 40%", asyncController.Status.Message.Text);
        preparer.Gate.SetResult(FakePreparer.Make(cache, config.ImagePath!));
        asyncController.Tick();
        Assert.Equal(BackdropState.AwaitingRedirect, asyncController.State);
    }

    [Fact] // [AC-hdri-backdrop-7]
    public void Hide_RemovesVfxThenTempMod()
    {
        var h = ShowAndSpawn();
        spawner.Calls.Clear(); penumbra.Calls.Clear();
        c.Hide();
        Assert.Same(h, spawner.Removes.Single());
        Assert.Equal("Clear", penumbra.Calls.Last());
        Assert.Equal(BackdropState.Hidden, c.State);
        var vm = new Gui.BackdropViewModel(c.Status, c.Blocker(), config);
        Assert.True(vm.CanShow);
    }

    [Fact] // [AC-hdri-backdrop-7]
    public void Teardown_RemovesEverything()
    {
        var h = ShowAndSpawn();
        c.Teardown();
        Assert.True(h.IsDead);
        Assert.Null(penumbra.Current);
        Assert.Equal(BackdropState.Hidden, c.State);
    }

    [Fact] // [AC-hdri-backdrop-7] [EDGE-hdri-backdrop-40]
    public void Startup_ClearsLeftoverTempMod()
    {
        c.OnPenumbraInitialized();
        Assert.Equal(1, penumbra.Clears);
        Assert.Empty(spawner.Spawns);
    }

    [Fact] // [EDGE-hdri-backdrop-40]
    public void PenumbraInitialized_ClearsLeftoverOnce()
    {
        c.OnPenumbraInitialized();
        Assert.Equal(1, penumbra.Clears);
        penumbra.State = PenumbraState.Missing;
        c.OnPenumbraInitialized();
        Assert.Equal(1, penumbra.Clears);
    }

    [Fact] // [AC-hdri-backdrop-8] [EDGE-hdri-backdrop-20]
    public void TerritoryChange_RemovesThenRespawnsRecentered()
    {
        var h = ShowAndSpawn();
        game.BetweenAreas = true;
        c.Tick();
        Assert.True(h.IsDead);
        Assert.Equal(BackdropState.Suspended, c.State);
        game.BetweenAreas = false;
        game.PlayerPosition = new Vector3(500, 0, -500);
        Ticks(BackdropController.RespawnDelayFrames);
        Assert.Equal(BackdropState.Shown, c.State);
        Assert.Equal(new Vector3(500, config.Sky.HeightOffset, -500), spawner.Spawns[^1].Pos);
    }

    [Fact] // [AC-hdri-backdrop-8] [EDGE-hdri-backdrop-21]
    public void Logout_RemovesAndStaysHidden()
    {
        var h = ShowAndSpawn();
        game.IsLoggedIn = false;
        c.OnLogout();
        Assert.True(h.IsDead);
        Assert.Null(penumbra.Current);
        Assert.Equal(BackdropState.Hidden, c.State);
        game.IsLoggedIn = true;
        Ticks(100);
        Assert.Single(spawner.Spawns);
    }

    [Fact] // [AC-hdri-backdrop-8] [EDGE-hdri-backdrop-33]
    public void GPose_KeepsDome()
    {
        var h = ShowAndSpawn();
        // GPose does not affect readiness (FakeGame mirrors GameState: only login, player, areas and cutscenes count).
        Ticks(100);
        Assert.False(h.IsDead);
        Assert.Single(spawner.Spawns);
        Assert.Empty(spawner.Removes);
    }

    [Fact] // [AC-hdri-backdrop-8] [EDGE-hdri-backdrop-34]
    public void Cutscene_SuspendsAndRespawnsSameCentre()
    {
        ShowAndSpawn();
        var first = spawner.Spawns[^1].Pos;
        game.InCutscene = true;
        c.Tick();
        Assert.Equal(BackdropState.Suspended, c.State);
        Assert.Single(spawner.Removes);
        game.PlayerPosition = new Vector3(1, 2, 3);
        game.InCutscene = false;
        Ticks(BackdropController.RespawnDelayFrames);
        Assert.Equal(first, spawner.Spawns[^1].Pos);
    }

    [Fact] // [AC-hdri-backdrop-9] [EDGE-hdri-backdrop-4]
    public void InteropUnavailable_NeverCallsNative()
    {
        spawner.Available = false;
        c.Show();
        Ticks(10);
        Assert.Equal(0, spawner.NativeCalls);
        Assert.Equal(0, preparer.Calls);
        Assert.Equal(MessageKey.InteropUnavailable, c.Blocker());
    }

    [Fact] // [AC-hdri-backdrop-10]
    public void Construction_DoesNotAutoShow()
    {
        Ticks(200);
        Assert.Equal(BackdropState.Hidden, c.State);
        Assert.Empty(penumbra.Sets);
        Assert.Empty(spawner.Spawns);
    }

    [Fact] // [EDGE-hdri-backdrop-1]
    public void PenumbraBecomesAvailable_EnablesShow()
    {
        penumbra.State = PenumbraState.Missing;
        Assert.False(new Gui.BackdropViewModel(c.Status, c.Blocker(), config).CanShow);
        penumbra.State = PenumbraState.Available;
        c.OnPenumbraInitialized();
        Assert.True(new Gui.BackdropViewModel(c.Status, c.Blocker(), config).CanShow);
    }

    [Fact] // [EDGE-hdri-backdrop-3]
    public void PenumbraDisposed_RemovesOnFrameworkThread_ThenHides()
    {
        var h = ShowAndSpawn();
        c.OnPenumbraDisposed();
        Assert.Same(h, spawner.Removes.Single());
        Assert.Equal(BackdropState.Hidden, c.State);
        Assert.Equal(MessageKey.PenumbraGone, c.Status.Message.Key);
        Ticks(50);
        Assert.Single(spawner.Spawns);
    }

    [Fact] // [EDGE-hdri-backdrop-5]
    public void Show_WhenNotReady_IsNoOp()
    {
        game.Ready = false;
        c.Show();
        Assert.Equal(0, preparer.Calls);
        Assert.Equal(MessageKey.NotLoggedIn, c.Blocker());
    }

    [Fact] // [EDGE-hdri-backdrop-15]
    public void SecondShow_CancelsFirst_LatestWins()
    {
        preparer.Gate = new TaskCompletionSource<PreparedTexture>();
        c.Show();
        var firstToken = preparer.LastToken;
        var firstGate = preparer.Gate;
        preparer.Gate = null;
        config.ImagePath = dir.File("second.jpg");
        c.Show();
        Assert.True(firstToken.IsCancellationRequested);
        firstGate.SetResult(FakePreparer.Make(cache, "x", "aaaaaaaaaaaaaaaa"));
        Ticks(3);
        Assert.Single(spawner.Spawns);
        Assert.DoesNotContain(penumbra.Current!.Keys, k => k.Contains("aaaaaaaaaaaaaaaa"));
    }

    [Fact] // [EDGE-hdri-backdrop-16]
    public void TeardownDuringPrepare_NoSpawn()
    {
        preparer.Gate = new TaskCompletionSource<PreparedTexture>();
        c.Show();
        var token = preparer.LastToken;
        c.Teardown();
        Assert.True(token.IsCancellationRequested);
        preparer.Gate.SetResult(FakePreparer.Make(cache, "x"));
        Ticks(5);
        Assert.Empty(spawner.Spawns);
        Assert.Empty(penumbra.Sets);
    }

    private sealed class ZeroEncoder : Milieu.Imaging.IBlockEncoder
    {
        public string CacheId => "zero";

        public Task<byte[]> EncodeMipAsync(byte[] rgba, int width, int height, IProgress<float>? progress, CancellationToken ct) =>
            Task.FromResult(new byte[AtexWriter.BlockBytes(width, height)]);
    }

    [Fact] // [AC-exr-support-5]
    public void UnsupportedExr_ShowsSpecificStatus()
    {
        var path = SyntheticExr.Write(dir.Path, "pano.exr", new ExrSpec { Compression = 8 });
        var cfg = new Configuration { ImagePath = path };
        var real = new BackdropController(spawner, penumbra, game, new BackdropPreparer(cache, new ZeroEncoder()), cache, cfg, log,
                                          run: f => f(), utcNow: () => now);
        real.Show();
        for (var i = 0; i < 3; i++) real.Tick();
        Assert.Equal(MessageKey.UnsupportedExrCompression, real.Status.Message.Key);
        Assert.Equal("pano.exr uses DWAA compression, which Milieu can't read. Re-save it with ZIP or PIZ compression, or as .hdr.",
                     new Milieu.Gui.BackdropViewModel(real.Status, MessageKey.None, cfg).StatusText);
        Assert.Empty(spawner.Spawns);
    }

    [Fact] // [EDGE-hdri-backdrop-17]
    public void WriteFailed_KeepsOldDome()
    {
        var h = ShowAndSpawn();
        preparer.Throw = new MilieuException(StatusMessage.Of(MessageKey.WriteFailed));
        c.Show();
        c.Tick();
        Assert.Equal(MessageKey.WriteFailed, c.Status.Message.Key);
        Assert.False(h.IsDead);
        Assert.Equal(BackdropState.Shown, c.State);
    }

    [Fact] // [EDGE-hdri-backdrop-18]
    public void RedirectTimeout_RestoresShownSet()
    {
        ShowAndSpawn();
        var shown = penumbra.Current!;
        config.Sky.Radius = 4000;
        penumbra.ResolveWorks = false;
        c.ApplyRebuild();
        Ticks(BackdropController.RedirectTimeoutTicks);
        Assert.Equal(MessageKey.RedirectTimeout, c.Status.Message.Key);
        Assert.Equal(shown, penumbra.Current);
        Assert.Single(spawner.Spawns);

        // No dome yet: a timeout clears instead.
        c.Hide();
        c.Show();
        Ticks(BackdropController.RedirectTimeoutTicks + 1);
        Assert.Null(penumbra.Current);
        Assert.Equal(BackdropState.Hidden, c.State);
    }

    [Fact] // [EDGE-hdri-backdrop-19]
    public void GameFreedVfx_NeverTouchedAgain_Respawns()
    {
        var h = ShowAndSpawn();
        now += TimeSpan.FromMinutes(1);
        spawner.GameFrees(h);
        c.ApplyPlacement();
        c.Tick();
        Assert.Empty(spawner.Moves);
        Assert.Empty(spawner.Removes);
        Ticks(BackdropController.RespawnDelayFrames);
        Assert.Equal(2, spawner.Spawns.Count);
        c.Hide();
        Assert.DoesNotContain(h, spawner.Removes);
    }

    [Fact] // [EDGE-hdri-backdrop-19]
    public void MarkDead_IsThreadSafe()
    {
        for (var round = 0; round < 50; round++)
        {
            var h = new VfxHandle(1, "x", DateTime.UtcNow);
            var winners = 0;
            Parallel.For(0, 16, _ => { if (h.MarkDead()) Interlocked.Increment(ref winners); });
            Assert.Equal(1, winners);
            Assert.True(h.IsDead);
        }
    }

    [Fact] // [EDGE-hdri-backdrop-22]
    public void LiveChange_WhileSuspended_NoNativeCall()
    {
        ShowAndSpawn();
        game.InCutscene = true;
        c.Tick();
        var calls = spawner.NativeCalls;
        config.Sky.YawDegrees = 45;
        c.ApplyPlacement();
        Assert.Equal(calls, spawner.NativeCalls);
    }

    [Fact] // [EDGE-hdri-backdrop-24]
    public void SettingsChange_WhileHidden_OnlySaves()
    {
        config.Sky.Radius = 300;
        c.ApplyRebuild();
        c.ApplyPlacement();
        Ticks(5);
        Assert.Empty(penumbra.Sets);
        Assert.Equal(0, spawner.NativeCalls);
    }

    [Fact] // [EDGE-hdri-backdrop-28]
    public void Off_WhileHiddenOrPreparing()
    {
        c.Hide();
        Assert.Equal(0, penumbra.Clears);
        Assert.Equal(0, spawner.NativeCalls);
        preparer.Gate = new TaskCompletionSource<PreparedTexture>();
        c.Show();
        c.Hide();
        Assert.True(preparer.LastToken.IsCancellationRequested);
        Assert.Equal(BackdropState.Hidden, c.State);
    }

    [Fact] // [EDGE-hdri-backdrop-29]
    public void TeardownTimeout_DoesNotHang_LeaksStrings()
    {
        var never = new TaskCompletionSource().Task;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(BackdropController.WaitForJob(never, TimeSpan.FromMilliseconds(50)));
        Assert.True(sw.ElapsedMilliseconds < 2000);
        Assert.True(BackdropController.WaitForJob(null, TimeSpan.Zero));
    }

    [Fact] // [EDGE-hdri-backdrop-31]
    public void Logs_NeverContainFullPath()
    {
        config.ImagePath = Path.Combine(dir.Path, "secret", "dir", "pano.jpg");
        preparer.Throw = new IOException($"Could not find {config.ImagePath}");
        c.Show();
        c.Tick();
        preparer.Throw = null;
        ShowAndSpawn();
        Assert.NotEmpty(log.Lines);
        Assert.All(log.Lines, l => Assert.DoesNotContain("secret", l.Text));
        Assert.DoesNotContain("secret", c.Status.Message.Text);
    }

    [Fact] // [EDGE-hdri-backdrop-32]
    public void RepeatedEarlyGameRemoval_StopsWithGameEndedVfx()
    {
        for (var i = 0; i < 3; i++)
        {
            var h = i == 0 ? ShowAndSpawn() : spawner.Spawns[^1].Handle;
            now += TimeSpan.FromSeconds(1);
            spawner.GameFrees(h);
            c.Tick();
            if (i < 2) Ticks(BackdropController.RespawnDelayFrames);
        }
        Assert.Equal(BackdropState.Hidden, c.State);
        Assert.Equal(MessageKey.GameEndedVfx, c.Status.Message.Key);
        Assert.Null(penumbra.Current);
        var spawns = spawner.Spawns.Count;
        Ticks(100);
        Assert.Equal(spawns, spawner.Spawns.Count);
        Assert.Single(log.Lines, l => l.Level == "Warning" && l.Text.Contains("kept ending"));
    }

    [Fact] // [EDGE-hdri-backdrop-35]
    public void ReadinessFlicker_NoRespawnBefore30Frames()
    {
        ShowAndSpawn();
        game.BetweenAreas = true;
        c.Tick();
        game.BetweenAreas = false;
        Ticks(BackdropController.RespawnDelayFrames - 5);
        game.BetweenAreas = true;
        c.Tick();
        game.BetweenAreas = false;
        Ticks(BackdropController.RespawnDelayFrames - 1);
        Assert.Single(spawner.Spawns);
        c.Tick();
        Assert.Equal(2, spawner.Spawns.Count);
    }

    [Fact] // [EDGE-hdri-backdrop-36]
    public void TerritoryChangedEvent_RemovesImmediately()
    {
        var h = ShowAndSpawn();
        c.OnTerritoryChanged();
        Assert.True(h.IsDead);
        Assert.Equal(BackdropState.Suspended, c.State);
    }

    [Fact] // [EDGE-hdri-backdrop-36]
    public void LogoutEvent_RemovesImmediately()
    {
        var h = ShowAndSpawn();
        c.OnLogout();
        Assert.True(h.IsDead);
        Assert.Equal(BackdropState.Hidden, c.State);
    }

    [Fact] // [EDGE-hdri-backdrop-37]
    public void DisposeDuringEncode_WaitsForJob_NoFileWritten()
    {
        preparer.Gate = new TaskCompletionSource<PreparedTexture>();
        c.Show();
        var running = c.CancelJobForDispose();
        Assert.NotNull(running);
        Assert.True(preparer.LastToken.IsCancellationRequested);
        preparer.Gate.SetCanceled();
        Assert.True(BackdropController.WaitForJob(running, TimeSpan.FromSeconds(2)));
        c.Teardown();
        Assert.False(Directory.Exists(cache.Root) && Directory.EnumerateFiles(cache.Root, "dome_*").Any());
    }

    [Fact] // [EDGE-hdri-backdrop-38]
    public void ModsDisabled_BlocksShow()
    {
        penumbra.State = PenumbraState.ModsDisabled;
        c.Show();
        Assert.Equal(0, preparer.Calls);
        Assert.Equal(MessageKey.PenumbraModsDisabled, c.Blocker());
    }

    [Fact] // [EDGE-hdri-backdrop-39]
    public void NoBaseCollection_BlocksShow()
    {
        penumbra.State = PenumbraState.NoBaseCollection;
        c.Show();
        Assert.Equal(0, preparer.Calls);
        Assert.Equal(MessageKey.PenumbraNoBaseCollection, c.Blocker());
    }

    [Fact] // [EDGE-hdri-backdrop-42]
    public void ShowDuringAwaitingRedirect_Supersedes_TimeoutRestoresShownSet()
    {
        ShowAndSpawn();
        var shown = penumbra.Current!;
        penumbra.ResolveWorks = false;
        config.Sky.Radius = 3000;
        c.ApplyRebuild();
        Assert.Equal(BackdropState.AwaitingRedirect, c.State);
        config.Sky.Radius = 2000;
        c.ApplyRebuild();                         // supersedes the pending set
        Assert.Equal(3, penumbra.Sets.Count);
        Ticks(BackdropController.RedirectTimeoutTicks);
        Assert.Equal(shown, penumbra.Current);    // the set actually on screen, not the superseded one
        Assert.Equal(BackdropState.Shown, c.State);
    }


    [Fact] // [EDGE-hdri-backdrop-32]
    public void EarlyRemovalGuard_ResetsWhenADomeSurvives10s()
    {
        // Two early removals…
        for (var i = 0; i < 2; i++)
        {
            var h = i == 0 ? ShowAndSpawn() : spawner.Spawns[^1].Handle;
            now += TimeSpan.FromSeconds(1);
            spawner.GameFrees(h);
            c.Tick();
            Ticks(BackdropController.RespawnDelayFrames);
        }
        // …then a dome that survives the window resets the count…
        now += BackdropController.EarlyRemovalWindow + TimeSpan.FromSeconds(1);
        c.Tick();
        // …so one more early removal still respawns.
        var survivor = spawner.Spawns[^1].Handle;
        now += TimeSpan.FromSeconds(1);
        spawner.GameFrees(survivor);
        c.Tick();
        Ticks(BackdropController.RespawnDelayFrames);
        Assert.Equal(BackdropState.Shown, c.State);
        Assert.Equal(4, spawner.Spawns.Count);
    }

    [Fact] // [AC-hdri-backdrop-8] [EDGE-hdri-backdrop-34]
    public void Cutscene_WhilePreparingAnotherImage_RemovesTheShownDome()
    {
        var a = ShowAndSpawn();
        preparer.Gate = new TaskCompletionSource<PreparedTexture>();
        config.ImagePath = dir.File("b.jpg");
        c.Show();
        Assert.Equal(BackdropState.Preparing, c.State);
        game.InCutscene = true;
        c.Tick();
        Assert.True(a.IsDead);
        Assert.Same(a, spawner.Removes.Single());
        game.InCutscene = false;
        preparer.Gate.SetResult(FakePreparer.Make(cache, "b", "bbbbbbbbbbbbbbbb"));
        Ticks(3);
        Assert.Equal(BackdropState.Shown, c.State);
        Assert.Equal(a.SpawnedAtUtc, a.SpawnedAtUtc);
        Assert.Equal(spawner.Spawns[0].Pos, spawner.Spawns[^1].Pos);   // same centre after a cutscene
    }

    [Fact] // [EDGE-hdri-backdrop-41]
    public void RefusedRemove_KeepsTheHandle()
    {
        var h = ShowAndSpawn();
        spawner.Refuse = true;
        c.Hide();
        Assert.False(h.IsDead);
        spawner.Refuse = false;
        c.Teardown();
        Assert.True(h.IsDead);   // still found and removed later
    }

    [Fact] // [AC-hdri-backdrop-1]
    public void PostedActions_RunOnTheNextTick()
    {
        c.Post(c.Show);
        Assert.Equal(0, preparer.Calls);
        c.Tick();
        Assert.Equal(1, preparer.Calls);
        game.Ready = false;
        c.Tick();
        Assert.Equal(MessageKey.NotLoggedIn, c.UiBlocker);
        game.Ready = true;
        c.Tick();
        Assert.Equal(MessageKey.None, c.UiBlocker);
    }

    [Fact] // [EDGE-hdri-backdrop-37]
    public void CancelJobForDispose_CoversEveryOutstandingJob()
    {
        var first = new TaskCompletionSource<PreparedTexture>();
        preparer.Gate = first;
        c.Show();
        var second = new TaskCompletionSource<PreparedTexture>();
        preparer.Gate = second;
        c.Show();
        var all = c.CancelJobForDispose()!;
        second.SetCanceled();
        Assert.False(BackdropController.WaitForJob(all, TimeSpan.FromMilliseconds(50)));   // the first is still running
        first.SetCanceled();
        Assert.True(BackdropController.WaitForJob(all, TimeSpan.FromSeconds(2)));
    }


    private float SpawnedFloorY()
    {
        var avfx = AvfxChunkReader.Parse(File.ReadAllBytes(penumbra.Current!.Values.Single(v => v.EndsWith(".avfx"))));
        var vdrw = avfx.Need("Modl").Need("VDrw").Data;
        var min = float.MaxValue;
        for (var o = 0; o < vdrw.Length; o += 36) min = Math.Min(min, (float)BitConverter.ToHalf(vdrw, o + 2));
        return -min;
    }

    [Fact] // [AC-hdri-backdrop-15]
    public void RoomDefaults_BuildWithFloorY_HeightOverRadius()
    {
        config.Mode = DomeMode.Room;
        ShowAndSpawn();
        Assert.Equal(0.16f, SpawnedFloorY(), 2);
        Assert.Equal(game.PlayerPosition!.Value.Y + 1.6f, spawner.Spawns[^1].Pos.Y, 4);
    }

    [Fact] // [EDGE-hdri-backdrop-82] [EDGE-half-dome-3] [EDGE-half-dome-4]
    public void FloorYNull_WhenHeightNotBelowRadiusOrNonPositive()
    {
        var d = DomeSettings.RoomDefaults();
        Assert.Equal(0.16f, d.FloorY()!.Value, 4);
        d.HeightOffset = 0; Assert.Null(d.FloorY());
        d.HeightOffset = -1; Assert.Null(d.FloorY());
        d.HeightOffset = 0.1f; Assert.Null(d.FloorY());   // below the minimum camera height (docs/adr/0015)
        d.HeightOffset = 10; Assert.Null(d.FloorY());     // = radius × vertical scale
        d.HeightOffset = 1.6f; d.GroundProjection = false; Assert.Null(d.FloorY());
        Assert.Equal(1.6f / 20000f, DomeSettings.SkyDefaults().FloorY()!.Value, 7);  // sky: eye height over the radius
    }

    [Fact] // [AC-hdri-backdrop-3] [EDGE-hdri-backdrop-84] [EDGE-half-dome-13]
    public void HeightRelease_ProjectionOn_FloorChanged_OneRebuildNoPlacement()
    {
        config.Mode = DomeMode.Room;
        ShowAndSpawn();
        var oldAvfx = spawner.Spawns[^1].Path;
        spawner.Calls.Clear();
        config.Room.HeightOffset = 2.0f;
        c.ApplyHeight();
        c.Tick();
        Assert.Equal(new[] { "Spawn", "Remove" }, spawner.Calls);
        Assert.NotEqual(oldAvfx, spawner.Spawns[^1].Path);
        Assert.Equal(0.20f, SpawnedFloorY(), 2);
        Assert.Equal(game.PlayerPosition!.Value.Y + 2.0f, spawner.Spawns[^1].Pos.Y, 4);
    }

    [Fact] // [AC-hdri-backdrop-3] [EDGE-hdri-backdrop-84]
    public void HeightRelease_ProjectionOn_FloorUnchanged_DoesPlacement()
    {
        config.Mode = DomeMode.Room;
        config.Room.HeightOffset = 12;   // ≥ radius × vertical scale: no floor
        ShowAndSpawn();
        var sets = penumbra.Sets.Count;
        var avfx = spawner.Spawns[^1].Path;
        spawner.Calls.Clear();
        config.Room.HeightOffset = 15;
        c.ApplyHeight();
        Assert.Equal(new[] { "Spawn", "Remove" }, spawner.Calls);
        Assert.Equal(avfx, spawner.Spawns[^1].Path);
        Assert.Equal(sets, penumbra.Sets.Count);
        Assert.Equal(game.PlayerPosition!.Value.Y + 15, spawner.Spawns[^1].Pos.Y, 4);
    }

    [Fact] // [AC-hdri-backdrop-3] [EDGE-hdri-backdrop-84]
    public void HeightRelease_ProjectionOff_DoesPlacement()
    {
        config.Sky.GroundProjection = false;
        ShowAndSpawn();
        var avfx = spawner.Spawns[^1].Path;
        var sets = penumbra.Sets.Count;
        spawner.Calls.Clear();
        config.Sky.HeightOffset = 800;
        c.ApplyHeight();
        Assert.Equal(new[] { "Spawn", "Remove" }, spawner.Calls);
        Assert.Equal(avfx, spawner.Spawns[^1].Path);
        Assert.Equal(sets, penumbra.Sets.Count);
    }

    [Fact] // [AC-hdri-backdrop-3]
    public void Recenter_RespawnsAtPlayer_NewFirst()
    {
        ShowAndSpawn();
        game.PlayerPosition = new Vector3(7, 8, 9);
        spawner.Calls.Clear();
        c.Recenter();
        Assert.Equal(new[] { "Spawn", "Remove" }, spawner.Calls);
        Assert.Equal(new Vector3(7, 8 + config.Sky.HeightOffset, 9), spawner.Spawns[^1].Pos);
    }

    [Fact] // [EDGE-hdri-backdrop-94]
    public void ModeSwitch_And_ProjectionToggle_OneRebuildOnly()
    {
        ShowAndSpawn();
        spawner.Calls.Clear();
        config.Mode = DomeMode.Room;
        c.ApplyRebuild();
        c.Tick();
        Assert.Equal(new[] { "Spawn", "Remove" }, spawner.Calls);
        Assert.Equal(game.PlayerPosition!.Value.Y + 1.6f, spawner.Spawns[^1].Pos.Y, 4);
        spawner.Calls.Clear();
        config.Room.GroundProjection = false;
        c.ApplyRebuild();
        c.Tick();
        Assert.Equal(new[] { "Spawn", "Remove" }, spawner.Calls);
    }

    [Fact] // [AC-half-dome-9] [EDGE-half-dome-19] [EDGE-hdri-backdrop-82]
    public void ProjectionStatus_DescribesShape()
    {
        var d = DomeSettings.RoomDefaults();
        d.Bottom = DomeBottom.ImageFloor;
        Assert.Equal("Half dome on the floor with the image's floor; its horizon 1.6 above your feet.", d.ProjectionStatus(true));
        Assert.Equal("Floor at your feet; horizon 1.6 above it.", d.ProjectionStatus(halfDomeAvailable: false));
        Assert.False(d.ProjectionInactive);
        d.HeightOffset = 0.25f;
        Assert.False(d.ProjectionInactive);
        d.HeightOffset = 0.1f;
        Assert.True(d.ProjectionInactive);
        Assert.Equal("Inactive: the camera height (0.1) must be at least 0.25.", d.ProjectionStatus(true));
        d.HeightOffset = 10;
        Assert.True(d.ProjectionInactive);
        Assert.Equal("Inactive: the camera height (10) must be below the dome's height (10). Lower it or raise the radius.", d.ProjectionStatus(true));
        d.Bottom = DomeBottom.Open;
        Assert.True(d.ProjectionInactive);   // open, the camera height above the dome's top [EDGE-half-dome-23]
        d.HeightOffset = 1.6f;
        Assert.False(d.ProjectionInactive);
        Assert.Equal("Dome cut at the floor, the image's horizon 1.6 above your feet; the game's floor shows below.", d.ProjectionStatus(true));
        d.HeightOffset = 0f;
        Assert.False(d.ProjectionInactive);
        Assert.Equal("Half dome on the floor, the image's horizon at your feet; the game's floor shows below.", d.ProjectionStatus(true));
        Assert.True(d.IsProjectionInactive(halfDomeAvailable: false));   // kill switch off: an open entry is the legacy floor
        Assert.StartsWith("Inactive:", d.ProjectionStatus(halfDomeAvailable: false));
        d.GroundProjection = false;
        Assert.False(d.ProjectionInactive);
        Assert.StartsWith("Off:", d.ProjectionStatus(true));
    }

    // ---------------------------------------------------------------- half dome (docs/adr/0015)

    private (int Vertices, float MinY, float MaxV) SpawnedMesh()
    {
        var avfx = AvfxChunkReader.Parse(File.ReadAllBytes(penumbra.Current!.Values.Single(v => v.EndsWith(".avfx"))));
        var vdrw = avfx.Need("Modl").Need("VDrw").Data;
        float minY = float.MaxValue, maxV = float.MinValue;
        for (var o = 0; o < vdrw.Length; o += 36)
        {
            minY = Math.Min(minY, (float)BitConverter.ToHalf(vdrw, o + 2));
            maxV = Math.Max(maxV, (float)BitConverter.ToHalf(vdrw, o + 22));
        }
        return (vdrw.Length / 36, minY, maxV);
    }

    [Fact] // [AC-half-dome-1]
    public void RoomDefaults_BuildImageFloorDome()
    {
        config.Mode = DomeMode.Room;
        ShowAndSpawn();
        var (vertices, minY, _) = SpawnedMesh();
        Assert.Equal(9894, vertices);
        Assert.Equal(-0.16f, minY, 2);
        Assert.Equal(game.PlayerPosition!.Value.Y + 1.6f, spawner.Spawns[^1].Pos.Y, 4);
    }

    [Fact] // [AC-half-dome-2]
    public void OpenBottom_AtTheFeet_SpawnsAtFeet()
    {
        config.Mode = DomeMode.Room;
        config.Room.Bottom = DomeBottom.Open;
        config.Room.HeightOffset = 0f;
        ShowAndSpawn();
        var (vertices, minY, maxV) = SpawnedMesh();
        Assert.Equal(2425, vertices);
        Assert.Equal(0f, minY);
        Assert.Equal(0f, maxV);
        Assert.Equal(game.PlayerPosition!.Value.Y, spawner.Spawns[^1].Pos.Y, 4);
    }

    [Fact] // [AC-half-dome-12]
    public void OpenBottom_CameraHeight_CutAtTheFloor()
    {
        config.Mode = DomeMode.Room;
        config.Room.Bottom = DomeBottom.Open;   // the room default: camera height 1.6, radius 10
        ShowAndSpawn();
        var (vertices, minY, maxV) = SpawnedMesh();
        Assert.Equal(28 * 97, vertices);   // reference rows down to −7.5°, then the cut ring at −asin(0.16) ≈ −9.2°
        Assert.Equal(-0.16f, minY, 3);   // the rim on the floor: 1.6 − 10 × 0.16 = 0
        Assert.Equal(Math.Asin(0.16) / Math.PI, maxV, 3);
        Assert.Equal(game.PlayerPosition!.Value.Y + 1.6f, spawner.Spawns[^1].Pos.Y, 4);   // the horizon at eye level
    }

    [Fact] // [AC-half-dome-12]
    public void OpenBottom_HeightChange_RebuildsAndSpawnsAtNewHeight()
    {
        config.Mode = DomeMode.Room;
        config.Room.Bottom = DomeBottom.Open;
        ShowAndSpawn();
        var sets = penumbra.Sets.Count;
        config.Room.HeightOffset = 2.5f;
        c.ApplyHeight();
        c.Tick();
        Assert.True(penumbra.Sets.Count > sets);   // a new cut: a new file
        var (_, minY, _) = SpawnedMesh();
        Assert.Equal(-0.25f, minY, 3);
        Assert.Equal(game.PlayerPosition!.Value.Y + 2.5f, spawner.Spawns[^1].Pos.Y, 4);
    }

    [Fact] // [AC-half-dome-4] [EDGE-half-dome-19]
    public void KillSwitchOff_LegacyBytes()
    {
        foreach (var bottom in new[] { DomeBottom.ImageFloor, DomeBottom.Open })
        {
            var p = new FakePenumbra();
            var cfg = new Configuration { ImagePath = config.ImagePath, Mode = DomeMode.Room };
            cfg.Room.Bottom = bottom;
            var ctl = new BackdropController(new FakeSpawner(), p, new FakeGame(), new FakePreparer(cache), cache, cfg, log,
                                             run: f => f(), utcNow: () => now, halfDomeAvailable: false);
            Assert.False(ctl.HalfDomeAvailable);
            ctl.Show();
            ctl.Tick();
            var set = p.Sets[^1];
            var tex = set.Keys.First(k => !k.EndsWith(".avfx"));
            var expected = DomeAvfxBuilder.Build(new DomeAvfxParams(tex, 10, 1, cfg.HorizontalRepeat, cfg.VerticalRepeat, cfg.FlipHorizontal,
                                                                    cfg.Brightness, FloorY: 0.16f));
            Assert.Equal(expected, File.ReadAllBytes(set.Values.Single(v => v.EndsWith(".avfx"))));
        }
    }

    [Fact] // [EDGE-half-dome-19]
    public void KillSwitchOff_HidesBottomChoice()
    {
        Assert.True(c.HalfDomeAvailable);
        var off = new BackdropController(spawner, penumbra, game, preparer, cache, config, log, halfDomeAvailable: false);
        Assert.False(off.HalfDomeAvailable);   // the window draws the Bottom radios only when this is true
    }

    [Fact] // [EDGE-half-dome-3]
    public void Shape_HeightAboveDome()
    {
        var d = DomeSettings.RoomDefaults();
        d.Bottom = DomeBottom.ImageFloor;
        d.HeightOffset = 10;
        Assert.Equal(new DomeShapeChoice(DomeMeshKind.Sphere, null, 10), d.Shape(true));
        d.Bottom = DomeBottom.Open;
        Assert.Equal(new DomeShapeChoice(DomeMeshKind.Sphere, null, 10), d.Shape(true));   // above the top: the plain sphere, shown inactive
    }

    [Fact] // [EDGE-half-dome-4]
    public void Shape_LowHeight()
    {
        var d = DomeSettings.RoomDefaults();
        d.Bottom = DomeBottom.ImageFloor;
        foreach (var h in new[] { 0.1f, 0f, -0.15f })
        {
            d.HeightOffset = h;
            Assert.Equal(new DomeShapeChoice(DomeMeshKind.Sphere, null, h), d.Shape(true));
            Assert.StartsWith("Inactive: the camera height", d.ProjectionStatus(true));
            Assert.EndsWith("must be at least 0.25.", d.ProjectionStatus(true));
        }
        d.HeightOffset = 0.25f;
        Assert.Equal(DomeMeshKind.ImageFloor, d.Shape(true).Kind);
        Assert.Equal(DomeMeshKind.LegacyFloor, d.Shape(false).Kind);
    }

    [Theory] // [EDGE-half-dome-5]
    [InlineData(0.5f)]
    [InlineData(2f)]
    public void VerticalScale_FloorAtWorldHeight(float vs)
    {
        var d = DomeSettings.RoomDefaults();
        d.VerticalScale = vs;
        Assert.Equal(1.6f, d.FloorY()!.Value * d.Radius * vs, 4);
    }

    [Fact] // [EDGE-half-dome-13]
    public void HeightRelease_OpenBottom_RespawnsWithoutRebuild()
    {
        config.Mode = DomeMode.Room;
        config.Room.Bottom = DomeBottom.Open;
        config.Room.HeightOffset = 0f;
        ShowAndSpawn();
        var sets = penumbra.Sets.Count;
        var avfx = spawner.Spawns[^1].Path;
        spawner.Calls.Clear();
        config.Room.HeightOffset = -0.1f;   // still at or below the feet: the same uncut mesh
        c.ApplyHeight();
        Assert.Equal(new[] { "Spawn", "Remove" }, spawner.Calls);
        Assert.Equal(avfx, spawner.Spawns[^1].Path);
        Assert.Equal(sets, penumbra.Sets.Count);
        Assert.Equal(game.PlayerPosition!.Value.Y, spawner.Spawns[^1].Pos.Y, 4);
    }

    [Fact] // [EDGE-half-dome-22]
    public void FailedRebuildThenYaw_KeepsBuiltCentre()
    {
        config.Mode = DomeMode.Room;
        ShowAndSpawn();
        var avfx = spawner.Spawns[^1].Path;
        config.Room.Bottom = DomeBottom.Open;
        config.Room.HeightOffset = 3f;   // the live height (the open bottom's centre) isn't the built centre
        penumbra.SetSucceeds = false;
        c.ApplyRebuild();   // refused: the image-floor dome stays shown
        Assert.Equal(BackdropState.Shown, c.State);
        config.Room.YawDegrees = 45;
        c.ApplyPlacement();
        Assert.Equal(avfx, spawner.Spawns[^1].Path);
        Assert.Equal(game.PlayerPosition!.Value.Y + 1.6f, spawner.Spawns[^1].Pos.Y, 4);   // its built centre, not the live 3
    }

    [Fact] // [EDGE-half-dome-22]
    public void FailedHeightRebuild_ImageFloorKeepsBuiltCentre()
    {
        config.Mode = DomeMode.Room;
        ShowAndSpawn();
        var avfx = spawner.Spawns[^1].Path;
        config.Room.HeightOffset = 2.5f;
        penumbra.SetSucceeds = false;
        c.ApplyHeight();   // a new floor: rebuild, refused
        config.Room.YawDegrees = 45;
        c.ApplyPlacement();
        Assert.Equal(avfx, spawner.Spawns[^1].Path);
        Assert.Equal(game.PlayerPosition!.Value.Y + 1.6f, spawner.Spawns[^1].Pos.Y, 4);   // the file's floor is baked for 1.6
    }

    [Fact] // [EDGE-half-dome-22]
    public void SphereYaw_UsesLiveHeight()
    {
        config.Sky.GroundProjection = false;
        ShowAndSpawn();
        config.Sky.HeightOffset = 7;
        config.Sky.YawDegrees = 30;
        c.ApplyPlacement();
        Assert.Equal(game.PlayerPosition!.Value.Y + 7, spawner.Spawns[^1].Pos.Y, 4);
    }

    [Fact] // [EDGE-half-dome-21]
    public void BuildFailure_ReportsWriteFailed()
    {
        config.Sky.Radius = float.NaN;   // past Clamp, as a corrupted value would be: the builder's guard throws
        c.Show();
        c.Tick();
        Assert.Equal(MessageKey.WriteFailed, c.Status.Message.Key);
        Assert.Empty(penumbra.Sets);
        Assert.Empty(Directory.Exists(cache.Root) ? Directory.GetFiles(cache.Root, "*.avfx", SearchOption.AllDirectories) : []);
    }

    private BackdropController WithBundled(FakeBundled bundled) =>
        new(spawner, penumbra, game, preparer, cache, config, log, run: f => f(), utcNow: () => now, bundled: bundled);

    [Fact] // [AC-hdri-backdrop-13]
    public void Show_Bundled_RegistersDownloadedFileDirectly_WithLoadingStatus()
    {
        var bdir = dir.File("bundled");
        Directory.CreateDirectory(bdir);
        var bundled = new FakeBundled(bdir);
        File.WriteAllBytes(bundled.PathOf("moon"), [1]);
        var ctl = WithBundled(bundled);
        config.ImagePath = "bundled:moon";
        preparer.Gate = new TaskCompletionSource<PreparedTexture>();
        ctl.Show();
        Assert.Equal(BackdropState.Preparing, ctl.State);
        Assert.Equal(MessageKey.LoadingBundled, ctl.Status.Message.Key);
        Assert.Equal("Loading Moon…", ctl.Status.Message.Text);
        var tex = new PreparedTexture("ae1bb9ba8d66dc58", bundled.PathOf("moon"), CacheStore.TextureGamePath("ae1bb9ba8d66dc58"), 8192, 4096,
                                      Milieu.Imaging.ImageKind.Jpeg, [], Preconverted: true);
        preparer.Gate.SetResult(tex);
        ctl.Tick();
        Assert.Equal(bundled.PathOf("moon"), penumbra.Current![tex.GamePath]);
        ctl.Tick();
        Assert.Equal(BackdropState.Shown, ctl.State);
    }

    [Fact] // [EDGE-hdri-backdrop-61]
    public void Show_BundledNotDownloaded_IsNoOpWithMessage()
    {
        var bundled = new FakeBundled(dir.File("bundled"));
        var ctl = WithBundled(bundled);
        config.ImagePath = "bundled:forest";
        ctl.Show();
        Assert.Equal(0, preparer.Calls);
        Assert.Equal(BackdropState.Hidden, ctl.State);
        Assert.Equal("Forest isn't downloaded yet.", ctl.Status.Message.Text);
    }

    [Fact] // [EDGE-hdri-backdrop-62]
    public void BundledCorrupt_RegistersNothing()
    {
        config.ImagePath = "bundled:moon";
        preparer.Throw = new MilieuException(StatusMessage.Of(MessageKey.BundledCorrupt, ("name", "Moon")));
        c.Show();
        c.Tick();
        Assert.Empty(penumbra.Sets);
        Assert.Empty(spawner.Spawns);
        Assert.Equal(MessageKey.BundledCorrupt, c.Status.Message.Key);
    }

    [Fact] // [EDGE-hdri-backdrop-77]
    public void ConversionSettingChange_DebouncedReconvert()
    {
        config.ImagePath = dir.File("mine.jpg");
        ShowAndSpawn();
        var calls = preparer.Calls;
        // Three changes within 500 ms → one re-run, 500 ms after the last.
        c.RequestReconvert(); now += TimeSpan.FromMilliseconds(200);
        c.RequestReconvert(); now += TimeSpan.FromMilliseconds(200);
        c.RequestReconvert();
        c.Tick();
        Assert.Equal(calls, preparer.Calls);
        now += TimeSpan.FromMilliseconds(499); c.Tick();
        Assert.Equal(calls, preparer.Calls);
        now += TimeSpan.FromMilliseconds(2); c.Tick();
        Assert.Equal(calls + 1, preparer.Calls);

        // Hidden → nothing; bundled → nothing.
        c.Hide();
        c.RequestReconvert(); now += TimeSpan.FromSeconds(1); c.Tick();
        Assert.Equal(calls + 1, preparer.Calls);
        config.ImagePath = "bundled:moon";
        c.RequestReconvert(); now += TimeSpan.FromSeconds(1); c.Tick();
        Assert.Equal(calls + 1, preparer.Calls);
    }

    [Fact] // [EDGE-hdri-backdrop-77]
    public void ConversionSettingChange_WhilePreparingOrAwaiting_RestartsLatestWins()
    {
        config.ImagePath = dir.File("mine.jpg");
        preparer.Gate = new TaskCompletionSource<PreparedTexture>();
        c.Show();
        var first = preparer.LastToken;
        var firstGate = preparer.Gate;
        preparer.Gate = null;
        c.RequestReconvert();
        now += TimeSpan.FromMilliseconds(600);
        c.Tick();                                        // debounced Show(): the running job is cancelled, a new one starts
        Assert.True(first.IsCancellationRequested);
        Assert.Equal(2, preparer.Calls);
        firstGate.SetResult(FakePreparer.Make(cache, "x", "aaaaaaaaaaaaaaaa"));
        c.Tick(); c.Tick();
        Assert.DoesNotContain(penumbra.Current!.Keys, k => k.Contains("aaaaaaaaaaaaaaaa"));   // only the latest registers

        // The same while waiting for Penumbra.
        penumbra.ResolveWorks = false;
        config.Sky.Radius = 4000;
        c.ApplyRebuild();
        Assert.Equal(BackdropState.AwaitingRedirect, c.State);
        c.RequestReconvert();
        now += TimeSpan.FromMilliseconds(600);
        c.Tick();
        Assert.Equal(3, preparer.Calls);
    }

    [Fact] // [AC-hdri-backdrop-3] [EDGE-hdri-backdrop-84]
    public void HeightRelease_DuringPendingRebuild_ComparesPendingFloor()
    {
        config.Mode = DomeMode.Room;          // r 10, h 1.6 → floor 0.16
        ShowAndSpawn();
        penumbra.ResolveWorks = false;
        config.Room.Radius = 20;              // pending rebuild with floor 0.08
        c.ApplyRebuild();
        Assert.Equal(BackdropState.AwaitingRedirect, c.State);
        var sets = penumbra.Sets.Count;
        config.Room.HeightOffset = 3.2f;      // floor back to 0.16 = the SHOWN floor, but not the pending one
        c.ApplyHeight();
        Assert.Equal(sets + 1, penumbra.Sets.Count);   // rebuilt for the new floor, not a no-op placement
        penumbra.ResolveWorks = true;
        c.Tick();
        Assert.Equal(game.PlayerPosition!.Value.Y + 3.2f, spawner.Spawns[^1].Pos.Y, 4);
        Assert.Equal(0.16f, SpawnedFloorY(), 2);
    }

    // ---------------------------------------------------------------- scene lighting: the dome as drawn (Lit), Hidden

    private static float Rad(float deg) => deg * MathF.PI / 180f;

    [Fact] // [AC-scene-lighting-1]
    public void Lit_SetOnCommit_CarriesTextureImageBuildAndSpawnYaw()
    {
        config.FlipHorizontal = true;
        config.HorizontalRepeat = 1.5f;
        config.VerticalRepeat = 0.75f;
        config.Sky.VerticalScale = 0.5f;
        config.Sky.YawDegrees = 30;
        penumbra.ResolveWorks = false;
        c.Show();
        c.Tick();
        Assert.Equal(BackdropState.AwaitingRedirect, c.State);
        Assert.Null(c.Lit);                                  // nothing drawn yet
        penumbra.ResolveWorks = true;
        c.Tick();
        var lit = Assert.IsType<Milieu.Lighting.LitBackdrop>(c.Lit);
        Assert.Equal(config.ImagePath, lit.ImagePath);
        Assert.Equal(new Milieu.Lighting.DomeView(Rad(30), true, 0.5f, 1.5f, 0.75f), lit.View);
        Assert.Equal(spawner.Spawns[^1].Yaw, lit.View.YawRadians);

        // Settings edited but not yet applied don't move the lights: Lit is what is drawn, not the config.
        config.Sky.YawDegrees = 90;
        config.HorizontalRepeat = 3f;
        config.Sky.VerticalScale = 2f;
        Assert.Equal(new Milieu.Lighting.DomeView(Rad(30), true, 0.5f, 1.5f, 0.75f), c.Lit!.View);
        // A rebuild commits the new build values (and respawns at the current yaw).
        c.ApplyRebuild();
        Assert.Equal(1.5f, c.Lit!.View.URepeat);               // still the old dome until the new one is drawn
        c.Tick();
        Assert.Equal(new Milieu.Lighting.DomeView(Rad(90), true, 2f, 3f, 0.75f), c.Lit!.View);
    }

    [Fact] // [AC-scene-lighting-1]
    public void Lit_YawUpdatedOnApplyPlacement()
    {
        ShowAndSpawn();
        Assert.Equal(0f, c.Lit!.View.YawRadians);
        config.Sky.YawDegrees = -120;
        c.ApplyPlacement();
        Assert.Equal(Rad(-120), c.Lit!.View.YawRadians, 1e-6f);
        Assert.Equal(spawner.Spawns[^1].Yaw, c.Lit!.View.YawRadians);
    }

    [Fact] // [AC-scene-lighting-2]
    public void Hide_RaisesHidden()
    {
        var hidden = 0;
        c.Hidden += () => hidden++;
        ShowAndSpawn();
        c.Hide();
        Assert.Equal(1, hidden);
        ShowAndSpawn();
        c.OnLogout();
        Assert.Equal(2, hidden);
        ShowAndSpawn();
        c.OnPenumbraDisposed();
        Assert.Equal(3, hidden);
        c.Teardown();
        Assert.Equal(4, hidden);
    }

    public static TheoryData<string> LitEnders => new() { "Hide", "DeadHandle", "NotReady", "PenumbraDisposed", "TerritoryChanged", "Logout", "Teardown" };

    [Theory] // [AC-scene-lighting-2] [EDGE-scene-lighting-21]
    [MemberData(nameof(LitEnders))]
    public void Lit_NullAfter(string what)
    {
        var h = ShowAndSpawn();
        Assert.NotNull(c.Lit);
        switch (what)
        {
            case "Hide": c.Hide(); break;
            case "DeadHandle": spawner.GameFrees(h); c.Tick(); break;
            case "NotReady": game.Ready = false; c.Tick(); break;
            case "PenumbraDisposed": c.OnPenumbraDisposed(); break;
            case "TerritoryChanged": c.OnTerritoryChanged(); break;
            case "Logout": c.OnLogout(); break;
            case "Teardown": c.Teardown(); break;
        }
        Assert.Null(c.Lit);
    }

    [Fact] // [EDGE-scene-lighting-39]
    public void YawChangedWhileSuspended_Respawn_LitHasNewYaw()
    {
        ShowAndSpawn();
        c.OnTerritoryChanged();
        Assert.Equal(BackdropState.Suspended, c.State);
        Assert.Null(c.Lit);
        config.Sky.YawDegrees = 45;                          // saved while suspended: applies on the next spawn
        Ticks(BackdropController.RespawnDelayFrames);
        Assert.Equal(BackdropState.Shown, c.State);
        Assert.Equal(Rad(45), c.Lit!.View.YawRadians, 1e-6f);
        Assert.Equal(spawner.Spawns[^1].Yaw, c.Lit!.View.YawRadians);
    }

    [Fact] // [EDGE-scene-lighting-41]
    public void ShowBWhileAShown_RebuildMidConversion_ThenBFaults_LitStaysA()
    {
        var a = config.ImagePath!;
        ShowAndSpawn();
        Assert.Equal(a, c.Lit!.ImagePath);

        config.ImagePath = dir.File("b.hdr");
        preparer.Gate = new TaskCompletionSource<PreparedTexture>();
        c.Show();
        Assert.Equal(BackdropState.Preparing, c.State);
        c.ApplyRebuild();                                    // mid-conversion: registers nothing today
        c.Tick();
        Assert.Equal(a, c.Lit!.ImagePath);

        preparer.Gate.SetException(new MilieuException(StatusMessage.Of(MessageKey.DecodeFailed, ("file", "b.hdr"))));
        c.Tick();
        Assert.Equal(BackdropState.Shown, c.State);          // B failed; A still drawn
        Assert.Equal(a, c.Lit!.ImagePath);

        var spawns = spawner.Spawns.Count;
        config.HorizontalRepeat = 3f;
        c.ApplyRebuild();                                    // rebuilds A's texture with the new repeat
        c.Tick();
        Assert.Equal(spawns + 1, spawner.Spawns.Count);      // committed
        Assert.Equal(3f, c.Lit!.View.URepeat);
        Assert.Equal(a, c.Lit!.ImagePath);                   // the texture binds the path, not the request
    }

    [Fact] // [EDGE-scene-lighting-41]
    public void TextureImagePath_SetOnlyWhenTextureAssigned()
    {
        var a = config.ImagePath!;
        ShowAndSpawn();
        config.ImagePath = dir.File("b.hdr");
        preparer.Gate = new TaskCompletionSource<PreparedTexture>();
        c.Show();
        preparer.Gate.SetCanceled();                         // the job is cancelled: no texture assigned
        c.Tick();
        Assert.Equal(BackdropState.Shown, c.State);
        c.ApplyRebuild();
        c.Tick();
        Assert.Equal(a, c.Lit!.ImagePath);

        // A job that completes does bind its own image.
        var b = config.ImagePath!;
        preparer.Gate = null;
        c.Show();
        c.Tick();
        c.Tick();
        Assert.Equal(b, c.Lit!.ImagePath);
    }
    [Theory] // [AC-per-backdrop-settings-5]
    [InlineData(true)]
    [InlineData(false)]
    public void ShowAndHide_ClearPendingReconvert(bool show)
    {
        var (c, preparer, now) = PerBackdropHarness();
        c.Show(); c.Tick(); c.Tick();
        var calls = preparer.Calls;
        c.RequestReconvert();
        if (show) c.Show(); else c.Hide();
        var after = preparer.Calls;
        for (var i = 0; i < 10; i++) { now.Value += TimeSpan.FromMilliseconds(200); c.Tick(); }
        Assert.Equal(after, preparer.Calls);   // the queued reconvert never runs
        Assert.Equal(show ? calls + 1 : calls, after);
    }

    private sealed class Clock { public DateTime Value = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc); }

    private (BackdropController, KeyedPreparer, Clock) PerBackdropHarness()
    {
        var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "milieu-pb-" + Guid.NewGuid().ToString("N")[..8]);
        var cache = new CacheStore(System.IO.Path.Combine(root, "cache"));
        var prep = new KeyedPreparer(cache);
        var clock = new Clock();
        var cfg = new Configuration { ImagePath = System.IO.Path.Combine(root, "pano.hdr") };
        var ctl = new BackdropController(new FakeSpawner(), new FakePenumbra(), new FakeGame(), prep, cache, cfg, new FakeLog(),
                                         run: f => f(), utcNow: () => clock.Value);
        return (ctl, prep, clock);
    }
}
