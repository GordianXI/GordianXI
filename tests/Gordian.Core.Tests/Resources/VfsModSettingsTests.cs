// tests/Gordian.Core.Tests/Resources/VfsModSettingsTests.cs
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Gordian.Core.Resources.Vfs;
using Xunit;

namespace Gordian.Core.Tests.Resources
{
    /// <summary>
    /// The Mods settings page's Core side (#382): listing the packs with their file counts, saving the switches and the
    /// order to <c>vfs.json</c> (which reloads), and the <c>hotReload</c> switch taking effect without a restart.
    /// </summary>
    public sealed class VfsModSettingsTests : IDisposable
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
        private readonly string _root;
        private readonly string _game;
        private readonly string _resources;
        private readonly string _dats;
        private readonly string _assets;

        public VfsModSettingsTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "gordian_vfs_mods_" + Guid.NewGuid().ToString("N"));
            _game = Path.Combine(_root, "game");
            _resources = Path.Combine(_root, "resources");
            _dats = Path.Combine(_resources, "dats");
            _assets = Path.Combine(_resources, "assets");
            Directory.CreateDirectory(Path.Combine(_game, "ROM", "1"));
            Directory.CreateDirectory(_dats);
            Directory.CreateDirectory(_assets);
            File.WriteAllText(Path.Combine(_game, "ROM", "1", "1.DAT"), "base");
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private string ConfigPath => Path.Combine(_resources, VirtualFileSystem.ConfigFileName);

        private void MakeDatPack(string id, string content, int extraFiles = 0)
        {
            string dir = Path.Combine(_dats, id, "ROM", "1");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "1.DAT"), content);
            for (int i = 0; i < extraFiles; i++)
            {
                File.WriteAllText(Path.Combine(dir, $"{i + 10}.DAT"), "x");
            }
            File.WriteAllText(Path.Combine(dir, "desktop.ini"), "ignored");
        }

        private void WriteConfig(bool hotReload, params (string Id, bool Enabled, int Priority)[] dats)
        {
            string entries = string.Join(",", dats.Select(d =>
                $"{{ \"id\": \"{d.Id}\", \"enabled\": {(d.Enabled ? "true" : "false")}, \"priority\": {d.Priority} }}"));
            File.WriteAllText(ConfigPath,
                $"{{ \"version\": 1, \"enabled\": true, \"hotReload\": {(hotReload ? "true" : "false")}, \"dats\": [ {entries} ], \"assets\": [] }}");
        }

        private static string ReadResolved(VirtualFileSystem vfs) =>
            vfs.TryResolveDat("ROM/1/1.DAT", out var asset) && asset != null ? asset.ReadAllText() : "<missing>";

        private static async Task<bool> WaitUntilAsync(Func<bool> condition)
        {
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < Timeout)
            {
                if (condition()) return true;
                await Task.Delay(50, TestContext.Current.CancellationToken);
            }
            return condition();
        }

        [Fact]
        public void ApplySettings_SetsTheSwitches_AndRenumbersFromTheOrder()
        {
            var config = new VfsConfig
            {
                Dats =
                {
                    new VfsPackEntry { Id = "A", Enabled = true, Priority = 100 },
                    new VfsPackEntry { Id = "B", Enabled = false, Priority = 50 },
                    new VfsPackEntry { Id = "C", Enabled = true, Priority = 20 },
                },
            };

            // B moved to the top and switched on, A switched off; C (discovered since the page opened) left out.
            config.ApplySettings(new VfsSettings(false, false,
                [new VfsPackChoice("b", true), new VfsPackChoice("A", false), new VfsPackChoice("Gone", true)], []));

            Assert.False(config.Enabled);
            Assert.False(config.HotReload);
            Assert.Equal(["B", "A", "C"], config.Dats.Select(d => d.Id));
            Assert.Equal([30, 20, 10], config.Dats.Select(d => d.Priority));
            Assert.Equal([true, false, true], config.Dats.Select(d => d.Enabled));
        }

        [Fact]
        public void GetPacks_ListsEveryPackHighestFirst_WithItsFileCount()
        {
            MakeDatPack("Low", "low", extraFiles: 2);
            MakeDatPack("High", "high");
            Directory.CreateDirectory(Path.Combine(_assets, "Hd", "models"));
            File.WriteAllText(Path.Combine(_assets, "Hd", "models", "a.glb"), "glb");
            WriteConfig(false, ("Low", false, 10), ("High", true, 90), ("Missing", true, 50));

            using var vfs = new VirtualFileSystem(_game, _resources);
            var packs = vfs.GetPacks();

            var dats = packs.Where(p => p.Kind == VfsPackKind.Dat).ToList();
            Assert.Equal(["High", "Missing", "Low"], dats.Select(p => p.Id));
            Assert.Equal(1, dats[0].FileCount);        // desktop.ini is not counted
            Assert.True(dats[0].IsMounted);
            Assert.False(dats[1].IsPresent);
            Assert.False(dats[1].IsMounted);
            Assert.Equal(3, dats[2].FileCount);        // counted on disk though it is switched off
            Assert.False(dats[2].IsMounted);

            var asset = Assert.Single(packs, p => p.Kind == VfsPackKind.Asset);
            Assert.Equal("Hd", asset.Id);
            Assert.False(asset.Enabled);               // discovered, so listed switched off
            Assert.Equal(1, asset.FileCount);
        }

        [Fact]
        public void SaveSettings_WithHotReloadOn_TogglingAndReordering_WritesVfsJson_AndReloads()
        {
            MakeDatPack("A", "a");
            MakeDatPack("B", "b");
            WriteConfig(true, ("A", true, 20), ("B", false, 10));

            using var vfs = new VirtualFileSystem(_game, _resources);
            Assert.Equal("a", ReadResolved(vfs));
            int reloads = 0;
            vfs.OnReloaded += () => reloads++;

            // Switch B on and move it above A.
            Assert.True(vfs.SaveSettings(new VfsSettings(true, true, [new VfsPackChoice("B", true), new VfsPackChoice("A", true)], [])));

            Assert.Equal(1, reloads);
            Assert.False(vfs.IsReloadPending);
            Assert.Equal("b", ReadResolved(vfs));
            var saved = VfsConfig.LoadOrCreate(ConfigPath);
            Assert.Equal(["B", "A"], saved.Dats.Select(d => d.Id));
            Assert.All(saved.Dats, d => Assert.True(d.Enabled));
            Assert.True(saved.Dats[0].Priority > saved.Dats[1].Priority);

            // Switch both off: the game's own file again.
            Assert.True(vfs.SaveSettings(new VfsSettings(true, true, [new VfsPackChoice("B", false), new VfsPackChoice("A", false)], [])));
            Assert.Equal("base", ReadResolved(vfs));
            Assert.Empty(vfs.ActiveDatPacks);
        }

        [Fact]
        public void SaveSettings_WithHotReloadOff_WritesVfsJson_ButWaitsForAReload()
        {
            MakeDatPack("A", "a");
            MakeDatPack("B", "b");
            WriteConfig(false, ("A", true, 20), ("B", false, 10));
            using var vfs = new VirtualFileSystem(_game, _resources);
            int reloads = 0;
            vfs.OnReloaded += () => reloads++;

            Assert.True(vfs.SaveSettings(new VfsSettings(false, false, [new VfsPackChoice("B", true), new VfsPackChoice("A", true)], [])));

            Assert.Equal(0, reloads);
            Assert.True(vfs.IsReloadPending);
            Assert.Equal("a", ReadResolved(vfs));          // still mounted as before
            Assert.True(vfs.IsEnabled);
            Assert.False(vfs.SavedEnabled);
            var saved = VfsConfig.LoadOrCreate(ConfigPath);
            Assert.False(saved.Enabled);
            Assert.Equal(["B", "A"], saved.Dats.Select(d => d.Id));

            // The page lists what vfs.json holds, with what is mounted now.
            var dats = vfs.GetPacks().Where(p => p.Kind == VfsPackKind.Dat).ToList();
            Assert.Equal(["B", "A"], dats.Select(p => p.Id));
            Assert.All(dats, p => Assert.True(p.Enabled));
            Assert.False(dats[0].IsMounted);
            Assert.True(dats[1].IsMounted);

            vfs.Reload();                                    // Reload DATs
            Assert.Equal(1, reloads);
            Assert.False(vfs.IsReloadPending);
            Assert.False(vfs.IsEnabled);
            Assert.Equal("base", ReadResolved(vfs));
        }

        [Fact]
        public void SaveSettings_WithHotReloadOff_AndTheSameMounts_IsNotPending()
        {
            MakeDatPack("A", "a");
            MakeDatPack("B", "b");
            WriteConfig(false, ("A", true, 20), ("B", false, 10));
            using var vfs = new VirtualFileSystem(_game, _resources);

            // B (off) moved above A: nothing would mount differently.
            Assert.True(vfs.SaveSettings(new VfsSettings(true, false, [new VfsPackChoice("B", false), new VfsPackChoice("A", true)], [])));
            Assert.False(vfs.IsReloadPending);
            Assert.Equal(["B", "A"], vfs.GetPacks().Select(p => p.Id));
        }

        [Fact]
        public void SaveSettings_VfsSwitchedOff_ReadsTheGameInstallOnly()
        {
            MakeDatPack("A", "a");
            WriteConfig(false, ("A", true, 10));
            using var vfs = new VirtualFileSystem(_game, _resources);

            Assert.True(vfs.SaveSettings(new VfsSettings(false, true, [new VfsPackChoice("A", true)], [])));

            Assert.False(vfs.IsEnabled);
            Assert.Equal("base", ReadResolved(vfs));
            Assert.False(VfsConfig.LoadOrCreate(ConfigPath).Enabled);
        }

        [Fact]
        public void SaveSettings_WithNoResourcesFolder_SavesNothing()
        {
            using var vfs = new VirtualFileSystem();
            Assert.False(vfs.SaveSettings(new VfsSettings(true, true, [], [])));
        }

        [Fact]
        public void HotReloadSwitch_TakesEffectOnSave_WithoutARestart()
        {
            MakeDatPack("A", "a");
            WriteConfig(false, ("A", true, 10));
            using var vfs = new VirtualFileSystem(_game, _resources);
            Assert.False(vfs.IsHotReloadActive);

            Assert.True(vfs.SaveSettings(new VfsSettings(true, true, [new VfsPackChoice("A", true)], [])));
            Assert.True(vfs.HotReload);
            Assert.True(vfs.IsHotReloadActive);

            Assert.True(vfs.SaveSettings(new VfsSettings(true, false, [new VfsPackChoice("A", true)], [])));
            Assert.False(vfs.HotReload);
            Assert.False(vfs.IsHotReloadActive);
            Assert.False(vfs.IsReloadPending);              // only the switch changed
            Assert.Equal("a", ReadResolved(vfs));
        }

        [Fact]
        public void HotReloadSwitchedOnByHand_StartsOnTheNextReload()
        {
            WriteConfig(false);
            using var vfs = new VirtualFileSystem(_game, _resources);
            Assert.False(vfs.IsHotReloadActive);

            WriteConfig(true);
            vfs.Reload(); // Reload DATs / /reloaddats
            Assert.True(vfs.IsHotReloadActive);
        }

        [Fact]
        public async Task HotReloadSwitchedOffByHand_StopsTheWatcherWithoutARestart()
        {
            MakeDatPack("A", "a");
            WriteConfig(true, ("A", false, 10));
            using var vfs = new VirtualFileSystem(_game, _resources);
            Assert.True(vfs.IsHotReloadActive);

            // The running watcher sees this save, reloads, and the reload stops it.
            WriteConfig(false, ("A", true, 10));
            Assert.True(await WaitUntilAsync(() => !vfs.IsHotReloadActive), "hot reload still running after it was switched off");
            Assert.Equal("a", ReadResolved(vfs));

            // Off now: a further edit is not picked up until a reload.
            WriteConfig(false, ("A", false, 10));
            await Task.Delay(1000, TestContext.Current.CancellationToken);
            Assert.Equal("a", ReadResolved(vfs));
            vfs.Reload();
            Assert.Equal("base", ReadResolved(vfs));
        }
    }
}
