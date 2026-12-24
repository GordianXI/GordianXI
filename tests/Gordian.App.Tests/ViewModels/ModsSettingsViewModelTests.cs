// tests/Gordian.App.Tests/ViewModels/ModsSettingsViewModelTests.cs
using System;
using System.IO;
using System.Linq;
using Gordian.App.ViewModels;
using Gordian.Core.Resources.Vfs;
using Xunit;

namespace Gordian.App.Tests.ViewModels
{
    /// <summary>The Mods tab (#382) on a real VFS in a temp folder: listing, toggling, reordering, Save and Discard.</summary>
    public sealed class ModsSettingsViewModelTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "GordianXI.ModsTab." + Guid.NewGuid().ToString("N"));
        private readonly string _resources;
        private readonly VirtualFileSystem _vfs;

        public ModsSettingsViewModelTests()
        {
            string game = Path.Combine(_root, "game");
            _resources = Path.Combine(_root, "resources");
            Directory.CreateDirectory(Path.Combine(game, "ROM", "1"));
            File.WriteAllText(Path.Combine(game, "ROM", "1", "1.DAT"), "base");
            foreach (var id in new[] { "A", "B", "C" })
            {
                string dir = Path.Combine(_resources, "dats", id, "ROM", "1");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "1.DAT"), id);
            }
            Directory.CreateDirectory(Path.Combine(_resources, "assets"));
            File.WriteAllText(Path.Combine(_resources, VirtualFileSystem.ConfigFileName), """
                { "version": 1, "enabled": true, "hotReload": false,
                  "dats": [ { "id": "A", "enabled": true, "priority": 30 },
                            { "id": "B", "enabled": false, "priority": 20 },
                            { "id": "C", "enabled": false, "priority": 10 } ],
                  "assets": [] }
                """);
            _vfs = new VirtualFileSystem(game, _resources);
        }

        public void Dispose()
        {
            _vfs.Dispose();
            try
            {
                if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
            }
            catch (IOException) { }
        }

        private ModsSettingsViewModel Page()
        {
            var page = new ModsSettingsViewModel(() => _vfs, action => action());
            page.IsPageShown = true;
            return page;
        }

        private string Resolved() => _vfs.TryResolveDat("ROM/1/1.DAT", out var asset) && asset != null ? asset.ReadAllText() : "<missing>";

        private VfsConfig Saved()
        {
            VfsConfig.Load(Path.Combine(_resources, VirtualFileSystem.ConfigFileName), out var config);
            return config;
        }

        [Fact]
        public void ShowingThePage_ListsThePacksInPriorityOrder()
        {
            var page = Page();

            Assert.True(page.HasResources);
            Assert.Equal(["A", "B", "C"], page.DatPacks.Select(r => r.Id));
            Assert.Equal([1, 2, 3], page.DatPacks.Select(r => r.Position));
            Assert.Equal("1 file", page.DatPacks[0].FileCountText);
            Assert.Equal("in use", page.DatPacks[0].StateText);
            Assert.Equal("not in use", page.DatPacks[1].StateText);
            Assert.False(page.DatPacks[0].CanMoveUp);
            Assert.False(page.DatPacks[2].CanMoveDown);
            Assert.True(page.NoAssetPacks);
            Assert.False(page.IsDirty);
            Assert.False(page.SaveCommand.CanExecute(null));
        }

        [Fact]
        public void ToggleAndReorder_ThenSave_WithHotReloadOn_WritesVfsJsonAndReloads()
        {
            var page = Page();
            page.HotReload = true;

            page.DatPacks[2].Enabled = true;                 // C on
            page.DatPacks[2].MoveUpCommand.Execute(null);    // C above B
            page.DatPacks[1].MoveUpCommand.Execute(null);    // C above A
            Assert.Equal(["C", "A", "B"], page.DatPacks.Select(r => r.Id));
            Assert.True(page.IsDirty);
            Assert.Equal("A", Resolved());                   // nothing changes before Save
            Assert.True(page.SaveCommand.CanExecute(null));

            page.SaveCommand.Execute(null);

            Assert.False(page.IsDirty);
            Assert.Contains("Saved vfs.json", page.StatusText, StringComparison.Ordinal);
            Assert.Equal("C", Resolved());
            var saved = Saved();
            Assert.Equal(["C", "A", "B"], saved.Dats.Select(d => d.Id));
            Assert.Equal([true, true, false], saved.Dats.Select(d => d.Enabled));
            Assert.Equal([30, 20, 10], saved.Dats.Select(d => d.Priority));
            Assert.Equal(["C", "A", "B"], page.DatPacks.Select(r => r.Id));
            Assert.Equal("in use", page.DatPacks[0].StateText);
            Assert.False(page.IsReloadPending);
        }

        /// <summary>Reload DATs says when it kept the old settings because <c>vfs.json</c> could not be used (#1621).</summary>
        [Fact]
        public void ReloadDats_SaysWhenVfsJsonCouldNotBeUsed()
        {
            var page = Page();
            string config = Path.Combine(_resources, VirtualFileSystem.ConfigFileName);
            string good = File.ReadAllText(config);

            using (new FileStream(config, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                page.ReloadDatsCommand.Execute(null);
            }
            Assert.Contains("vfs.json could not be read, so the mod settings are unchanged for now; it is tried again", page.StatusText, StringComparison.Ordinal);

            File.WriteAllText(config, "{ \"dats\": [");
            page.ReloadDatsCommand.Execute(null);
            Assert.Contains("vfs.json has a mistake in it, so the mod settings are unchanged", page.StatusText, StringComparison.Ordinal);
            Assert.Equal("A", Resolved());

            File.WriteAllText(config, good);
            page.ReloadDatsCommand.Execute(null);
            Assert.StartsWith("DATs reloaded", page.StatusText, StringComparison.Ordinal);
            Assert.DoesNotContain("unchanged", page.StatusText, StringComparison.Ordinal);
        }

        /// <summary>
        /// A Save that fails because <c>vfs.json</c> cannot be written (read-only) or even read (locked by another
        /// program) keeps the edits, so pressing Save again writes them (#1631).
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Save_ThatFails_KeepsTheEdits_SoItCanBePressedAgain(bool locked)
        {
            string config = Path.Combine(_resources, VirtualFileSystem.ConfigFileName);
            var page = Page();
            page.HotReload = true;
            page.DatPacks[2].Enabled = true;                 // C on
            page.DatPacks[2].MoveUpCommand.Execute(null);    // C above B
            page.DatPacks[1].MoveUpCommand.Execute(null);    // C above A

            if (locked)
            {
                using (new FileStream(config, FileMode.Open, FileAccess.Read, FileShare.None)) page.SaveCommand.Execute(null);
            }
            else
            {
                File.SetAttributes(config, FileAttributes.ReadOnly);
                page.SaveCommand.Execute(null);
                File.SetAttributes(config, FileAttributes.Normal);
            }

            Assert.Contains("Could not save vfs.json", page.StatusText, StringComparison.Ordinal);
            Assert.True(page.HotReload);
            Assert.Equal(["C", "A", "B"], page.DatPacks.Select(r => r.Id));
            Assert.Equal([true, true, false], page.DatPacks.Select(r => r.Enabled));
            Assert.True(page.IsDirty);
            Assert.True(page.SaveCommand.CanExecute(null));
            Assert.Equal(["A", "B", "C"], Saved().Dats.Select(d => d.Id));
            Assert.Equal("A", Resolved());

            page.SaveCommand.Execute(null);

            Assert.Contains("Saved vfs.json", page.StatusText, StringComparison.Ordinal);
            Assert.False(page.IsDirty);
            Assert.Equal(["C", "A", "B"], Saved().Dats.Select(d => d.Id));
            Assert.Equal("C", Resolved());
        }

        [Fact]
        public void Save_WithHotReloadOff_WritesVfsJson_AndWaitsForReloadDats()
        {
            var page = Page();
            Assert.False(page.HotReload);

            page.DatPacks[0].Enabled = false;                // A off
            page.DatPacks[2].Enabled = true;                 // C on
            page.SaveCommand.Execute(null);

            // Written, but the packs in use are unchanged.
            Assert.False(page.IsDirty);
            Assert.Equal([false, false, true], Saved().Dats.Select(d => d.Enabled));
            Assert.Equal("A", Resolved());
            Assert.True(page.IsReloadPending);
            Assert.Contains("Reload DATs", page.StatusText, StringComparison.Ordinal);
            Assert.Contains("Reload DATs", page.ReloadPendingText, StringComparison.Ordinal);
            // The page shows what was saved; the row states still say what is mounted.
            Assert.Equal([false, false, true], page.DatPacks.Select(r => r.Enabled));
            Assert.Equal("in use", page.DatPacks[0].StateText);

            page.ReloadDatsCommand.Execute(null);

            Assert.Equal("C", Resolved());
            Assert.False(page.IsReloadPending);
            Assert.Equal("not in use", page.DatPacks[0].StateText);
            Assert.Equal("in use", page.DatPacks[2].StateText);
        }

        [Fact]
        public void Save_WithHotReloadOff_AndNoPackChange_IsNotPending()
        {
            var page = Page();
            page.DatPacks[1].Enabled = true;                 // B on, then off again: nothing to mount differently
            page.DatPacks[1].Enabled = false;
            page.DatPacks[2].MoveUpCommand.Execute(null);    // reorder two switched-off packs
            page.SaveCommand.Execute(null);

            Assert.False(page.IsReloadPending);
            Assert.Contains("already match", page.StatusText, StringComparison.Ordinal);
        }

        [Fact]
        public void HotReloadSwitch_IsSavedAndTakesEffect()
        {
            var page = Page();
            Assert.False(page.HotReload);
            Assert.False(_vfs.IsHotReloadActive);

            page.HotReload = true;
            page.SaveCommand.Execute(null);

            Assert.True(Saved().HotReload);
            Assert.True(_vfs.IsHotReloadActive);
            Assert.True(page.HotReload);

            page.HotReload = false;
            page.SaveCommand.Execute(null);

            Assert.False(Saved().HotReload);
            Assert.False(_vfs.IsHotReloadActive);
            Assert.False(page.HotReload);
            Assert.False(page.IsReloadPending);
        }

        [Fact]
        public void Discard_DropsTheEdits()
        {
            var page = Page();
            page.DatPacks[0].Enabled = false;
            page.VfsEnabled = false;

            page.DiscardCommand.Execute(null);

            Assert.False(page.IsDirty);
            Assert.True(page.VfsEnabled);
            Assert.True(page.DatPacks[0].Enabled);
            Assert.True(Saved().Dats[0].Enabled);
        }

        [Fact]
        public void AReloadElsewhere_RefreshesThePage_UnlessItHoldsEdits()
        {
            var page = Page();
            File.WriteAllText(Path.Combine(_resources, VirtualFileSystem.ConfigFileName), """
                { "version": 1, "enabled": true, "hotReload": false,
                  "dats": [ { "id": "B", "enabled": true, "priority": 30 } ], "assets": [] }
                """);

            _vfs.Reload(); // /reloaddats, or a hot reload
            Assert.Equal("B", page.DatPacks[0].Id);
            Assert.True(page.DatPacks[0].Enabled);

            page.DatPacks[0].Enabled = false;
            _vfs.Reload();
            Assert.False(page.DatPacks[0].Enabled); // the edit is kept
            Assert.True(page.IsDirty);
        }

        [Fact]
        public void WithNoInstallLoaded_ThePageSaysSo()
        {
            var page = new ModsSettingsViewModel(() => null, action => action()) { IsPageShown = true };

            Assert.False(page.HasResources);
            Assert.Empty(page.DatPacks);
            Assert.Contains("No game install", page.StatusText, StringComparison.Ordinal);
            Assert.False(page.SaveCommand.CanExecute(null));
        }
    }
}
