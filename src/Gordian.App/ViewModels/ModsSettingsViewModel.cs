// src/Gordian.App/ViewModels/ModsSettingsViewModel.cs
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using Gordian.App.Common;
using Gordian.App.Services;
using Gordian.Core.Resources.Vfs;

namespace Gordian.App.ViewModels
{
    /// <summary>
    /// The desktop shell's Mods tab (#382): the DAT and asset packs <c>vfs.json</c> lists, each with its switch, its
    /// place in the priority order and its file count, plus the VFS and hot reload switches. Edits stay on the page until
    /// Save, which writes <c>vfs.json</c> through <see cref="IVirtualFileSystem.SaveSettings"/> and, with hot reload on,
    /// reloads; with it off the page says the saved changes wait for Reload DATs (<see cref="IsReloadPending"/>). Discard reads
    /// the file again, and Reload DATs runs <see cref="DatReload"/> as the Graphics &amp; Viewport page does. The page
    /// reads the packs when it is first shown (so opening the shell does not load the game install) and again after
    /// every VFS reload (a hot reload, <c>/reloaddats</c>), unless it holds unsaved edits.
    /// </summary>
    public sealed class ModsSettingsViewModel : ViewModelBase
    {
        private readonly Func<IVirtualFileSystem?> _vfsProvider;
        private readonly Action<Action> _post;
        private IVirtualFileSystem? _subscribed;
        private bool _vfsEnabled = true;
        private bool _hotReload = true;
        private bool _isDirty;
        private bool _hasResources;
        private bool _isPageShown;
        private bool _loading;
        private bool _isReloadPending;
        private string _statusText = string.Empty;

        /// <summary>The page as the shell builds it: the loaded install's VFS, refreshes posted to the UI thread.</summary>
        public ModsSettingsViewModel()
            : this(() => AppResourceManager.Instance?.Vfs, action => Avalonia.Threading.Dispatcher.UIThread.Post(action))
        {
        }

        /// <summary>Tests pass the VFS and run posted refreshes inline.</summary>
        internal ModsSettingsViewModel(Func<IVirtualFileSystem?> vfsProvider, Action<Action> post)
        {
            _vfsProvider = vfsProvider ?? throw new ArgumentNullException(nameof(vfsProvider));
            _post = post ?? throw new ArgumentNullException(nameof(post));
            SaveCommand = new RelayCommand(Save, () => _isDirty && _hasResources);
            DiscardCommand = new RelayCommand(Refresh);
            ReloadDatsCommand = new RelayCommand(ReloadDats);
        }

        /// <summary>The DAT overlay packs (<c>resources/dats</c>), highest priority first.</summary>
        public ObservableCollection<ModPackRowViewModel> DatPacks { get; } = new();

        /// <summary>The modern asset packs (<c>resources/assets</c>), highest priority first.</summary>
        public ObservableCollection<ModPackRowViewModel> AssetPacks { get; } = new();

        /// <summary>The VFS switch (<c>enabled</c> in <c>vfs.json</c>); off reads the game install only.</summary>
        public bool VfsEnabled
        {
            get => _vfsEnabled;
            set
            {
                if (SetProperty(ref _vfsEnabled, value)) MarkDirty();
            }
        }

        /// <summary>The hot reload switch (<c>hotReload</c> in <c>vfs.json</c>); takes effect on Save (#382).</summary>
        public bool HotReload
        {
            get => _hotReload;
            set
            {
                if (SetProperty(ref _hotReload, value)) MarkDirty();
            }
        }

        /// <summary>True while the page holds edits not yet saved to <c>vfs.json</c>.</summary>
        public bool IsDirty
        {
            get => _isDirty;
            private set
            {
                if (SetProperty(ref _isDirty, value)) SaveCommand.RaiseCanExecuteChanged();
            }
        }

        /// <summary>False when no game install (and so no VFS) is loaded.</summary>
        public bool HasResources
        {
            get => _hasResources;
            private set
            {
                if (SetProperty(ref _hasResources, value)) SaveCommand.RaiseCanExecuteChanged();
            }
        }

        /// <summary>
        /// True while changes saved with hot reload off wait for Reload DATs (#382); the page shows
        /// <see cref="ReloadPendingText"/> then.
        /// </summary>
        public bool IsReloadPending
        {
            get => _isReloadPending;
            private set => SetProperty(ref _isReloadPending, value);
        }

        /// <summary>The page's note while a reload is pending.</summary>
        public string ReloadPendingText => "Saved changes are waiting: " + DatReload.PendingNote;

        /// <summary>True when <c>vfs.json</c> lists no DAT pack.</summary>
        public bool NoDatPacks => DatPacks.Count == 0;

        /// <summary>True when <c>vfs.json</c> lists no asset pack.</summary>
        public bool NoAssetPacks => AssetPacks.Count == 0;

        /// <summary>Where the packs go, for the page's help line.</summary>
        public string ResourcesFolder { get; private set; } = string.Empty;

        /// <summary>The last Save / Reload report.</summary>
        public string StatusText
        {
            get => _statusText;
            private set => SetProperty(ref _statusText, value);
        }

        /// <summary>Bound to the tab's selection: the first time the page is shown it reads the packs.</summary>
        public bool IsPageShown
        {
            get => _isPageShown;
            set
            {
                if (SetProperty(ref _isPageShown, value) && value && !_isDirty) Refresh();
            }
        }

        /// <summary>Writes the page to <c>vfs.json</c> and reloads.</summary>
        public RelayCommand SaveCommand { get; }

        /// <summary>Drops unsaved edits and reads <c>vfs.json</c> again.</summary>
        public ICommand DiscardCommand { get; }

        /// <summary>Reload DATs (#374), as on the Graphics &amp; Viewport page; drops unsaved edits.</summary>
        public ICommand ReloadDatsCommand { get; }

        /// <summary>Reads the packs and switches from the VFS, dropping unsaved edits.</summary>
        public void Refresh()
        {
            var vfs = Attach();
            _loading = true;
            try
            {
                DatPacks.Clear();
                AssetPacks.Clear();
                if (vfs == null)
                {
                    ResourcesFolder = string.Empty;
                    IsReloadPending = false;
                    StatusText = "No game install is loaded, so there are no packs to show.";
                }
                else
                {
                    ResourcesFolder = vfs.ResourcesDirectory;
                    VfsEnabled = vfs.SavedEnabled;
                    HotReload = vfs.HotReload;
                    IsReloadPending = vfs.IsReloadPending;
                    foreach (var pack in vfs.GetPacks())
                    {
                        var rows = pack.Kind == VfsPackKind.Dat ? DatPacks : AssetPacks;
                        rows.Add(new ModPackRowViewModel(this, pack));
                    }
                }
            }
            finally
            {
                _loading = false;
            }

            Renumber(DatPacks);
            Renumber(AssetPacks);
            IsDirty = false;
            OnPropertyChanged(nameof(ResourcesFolder));
            OnPropertyChanged(nameof(NoDatPacks));
            OnPropertyChanged(nameof(NoAssetPacks));
        }

        /// <summary>The page's switches and order as <c>vfs.json</c> takes them.</summary>
        public VfsSettings BuildSettings() => new(
            VfsEnabled,
            HotReload,
            DatPacks.Select(r => new VfsPackChoice(r.Id, r.Enabled)).ToList(),
            AssetPacks.Select(r => new VfsPackChoice(r.Id, r.Enabled)).ToList());

        private void Save()
        {
            var vfs = Attach();
            if (vfs == null)
            {
                StatusText = "No game install is loaded; nothing was saved.";
                return;
            }

            var settings = BuildSettings();
            // The save reloads the VFS, whose OnReloaded refreshes this page; clear the edits first so that refresh runs.
            IsDirty = false;
            string report = DatReload.Save(vfs, settings);
            Refresh();
            StatusText = report;
        }

        private void ReloadDats()
        {
            var vfs = Attach();
            if (vfs == null)
            {
                StatusText = "No game install is loaded; nothing to reload.";
                return;
            }

            IsDirty = false;
            string report = DatReload.Reload(vfs);
            Refresh();
            StatusText = report;
        }

        /// <summary>Moves a row one place up (toward higher priority) or down within its list.</summary>
        internal void Move(ModPackRowViewModel row, int delta)
        {
            var rows = row.Kind == VfsPackKind.Dat ? DatPacks : AssetPacks;
            int from = rows.IndexOf(row);
            int to = from + delta;
            if (from < 0 || to < 0 || to >= rows.Count) return;
            rows.Move(from, to);
            Renumber(rows);
            MarkDirty();
        }

        internal void MarkDirty()
        {
            if (!_loading) IsDirty = true;
        }

        private static void Renumber(ObservableCollection<ModPackRowViewModel> rows)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                rows[i].SetPosition(i + 1, rows.Count);
            }
        }

        /// <summary>The current VFS, following it across install switches so a reload refreshes the page.</summary>
        private IVirtualFileSystem? Attach()
        {
            var vfs = _vfsProvider();
            HasResources = vfs != null;
            if (!ReferenceEquals(vfs, _subscribed))
            {
                if (_subscribed != null) _subscribed.OnReloaded -= OnVfsReloaded;
                _subscribed = vfs;
                if (vfs != null) vfs.OnReloaded += OnVfsReloaded;
            }
            return vfs;
        }

        private void OnVfsReloaded() => _post(() =>
        {
            // A hot reload while the page holds edits keeps them; Save writes them over whatever changed.
            if (!_isDirty) Refresh();
        });
    }

    /// <summary>One pack on the Mods page (#382).</summary>
    public sealed class ModPackRowViewModel : ViewModelBase
    {
        private readonly ModsSettingsViewModel _owner;
        private bool _enabled;
        private int _position;
        private int _count;

        internal ModPackRowViewModel(ModsSettingsViewModel owner, VfsPackInfo pack)
        {
            _owner = owner;
            Kind = pack.Kind;
            Id = pack.Id;
            _enabled = pack.Enabled;
            FileCount = pack.FileCount;
            IsPresent = pack.IsPresent;
            IsMounted = pack.IsMounted;
            MoveUpCommand = new RelayCommand(() => _owner.Move(this, -1), () => CanMoveUp);
            MoveDownCommand = new RelayCommand(() => _owner.Move(this, +1), () => CanMoveDown);
        }

        /// <summary>The folder the pack lives in.</summary>
        public VfsPackKind Kind { get; }

        /// <summary>The pack's folder name.</summary>
        public string Id { get; }

        /// <summary>The files in the pack folder.</summary>
        public int FileCount { get; }

        /// <summary>False when the pack's folder is gone.</summary>
        public bool IsPresent { get; }

        /// <summary>True when the pack was mounted at the last reload.</summary>
        public bool IsMounted { get; }

        /// <summary>The file count as the page shows it.</summary>
        public string FileCountText => FileCount == 1 ? "1 file" : $"{FileCount:N0} files";

        /// <summary>The pack's state at the last reload: mounted, off, or its folder missing.</summary>
        public string StateText => !IsPresent ? "folder missing" : IsMounted ? "in use" : "not in use";

        /// <summary>The pack's switch.</summary>
        public bool Enabled
        {
            get => _enabled;
            set
            {
                if (SetProperty(ref _enabled, value)) _owner.MarkDirty();
            }
        }

        /// <summary>Its place in the order, 1 for the highest priority.</summary>
        public int Position => _position;

        /// <summary>True unless it is first.</summary>
        public bool CanMoveUp => _position > 1;

        /// <summary>True unless it is last.</summary>
        public bool CanMoveDown => _position < _count;

        /// <summary>Raises its priority one place.</summary>
        public RelayCommand MoveUpCommand { get; }

        /// <summary>Lowers its priority one place.</summary>
        public RelayCommand MoveDownCommand { get; }

        internal void SetPosition(int position, int count)
        {
            _position = position;
            _count = count;
            OnPropertyChanged(nameof(Position));
            OnPropertyChanged(nameof(CanMoveUp));
            OnPropertyChanged(nameof(CanMoveDown));
            MoveUpCommand.RaiseCanExecuteChanged();
            MoveDownCommand.RaiseCanExecuteChanged();
        }
    }
}
