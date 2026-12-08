// src/Gordian.App/ViewModels/MainWindowViewModel.cs
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Gordian.App.Common;
using Gordian.App.Services;
using Gordian.Core.Config;
using Gordian.Core.Diagnostics;
using Gordian.Core.Network;
using Gordian.Core.Network.LandSandBoat;
using Gordian.Core.Network.Lobby;
using Gordian.Core.Network.Retail;
using Gordian.Core.Profiles;
using Gordian.Engine.Sessions;

namespace Gordian.App.ViewModels
{
    /// <summary>
    /// ViewModel for the primary launcher window, managing profile collection,
    /// form inputs, and launch commands without code-behind coupling.
    /// </summary>
    public sealed class MainWindowViewModel : ViewModelBase, IDisposable
    {
        private readonly SessionRegistry _sessionRegistry;
        private string? _editingOriginalProfileName;
        private string? _editingOriginalFolder;
        /// <summary>The <see cref="AccountProfile.Id"/> of the profile open in the editor, or null for a new profile (#638).</summary>
        private string? _editingProfileId;
        private string _formProfileName = string.Empty;
        private string _formCharacterName = string.Empty;
        private int _formCharacterSlot;
        private string _formFolder = string.Empty;
        private string _formServerHost = string.Empty;
        private int _formServerPort = AccountProfile.DefaultLsbAuthPort;
        private int _formDataPort = AccountProfile.DefaultLsbDataPort;
        private int _formViewPort = AccountProfile.DefaultLsbViewPort;
        private int _formLobbyTransportIndex;
        private string _defaultGameDirectory = string.Empty;
        private ProfileServerType _formServerType = ProfileServerType.LandSandBoat;
        private string _formUsername = string.Empty;
        private string _formPassword = string.Empty;
        private string _formPolId = string.Empty;
        private string _formPolPassword = string.Empty;
        private string _formGameDirectory = string.Empty;
        private string _formOtpSeed = string.Empty;
        private TwoFactorMode _formTwoFactorMode = TwoFactorMode.None;
        private bool _isEditorOpen;
        private bool _formShowPasswords;
        private string _newFolderName = string.Empty;
        private string _statusMessage = string.Empty;

        public ObservableCollection<ProfileItemViewModel> Profiles { get; } = new();
        public ObservableCollection<LaunchTreeNodeViewModel> LaunchTree { get; } = new();

        /// <summary>
        /// ViewModel driving the live network packet inspector tab.
        /// </summary>
        public PacketInspectorViewModel Inspector { get; } = new();

        /// <summary>
        /// ViewModel driving the character vitals, world state, and telemetry inspector tab.
        /// </summary>
        public StateInspectorViewModel StateInspector { get; } = new();

        /// <summary>
        /// ViewModel driving the live chat and communication window / tab.
        /// </summary>
        public ChatViewModel Chat { get; } = new();

        /// <summary>
        /// ViewModel driving the inventory, container items, equipment, and currencies tab.
        /// </summary>
        public InventoryViewModel Inventory { get; } = new();

        /// <summary>
        /// ViewModel driving the interactive character command console (CLI) tab, on this view model's session registry.
        /// It follows the character shown in the main viewport window (<see cref="FollowViewportCharacter"/>).
        /// </summary>
        public CommandConsoleViewModel Console { get; }

        /// <summary>
        /// ViewModel driving the cross-platform Controls & Input configuration and telemetry tab.
        /// </summary>
        public ControlsInputViewModel Controls { get; } = new();

        /// <summary>
        /// ViewModel driving the 3D viewport surface and graphics backend telemetry tab.
        /// </summary>
        public ViewportViewModel Viewport { get; } = new();

        /// <summary>
        /// ViewModel driving the Sound tab: GordianXI-only sound controls (#265).
        /// </summary>
        public SoundSettingsViewModel Sound { get; } = new();

        /// <summary>The Logs tab: the logs folder's tree and a terminal-style viewer (#566).</summary>
        public LogsViewModel Logs { get; } = new();

        /// <summary>The Logs tab's settings expander: levels, network file, chat logs (#566).</summary>
        public LoggingSettingsViewModel LoggingSettings { get; } = new();

        /// <summary>The main window's tab index of the Profiles and Launch tab.</summary>
        public const int ProfilesTabIndex = 0;

        /// <summary>The main window's tab index of the LSB Accounts tab (#652).</summary>
        public const int LsbAccountsTabIndex = 1;

        /// <summary>The main window's tab index of the Logs tab.</summary>
        public const int LogsTabIndex = 2;

        private int _selectedTabIndex;

        /// <summary>The main window's selected tab.</summary>
        public int SelectedTabIndex
        {
            get => _selectedTabIndex;
            set
            {
                if (!SetProperty(ref _selectedTabIndex, value)) return;
                if (value == LsbAccountsTabIndex) LsbAccounts.RefreshProfiles();
            }
        }

        /// <summary>The LSB Accounts tab: account creation, password change and two-factor for LandSandBoat (#652).</summary>
        public LsbAccountsViewModel LsbAccounts { get; }

        /// <summary>The status box's history: this launch's latest status messages, oldest first (#566).</summary>
        public ObservableCollection<string> RecentStatusLines { get; } = new();

        /// <summary>How many status messages the Profiles and Launch box keeps; the Logs tab shows them all.</summary>
        public const int RecentStatusCapacity = 50;

        /// <summary>Opens the Logs tab on this launch's status file.</summary>
        public ICommand ShowLogsTabCommand { get; }

        private bool _showStateInspector = true;

        /// <summary>
        /// Gets or sets whether the diagnostic State Inspector tab is visible in the UI.
        /// Can be toggled or disabled for non-debug runtime builds.
        /// </summary>
        public bool ShowStateInspector
        {
            get => _showStateInspector;
            set => SetProperty(ref _showStateInspector, value);
        }

        /// <summary>Whether the editor is open on an existing profile (false for a new one, or when the editor is closed).</summary>
        public bool IsEditing => !string.IsNullOrEmpty(_editingOriginalProfileName);

        /// <summary>
        /// Whether the profile editor fills the Profiles tab (New Profile or Edit); otherwise the launch list does.
        /// </summary>
        public bool IsEditorOpen
        {
            get => _isEditorOpen;
            private set
            {
                if (SetProperty(ref _isEditorOpen, value)) OnPropertyChanged(nameof(IsListVisible));
            }
        }

        /// <summary>The other side of <see cref="IsEditorOpen"/>: the launch list shows.</summary>
        public bool IsListVisible => !_isEditorOpen;

        public string FormTitle => IsEditing ? $"Edit Profile: {_editingOriginalProfileName}" : "New Profile";

        /// <summary>The server type the editor shows the fields of.</summary>
        public ProfileServerType FormServerType
        {
            get => _formServerType;
            set
            {
                if (SetProperty(ref _formServerType, value))
                {
                    OnPropertyChanged(nameof(FormIsRetail));
                    OnPropertyChanged(nameof(FormIsLsb));
                    OnPropertyChanged(nameof(FormAccountLabel));
                    OnPropertyChanged(nameof(FormAccountPlaceholder));
                }
            }
        }

        /// <summary>The Retail side of the server type toggle.</summary>
        public bool FormIsRetail
        {
            get => _formServerType == ProfileServerType.Retail;
            set { if (value) FormServerType = ProfileServerType.Retail; }
        }

        /// <summary>The LandSandBoat side of the server type toggle.</summary>
        public bool FormIsLsb
        {
            get => _formServerType == ProfileServerType.LandSandBoat;
            set { if (value) FormServerType = ProfileServerType.LandSandBoat; }
        }

        /// <summary>The account field's label: the Square Enix ID on retail, the account name on a private server.</summary>
        public string FormAccountLabel => FormIsRetail ? "Square Enix ID:" : "Account Name:";

        public string FormAccountPlaceholder => FormIsRetail ? "Square Enix account ID" : "e.g. account_user";

        public string FormPolId
        {
            get => _formPolId;
            set => SetProperty(ref _formPolId, value);
        }

        public string FormPolPassword
        {
            get => _formPolPassword;
            set => SetProperty(ref _formPolPassword, value);
        }

        /// <summary>The profile's FFXI install folder; empty for the one found in the registry.</summary>
        public string FormGameDirectory
        {
            get => _formGameDirectory;
            set => SetProperty(ref _formGameDirectory, value);
        }

        public int FormDataPort
        {
            get => _formDataPort;
            set => SetProperty(ref _formDataPort, value);
        }

        public int FormViewPort
        {
            get => _formViewPort;
            set => SetProperty(ref _formViewPort, value);
        }

        /// <summary>
        /// The app-wide default FFXI install folder (profiles.json), or empty for the registry's. New profiles start with
        /// it and a profile without a folder uses it (<see cref="GameDirectoryDetector.DetectGameDirectory"/>).
        /// </summary>
        public string DefaultGameDirectory
        {
            get => _defaultGameDirectory;
            set
            {
                string trimmed = (value ?? string.Empty).Trim();
                if (!SetProperty(ref _defaultGameDirectory, trimmed)) return;
                GameDirectoryDetector.DefaultGameDirectory = trimmed;
                // The cards' own-install marker compares against the default.
                foreach (var item in Profiles) item.RefreshProfile();
                if (trimmed.Length > 0 && !AppResourceManager.LooksLikeGameDirectory(trimmed))
                    StatusMessage = $"'{trimmed}' has no VTABLE.DAT and FTABLE.DAT: pick the FFXI folder itself (e.g. ...{Path.DirectorySeparatorChar}SquareEnix{Path.DirectorySeparatorChar}FINAL FANTASY XI).";
                if (!_loadingProfiles) SaveProfilesToStore();
            }
        }

        /// <summary>What an empty default folder means: the registry's install, or that none was found.</summary>
        public string DefaultGameDirectoryPlaceholder =>
            GameDirectoryDetector.DetectRegistryGameDirectory() is { } detected
                ? $"Empty: use the detected install ({detected})"
                : "Choose the FFXI install folder (the one with VTABLE.DAT)";

        private bool _loadingProfiles;

        /// <summary>The lobby connection choice, an index into <see cref="LobbyTransportChoices"/> (<see cref="LsbLobbyTransport"/> order).</summary>
        public int FormLobbyTransportIndex
        {
            get => _formLobbyTransportIndex;
            set => SetProperty(ref _formLobbyTransportIndex, value);
        }

        /// <summary>The lobby connection choices, in <see cref="LsbLobbyTransport"/> order.</summary>
        public IReadOnlyList<string> LobbyTransportChoices { get; } =
            new[] { "Automatic", "TLS (xiloader 3.0 servers)", "Plain (older servers)" };

        /// <summary>The 2FA mode radio group's value.</summary>
        public TwoFactorMode FormTwoFactorMode
        {
            get => _formTwoFactorMode;
            set
            {
                if (SetProperty(ref _formTwoFactorMode, value))
                {
                    OnPropertyChanged(nameof(FormTwoFactorNone));
                    OnPropertyChanged(nameof(FormTwoFactorKey));
                    OnPropertyChanged(nameof(FormTwoFactorAtLaunch));
                }
            }
        }

        public bool FormTwoFactorNone
        {
            get => _formTwoFactorMode == TwoFactorMode.None;
            set { if (value) FormTwoFactorMode = TwoFactorMode.None; }
        }

        public bool FormTwoFactorKey
        {
            get => _formTwoFactorMode == TwoFactorMode.AuthenticatorKey;
            set { if (value) FormTwoFactorMode = TwoFactorMode.AuthenticatorKey; }
        }

        public bool FormTwoFactorAtLaunch
        {
            get => _formTwoFactorMode == TwoFactorMode.EnterAtLaunch;
            set { if (value) FormTwoFactorMode = TwoFactorMode.EnterAtLaunch; }
        }

        /// <summary>Whether the editor's password fields show their text (the eye toggle).</summary>
        public bool FormShowPasswords
        {
            get => _formShowPasswords;
            set => SetProperty(ref _formShowPasswords, value);
        }

        public string FormProfileName
        {
            get => _formProfileName;
            set => SetProperty(ref _formProfileName, value);
        }

        private bool _formAutoLogin;

        /// <summary>The profile's login mode radio: Auto-Login (true) or the Character Select screen (false, the default).</summary>
        public bool FormAutoLogin
        {
            get => _formAutoLogin;
            set
            {
                if (SetProperty(ref _formAutoLogin, value)) OnPropertyChanged(nameof(FormCharacterSelect));
            }
        }

        /// <summary>The other side of <see cref="FormAutoLogin"/>, for the second radio button.</summary>
        public bool FormCharacterSelect
        {
            get => !_formAutoLogin;
            set => FormAutoLogin = !value;
        }

        /// <summary>
        /// The slot drop-down's entries: index 0 is "not set" (pick by name), index n is slot n (1-16), so the
        /// drop-down's selected index is the stored <see cref="AccountProfile.CharacterSlot"/> value.
        /// </summary>
        public IReadOnlyList<string> CharacterSlotChoices { get; } =
            ["Not set (use the name)", .. Enumerable.Range(1, 16).Select(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture))];

        /// <summary>
        /// Gets or sets the LandSandBoat character slot (1-16) the profile logs in as; 0 = not set (pick by name).
        /// </summary>
        public int FormCharacterSlot
        {
            get => _formCharacterSlot;
            set => SetProperty(ref _formCharacterSlot, value is >= 0 and <= 16 ? value : 0);
        }

        public string FormCharacterName
        {
            get => _formCharacterName;
            set => SetProperty(ref _formCharacterName, value);
        }

        public string FormFolder
        {
            get => _formFolder;
            set => SetProperty(ref _formFolder, value);
        }

        public string FormServerHost
        {
            get => _formServerHost;
            set => SetProperty(ref _formServerHost, value);
        }

        public int FormServerPort
        {
            get => _formServerPort;
            set => SetProperty(ref _formServerPort, value);
        }

        public string FormUsername
        {
            get => _formUsername;
            set => SetProperty(ref _formUsername, value);
        }

        public string FormPassword
        {
            get => _formPassword;
            set => SetProperty(ref _formPassword, value);
        }

        public string FormOtpSeed
        {
            get => _formOtpSeed;
            set => SetProperty(ref _formOtpSeed, value);
        }

        private LaunchTreeNodeViewModel? _selectedTreeNode;

        public LaunchTreeNodeViewModel? SelectedTreeNode
        {
            get => _selectedTreeNode;
            set => SetProperty(ref _selectedTreeNode, value);
        }

        public string NewFolderName
        {
            get => _newFolderName;
            set => SetProperty(ref _newFolderName, value);
        }

        /// <summary>
        /// The message in the Profiles and Launch status box. Every non-empty message is also written to this launch's
        /// status log (<see cref="GordianLog.Status"/>), even when it repeats the previous one.
        /// </summary>
        public string StatusMessage
        {
            get => _statusMessage;
            set
            {
                GordianLog.Status(value);
                SetProperty(ref _statusMessage, value);
                if (!string.IsNullOrWhiteSpace(value)) AddRecentStatus(value, DateTime.Now);
            }
        }

        /// <summary>
        /// The status box message for a session reaching <paramref name="state"/>, or null when that state has none of its
        /// own (Disconnecting) or is a repeat of a disconnect already reported (<paramref name="firstDisconnect"/> false).
        /// </summary>
        internal static string? SessionStateStatus(string character, SessionState state, MapSessionTicket ticket, bool timedOut, bool firstDisconnect) => state switch
        {
            SessionState.ConnectingToGameServer => $"[{character}] Connecting UDP socket to {ticket.ZoneIp}:{ticket.ZonePort}...",
            SessionState.ExchangingCryptoKeys => $"[{character}] Handshaking (0x00A) with map server at {ticket.ZoneIp}:{ticket.ZonePort}...",
            SessionState.LoadingWorldData => $"[{character}] Loading zone world data...",
            SessionState.ActiveInWorld => $"[{character}] Connected! In-game session active in world.",
            SessionState.Disconnected when firstDisconnect => timedOut ? $"[{character}] Lost connection to the server." : $"[{character}] Session disconnected.",
            _ => null,
        };

        /// <summary>
        /// Whether reaching <paramref name="state"/> means the session is connecting again, so its next disconnect is new and
        /// gets reported. Disconnecting and Disconnected do not: a single disconnect passes through both twice.
        /// </summary>
        internal static bool DisconnectReportRearms(SessionState state) =>
            state is not (SessionState.Disconnecting or SessionState.Disconnected);

        /// <summary>
        /// Adds a message to <see cref="RecentStatusLines"/> as the status file shows it (<c>[HH:mm:ss] message</c>),
        /// dropping the oldest past <see cref="RecentStatusCapacity"/>.
        /// </summary>
        internal void AddRecentStatus(string message, DateTime time)
        {
            RecentStatusLines.Add($"[{time:HH:mm:ss}] {message}");
            while (RecentStatusLines.Count > RecentStatusCapacity) RecentStatusLines.RemoveAt(0);
        }

        private bool _isConfirmDeleteModalVisible;
        private string _confirmDeleteModalTitle = string.Empty;
        private string _confirmDeleteModalMessage = string.Empty;
        private ICommand? _confirmDeleteModalActionCommand;

        public bool IsConfirmDeleteModalVisible
        {
            get => _isConfirmDeleteModalVisible;
            set => SetProperty(ref _isConfirmDeleteModalVisible, value);
        }

        public string ConfirmDeleteModalTitle
        {
            get => _confirmDeleteModalTitle;
            set => SetProperty(ref _confirmDeleteModalTitle, value);
        }

        public string ConfirmDeleteModalMessage
        {
            get => _confirmDeleteModalMessage;
            set => SetProperty(ref _confirmDeleteModalMessage, value);
        }

        public ICommand? ConfirmDeleteModalActionCommand
        {
            get => _confirmDeleteModalActionCommand;
            set => SetProperty(ref _confirmDeleteModalActionCommand, value);
        }

        public ICommand CancelDeleteModalCommand { get; }

        private bool _isCertificateModalVisible;
        private bool _isCertificateChanged;
        private string _certificateModalTitle = string.Empty;
        private string _certificateModalMessage = string.Empty;
        private TaskCompletionSource<bool>? _certificateDecision;

        /// <summary>Whether the "trust this server's certificate?" prompt is showing (#445).</summary>
        public bool IsCertificateModalVisible
        {
            get => _isCertificateModalVisible;
            set => SetProperty(ref _isCertificateModalVisible, value);
        }

        /// <summary>Whether the prompt is for a certificate that changed since it was trusted (shown as a warning).</summary>
        public bool IsCertificateChanged
        {
            get => _isCertificateChanged;
            set
            {
                if (SetProperty(ref _isCertificateChanged, value)) OnPropertyChanged(nameof(CertificateModalBorder));
            }
        }

        /// <summary>The prompt's border: red for a changed certificate, blue for a first connection.</summary>
        public Avalonia.Media.IBrush CertificateModalBorder =>
            IsCertificateChanged ? Avalonia.Media.Brushes.Firebrick : Avalonia.Media.Brushes.SteelBlue;

        public string CertificateModalTitle
        {
            get => _certificateModalTitle;
            set => SetProperty(ref _certificateModalTitle, value);
        }

        public string CertificateModalMessage
        {
            get => _certificateModalMessage;
            set => SetProperty(ref _certificateModalMessage, value);
        }

        public ICommand TrustCertificateCommand { get; }
        public ICommand RejectCertificateCommand { get; }
        public ICommand OpenProfilesDirectoryCommand { get; }

        public ICommand SaveProfileCommand { get; }
        public ICommand ClearFormCommand { get; }

        /// <summary>Opens the editor on a blank profile (in the folder selected in the launch list, if any).</summary>
        public ICommand NewProfileCommand { get; }

        /// <summary>Clears the profile's game folder back to the registry install.</summary>
        public ICommand ClearGameDirectoryCommand { get; }
        public ICommand ClearDefaultGameDirectoryCommand { get; }
        public ICommand LaunchSelectedCommand { get; }
        public ICommand TerminateAllCommand { get; }
        public ICommand SelectAllCommand { get; }
        public ICommand DeselectAllCommand { get; }
        public ICommand ExpandAllCommand { get; }
        public ICommand CollapseAllCommand { get; }
        public ICommand CreateFolderCommand { get; }
        public ICommand OpenViewportWindowCommand => Viewport.LaunchViewportCommand;

        /// <param name="loadProfilesLater">
        /// Leave the launch list empty for <see cref="LoadProfilesAsync"/> to fill once the window is up: reading
        /// <c>profiles.json</c> looks up the master key, and an OS key store may ask to unlock first (#531).
        /// </param>
        public MainWindowViewModel(SessionRegistry? registry = null, bool loadProfilesLater = false)
        {
            _sessionRegistry = registry ?? SessionRegistry.Default;
            Console = new CommandConsoleViewModel(_sessionRegistry);

            CancelDeleteModalCommand = new RelayCommand(() => IsConfirmDeleteModalVisible = false);
            TrustCertificateCommand = new RelayCommand(() => AnswerCertificatePrompt(true));
            RejectCertificateCommand = new RelayCommand(() => AnswerCertificatePrompt(false));
            OpenProfilesDirectoryCommand = new RelayCommand(OpenProfilesDirectory);
            ShowLogsTabCommand = new RelayCommand(() =>
            {
                Logs.ShowStatusCommand.Execute(null);
                SelectedTabIndex = LogsTabIndex;
            });

            SaveProfileCommand = new RelayCommand(SaveProfile);
            ClearFormCommand = new RelayCommand(ClearForm);
            NewProfileCommand = new RelayCommand(NewProfile);
            ClearGameDirectoryCommand = new RelayCommand(() => FormGameDirectory = string.Empty);
            ClearDefaultGameDirectoryCommand = new RelayCommand(() => DefaultGameDirectory = string.Empty);
            LaunchSelectedCommand = new RelayCommand(LaunchSelected);
            TerminateAllCommand = new RelayCommand(TerminateAll);
            SelectAllCommand = new RelayCommand(SelectAll);
            DeselectAllCommand = new RelayCommand(DeselectAll);
            ExpandAllCommand = new RelayCommand(ExpandAll);
            CollapseAllCommand = new RelayCommand(CollapseAll);
            CreateFolderCommand = new RelayCommand(CreateFolder);

            _sessionRegistry.SessionRegistered += OnSessionRegistryChanged;
            _sessionRegistry.SessionUnregistered += OnSessionRegistryChanged;

            Controls.SetSession(Console.SelectedSession);
            _sessionRegistry.SetPrimaryRenderingSession(Console.SelectedSession);
            Console.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(CommandConsoleViewModel.SelectedSession))
                {
                    Controls.SetSession(Console.SelectedSession);
                    _sessionRegistry.SetPrimaryRenderingSession(Console.SelectedSession);
                }
            };

            // The console acts on the character the main viewport shows (#29 round 3: with two characters it stayed on
            // the first registered one, so /stockui show chat restored the other character's chat).
            Viewport.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(ViewportViewModel.ActiveTab)) FollowViewportCharacter();
            };

            // Wire ViewportWindowManager to use our ViewportViewModel
            ViewportWindowManager.Default.SetPrimaryViewModel(Viewport);
            // ...and a pop-out window's character when that window gets the focus (#29 round 4).
            AttachViewportFocus(ViewportWindowManager.Default.WindowFocus);

            if (!loadProfilesLater) LoadProfiles();
            LsbAccounts = new LsbAccountsViewModel(
                new LsbLoginClient { ConfirmServerCertificate = ConfirmServerCertificateAsync },
                () => Profiles.Select(p => p.Profile),
                OpenPrefilledProfile,
                SaveChangedProfile);
        }

        /// <summary>
        /// Whether the launch list holds the saved profiles. Until then nothing writes <c>profiles.json</c>
        /// (<see cref="SaveProfilesToStore"/>), so an empty list never saves over it.
        /// </summary>
        public bool ProfilesLoaded { get; private set; }

        public void LoadProfiles() => ShowProfiles(ProfileStorageService.Load(GordianStorage.ProfilesDirectory));

        /// <summary>
        /// Reads <c>profiles.json</c> off the UI thread, then fills the launch list. Decrypting the saved secrets looks up
        /// the master key, which on Linux and macOS can wait on a keyring unlock or access prompt (#531, PR #830): the
        /// launcher window stays up and responsive meanwhile, with the status box saying why.
        /// </summary>
        public async Task LoadProfilesAsync()
        {
            StatusMessage = "Reading the saved profiles...";
            string profilesDir = GordianStorage.ProfilesDirectory;
            var doc = await Task.Run(() => ProfileStorageService.Load(profilesDir));
            ShowProfiles(doc);
            if (StatusMessage == "Reading the saved profiles...") StatusMessage = $"Loaded {Profiles.Count} profile(s).";
        }

        private void ShowProfiles(ProfileStoreDocument doc)
        {
            Profiles.Clear();
            LaunchTree.Clear();
            _loadingProfiles = true;
            try { DefaultGameDirectory = doc.DefaultGameDirectory; }
            finally { _loadingProfiles = false; }

            // Recreate saved folders preserving their expansion states
            foreach (var folderEntry in doc.Folders)
            {
                var folderVm = GetOrCreateFolder(folderEntry.Path);
                folderVm.IsExpanded = folderEntry.IsExpanded;
            }

            // Add saved profiles in exact sequence
            foreach (var profile in doc.Profiles)
            {
                AddProfileToTree(profile);
            }

            ProfilesLoaded = true;
            ReportUnreadableSecrets(doc.Profiles);

            // An empty store stays empty: a first launch shows no profiles and writes nothing.
            foreach (var node in LaunchTree)
            {
                if (node is LaunchFolderViewModel folder)
                {
                    folder.UpdateCheckStateFromChildren();
                }
            }
        }

        /// <summary>
        /// Tells the player when the profile master key could not be read or a saved secret did not decrypt (#531): the
        /// profiles named must have their passwords and authenticator keys entered again, and refuse to launch until then.
        /// </summary>
        private void ReportUnreadableSecrets(IEnumerable<AccountProfile> profiles)
        {
            var list = profiles.ToList();
            var names = list.Where(p => p.SecretsNeedReentry).Select(p => p.ProfileName).ToList();
            var locked = list.Where(p => p.SecretsLocked).Select(p => p.ProfileName).ToList();
            string? keyProblem = MasterKeyStore.Problem;
            if (names.Count == 0 && locked.Count == 0 && keyProblem == null) return;
            var parts = new List<string>();
            if (keyProblem != null) parts.Add(keyProblem);
            if (locked.Count > 0) parts.Add($"Profiles waiting for the key store: {string.Join(", ", locked)}.");
            if (names.Count > 0)
                parts.Add($"Saved passwords or authenticator keys could not be decrypted for: {string.Join(", ", names)}. Open each profile's editor and enter them again.");
            string message = string.Join(" ", parts);
            GordianLog.Warn(LogCategories.Profile, message);
            StatusMessage = message;
        }

        public void SelectAll()
        {
            foreach (var node in LaunchTree)
            {
                node.IsSelectedForLaunch = true;
            }
            SaveProfilesToStore();
        }

        public void DeselectAll()
        {
            foreach (var node in LaunchTree)
            {
                node.IsSelectedForLaunch = false;
            }
            SaveProfilesToStore();
        }

        public void ExpandAll()
        {
            SetExpandedRecursive(LaunchTree, true);
            SaveProfilesToStore();
        }

        public void CollapseAll()
        {
            SetExpandedRecursive(LaunchTree, false);
            SaveProfilesToStore();
        }

        private static void SetExpandedRecursive(IEnumerable<LaunchTreeNodeViewModel> nodes, bool isExpanded)
        {
            foreach (var node in nodes)
            {
                node.IsExpanded = isExpanded;
                if (node.Children != null)
                {
                    SetExpandedRecursive(node.Children, isExpanded);
                }
            }
        }

        public void CreateFolder()
        {
            LaunchFolderViewModel? targetParent = null;
            if (SelectedTreeNode is LaunchFolderViewModel folder)
            {
                targetParent = folder;
            }
            else if (SelectedTreeNode is ProfileItemViewModel profile)
            {
                targetParent = profile.Parent;
            }

            // If a custom name was typed in NewFolderName, create or resolve it; otherwise generate Windows Explorer-style default name
            if (!string.IsNullOrWhiteSpace(NewFolderName))
            {
                string inputPath = NewFolderName.Trim().Replace('\\', '/');
                NewFolderName = string.Empty;

                string fullPath = targetParent != null
                    ? $"{targetParent.FolderPath}/{inputPath}"
                    : inputPath;

                var createdFolder = GetOrCreateFolder(fullPath);
                createdFolder.IsExpanded = true;
                SelectedTreeNode = createdFolder;
                SaveProfilesToStore();
                StatusMessage = $"Created folder '{createdFolder.FolderPath}'.";
                return;
            }

            var siblings = targetParent != null ? targetParent.Children : LaunchTree;
            var existingNames = new HashSet<string>(
                siblings.OfType<LaunchFolderViewModel>().Select(f => f.Name),
                StringComparer.OrdinalIgnoreCase);

            string candidateName = "New Folder";
            if (existingNames.Contains(candidateName))
            {
                int counter = 1;
                while (existingNames.Contains($"New Folder {counter}"))
                {
                    counter++;
                }
                candidateName = $"New Folder {counter}";
            }

            string accumulatedPath = targetParent != null
                ? $"{targetParent.FolderPath}/{candidateName}"
                : candidateName;

            var newFolder = new LaunchFolderViewModel(candidateName, accumulatedPath, targetParent);
            newFolder.DeleteRequested += OnFolderDeleteRequested;
            newFolder.RenameCommitted += OnFolderRenameCommitted;
            newFolder.MoveUpRequested += OnFolderMoveUpRequested;
            newFolder.MoveDownRequested += OnFolderMoveDownRequested;

            if (targetParent != null)
            {
                targetParent.AddChild(newFolder);
                targetParent.IsExpanded = true;
            }
            else
            {
                LaunchTree.Add(newFolder);
            }

            SelectedTreeNode = newFolder;
            newFolder.BeginRename();
            SaveProfilesToStore();
            StatusMessage = $"Created folder '{candidateName}'. Press Enter to commit rename.";
        }

        public void MoveProfileToFolder(ProfileItemViewModel profile, LaunchFolderViewModel? targetFolder)
        {
            if (profile == null) return;

            // Check if already in target location
            if (profile.Parent == targetFolder) return;
            if (targetFolder == null && profile.Parent == null) return;
            if (RefuseNameClashOnMove(profile, targetFolder?.FolderPath)) return;

            string oldFilePath = Path.Combine(GordianStorage.ProfilesDirectory, profile.Profile.GetRelativeFilePath());

            // Detach from current parent
            if (profile.Parent != null)
            {
                profile.Parent.RemoveChild(profile);
            }
            else
            {
                LaunchTree.Remove(profile);
            }

            // Update folder path and save profile to disk
            string newFolderPath = targetFolder != null ? targetFolder.FolderPath : string.Empty;
            profile.Profile.Folder = newFolderPath;
            profile.Profile.SaveToFile(GordianStorage.ProfilesDirectory);

            // Clean up old file location if moved
            string newFilePath = Path.Combine(GordianStorage.ProfilesDirectory, profile.Profile.GetRelativeFilePath());
            if (!string.Equals(oldFilePath, newFilePath, StringComparison.OrdinalIgnoreCase) && File.Exists(oldFilePath))
            {
                try
                {
                    File.Delete(oldFilePath);
                }
                catch
                {
                    // Best-effort cleanup
                }
            }

            // Attach to new parent
            if (targetFolder != null)
            {
                targetFolder.AddChild(profile);
                targetFolder.IsExpanded = true;
            }
            else
            {
                LaunchTree.Add(profile);
            }

            SaveProfilesToStore();
            StatusMessage = $"Moved '{profile.ProfileName}' to {(targetFolder != null ? targetFolder.Name : "Root")}.";
        }

        public void MoveProfileRelative(ProfileItemViewModel dragged, ProfileItemViewModel target, bool insertAfter)
        {
            if (dragged == null || target == null || dragged == target) return;
            if (RefuseNameClashOnMove(dragged, target.Parent?.FolderPath)) return;

            string oldFilePath = Path.Combine(GordianStorage.ProfilesDirectory, dragged.Profile.GetRelativeFilePath());

            // Remove from current position
            if (dragged.Parent != null)
            {
                dragged.Parent.RemoveChild(dragged);
            }
            else
            {
                LaunchTree.Remove(dragged);
            }

            // Determine target parent
            var targetParent = target.Parent;
            var targetList = targetParent != null ? targetParent.Children : LaunchTree;

            string newFolder = targetParent != null ? targetParent.FolderPath : string.Empty;
            dragged.Profile.Folder = newFolder;
            dragged.Profile.SaveToFile(GordianStorage.ProfilesDirectory);
            dragged.Parent = targetParent;

            // Clean up old file location if moved folders
            string newFilePath = Path.Combine(GordianStorage.ProfilesDirectory, dragged.Profile.GetRelativeFilePath());
            if (!string.Equals(oldFilePath, newFilePath, StringComparison.OrdinalIgnoreCase) && File.Exists(oldFilePath))
            {
                try
                {
                    File.Delete(oldFilePath);
                }
                catch { }
            }

            int targetIndex = targetList.IndexOf(target);
            if (targetIndex < 0)
            {
                targetList.Add(dragged);
            }
            else
            {
                int insertIndex = insertAfter ? targetIndex + 1 : targetIndex;
                if (insertIndex >= targetList.Count)
                {
                    targetList.Add(dragged);
                }
                else
                {
                    targetList.Insert(insertIndex, dragged);
                }
            }

            if (targetParent != null)
            {
                targetParent.IsExpanded = true;
                targetParent.UpdateCheckStateFromChildren();
            }

            SyncProfilesCollectionWithTree();
            SaveProfilesToStore();
            StatusMessage = $"Reordered '{dragged.ProfileName}' next to '{target.ProfileName}'.";
        }

        /// <summary>
        /// Refuses (with a status message) moving <paramref name="profile"/> into the folder <paramref name="folderPath"/>
        /// (null or empty for the root) when another profile there has its name: names are unique within a folder (#638).
        /// A move within the profile's own folder (a reorder) is never refused.
        /// </summary>
        private bool RefuseNameClashOnMove(ProfileItemViewModel profile, string? folderPath)
        {
            if (ProfilePath.SameFolder(profile.Profile.Folder, folderPath)) return false;
            if (ProfilePath.FindNameInFolder(Profiles.Select(p => p.Profile), folderPath, profile.ProfileName, profile.Profile.Id) == null) return false;
            string where = string.IsNullOrEmpty(ProfilePath.NormalizeFolder(folderPath)) ? "the top level" : $"'{ProfilePath.NormalizeFolder(folderPath)}'";
            StatusMessage = $"Not moved: {where} already has a profile named '{profile.ProfileName}'. Rename one of them first.";
            return true;
        }

        public void MoveProfileUp(ProfileItemViewModel profile)
        {
            if (profile == null) return;
            var list = profile.Parent != null ? profile.Parent.Children : LaunchTree;
            int index = list.IndexOf(profile);
            if (index > 0)
            {
                list.Move(index, index - 1);
                SyncProfilesCollectionWithTree();
                SaveProfilesToStore();
                StatusMessage = $"Moved '{profile.ProfileName}' up.";
            }
        }

        public void MoveProfileDown(ProfileItemViewModel profile)
        {
            if (profile == null) return;
            var list = profile.Parent != null ? profile.Parent.Children : LaunchTree;
            int index = list.IndexOf(profile);
            if (index >= 0 && index < list.Count - 1)
            {
                list.Move(index, index + 1);
                SyncProfilesCollectionWithTree();
                SaveProfilesToStore();
                StatusMessage = $"Moved '{profile.ProfileName}' down.";
            }
        }

        public void MoveFolderUp(LaunchFolderViewModel folder)
        {
            if (folder == null) return;
            var list = folder.Parent != null ? folder.Parent.Children : LaunchTree;
            int index = list.IndexOf(folder);
            if (index > 0)
            {
                list.Move(index, index - 1);
                SyncProfilesCollectionWithTree();
                SaveProfilesToStore();
                StatusMessage = $"Moved folder '{folder.Name}' up.";
            }
        }

        public void MoveFolderDown(LaunchFolderViewModel folder)
        {
            if (folder == null) return;
            var list = folder.Parent != null ? folder.Parent.Children : LaunchTree;
            int index = list.IndexOf(folder);
            if (index >= 0 && index < list.Count - 1)
            {
                list.Move(index, index + 1);
                SyncProfilesCollectionWithTree();
                SaveProfilesToStore();
                StatusMessage = $"Moved folder '{folder.Name}' down.";
            }
        }

        public void CopyProfile(ProfileItemViewModel sourceVm)
        {
            if (sourceVm == null) return;

            // The copy stays in the source's folder, so its name only has to be free there (#638).
            string baseName = sourceVm.ProfileName;
            string candidateName = ProfilePath.FreeNameInFolder(Profiles.Select(p => p.Profile), sourceVm.Profile.Folder,
                $"{baseName} - Copy", n => $"{baseName} - Copy {n}");

            var clonedProfile = sourceVm.Profile.Clone(candidateName);
            clonedProfile.SaveToFile(GordianStorage.ProfilesDirectory);

            var newVm = new ProfileItemViewModel(clonedProfile, _sessionRegistry);
            WireProfileEvents(newVm);

            // Insert immediately after sourceVm in the tree
            if (sourceVm.Parent != null)
            {
                int index = sourceVm.Parent.Children.IndexOf(sourceVm);
                if (index >= 0 && index + 1 <= sourceVm.Parent.Children.Count)
                {
                    newVm.Parent = sourceVm.Parent;
                    sourceVm.Parent.Children.Insert(index + 1, newVm);
                    sourceVm.Parent.UpdateCheckStateFromChildren();
                }
                else
                {
                    sourceVm.Parent.AddChild(newVm);
                }
            }
            else
            {
                int index = LaunchTree.IndexOf(sourceVm);
                if (index >= 0 && index + 1 <= LaunchTree.Count)
                {
                    LaunchTree.Insert(index + 1, newVm);
                }
                else
                {
                    LaunchTree.Add(newVm);
                }
            }

            // Insert into Profiles collection
            int profIndex = Profiles.IndexOf(sourceVm);
            if (profIndex >= 0 && profIndex + 1 <= Profiles.Count)
            {
                Profiles.Insert(profIndex + 1, newVm);
            }
            else
            {
                Profiles.Add(newVm);
            }

            SaveProfilesToStore();

            // Populate form with copied profile so user can immediately edit credentials
            OnProfileEditRequested(this, newVm);

            StatusMessage = $"Copied profile to '{candidateName}'. Modify credentials and click Save.";
        }

        private void OnFolderRenameCommitted(object? sender, string newName)
        {
            if (sender is not LaunchFolderViewModel folder) return;
            RenameFolder(folder, newName);
        }

        public void RenameFolder(LaunchFolderViewModel folder, string newName)
        {
            // '/' and '\' separate folders in a path; Linux allows '\' in a file name, so it is removed explicitly.
            string cleanName = string.Concat(newName.Split([.. Path.GetInvalidFileNameChars(), '/', '\\'])).Trim();
            if (string.IsNullOrWhiteSpace(cleanName))
            {
                folder.CancelRename();
                return;
            }

            string oldPath = folder.FolderPath;
            string parentPath = folder.Parent != null ? folder.Parent.FolderPath : string.Empty;
            string newPath = string.IsNullOrEmpty(parentPath) ? cleanName : $"{parentPath}/{cleanName}";

            if (string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase))
            {
                folder.Name = cleanName;
                return;
            }

            // Renaming onto a folder that already exists merges the two (#638): refused when a profile name would then
            // be in the same folder twice, otherwise the renamed folder's contents move into the existing one.
            var siblings = folder.Parent != null ? folder.Parent.Children : LaunchTree;
            var mergeTarget = siblings.OfType<LaunchFolderViewModel>()
                .FirstOrDefault(f => f != folder && string.Equals(f.Name, cleanName, StringComparison.OrdinalIgnoreCase));
            if (mergeTarget != null)
            {
                string? clash = FindMergeClash(folder, mergeTarget);
                if (clash != null)
                {
                    folder.CancelRename();
                    StatusMessage = $"Not renamed: '{mergeTarget.FolderPath}' already has a profile named '{clash}'. Rename one of them first.";
                    return;
                }
                MergeFolderInto(folder, mergeTarget);
                SyncProfilesCollectionWithTree();
                SaveProfilesToStore();
                StatusMessage = $"Merged folder '{oldPath}' into '{mergeTarget.FolderPath}'.";
                return;
            }

            // Move directory on disk
            string oldDiskDir = Path.Combine(GordianStorage.ProfilesDirectory, oldPath.Replace('/', Path.DirectorySeparatorChar));
            string newDiskDir = Path.Combine(GordianStorage.ProfilesDirectory, newPath.Replace('/', Path.DirectorySeparatorChar));

            if (Directory.Exists(oldDiskDir))
            {
                try
                {
                    if (!Directory.Exists(newDiskDir))
                    {
                        Directory.Move(oldDiskDir, newDiskDir);
                    }
                }
                catch
                {
                    // Best-effort directory move
                }
            }

            folder.Name = cleanName;
            folder.FolderPath = newPath;

            // Recursively update child folders and profiles
            UpdateDescendantPaths(folder);
            SaveProfilesToStore();

            StatusMessage = $"Renamed folder to '{cleanName}'.";
        }

        /// <summary>
        /// The first profile name that would be in one folder twice if <paramref name="source"/>'s contents moved into
        /// <paramref name="target"/> (subfolders of the same name merge too), or null when none would.
        /// </summary>
        private static string? FindMergeClash(LaunchFolderViewModel source, LaunchFolderViewModel target)
        {
            foreach (var profile in source.Children.OfType<ProfileItemViewModel>())
            {
                if (target.Children.OfType<ProfileItemViewModel>().Any(p =>
                        string.Equals(p.ProfileName.Trim(), profile.ProfileName.Trim(), StringComparison.OrdinalIgnoreCase)))
                    return profile.ProfileName;
            }
            foreach (var sub in source.Children.OfType<LaunchFolderViewModel>())
            {
                var match = target.Children.OfType<LaunchFolderViewModel>()
                    .FirstOrDefault(f => string.Equals(f.Name, sub.Name, StringComparison.OrdinalIgnoreCase));
                if (match != null && FindMergeClash(sub, match) is { } clash) return clash;
            }
            return null;
        }

        /// <summary>
        /// Moves every child of <paramref name="source"/> into <paramref name="target"/> (merging subfolders of the same
        /// name), rewrites the moved profiles' folder and files, and removes <paramref name="source"/>. Callers check
        /// <see cref="FindMergeClash"/> first.
        /// </summary>
        private void MergeFolderInto(LaunchFolderViewModel source, LaunchFolderViewModel target)
        {
            foreach (var child in source.Children.ToList())
            {
                if (child is LaunchFolderViewModel sub)
                {
                    var match = target.Children.OfType<LaunchFolderViewModel>()
                        .FirstOrDefault(f => string.Equals(f.Name, sub.Name, StringComparison.OrdinalIgnoreCase));
                    if (match != null)
                    {
                        MergeFolderInto(sub, match);
                    }
                    else
                    {
                        foreach (var moved in sub.GetDescendantProfiles()) moved.Profile.DeleteFile(GordianStorage.ProfilesDirectory);
                        source.RemoveChild(sub);
                        target.AddChild(sub);
                        sub.FolderPath = $"{target.FolderPath}/{sub.Name}";
                        UpdateDescendantPaths(sub);
                    }
                }
                else if (child is ProfileItemViewModel profile)
                {
                    source.RemoveChild(profile);
                    profile.Profile.DeleteFile(GordianStorage.ProfilesDirectory);
                    profile.Profile.Folder = target.FolderPath;
                    profile.Profile.SaveToFile(GordianStorage.ProfilesDirectory);
                    target.AddChild(profile);
                }
            }
            target.UpdateCheckStateFromChildren();

            source.DeleteRequested -= OnFolderDeleteRequested;
            source.RenameCommitted -= OnFolderRenameCommitted;
            source.MoveUpRequested -= OnFolderMoveUpRequested;
            source.MoveDownRequested -= OnFolderMoveDownRequested;
            RemoveNodeFromTree(source);

            string oldDiskDir = Path.Combine(GordianStorage.ProfilesDirectory, source.FolderPath.Replace('/', Path.DirectorySeparatorChar));
            try
            {
                if (Directory.Exists(oldDiskDir) && Directory.GetFileSystemEntries(oldDiskDir, "*", SearchOption.AllDirectories).All(Directory.Exists))
                    Directory.Delete(oldDiskDir, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best-effort: only empty folders are removed.
            }
        }

        private void UpdateDescendantPaths(LaunchFolderViewModel folder)
        {
            foreach (var child in folder.Children)
            {
                if (child is LaunchFolderViewModel sub)
                {
                    sub.FolderPath = $"{folder.FolderPath}/{sub.Name}";
                    UpdateDescendantPaths(sub);
                }
                else if (child is ProfileItemViewModel profile)
                {
                    profile.Profile.Folder = folder.FolderPath;
                    profile.Profile.SaveToFile(GordianStorage.ProfilesDirectory);
                }
            }
        }

        private ProfileItemViewModel AddProfileToTree(AccountProfile profile)
        {
            var vm = new ProfileItemViewModel(profile, _sessionRegistry);
            WireProfileEvents(vm);
            Profiles.Add(vm);

            if (string.IsNullOrWhiteSpace(profile.Folder))
            {
                LaunchTree.Add(vm);
            }
            else
            {
                var folder = GetOrCreateFolder(profile.Folder);
                folder.AddChild(vm);
            }

            return vm;
        }

        private LaunchFolderViewModel GetOrCreateFolder(string folderPath)
        {
            string[] parts = folderPath.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
            LaunchFolderViewModel? currentFolder = null;
            string accumulatedPath = string.Empty;

            foreach (var part in parts)
            {
                accumulatedPath = string.IsNullOrEmpty(accumulatedPath) ? part : $"{accumulatedPath}/{part}";
                ObservableCollection<LaunchTreeNodeViewModel> searchList =
                    currentFolder != null ? currentFolder.Children : LaunchTree;

                var existing = searchList.OfType<LaunchFolderViewModel>()
                    .FirstOrDefault(f => string.Equals(f.Name, part, StringComparison.OrdinalIgnoreCase));

                if (existing == null)
                {
                    existing = new LaunchFolderViewModel(part, accumulatedPath, currentFolder);
                    existing.DeleteRequested += OnFolderDeleteRequested;
                    existing.RenameCommitted += OnFolderRenameCommitted;
                    existing.MoveUpRequested += OnFolderMoveUpRequested;
                    existing.MoveDownRequested += OnFolderMoveDownRequested;
                    if (currentFolder != null)
                    {
                        currentFolder.AddChild(existing);
                    }
                    else
                    {
                        LaunchTree.Add(existing);
                    }
                }

                currentFolder = existing;
            }

            return currentFolder!;
        }

        private void RemoveNodeFromTree(LaunchTreeNodeViewModel node)
        {
            if (node.Parent != null)
            {
                node.Parent.RemoveChild(node);
            }
            else
            {
                LaunchTree.Remove(node);
            }
        }

        private void OnFolderDeleteRequested(object? sender, LaunchFolderViewModel folder)
        {
            int profileCount = folder.CountDescendantProfiles();
            if (profileCount == 0)
            {
                ExecuteDeleteFolderAndContents(folder);
                return;
            }

            ConfirmDeleteModalTitle = "Confirm Folder Deletion";
            ConfirmDeleteModalMessage = $"Folder \"{folder.Name}\" contains {profileCount} profile(s). All profiles within this folder will be deleted also.\n\nDo you wish to delete \"{folder.Name}\" and its {profileCount} profile(s)?";
            ConfirmDeleteModalActionCommand = new RelayCommand(() =>
            {
                ExecuteDeleteFolderAndContents(folder);
                IsConfirmDeleteModalVisible = false;
            });
            IsConfirmDeleteModalVisible = true;
        }

        public void ExecuteDeleteFolderAndContents(LaunchFolderViewModel folder)
        {
            var profilesToDelete = folder.GetDescendantProfiles();
            int count = profilesToDelete.Count;

            foreach (var profileItem in profilesToDelete)
            {
                profileItem.Terminate();
                profileItem.Profile.DeleteFile(GordianStorage.ProfilesDirectory);
                UnwireProfileEvents(profileItem);
                Profiles.Remove(profileItem);
            }

            folder.DeleteRequested -= OnFolderDeleteRequested;
            folder.RenameCommitted -= OnFolderRenameCommitted;
            folder.MoveUpRequested -= OnFolderMoveUpRequested;
            folder.MoveDownRequested -= OnFolderMoveDownRequested;
            RemoveNodeFromTree(folder);

            string folderDiskPath = Path.Combine(GordianStorage.ProfilesDirectory, folder.FolderPath.Replace('/', Path.DirectorySeparatorChar));
            if (Directory.Exists(folderDiskPath))
            {
                try
                {
                    Directory.Delete(folderDiskPath, true);
                }
                catch
                {
                    // Best-effort directory cleanup
                }
            }

            SaveProfilesToStore();

            StatusMessage = $"Deleted folder '{folder.Name}'{(count > 0 ? $" and {count} profile(s)" : "")}.";
        }

        private void OnFolderMoveUpRequested(object? sender, LaunchFolderViewModel folder)
        {
            MoveFolderUp(folder);
        }

        private void OnFolderMoveDownRequested(object? sender, LaunchFolderViewModel folder)
        {
            MoveFolderDown(folder);
        }

        public void OpenProfilesDirectory()
        {
            string dir = GordianStorage.ProfilesDirectory;
            if (!Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            try
            {
                if (OperatingSystem.IsWindows())
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"\"{dir}\"",
                        UseShellExecute = true
                    });
                }
                else if (OperatingSystem.IsMacOS())
                {
                    System.Diagnostics.Process.Start("open", $"\"{dir}\"");
                }
                else
                {
                    System.Diagnostics.Process.Start("xdg-open", $"\"{dir}\"");
                }
                StatusMessage = $"Opened profiles directory: {dir}";
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.App, "Failed to open the profiles directory", ex);
                StatusMessage = $"Failed to open profiles directory: {ex.Message}";
            }
        }

        private void WireProfileEvents(ProfileItemViewModel vm)
        {
            vm.EditRequested += OnProfileEditRequested;
            vm.DeleteRequested += OnProfileDeleteRequested;
            vm.CopyRequested += OnProfileCopyRequested;
            vm.MoveUpRequested += OnProfileMoveUpRequested;
            vm.MoveDownRequested += OnProfileMoveDownRequested;
            vm.SelectionChanged += OnProfileSelectionChanged;
        }

        private void UnwireProfileEvents(ProfileItemViewModel vm)
        {
            vm.EditRequested -= OnProfileEditRequested;
            vm.DeleteRequested -= OnProfileDeleteRequested;
            vm.CopyRequested -= OnProfileCopyRequested;
            vm.MoveUpRequested -= OnProfileMoveUpRequested;
            vm.MoveDownRequested -= OnProfileMoveDownRequested;
            vm.SelectionChanged -= OnProfileSelectionChanged;
        }

        private void OnProfileSelectionChanged(object? sender, ProfileItemViewModel item)
        {
            SaveProfilesToStore();
        }

        private void OnProfileCopyRequested(object? sender, ProfileItemViewModel item)
        {
            CopyProfile(item);
        }

        private void OnProfileMoveUpRequested(object? sender, ProfileItemViewModel item)
        {
            MoveProfileUp(item);
        }

        private void OnProfileMoveDownRequested(object? sender, ProfileItemViewModel item)
        {
            MoveProfileDown(item);
        }

        private void SyncProfilesCollectionWithTree()
        {
            var treeProfiles = new List<ProfileItemViewModel>();
            CollectProfileViewModelsInTreeOrder(LaunchTree, treeProfiles);

            for (int i = 0; i < treeProfiles.Count; i++)
            {
                int curIndex = Profiles.IndexOf(treeProfiles[i]);
                if (curIndex >= 0 && curIndex != i)
                {
                    Profiles.Move(curIndex, i);
                }
            }
        }

        private static void CollectProfileViewModelsInTreeOrder(IEnumerable<LaunchTreeNodeViewModel> nodes, List<ProfileItemViewModel> list)
        {
            foreach (var node in nodes)
            {
                if (node is ProfileItemViewModel profile)
                {
                    list.Add(profile);
                }
                else if (node is LaunchFolderViewModel folder)
                {
                    CollectProfileViewModelsInTreeOrder(folder.Children, list);
                }
            }
        }

        /// <summary>
        /// Whether the editor's secret fields hold something the locked key store can't save: a secret typed or changed
        /// compared with <paramref name="existing"/>. Looks the key up only when there is such a secret or the profile is
        /// itself locked.
        /// </summary>
        private bool LockedStoreBlocksSave(AccountProfile? existing)
        {
            bool lsb = FormIsLsb;
            string password = FormPassword, polPassword = lsb ? string.Empty : FormPolPassword, otpSeed = FormOtpSeed.Trim();
            bool changed = !string.Equals(password, existing?.Password ?? string.Empty, StringComparison.Ordinal)
                || !string.Equals(polPassword, existing?.PolPassword ?? string.Empty, StringComparison.Ordinal)
                || !string.Equals(otpSeed, existing?.OtpSeed ?? string.Empty, StringComparison.Ordinal);
            bool hasSecret = password.Length > 0 || polPassword.Length > 0 || otpSeed.Length > 0;
            if (!(changed && hasSecret)) return false;
            return MasterKeyStore.IsLocked;
        }

        public void SaveProfilesToStore()
        {
            if (!ProfilesLoaded)
            {
                GordianLog.Debug(LogCategories.Profile, "Not saving the profiles: they have not loaded yet.");
                return;
            }
            var doc = new ProfileStoreDocument();
            CollectFolderEntries(LaunchTree, doc.Folders);
            CollectProfilesInTreeOrder(LaunchTree, doc.Profiles);
            doc.DefaultGameDirectory = _defaultGameDirectory;
            ProfileStorageService.Save(GordianStorage.ProfilesDirectory, doc);
        }

        private static void CollectFolderEntries(IEnumerable<LaunchTreeNodeViewModel> nodes, List<ProfileFolderEntry> folders)
        {
            foreach (var node in nodes)
            {
                if (node is LaunchFolderViewModel folder)
                {
                    folders.Add(new ProfileFolderEntry(folder.FolderPath, folder.IsExpanded));
                    CollectFolderEntries(folder.Children, folders);
                }
            }
        }

        private static void CollectProfilesInTreeOrder(IEnumerable<LaunchTreeNodeViewModel> nodes, List<AccountProfile> profiles)
        {
            foreach (var node in nodes)
            {
                if (node is ProfileItemViewModel profileItem)
                {
                    profiles.Add(profileItem.Profile);
                }
                else if (node is LaunchFolderViewModel folder)
                {
                    CollectProfilesInTreeOrder(folder.Children, profiles);
                }
            }
        }

        private void OnProfileEditRequested(object? sender, ProfileItemViewModel item)
        {
            _editingOriginalProfileName = item.Profile.ProfileName;
            _editingOriginalFolder = item.Profile.Folder;
            _editingProfileId = item.Profile.Id;
            FormProfileName = item.Profile.ProfileName;
            FormCharacterName = item.Profile.CharacterName;
            FormCharacterSlot = item.Profile.CharacterSlot;
            FormAutoLogin = item.Profile.EffectiveLoginMode == ProfileLoginMode.AutoLogin;
            FormFolder = item.Profile.Folder;
            FormServerType = item.Profile.EffectiveServerType;
            FormServerHost = item.Profile.EffectiveServerType == ProfileServerType.LandSandBoat ? item.Profile.EffectiveServerHost : item.Profile.ServerHost;
            FormServerPort = item.Profile.EffectiveServerPort;
            FormDataPort = item.Profile.EffectiveDataPort;
            FormViewPort = item.Profile.EffectiveViewPort;
            FormLobbyTransportIndex = (int)item.Profile.LobbyTransport;
            FormUsername = item.Profile.Username;
            FormPassword = item.Profile.Password;
            FormPolId = item.Profile.PolId;
            FormPolPassword = item.Profile.PolPassword;
            FormGameDirectory = item.Profile.GameDirectory;
            FormOtpSeed = item.Profile.OtpSeed;
            FormTwoFactorMode = item.Profile.EffectiveTwoFactorMode;
            FormShowPasswords = false;

            OnPropertyChanged(nameof(IsEditing));
            OnPropertyChanged(nameof(FormTitle));
            IsEditorOpen = true;
            StatusMessage = $"Editing profile '{item.Profile.ProfileName}'. Modify fields and click Save.";
        }

        /// <summary>
        /// Opens the editor on a blank LandSandBoat profile. The new profile goes in the folder selected in the launch
        /// list (or the folder of the selected profile), the root otherwise; dragging it moves it afterwards.
        /// </summary>
        public void NewProfile()
        {
            ClearForm();
            // A new profile starts with the app-wide install folder; it can be changed per profile (a server shipping its
            // own client files, say).
            FormGameDirectory = DefaultGameDirectory;
            FormFolder = SelectedTreeNode switch
            {
                LaunchFolderViewModel folder => folder.FolderPath,
                ProfileItemViewModel { Parent: LaunchFolderViewModel parent } => parent.FolderPath,
                _ => string.Empty,
            };
            IsEditorOpen = true;
        }

        private void OnProfileDeleteRequested(object? sender, ProfileItemViewModel item)
        {
            // Terminate any live session before deleting
            item.Terminate();

            // Delete file from storage
            item.Profile.DeleteFile(GordianStorage.ProfilesDirectory);

            // Detach events and remove from collection
            UnwireProfileEvents(item);
            Profiles.Remove(item);
            RemoveNodeFromTree(item);

            SaveProfilesToStore();

            // If we were editing this profile, clear the form
            if (_editingProfileId != null && string.Equals(_editingProfileId, item.Profile.Id, StringComparison.Ordinal))
            {
                ClearForm();
            }

            StatusMessage = $"Deleted profile '{item.Profile.ProfileName}'.";
        }

        /// <summary>
        /// Opens the profile editor filled in from <paramref name="template"/> (a just-created LSB account, #652) on the
        /// Profiles tab, starting from the default install like any new profile. A name already in use gets a number.
        /// </summary>
        public void OpenPrefilledProfile(AccountProfile template)
        {
            NewProfile();
            string name = string.IsNullOrWhiteSpace(template.ProfileName) ? template.Username : template.ProfileName.Trim();
            // Free within the folder the new profile goes in (#638).
            FormProfileName = ProfilePath.FreeNameInFolder(Profiles.Select(p => p.Profile), FormFolder, name, n => $"{name} {n}");
            FormServerType = template.EffectiveServerType;
            FormServerHost = template.EffectiveServerHost;
            FormServerPort = template.EffectiveServerPort;
            FormDataPort = template.EffectiveDataPort;
            FormViewPort = template.EffectiveViewPort;
            FormUsername = template.Username;
            FormPassword = template.Password;
            // A key from two-factor setup during account creation: the profile makes the codes itself.
            FormOtpSeed = template.OtpSeed ?? string.Empty;
            FormTwoFactorMode = template.EffectiveTwoFactorMode;
            SelectedTabIndex = ProfilesTabIndex;
            StatusMessage = $"New profile for account '{template.Username}': add a character or two-factor if you like, then Save.";
        }

        /// <summary>Saves a profile changed outside the editor (a password or key from the LSB Accounts tab) and refreshes its card.</summary>
        public void SaveChangedProfile(AccountProfile profile)
        {
            if (MasterKeyStore.IsLocked)
                StatusMessage = $"'{profile.ProfileName}': the new password or key is not saved while the OS key store is locked or refuses access. Unlock it (or allow access), restart GordianXI and save it again.";
            profile.SaveToFile(GordianStorage.ProfilesDirectory);
            SaveProfilesToStore();
            Profiles.FirstOrDefault(p => ReferenceEquals(p.Profile, profile))?.RefreshProfile();
        }

        public void ClearForm()
        {
            _editingOriginalProfileName = null;
            _editingOriginalFolder = null;
            _editingProfileId = null;
            FormProfileName = string.Empty;
            FormCharacterName = string.Empty;
            FormCharacterSlot = 0;
            FormAutoLogin = false;
            FormFolder = string.Empty;
            FormServerType = ProfileServerType.LandSandBoat;
            FormServerHost = string.Empty;
            FormServerPort = AccountProfile.DefaultLsbAuthPort;
            FormDataPort = AccountProfile.DefaultLsbDataPort;
            FormViewPort = AccountProfile.DefaultLsbViewPort;
            FormLobbyTransportIndex = (int)LsbLobbyTransport.Auto;
            FormUsername = string.Empty;
            FormPassword = string.Empty;
            FormPolId = string.Empty;
            FormPolPassword = string.Empty;
            FormGameDirectory = string.Empty;
            FormOtpSeed = string.Empty;
            FormTwoFactorMode = TwoFactorMode.None;
            FormShowPasswords = false;

            OnPropertyChanged(nameof(IsEditing));
            OnPropertyChanged(nameof(FormTitle));
            IsEditorOpen = false;
            StatusMessage = string.Empty;
        }

        /// <summary>Why the editor's values cannot be saved, or null.</summary>
        private string? ValidateForm()
        {
            if (string.IsNullOrWhiteSpace(FormProfileName)) return "Profile name cannot be empty.";

            // A name is unique within its launch-list folder (#638): Horizon/Gordian and Retail/Gordian may both exist.
            // '/' separates folders in a profile path (--profile Horizon/Gordian), so a name cannot hold one.
            string name = FormProfileName.Trim();
            if (ProfilePath.HasSeparator(name)) return "A profile name cannot contain '/' or '\\'.";
            string folder = ProfilePath.NormalizeFolder(FormFolder);
            if (ProfilePath.FindNameInFolder(Profiles.Select(p => p.Profile), folder, name, _editingProfileId) != null)
                return folder.Length == 0
                    ? $"A profile named '{name}' already exists. Choose another name."
                    : $"A profile named '{name}' already exists in '{folder}'. Choose another name.";

            if (FormAutoLogin && string.IsNullOrWhiteSpace(FormCharacterName) && FormCharacterSlot is < 1 or > 16)
                return "Auto-Login needs a Character Name or a Character Slot (1-16).";

            if (FormIsLsb)
            {
                if (string.IsNullOrWhiteSpace(FormServerHost)) return "A LandSandBoat profile needs a Server Host.";
                if (FormServerPort is < 1 or > 65535 || FormDataPort is < 1 or > 65535 || FormViewPort is < 1 or > 65535)
                    return "Ports must be between 1 and 65535.";
            }
            else
            {
                // Field lengths from docs/network/retail-login-spec.md section 6.1.
                if (FormPolId.Trim().Length > 8) return "The POL ID is 8 characters.";
                if (FormPolPassword.Length > 16) return "The POL Password is at most 16 characters.";
                if (FormUsername.Trim().Length > 16) return "The Square Enix ID is at most 16 characters.";
            }

            if (FormTwoFactorKey && !TotpEngine.IsValidSecret(FormOtpSeed))
                return "The authenticator key must be the Base32 key from the authenticator setup (letters and digits 2-7, at least 16).";

            if (!string.IsNullOrWhiteSpace(FormGameDirectory) && !AppResourceManager.LooksLikeGameDirectory(FormGameDirectory))
                return $"'{FormGameDirectory.Trim()}' is not an FFXI install folder (it has no VTABLE.DAT and FTABLE.DAT).";

            return null;
        }

        private void SaveProfile()
        {
            if (!ProfilesLoaded)
            {
                StatusMessage = "The saved profiles are still loading; try again in a moment.";
                return;
            }
            string? problem = ValidateForm();
            if (problem != null)
            {
                StatusMessage = problem;
                return;
            }

            string targetName = FormProfileName.Trim();
            string targetFolder = ProfilePath.NormalizeFolder(FormFolder);

            // If renaming an existing profile or moving folder, clean up the old file. Compared exactly: a rename that
            // only changes capitals is a different file name on a case-sensitive file system (#638).
            if (!string.IsNullOrEmpty(_editingOriginalProfileName))
            {
                if (!string.Equals(_editingOriginalProfileName, targetName, StringComparison.Ordinal) ||
                    !string.Equals(ProfilePath.NormalizeFolder(_editingOriginalFolder), targetFolder, StringComparison.Ordinal))
                {
                    var oldProfile = new AccountProfile
                    {
                        ProfileName = _editingOriginalProfileName,
                        Folder = _editingOriginalFolder ?? string.Empty
                    };
                    oldProfile.DeleteFile(GordianStorage.ProfilesDirectory);
                }
            }

            // The profile being edited, found by its id: names repeat across folders (#638).
            var existing = _editingProfileId == null
                ? null
                : Profiles.FirstOrDefault(p => string.Equals(p.Profile.Id, _editingProfileId, StringComparison.Ordinal));

            bool isSelected = existing?.IsSelectedForLaunch == true;

            // While the OS key store refuses the master key nothing can be encrypted (#531, PR #830): a typed secret would
            // be lost, and a locked profile's saved ones must not be saved over.
            if (LockedStoreBlocksSave(existing?.Profile))
            {
                StatusMessage = "The OS key store is locked or refuses access, so passwords and authenticator keys can't be saved now. " +
                    "Unlock it (or allow GordianXI access) and restart GordianXI, or leave the password and key fields as they were to save the other changes.";
                return;
            }

            // Only the chosen server type's fields are kept, so a profile switched from one type to the other carries
            // nothing of the old one.
            bool lsb = FormIsLsb;
            var profile = new AccountProfile
            {
                Id = existing?.Profile.Id ?? AccountProfile.NewId(),
                ProfileName = targetName,
                CharacterName = FormCharacterName.Trim(),
                CharacterSlot = FormCharacterSlot is >= 1 and <= 16 ? FormCharacterSlot : 0,
                LoginMode = FormAutoLogin ? ProfileLoginMode.AutoLogin : ProfileLoginMode.CharacterSelect,
                ServerType = FormServerType,
                Folder = targetFolder,
                ServerHost = lsb ? FormServerHost.Trim() : string.Empty,
                ServerPort = lsb ? FormServerPort : AccountProfile.DefaultLsbAuthPort,
                DataPort = lsb ? FormDataPort : 0,
                ViewPort = lsb ? FormViewPort : 0,
                LobbyTransport = lsb && Enum.IsDefined((LsbLobbyTransport)FormLobbyTransportIndex) ? (LsbLobbyTransport)FormLobbyTransportIndex : LsbLobbyTransport.Auto,
                Username = FormUsername.Trim(),
                Password = FormPassword,
                PolId = lsb ? string.Empty : FormPolId.Trim(),
                PolPassword = lsb ? string.Empty : FormPolPassword,
                GameDirectory = FormGameDirectory.Trim(),
                // Kept whatever the mode: an authenticator key is hard to get again, so switching modes must not lose it.
                OtpSeed = FormOtpSeed.Trim(),
                TwoFactor = FormTwoFactorMode,
                IsSelectedForLaunch = existing != null ? isSelected : true,
                // Not on the form: the zoom an older build saved on the profile carries over, to seed its characters (#680).
                // SecretsNeedReentry is left false: the player has seen the editor, with any undecryptable secret empty (#531).
                LegacyCameraZoom = existing?.Profile.LegacyCameraZoom,
                // Not on the form either: the lobby Config window's settings (#554) stay as the lobby saved them.
                Lobby = existing?.Profile.Lobby.Clone() ?? new LobbySettings(),
            };

            // A locked profile's saved secrets go back to the file exactly as they were.
            if (existing != null) profile.KeepHeldSecretsFrom(existing.Profile);

            profile.SaveToFile(GordianStorage.ProfilesDirectory);

            if (existing != null)
            {
                int index = Profiles.IndexOf(existing);
                // Remember where the profile sits in the tree: a save that keeps its folder must keep its position.
                bool sameFolder = ProfilePath.SameFolder(existing.Profile.Folder, targetFolder);
                int treeIndex = existing.Parent != null ? existing.Parent.Children.IndexOf(existing) : LaunchTree.IndexOf(existing);
                UnwireProfileEvents(existing);
                RemoveNodeFromTree(existing);

                var updatedVm = new ProfileItemViewModel(profile, _sessionRegistry);
                WireProfileEvents(updatedVm);
                Profiles[index] = updatedVm;

                if (string.IsNullOrWhiteSpace(profile.Folder))
                {
                    if (sameFolder && treeIndex >= 0) LaunchTree.Insert(Math.Min(treeIndex, LaunchTree.Count), updatedVm);
                    else LaunchTree.Add(updatedVm);
                }
                else
                {
                    var folderVm = GetOrCreateFolder(profile.Folder);
                    if (sameFolder && treeIndex >= 0) folderVm.InsertChild(treeIndex, updatedVm);
                    else folderVm.AddChild(updatedVm);
                }
            }
            else
            {
                AddProfileToTree(profile);
            }

            foreach (var node in LaunchTree)
            {
                if (node is LaunchFolderViewModel f)
                {
                    f.UpdateCheckStateFromChildren();
                }
            }

            SaveProfilesToStore();

            ClearForm();
            StatusMessage = $"Saved profile '{profile.ProfileName}'.";
        }

        /// <summary>
        /// Why a profile must not be launched right now, or null. Online status is per profile (#180), but the server
        /// allows one session per account (a second login is denied and drops the first), so an account that already
        /// has a character in game blocks every other profile of that account.
        /// </summary>
        public string? GetLaunchSkipReason(AccountProfile profile)
        {
            if (_sessionRegistry.IsProfileOnline(profile.Id, profile.ProfileName, profile.CharacterName))
            {
                return $"Profile '{ProfilePath.Format(profile)}' ({profile.Username}) is already active in memory. Skipped.";
            }
            if (_sessionRegistry.TryGetActiveAccountSession(profile.Username, out var live) && live != null)
            {
                return $"Account '{profile.Username}' already has a character in game ({live.CharacterName}). Skipped.";
            }
            return null;
        }

        private void LaunchSelected()
        {
            var rawProfiles = Profiles.Select(vm => vm.Profile).ToList();
            var targetsToLaunch = rawProfiles.Where(p => p.IsSelectedForLaunch).ToList();
            if (targetsToLaunch.Count == 0)
            {
                StatusMessage = "No profiles selected for launch.";
                return;
            }

            LaunchProfiles(targetsToLaunch);
        }

        /// <summary>
        /// Logs in one saved profile for the <c>--profile</c> launch option, retail or private server, through the same
        /// checks as the Launch button. <paramref name="spec"/> is a profile name, or a folder path and name such as
        /// <c>Horizon/Gordian</c> (<see cref="ProfilePath.Find"/>), never the hidden id. A bare name that profiles in
        /// several folders share launches nothing and lists their paths instead (#638).
        /// </summary>
        public void LaunchProfileByName(string spec)
        {
            var matches = ProfilePath.Find(Profiles.Select(vm => vm.Profile), spec);
            if (matches.Count == 0)
            {
                StatusMessage = $"Launch option: no profile named {spec}.";
                GordianLog.Warn(LogCategories.Profile, StatusMessage);
                return;
            }
            if (matches.Count > 1)
            {
                StatusMessage = $"Launch option: {matches.Count} profiles are named {spec}; use one of: {string.Join(", ", matches.Select(ProfilePath.Format))}.";
                GordianLog.Warn(LogCategories.Profile, StatusMessage);
                return;
            }
            LaunchProfiles([matches[0]]);
        }

        /// <summary>A login stopped because every two-factor code the server would take now was just used (#652).</summary>
        private sealed class TwoFactorCodeNotReadyException(string message) : InvalidOperationException(message);

        /// <summary>The ledger accounts with a "new two-factor code ready" notice pending, so each gets one notice.</summary>
        private readonly HashSet<string> _pendingCodeNotices = new(StringComparer.Ordinal);

        /// <summary>
        /// For an LSB profile with a stored authenticator key, makes each login attempt's code through the shared
        /// <see cref="TotpCodeLedger"/>, so a login soon after another (Log Out, a retry, right after two-factor setup)
        /// never resends a code LandSandBoat already accepted; null for the other modes, which send
        /// <see cref="TakeOneTimeCode"/>'s code. When every usable code was just sent, the login stops instead of waiting,
        /// and "New two-factor code ready" goes to the status box and the log once the next one can be used; the player
        /// launches again then (maintainer, #652).
        /// </summary>
        private Func<CancellationToken, Task<string>>? LsbOneTimeCode(AccountProfile profile)
        {
            if (profile.EffectiveTwoFactorMode != TwoFactorMode.AuthenticatorKey || !TotpEngine.IsValidSecret(profile.OtpSeed)) return null;
            string account = TotpCodeLedger.AccountKey(profile.EffectiveServerHost, profile.EffectiveServerPort, profile.Username);
            string secret = profile.OtpSeed;
            return _ =>
            {
                string? code = TotpCodeLedger.Shared.TryTake(account, secret, DateTimeOffset.UtcNow, out var wait);
                if (code != null) return Task.FromResult(code);
                NoticeWhenCodeReady(profile.ProfileName, account, wait);
                throw new TwoFactorCodeNotReadyException(
                    $"the last two-factor codes for this account were just used. A new code is ready in {Math.Ceiling(wait.TotalSeconds):0} s; launch again then.");
            };
        }

        /// <summary>Writes "New two-factor code ready" to the status box and the log after <paramref name="wait"/>, once per account.</summary>
        private void NoticeWhenCodeReady(string profileName, string account, TimeSpan wait)
        {
            lock (_pendingCodeNotices)
            {
                if (!_pendingCodeNotices.Add(account)) return;
            }
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(wait).ConfigureAwait(false);
                    string message = $"[{profileName}] New two-factor code ready.";
                    GordianLog.Info(LogCategories.LsbLogin, message);
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => StatusMessage = message);
                }
                finally
                {
                    lock (_pendingCodeNotices) _pendingCodeNotices.Remove(account);
                }
            });
        }

        /// <summary>
        /// The one-time code a login of <paramref name="profile"/> sends now. A code typed on the card is used once: it is
        /// cleared from the card here, and a later login (the return to character select after Log Out) needs a new one.
        /// </summary>
        private string TakeOneTimeCode(AccountProfile profile)
        {
            string code = profile.ResolveOneTimeCode();
            if (profile.EffectiveTwoFactorMode == TwoFactorMode.EnterAtLaunch)
            {
                if (!AccountProfile.IsValidOneTimeCode(code))
                    throw new InvalidOperationException("enter the current 6-digit authenticator code on the profile's card, then launch again.");
                profile.EnteredOneTimeCode = string.Empty;
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    Profiles.FirstOrDefault(vm => ReferenceEquals(vm.Profile, profile))?.RefreshEnteredCode());
            }
            return code;
        }

        private void LaunchProfiles(List<AccountProfile> targetsToLaunch)
        {
            // Separate LandSandBoat profiles (LsbLoginClient) from retail profiles (direct retail login)
            var directLsbProfiles = new List<AccountProfile>();
            var directRetailProfiles = new List<AccountProfile>();
            var lsbHolds = new List<AppResourceManager.LaunchHold>();
            var retailHolds = new List<AppResourceManager.LaunchHold>();
            var problems = new List<string>();

            foreach (var p in targetsToLaunch)
            {
                // What the profile itself is missing (a server host, its authenticator code), then its FFXI install: one
                // install is loaded at a time, switched only while nothing uses it (AppResourceManager, #665). The hold
                // keeps it loaded until this batch's launches have their lobby window or session (or failed).
                string? problem = p.GetLaunchProblem();
                AppResourceManager.LaunchHold? hold = null;
                if (problem == null) problem = AppResourceManager.SelectForLaunch(p.GameDirectory, out hold);
                if (problem != null)
                {
                    problems.Add($"[{p.ProfileName}] Not launched: it {problem}");
                    continue;
                }

                if (p.EffectiveServerType == ProfileServerType.LandSandBoat)
                {
                    directLsbProfiles.Add(p);
                    if (hold != null) lsbHolds.Add(hold);
                }
                else
                {
                    directRetailProfiles.Add(p);
                    if (hold != null) retailHolds.Add(hold);
                }
            }

            if (problems.Count > 0)
            {
                foreach (string problem in problems) GordianLog.Warn(LogCategories.Session, problem);
                StatusMessage = string.Join(Environment.NewLine, problems);
            }

            // 1. Launch LandSandBoat private server profiles natively via LsbLoginClient
            if (directLsbProfiles.Count > 0)
            {
                _ = Task.Run(async () =>
                {
                    var client = new LsbLoginClient { ConfirmServerCertificate = ConfirmServerCertificateAsync };
                    client.PacketInspected += (s, entry) =>
                    {
                        Inspector.OnPacketInspected(s, entry);
                    };
                    client.StatusChanged += (s, msg) =>
                    {
                        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                        {
                            StatusMessage = msg;
                        });
                    };
                    try
                    {
                        foreach (var profile in directLsbProfiles)
                        {
                            string? skipReason = GetLaunchSkipReason(profile);
                            if (skipReason != null)
                            {
                                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                                {
                                    StatusMessage = skipReason;
                                });
                                continue;
                            }

                            try
                            {
                                string serverHost = profile.EffectiveServerHost;
                                int connectPort = profile.EffectiveServerPort;
                                int dataPort = profile.EffectiveDataPort;
                                int viewPort = profile.EffectiveViewPort;
                                // The lobby login reports the install's FFXI version, as the legacy client does; LandSandBoat
                                // refuses one older than its CLIENT_VER by default.
                                client.ClientVersion = InstalledClientVersion(profile);

                                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                                {
                                    StatusMessage = $"[{profile.ProfileName}] Authenticating with LandSandBoat at {serverHost}:{connectPort}...";
                                });

                                string otp = TakeOneTimeCode(profile);

                                // No character on the profile: the character select screen, as the retail client always shows
                                // (#32). A profile with a character name or slot keeps the direct fast path.
                                if (UsesCharacterSelect(profile))
                                {
                                    await OpenLobbyAsync(client, profile, serverHost, connectPort, dataPort, viewPort, otp).ConfigureAwait(false);
                                    continue;
                                }

                                string? targetCharName = !string.IsNullOrWhiteSpace(profile.CharacterName)
                                    ? profile.CharacterName
                                    : null;

                                var ticket = await client.LoginAndSelectAsync(
                                    host: serverHost,
                                    username: profile.Username,
                                    password: profile.Password,
                                    otp: otp,
                                    connectPort: connectPort,
                                    dataPort: dataPort,
                                    viewPort: viewPort,
                                    targetCharacterName: targetCharName,
                                    targetCharacterSlot: profile.CharacterSlot,
                                    transport: profile.LobbyTransport,
                                    oneTimeCode: LsbOneTimeCode(profile)
                                ).ConfigureAwait(false);

                                // Log Out and a dropped connection go to the character select screen, as retail does (#235), even
                                // though this launch skipped it: LandSandBoat ends the map session on Log Out, so the launcher logs in
                                // to the lobby servers again (a new xi_data / xi_view session) exactly as after a character select
                                // launch (round 2 of #368 / #377 testing: before, Log Out on the fast path ended the session).
                                Func<Task> toLobby = () => OpenLobbyAsync(client, profile, serverHost, connectPort, dataPort, viewPort,
                                    TakeOneTimeCode(profile), showLicence: false);
                                await StartLsbSessionAsync(profile, ticket, afterLogout: toLobby).ConfigureAwait(false);
                            }
                            catch (TwoFactorCodeNotReadyException ex)
                            {
                                GordianLog.Warn(LogCategories.LsbLogin, $"[{profile.ProfileName}] Not launched: {ex.Message}");
                                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                                {
                                    StatusMessage = $"[{profile.ProfileName}] Not launched: {ex.Message}";
                                    RefreshAllStatuses();
                                });
                            }
                            catch (Exception ex)
                            {
                                GordianLog.Error(LogCategories.Session, $"Connection error for profile '{profile.ProfileName}'", ex);
                                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                                {
                                    StatusMessage = $"[{profile.ProfileName}] Connection error: {ex.Message}";
                                    RefreshAllStatuses();
                                });
                            }
                        }
                    }
                    finally
                    {
                        ReleaseLaunchHolds(lsbHolds);
                    }
                });
            }
            else
            {
                ReleaseLaunchHolds(lsbHolds);
            }

            // 2. Retail profiles log in directly (docs/network/retail-login.md), one at a time.
            if (directRetailProfiles.Count > 0)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        foreach (var profile in directRetailProfiles)
                        {
                            string? skipReason = GetLaunchSkipReason(profile);
                            if (skipReason != null)
                            {
                                Avalonia.Threading.Dispatcher.UIThread.Post(() => StatusMessage = skipReason);
                                continue;
                            }
                            try
                            {
                                await LaunchRetailAsync(profile).ConfigureAwait(false);
                            }
                            catch (Exception ex)
                            {
                                GordianLog.Error(LogCategories.Session, $"Retail login failed for profile '{profile.ProfileName}'", ex);
                                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                                {
                                    StatusMessage = $"[{profile.ProfileName}] {ex.Message}";
                                    RefreshAllStatuses();
                                });
                            }
                        }
                    }
                    finally
                    {
                        ReleaseLaunchHolds(retailHolds);
                    }
                });
            }
            else
            {
                ReleaseLaunchHolds(retailHolds);
            }
        }

        /// <summary>
        /// Lets the install switch again once a batch's launches are done (#665). Posted to the UI thread, after the
        /// lobby or session window those launches posted there, so the window counts as a user before the hold goes.
        /// </summary>
        private static void ReleaseLaunchHolds(List<AppResourceManager.LaunchHold> holds)
        {
            if (holds.Count == 0) return;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                foreach (var hold in holds) hold.Dispose();
            });
        }

        /// <summary>
        /// Asks the user whether to trust an auth server certificate that does not verify (#445): the first time a
        /// self-signed LandSandBoat server is used, or, as a warning, when a trusted server's certificate changed.
        /// Completes with the answer; a cancelled login counts as a refusal.
        /// </summary>
        private Task<bool> ConfirmServerCertificateAsync(ServerCertificateInfo info, System.Threading.CancellationToken ct)
        {
            var decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            ct.Register(() =>
            {
                if (!decision.TrySetResult(false)) return;
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (_certificateDecision != decision) return;
                    _certificateDecision = null;
                    IsCertificateModalVisible = false;
                });
            });
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                _certificateDecision?.TrySetResult(false);
                _certificateDecision = decision;
                string details =
                    $"SHA-256: {info.Sha256Fingerprint}\nSubject: {info.Subject}\nIssuer: {info.Issuer}\n" +
                    $"Valid: {info.NotBefore:yyyy-MM-dd} to {info.NotAfter:yyyy-MM-dd}";
                IsCertificateChanged = info.IsChanged;
                if (info.IsChanged)
                {
                    CertificateModalTitle = $"Certificate of {info.Host}:{info.Port} changed";
                    CertificateModalMessage =
                        "This server's certificate is not the one you trusted before. The server's operator may have replaced it, " +
                        "but it can also mean someone is intercepting the connection to read your password. Only trust it if the " +
                        "operator announced a new certificate and its fingerprint matches.\n\n" +
                        $"Previously trusted SHA-256: {info.PreviousFingerprint}\n\nNew certificate:\n{details}";
                }
                else
                {
                    CertificateModalTitle = $"Trust the certificate of {info.Host}:{info.Port}?";
                    CertificateModalMessage =
                        "GordianXI cannot verify this server's identity. Private LandSandBoat servers usually use a self-signed " +
                        "certificate, so this is expected the first time you connect. If your server's operator publishes its " +
                        "fingerprint, check that it matches. GordianXI remembers your answer and only asks again if the " +
                        $"certificate changes. Your password is not sent until you trust it.\n\n{details}";
                }
                IsCertificateModalVisible = true;
            });
            return decision.Task;
        }

        private void AnswerCertificatePrompt(bool trust)
        {
            IsCertificateModalVisible = false;
            var decision = _certificateDecision;
            _certificateDecision = null;
            decision?.TrySetResult(trust);
            if (!trust) StatusMessage = "Login stopped: the server's certificate was not trusted.";
        }

        /// <summary>
        /// The FFXI version installed where <paramref name="profile"/> plays (its own folder, else the app-wide default,
        /// else the registry's), from <c>patch.cfg</c>. The lobby login reports it as the legacy client does; without a
        /// readable version the launch stops, so a profile always logs in with a real install behind it.
        /// </summary>
        private static string InstalledClientVersion(AccountProfile profile)
        {
            string? root = string.IsNullOrWhiteSpace(profile.GameDirectory) ? GameDirectoryDetector.DetectGameDirectory() : profile.GameDirectory.Trim();
            if (root == null)
                throw new InvalidOperationException("No FFXI install found: set the default install folder (Profiles and Launch) or the profile's own folder.");
            try
            {
                return Gordian.Core.Network.Retail.PatchConfigFile.ReadInstalledVersion(root)
                    ?? throw new InvalidOperationException($"The FFXI install at '{root}' has no version in patch.cfg. Check the install folder.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException($"Could not read the FFXI version from '{Path.Combine(root, Gordian.Core.Network.Retail.PatchConfigFile.FileName)}': {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Whether a profile opens the character select screen: one that names no character (no name, slot 0). Profiles
        /// with a character keep logging straight in (the saved-profile fast path).
        /// </summary>
        public static bool UsesCharacterSelect(AccountProfile profile) =>
            profile.EffectiveLoginMode == ProfileLoginMode.CharacterSelect;

        /// <summary>
        /// Logs in and opens the character lobby in the viewport (#32): one lobby at a time. The chosen character's
        /// ticket starts the game session as the fast path does; leaving the lobby (Back) or losing it disconnects.
        /// </summary>
        private async Task OpenLobbyAsync(LsbLoginClient client, AccountProfile profile, string serverHost, int connectPort, int dataPort, int viewPort, string otp,
            bool showLicence = true)
        {
            if (ViewportWindowManager.Default.IsLobbyOpen)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() => StatusMessage = $"[{profile.ProfileName}] Another character select screen is open. Skipped.");
                return;
            }

            var lobbySession = await client.LoginToLobbyAsync(serverHost, profile.Username, profile.Password, otp, connectPort, dataPort, viewPort,
                transport: profile.LobbyTransport, oneTimeCode: LsbOneTimeCode(profile)).ConfigureAwait(false);
            var resources = AppResourceManager.Instance;
            var library = resources != null ? Gordian.Core.Resources.Ui.UiResourceLibrary.LoadLobby(resources) : null;
            var text = resources != null ? Gordian.Core.Resources.Tables.LobbyTextTables.Load(resources.LoadDatBytes) : null;
            // The licence page shows once per launch, not again when a Log Out returns to the title menu.
            var lobby = new Gordian.Engine.Ui.Lobby.LobbyController(lobbySession, library, text, showLicence);
            ConfigureLobby(lobby, profile, afterLogout: !showLicence);

            lobby.CharacterSelected += ticket => _ = Task.Run(async () =>
            {
                try
                {
                    // A Log Out in game comes back here: the title menu of a fresh lobby login.
                    Func<Task> backToTitle = () => OpenLobbyAsync(client, profile, serverHost, connectPort, dataPort, viewPort,
                        TakeOneTimeCode(profile), showLicence: false);
                    await StartLsbSessionAsync(profile, ticket, () => ViewportWindowManager.Default.CloseLobby(lobby), backToTitle).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    GordianLog.Error(LogCategories.Session, $"Connection error for profile '{profile.ProfileName}' after character select", ex);
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => StatusMessage = $"[{profile.ProfileName}] Connection error: {ex.Message}");
                }
                finally
                {
                    ViewportWindowManager.Default.CloseLobby(lobby);
                    await lobbySession.DisposeAsync().ConfigureAwait(false);
                }
            });
            lobby.Closed += reason =>
            {
                ViewportWindowManager.Default.CloseLobby(lobby);
                _ = lobbySession.DisposeAsync().AsTask();
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    StatusMessage = reason == null ? $"[{profile.ProfileName}] Left the character select screen." : $"[{profile.ProfileName}] Character select closed: {reason}");
            };

            GordianLog.Info(LogCategories.LsbLogin, $"Profile '{profile.ProfileName}' has no character set: opening the character select screen ({lobbySession.Characters.Count} content ids).");
            ViewportWindowManager.Default.ShowLobby(lobby);
            Avalonia.Threading.Dispatcher.UIThread.Post(() => StatusMessage = $"[{profile.ProfileName}] Character select: choose a character in the viewport.");
        }

        /// <summary>
        /// The lobby Config window's side (#554): the account profile's lobby settings go in, every change is saved on the
        /// profile and applied to the title music and its volume, the gamepad list edits the shared input profile, and a Log
        /// Out with the destination set to Select Character opens on the character list.
        /// </summary>
        private void ConfigureLobby(Gordian.Engine.Ui.Lobby.LobbyController lobby, AccountProfile profile, bool afterLogout)
        {
            // The lobby opens on a pool thread: the profile it was launched with, which every change below keeps current.
            var settings = profile.Lobby.Clone();
            lobby.Settings = settings;
            ApplyLobbyAudio(settings);
            lobby.GamepadProfile = () => Gordian.Engine.Input.InputProfileHub.Default.Profile;
            lobby.GamepadProfileEdited = edit => Gordian.Engine.Input.InputProfileHub.Default.Edit(edit, lobby);
            lobby.SettingsChanged += changed =>
            {
                ApplyLobbyAudio(changed);
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    // The profile as the launcher holds it now: the editor replaces the object when it saves.
                    var current = CurrentProfile(profile);
                    current.Lobby = changed;
                    if (!ReferenceEquals(current, profile)) profile.Lobby = changed.Clone();
                    try
                    {
                        SaveProfilesToStore();
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        GordianLog.Warn(LogCategories.Profile, $"Could not save the lobby settings of '{current.ProfileName}': {ex.Message}");
                    }
                });
            };
            if (afterLogout && settings.LogoutDestination == LobbyLogoutDestination.SelectCharacter) lobby.ShowCharacterSelect();
        }

        /// <summary>The launch list's profile with <paramref name="profile"/>'s id (the editor may have replaced it), else <paramref name="profile"/>.</summary>
        private AccountProfile CurrentProfile(AccountProfile profile) =>
            Profiles.FirstOrDefault(p => string.Equals(p.Profile.Id, profile.Id, StringComparison.Ordinal))?.Profile ?? profile;

        /// <summary>The lobby's title song and volume (the audio service reads them each frame while the lobby is up).</summary>
        private static void ApplyLobbyAudio(LobbySettings settings)
        {
            Audio.GameAudioService.TitleMusicChoice = settings.TitleMusic;
            Audio.GameAudioService.LobbyVolume = settings.Volume;
        }

        /// <summary>
        /// Logs a retail profile in without pol.exe (docs/network/retail-login.md): the PlayOnline and Square Enix logins,
        /// then the character select screen, or straight into the game as the profile's character. The PlayOnline session
        /// stays open while the game runs and a Log Out returns to character select on it; it ends when the player leaves
        /// character select or the game session ends.
        /// </summary>
        private async Task LaunchRetailAsync(AccountProfile profile)
        {
            string? root = string.IsNullOrWhiteSpace(profile.GameDirectory) ? GameDirectoryDetector.DetectGameDirectory() : profile.GameDirectory.Trim();
            if (string.IsNullOrWhiteSpace(root))
                throw new InvalidOperationException("No FFXI install was found. Set the profile's game folder.");

            var client = new RetailLoginClient { PacketLog = entry => Inspector.OnPacketInspected(this, entry) };
            client.StatusChanged += (_, message) =>
                Avalonia.Threading.Dispatcher.UIThread.Post(() => StatusMessage = $"[{profile.ProfileName}] {message}");

            var credentials = new RetailCredentials(profile.PolId.Trim().ToUpperInvariant(), profile.PolPassword, profile.Username.Trim(),
                profile.Password, TakeOneTimeCode(profile), root, GameDirectoryDetector.DetectViewerDirectory());
            var account = await client.LoginAsync(credentials).ConfigureAwait(false);
            try
            {
                if (UsesCharacterSelect(profile))
                {
                    await OpenRetailLobbyAsync(profile, account).ConfigureAwait(false);
                    return;
                }

                MapSessionTicket ticket;
                await using (var lobby = await account.OpenLobbyAsync().ConfigureAwait(false))
                {
                    var slots = lobby.Characters.Where(c => !c.IsEmpty).Select(c => new LsbCharacterSlot(c.Slot, c.ContentId, c.Name)).ToList();
                    if (slots.Count == 0) throw new InvalidOperationException("The account has no characters. Leave Auto-Login off to create one.");
                    var chosen = LsbLoginClient.ChooseCharacter(slots, profile.CharacterName, 0, profile.CharacterSlot);
                    var character = lobby.Characters.First(c => c.Slot == chosen.Slot);
                    ticket = await lobby.SelectCharacterAsync(character).ConfigureAwait(false);
                }
                await StartLsbSessionAsync(profile, ticket, afterLogout: RetailBackToTitle(profile, account), ended: account.DisposeAsync).ConfigureAwait(false);
            }
            catch
            {
                await account.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        /// <summary>A Log Out's way back to character select on the same PlayOnline session; a failure ends that session.</summary>
        private Func<Task> RetailBackToTitle(AccountProfile profile, RetailAccountSession account) => async () =>
        {
            try
            {
                await OpenRetailLobbyAsync(profile, account, showLicence: false).ConfigureAwait(false);
            }
            catch
            {
                await account.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        };

        /// <summary>
        /// The retail character select screen (#32 for LandSandBoat): a fresh lobby connection on the account session. A
        /// refused selection (3307: the character is still logged in) shows the lobby's message and stays on the screen.
        /// </summary>
        private async Task OpenRetailLobbyAsync(AccountProfile profile, RetailAccountSession account, bool showLicence = true)
        {
            if (ViewportWindowManager.Default.IsLobbyOpen)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() => StatusMessage = $"[{profile.ProfileName}] Another character select screen is open. Skipped.");
                await account.DisposeAsync().ConfigureAwait(false);
                return;
            }

            var lobbySession = await account.OpenLobbyAsync().ConfigureAwait(false);
            var resources = AppResourceManager.Instance;
            var library = resources != null ? Gordian.Core.Resources.Ui.UiResourceLibrary.LoadLobby(resources) : null;
            var text = resources != null ? Gordian.Core.Resources.Tables.LobbyTextTables.Load(resources.LoadDatBytes) : null;
            var lobby = new Gordian.Engine.Ui.Lobby.LobbyController(lobbySession, library, text, showLicence);
            ConfigureLobby(lobby, profile, afterLogout: !showLicence);

            lobby.CharacterSelected += ticket => _ = Task.Run(async () =>
            {
                try
                {
                    await StartLsbSessionAsync(profile, ticket, () => ViewportWindowManager.Default.CloseLobby(lobby),
                        RetailBackToTitle(profile, account), account.DisposeAsync).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    GordianLog.Error(LogCategories.Session, $"Connection error for retail profile '{profile.ProfileName}' after character select", ex);
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => StatusMessage = $"[{profile.ProfileName}] Connection error: {ex.Message}");
                    await account.DisposeAsync().ConfigureAwait(false);
                }
                finally
                {
                    ViewportWindowManager.Default.CloseLobby(lobby);
                    await lobbySession.DisposeAsync().ConfigureAwait(false);
                }
            });
            lobby.Closed += reason =>
            {
                ViewportWindowManager.Default.CloseLobby(lobby);
                _ = lobbySession.DisposeAsync().AsTask();
                _ = account.DisposeAsync().AsTask();
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    StatusMessage = reason == null ? $"[{profile.ProfileName}] Left the character select screen." : $"[{profile.ProfileName}] Character select closed: {reason}");
            };

            GordianLog.Info(LogCategories.RetailLogin, $"Profile '{profile.ProfileName}': opening the character select screen ({lobbySession.Characters.Count} content ids).");
            ViewportWindowManager.Default.ShowLobby(lobby);
            Avalonia.Threading.Dispatcher.UIThread.Post(() => StatusMessage = $"[{profile.ProfileName}] Character select: choose a character in the viewport.");
        }

        /// <summary>Starts and registers the game session for a lobby ticket (direct login or character select).</summary>
        /// <param name="ended">
        /// Runs once when the game session ends without going back to character select (a retail login ends its
        /// PlayOnline session there).
        /// </param>
        private async Task StartLsbSessionAsync(AccountProfile profile, MapSessionTicket ticket, Action? registered = null, Func<Task>? afterLogout = null,
            Func<ValueTask>? ended = null)
        {
            GordianLog.Info(LogCategories.Session, $"Profile '{profile.ProfileName}' (name='{profile.CharacterName}', slot={profile.CharacterSlot}) logged in as '{ticket.CharacterName}' (ID {ticket.CharacterId}).");

            // The profile resolves to a character only now (by slot, or a name that was not found), so
            // make sure that exact character is not already in the game from another profile.
            if (_sessionRegistry.IsCharacterIdActive(ticket.CharacterId))
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    StatusMessage = $"[{profile.ProfileName}] Character '{ticket.CharacterName}' (ID {ticket.CharacterId}) is already in the game. Skipped.";
                });
                if (ended != null) await ended().ConfigureAwait(false);
                return;
            }

            string resolvedCharName = !string.IsNullOrWhiteSpace(ticket.CharacterName)
                ? ticket.CharacterName
                : (!string.IsNullOrWhiteSpace(profile.CharacterName) ? profile.CharacterName : profile.ProfileName);

            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                StatusMessage = $"[{profile.ProfileName}] Character '{resolvedCharName}' selected (ID: {ticket.CharacterId}). Establishing game session to {ticket.ZoneIp}:{ticket.ZonePort}...";
            });

            // Create and register the character session in SessionRegistry
            var netManager = new SessionNetworkManager(ticket.ZoneIp, ticket.ZonePort)
            {
                CharacterId = ticket.CharacterId,
                CharacterName = resolvedCharName,
                AccountName = profile.Username,
                Ticket = ticket.SessionHash
            };

            // Initialize the session Blowfish key: every candidate LandSandBoat scheme, the map server's first datagram picks one
            netManager.Parser.InitializeSessionCrypto(ticket.CryptoKeyCandidates);
            // Retail: its own first datagram, and the search server the lobby named.
            netManager.LoginDatagramBuilder = ticket.LoginDatagramBuilder;
            netManager.RetailMapProtocol = ticket.RetailMapProtocol;
            netManager.RetailClientAddress = ticket.RetailClientAddress;
            if (!string.IsNullOrWhiteSpace(ticket.SearchIp) && ticket.SearchPort > 0)
            {
                netManager.Parser.Search.Configure(ticket.SearchIp, ticket.SearchPort, retail: ticket.RetailMapProtocol);
            }

            // A non-default-port server's files move from the host's folder to <host>_<port> once (#683).
            // This runs off the UI thread: a copy of the launch list (CopyTo, which an edit at the same moment can't make
            // throw) is enough to see which ports the profiles use with this host.
            var allProfiles = Profiles.ToArray().Where(p => p != null).Select(p => p.Profile).Append(profile).ToList();
            ServerFolderMigration.MoveLegacyFolders(profile, allProfiles);

            // The character's saved camera zoom comes back before the first frame and settled zooms are saved in its
            // ui_settings.json; one with none yet starts from the zoom an older build saved on the profile (#550, #680).
            var session = new CharacterSession(
                netManager.CharacterName,
                ticket.CharacterId,
                profile.Username,
                netManager,
                serverName: profile.ServerFolderName,
                worldName: ticket.WorldName,
                seedCameraZoom: profile.LegacyCameraZoom
            )
            {
                ProfileName = profile.ProfileName,
                ProfileId = profile.Id,
            };

            // The bump sizes characters from the install's model bodies, read whether or not a viewport shows this session (#713).
            // The install cannot switch while a character is logged in (#665), so the session keeps this one.
            session.World.ModelBodies = AppResourceManager.Instance?.ModelBodies;

            bool timedOut = false;
            bool returningToLobby = false;
            int endedOnce = 0;
            int disconnectReported = 0;
            netManager.StateChanged += (s, state) =>
            {
                if (state == SessionState.Disconnected && ended != null && !Volatile.Read(ref returningToLobby) &&
                    Interlocked.Exchange(ref endedOnce, 1) == 0)
                {
                    _ = Task.Run(async () =>
                    {
                        try { await ended().ConfigureAwait(false); }
                        catch (Exception ex) { GordianLog.Warn(LogCategories.Session, $"Ending '{profile.ProfileName}''s login session failed: {ex.Message}"); }
                    });
                }
                // A disconnect passes through Disconnecting -> Disconnected twice (Disconnect, then the read loop's cleanup):
                // say it once, and only again after the session has connected anew.
                bool firstDisconnect = state == SessionState.Disconnected && Interlocked.Exchange(ref disconnectReported, 1) == 0;
                if (DisconnectReportRearms(state)) Interlocked.Exchange(ref disconnectReported, 0);
                string? message = SessionStateStatus(session.CharacterName, state, ticket, Volatile.Read(ref timedOut), firstDisconnect);
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    RefreshAllStatuses();
                    // States without a message of their own (Disconnecting) leave the status box as it is, rather than
                    // writing its last message to the status log again.
                    if (message != null) StatusMessage = message;
                });
            };

            netManager.ZoneTransitionStarted += (targetIp, targetPort) =>
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    StatusMessage = $"[{session.CharacterName}] Crossing zoneline... Transitioning to map server {targetIp}:{targetPort}...";
                });
            };

            // A session goes back to the character select screen on Log Out (/logout or the menu), as retail does
            // (afterLogout: a launch through character select and a direct fast-path launch alike); a shutdown does not. The
            // server answers Log Out and Shut Down with the same S2C 0x00B state, so the client's own request decides (#270).
            // When the map server stops answering for the timeout (#235), retail also tries to go back to the lobby, and shuts
            // down when that fails (maintainer, 2026-10-07). If the lobby cannot be reached, the error is shown and the
            // session ends; Online goes off when the registry drops it.
            netManager.LoggedOut += logout =>
            {
                bool timeout = logout.State == Gordian.Core.Network.Packets.LogoutState.Timeout;
                if (timeout)
                {
                    GordianLog.Warn(LogCategories.Session, $"'{session.CharacterName}': the map server stopped answering; the session has ended.");
                    timedOut = true;
                }
                Func<Task>? toLobby = afterLogout;
                if (toLobby == null) return;
                if (!logout.ReturnsToLobby)
                {
                    GordianLog.Info(LogCategories.Session, $"'{session.CharacterName}' {(logout.IsShutdown ? "shut down" : $"logged out ({logout.State})")}: ending the session.");
                    return;
                }
                // Raised before the session disconnects: the viewport window stays open (black) when the tab goes, and
                // the lobby fades in there once the launcher has logged in again.
                Volatile.Write(ref returningToLobby, true);
                ViewportWindowManager.Default.BeginLobbyReturn();
                _ = Task.Run(async () =>
                {
                    try
                    {
                        GordianLog.Info(LogCategories.Session, $"'{session.CharacterName}' {(timeout ? "lost the connection" : "logged out")}: back to the character select screen.");
                        await toLobby().ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        GordianLog.Error(LogCategories.Session, $"Could not reopen the character select screen for '{profile.ProfileName}'", ex);
                        string prefix = timeout ? "Lost connection to the server; could not" : "Could not";
                        Avalonia.Threading.Dispatcher.UIThread.Post(() => StatusMessage = $"[{profile.ProfileName}] {prefix} return to character select: {ex.Message}");
                    }
                    finally
                    {
                        ViewportWindowManager.Default.EndLobbyReturn();
                        _sessionRegistry.UnregisterSession(session);
                    }
                });
            };

            _sessionRegistry.RegisterSession(session);
            registered?.Invoke();

            // Connect UDP socket and transmit 0x00A login handshake
            await netManager.ConnectAsync().ConfigureAwait(false);
        }

        private void TerminateAll()
        {
            int count = _sessionRegistry.ActiveSessions.Count;
            _sessionRegistry.Clear();
            StatusMessage = $"Terminated {count} active session(s).";
            RefreshAllStatuses();
        }

        public void RefreshAllStatuses()
        {
            foreach (var item in Profiles)
            {
                item.RefreshOnlineStatus();
            }
        }

        /// <summary>
        /// Selects the main viewport's shown character in the Command Console, so a command typed there (such as
        /// <c>/stockui show chat</c> while the in-game chat line is hidden) reaches the character on screen. Picking another
        /// character in the console still works until the viewport switches character again (Ctrl+Tab, a switcher click).
        /// </summary>
        private void FollowViewportCharacter()
        {
            if (Viewport.ActiveTab?.Session is { } shown && !ReferenceEquals(Console.SelectedSession, shown))
            {
                Console.SelectedSession = shown;
            }
        }

        private WindowFocusTracker? _viewportFocus;

        /// <summary>The focused viewport's character the console last switched to; cleared when no viewport has the focus.</summary>
        private CharacterSession? _followedFocus;

        /// <summary>
        /// Makes the Command Console follow the character of whichever viewport window is active: the main window's or a
        /// pop-out's, when that window gets the focus or switches character (#29 round 4: focusing a pop-out left the
        /// console on the main window's character). A character picked by hand in the console holds while the focus is
        /// outside the viewports (in the main window, using the console) and until a viewport window is focused again or
        /// switches character.
        /// </summary>
        internal void AttachViewportFocus(WindowFocusTracker tracker)
        {
            ArgumentNullException.ThrowIfNull(tracker);
            if (_viewportFocus != null) _viewportFocus.Changed -= OnViewportFocusChanged;
            _viewportFocus = tracker;
            _followedFocus = null;
            tracker.Changed += OnViewportFocusChanged;
        }

        private void OnViewportFocusChanged(object? sender, EventArgs e)
        {
            if (_viewportFocus is not { } tracker) return;
            if (!tracker.IsViewportFocused)
            {
                // The focus left the viewports (perhaps to this console): the next viewport focus is followed again.
                _followedFocus = null;
                return;
            }
            var focused = tracker.FocusedSession;
            if (focused == null || ReferenceEquals(focused, _followedFocus)) return;
            _followedFocus = focused;
            if (!ReferenceEquals(Console.SelectedSession, focused)) Console.SelectedSession = focused;
        }

        /// <summary>
        /// A character logged in or out, raised on the thread that registered it: the profile list's online lights are
        /// refreshed on the UI thread, as everything a view binds must be (#859). The Controls page and the rendering
        /// session follow the console's character, which the console itself moves on the UI thread (the
        /// <see cref="CommandConsoleViewModel.SelectedSession"/> handler in the constructor).
        /// </summary>
        private void OnSessionRegistryChanged(object? sender, CharacterSession session)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(RefreshAllStatuses);
        }

        public void Dispose()
        {
            _sessionRegistry.SessionRegistered -= OnSessionRegistryChanged;
            _sessionRegistry.SessionUnregistered -= OnSessionRegistryChanged;
            if (_viewportFocus != null) _viewportFocus.Changed -= OnViewportFocusChanged;
            Inspector.Dispose();
            StateInspector.Dispose();
            Chat.Dispose();
            Inventory.Dispose();
            Console.Dispose();
            Logs.Dispose();
        }
    }
}
