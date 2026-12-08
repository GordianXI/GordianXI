// src/Gordian.Core/Profiles/AccountProfile.cs
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Gordian.Core.Profiles
{
    /// <summary>How a LandSandBoat profile picks its character at launch.</summary>
    public enum ProfileLoginMode
    {
        /// <summary>The character select screen (the lobby), as the retail client always shows.</summary>
        CharacterSelect,

        /// <summary>Straight into the game as the character named by <see cref="AccountProfile.CharacterName"/> or <see cref="AccountProfile.CharacterSlot"/>.</summary>
        AutoLogin,
    }

    /// <summary>Which kind of server a profile logs in to; it decides which fields the profile editor asks for.</summary>
    public enum ProfileServerType
    {
        /// <summary>Square Enix's retail service: POL ID and password, then the Square Enix account (docs/network/retail-login-spec.md).</summary>
        Retail,

        /// <summary>A LandSandBoat private server: account and password at a server host and port.</summary>
        LandSandBoat,
    }

    /// <summary>Where a profile's one-time password (the 6-digit authenticator code) comes from at login.</summary>
    public enum TwoFactorMode
    {
        /// <summary>The account has no authenticator; no code is sent.</summary>
        None,

        /// <summary>GordianXI computes the code from the stored authenticator key (<see cref="AccountProfile.OtpSeed"/>).</summary>
        AuthenticatorKey,

        /// <summary>The player types the current code on the profile's card before launching; it is never saved.</summary>
        EnterAtLaunch,
    }

    public sealed class AccountProfile
    {
        /// <summary>LandSandBoat's default auth (login) port.</summary>
        public const int DefaultLsbAuthPort = Network.LandSandBoat.LsbLoginClient.DefaultConnectPort;

        /// <summary>LandSandBoat's default data (xi_data) port.</summary>
        public const int DefaultLsbDataPort = Network.LandSandBoat.LsbLoginClient.DefaultDataPort;

        /// <summary>LandSandBoat's default view (xi_view) port.</summary>
        public const int DefaultLsbViewPort = Network.LandSandBoat.LsbLoginClient.DefaultViewPort;

        /// <summary>
        /// The profile's hidden, stable id (#638): a GUID made when the profile is created, or by
        /// <see cref="ProfileStorageService.Load"/> for a profile saved before ids existed. The launcher, the editor and
        /// online status track a profile by it, so two profiles may share a name in different launch-list folders and a
        /// rename or move keeps everything pointed at the same profile. Never shown, never typed (the <c>--profile</c>
        /// option takes a name or a folder path, <see cref="ProfilePath"/>), and never used as a file or folder name.
        /// </summary>
        public string Id { get; set; } = string.Empty;

        /// <summary>A new profile id.</summary>
        public static string NewId() => Guid.NewGuid().ToString("N");

        /// <summary>
        /// The name shown in the launch list. Unique within its <see cref="Folder"/> (ignoring case), not across folders
        /// (#638); it never contains <c>/</c> or <c>\</c>, which separate folders in a <see cref="ProfilePath"/>.
        /// </summary>
        public string ProfileName { get; set; } = "Default Profile";
        public string CharacterName { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the LandSandBoat character slot (1-16, the position in the xi_view 0x20 character list, as the
        /// retail select screen shows it) to log in as. 0 (also what an older profile file without this field loads as)
        /// means "not set": the character is picked by <see cref="CharacterName"/>. The name wins when both are set.
        /// </summary>
        public int CharacterSlot { get; set; }

        /// <summary>
        /// The login mode the player chose, or null for a profile saved before the choice existed: such a profile logs in
        /// automatically when it names a character (name or slot) and opens character select otherwise
        /// (<see cref="EffectiveLoginMode"/>).
        /// </summary>
        public ProfileLoginMode? LoginMode { get; set; }

        /// <summary>Whether the profile names a character to log in as (a name, or a slot 1-16).</summary>
        [JsonIgnore]
        public bool HasCharacter => !string.IsNullOrWhiteSpace(CharacterName) || CharacterSlot is >= 1 and <= 16;

        /// <summary>
        /// The mode in effect: Auto-Login only when chosen (or, for an older profile, implied) and a character is named;
        /// otherwise character select.
        /// </summary>
        [JsonIgnore]
        public ProfileLoginMode EffectiveLoginMode =>
            (LoginMode ?? (HasCharacter ? ProfileLoginMode.AutoLogin : ProfileLoginMode.CharacterSelect)) == ProfileLoginMode.AutoLogin && HasCharacter
                ? ProfileLoginMode.AutoLogin
                : ProfileLoginMode.CharacterSelect;

        /// <summary>
        /// The server type the player chose, or null for a profile saved before the choice existed: such a profile is a
        /// LandSandBoat profile when it names a server host and retail otherwise (<see cref="EffectiveServerType"/>).
        /// </summary>
        public ProfileServerType? ServerType { get; set; }

        /// <summary>The server type in effect: the chosen one, or for an older profile the one its fields imply.</summary>
        [JsonIgnore]
        public ProfileServerType EffectiveServerType =>
            ServerType ?? (string.IsNullOrWhiteSpace(ServerHost) ? ProfileServerType.Retail : ProfileServerType.LandSandBoat);

        /// <summary>The account name: the LandSandBoat account, or on retail the Square Enix ID.</summary>
        public string Username { get; set; } = string.Empty;

        /// <summary>The retail PlayOnline ID (8 characters). Retail profiles only.</summary>
        public string PolId { get; set; } = string.Empty;

        /// <summary>
        /// The retail PlayOnline password (up to 16 characters) in memory. Retail profiles only. Encrypted with AES-GCM
        /// when serialized to disk (<see cref="SealSecret"/>).
        /// </summary>
        [JsonIgnore]
        public string PolPassword { get; set; } = string.Empty;

        [JsonInclude, JsonPropertyName(nameof(PolPassword))]
        private string StoredPolPassword
        {
            get => SealSecret(nameof(PolPassword), PolPassword);
            set => PolPassword = OpenSecret(nameof(PolPassword), value);
        }

        /// <summary>
        /// The FFXI install this profile plays with, or empty for the one found in the registry. A private server can
        /// ship its own install with changed DATs (Horizon does, applied through XIPivot), and it can lag behind retail.
        /// </summary>
        public string GameDirectory { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the folder group path for this profile (e.g. "" for root, "Test1", "Test2/Test3"). Set by
        /// dragging the profile in the launch list.
        /// </summary>
        public string Folder { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the target game server host or IP (e.g. "127.0.0.1" or "play.myserver.net").
        /// </summary>
        public string ServerHost { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the authentication/connect port for the target game server (default 54231).
        /// </summary>
        public int ServerPort { get; set; } = DefaultLsbAuthPort;

        /// <summary>The LandSandBoat data (xi_data) port, or 0 for the default.</summary>
        public int DataPort { get; set; }

        /// <summary>The LandSandBoat view (xi_view) port, or 0 for the default.</summary>
        public int ViewPort { get; set; }

        /// <summary>
        /// How the LandSandBoat lobby (data and view) connections are made: <see cref="Network.LandSandBoat.LsbLobbyTransport.Auto"/>
        /// (the default, also what an older profile file loads as) follows the xiloader version the server accepted; TLS
        /// or Plain override it for a server that version detection gets wrong (#656).
        /// </summary>
        public Network.LandSandBoat.LsbLobbyTransport LobbyTransport { get; set; }

        /// <summary>The server host in effect (<see cref="ServerHost"/>, trimmed).</summary>
        [JsonIgnore]
        public string EffectiveServerHost => (ServerHost ?? string.Empty).Trim();

        /// <summary>
        /// The server folder this profile's characters keep their files under: their chat logs
        /// (<c>logs/chat/&lt;server&gt;/</c>, #565) and their config (<c>CharConfig/&lt;server&gt;/</c>, #639).
        /// <c>Retail</c>, or a LandSandBoat profile's server host, so the same character name on two servers never shares
        /// a file. The host is lower-cased: host names ignore case, and a case-sensitive file system would otherwise give
        /// <c>Play.Example.com</c> and <c>play.example.com</c> separate folders. A port other than the default 54231 is
        /// added as <c>&lt;host&gt;_&lt;port&gt;</c> (#683), so two servers on one host keep apart; the name goes through
        /// <see cref="Config.GordianStorage.SafeFolderName"/> (no <c>:</c> on Windows, IPv6 hosts included).
        /// <see cref="Config.ServerFolderMigration"/> moves an older build's <c>&lt;host&gt;</c> folder to it.
        /// </summary>
        [JsonIgnore]
        public string ServerFolderName
        {
            get
            {
                if (EffectiveServerType == ProfileServerType.Retail) return "Retail";
                string host = EffectiveServerHost.ToLowerInvariant();
                if (host.Length == 0) return string.Empty;
                return Config.GordianStorage.SafeFolderName(EffectiveServerPort == DefaultLsbAuthPort
                    ? host
                    : host + "_" + EffectiveServerPort.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        /// <summary>
        /// The server folder older builds gave this profile, before the port was part of it (#683): the host alone.
        /// Null when that is the same as <see cref="ServerFolderName"/> (retail, or the default port).
        /// </summary>
        [JsonIgnore]
        public string? LegacyServerFolderName
        {
            get
            {
                if (EffectiveServerType == ProfileServerType.Retail || EffectiveServerPort == DefaultLsbAuthPort) return null;
                string host = EffectiveServerHost.ToLowerInvariant();
                return host.Length == 0 ? null : Config.GordianStorage.SafeFolderName(host);
            }
        }

        /// <summary>The auth port in effect: <see cref="ServerPort"/>, or 54231.</summary>
        [JsonIgnore]
        public int EffectiveServerPort => ServerPort > 0 ? ServerPort : DefaultLsbAuthPort;

        /// <summary>The data port in effect: <see cref="DataPort"/>, or 54230.</summary>
        [JsonIgnore]
        public int EffectiveDataPort => DataPort > 0 ? DataPort : DefaultLsbDataPort;

        /// <summary>The view port in effect: <see cref="ViewPort"/>, or 54001.</summary>
        [JsonIgnore]
        public int EffectiveViewPort => ViewPort > 0 ? ViewPort : DefaultLsbViewPort;

        /// <summary>
        /// The account password in memory. Encrypted with AES-GCM when serialized to disk (<see cref="SealSecret"/>).
        /// </summary>
        [JsonIgnore]
        public string Password { get; set; } = string.Empty;

        [JsonInclude, JsonPropertyName(nameof(Password))]
        private string StoredPassword
        {
            get => SealSecret(nameof(Password), Password);
            set => Password = OpenSecret(nameof(Password), value);
        }

        /// <summary>
        /// The authenticator (TOTP) key in memory. Encrypted with AES-GCM when serialized to disk (<see cref="SealSecret"/>).
        /// </summary>
        [JsonIgnore]
        public string OtpSeed { get; set; } = string.Empty;

        [JsonInclude, JsonPropertyName(nameof(OtpSeed))]
        private string StoredOtpSeed
        {
            get => SealSecret(nameof(OtpSeed), OtpSeed);
            set => OtpSeed = OpenSecret(nameof(OtpSeed), value);
        }

        /// <summary>
        /// The 2FA mode the player chose, or null for a profile saved before the choice existed: such a profile uses its
        /// authenticator key when it has one and no code otherwise (<see cref="EffectiveTwoFactorMode"/>).
        /// </summary>
        public TwoFactorMode? TwoFactor { get; set; }

        /// <summary>The 2FA mode in effect.</summary>
        [JsonIgnore]
        public TwoFactorMode EffectiveTwoFactorMode =>
            TwoFactor ?? (string.IsNullOrWhiteSpace(OtpSeed) ? TwoFactorMode.None : TwoFactorMode.AuthenticatorKey);

        /// <summary>
        /// The code the player typed on the profile's card for <see cref="TwoFactorMode.EnterAtLaunch"/>. Memory only:
        /// never saved, and cleared once a launch has used it.
        /// </summary>
        [JsonIgnore]
        public string EnteredOneTimeCode { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets whether this profile is checked for launching.
        /// Persisted across client restarts.
        /// </summary>
        public bool IsSelectedForLaunch { get; set; }

        /// <summary>
        /// The lobby Config window's settings (#554): title music, its volume, the Log Out destination and the background
        /// aspect ratio. Kept on the account profile because the lobby runs before a character is chosen. A profile saved
        /// before the window existed loads the defaults.
        /// </summary>
        public LobbySettings Lobby
        {
            get => _lobby;
            set => _lobby = value ?? new LobbySettings();
        }

        private LobbySettings _lobby = new();

        /// <summary>
        /// The camera zoom older builds saved on the profile (#550), read from <c>CameraZoom</c> in <c>profiles.json</c>
        /// only to seed it: the zoom is now saved per character in <c>ui_settings.json</c> (#680), and a character with no
        /// zoom of its own starts from this one once. Never written by this build; it stays in the file as it was (so each
        /// of the account's characters can seed from it) until a later build drops it.
        /// </summary>
        [JsonPropertyName("CameraZoom")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public CameraZoom? LegacyCameraZoom { get; set; }

        /// <summary>
        /// Whether a saved secret (<see cref="Password"/>, <see cref="PolPassword"/>, <see cref="OtpSeed"/>) did not decrypt
        /// when the profile was loaded (#531): it loaded as empty, and the player must enter it again in the profile editor,
        /// which clears this. The launcher refuses to launch the profile meanwhile (<see cref="GetLaunchProblem"/>). Saved
        /// only while true, so the mark survives a restart even though the empty value no longer fails to decrypt.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool SecretsNeedReentry { get; set; }

        /// <summary>
        /// The secrets read while the key store refused the master key (#531): each field's text exactly as it was in the
        /// file, and the value it loaded as (empty for a ciphertext, the text itself for legacy plain text). While the store
        /// is locked they are written back unchanged, so nothing in <c>profiles.json</c> is lost or saved over.
        /// </summary>
        private Dictionary<string, (string Stored, string Loaded)>? _heldSecrets;

        /// <summary>
        /// Whether this profile has saved secrets that can't be read because the OS key store is locked or refused access
        /// this session (<see cref="MasterKeyStore.IsLocked"/>, #531). Nothing is lost: they are written back as they were,
        /// and read again once the store is unlocked and GordianXI restarted. The profile can't launch meanwhile.
        /// </summary>
        [JsonIgnore]
        public bool SecretsLocked => _heldSecrets?.Values.Any(h => ProfileCrypto.LooksLikeCiphertext(h.Stored)) == true;

        /// <summary>
        /// A secret as it is read from the file (#531): empty stays empty; text that can't be our ciphertext is legacy
        /// plain text and read as it is; ciphertext is decrypted. Ciphertext that does not decrypt loads as empty (never as
        /// the ciphertext, which must never be sent as a credential) and sets <see cref="SecretsNeedReentry"/>. While the
        /// key store is locked nothing is decrypted: the text is held for <see cref="SealSecret"/> and loads as empty.
        /// </summary>
        private string OpenSecret(string field, string? stored)
        {
            if (string.IsNullOrEmpty(stored)) return string.Empty;
            bool cipher = ProfileCrypto.LooksLikeCiphertext(stored);
            if (MasterKeyStore.IsLocked)
            {
                string loaded = cipher ? string.Empty : stored;
                (_heldSecrets ??= new())[field] = (stored, loaded);
                return loaded;
            }
            if (!cipher) return stored;
            if (ProfileCrypto.TryDecrypt(stored, out string plainText)) return plainText;
            SecretsNeedReentry = true;
            Gordian.Core.Diagnostics.GordianLog.Warn(Gordian.Core.Diagnostics.LogCategories.Profile,
                $"'{ProfileName}': the saved {field} does not decrypt under the current master key; it loads as empty and must be entered again.");
            return string.Empty;
        }

        /// <summary>
        /// A secret as it is written to the file: AES-GCM ciphertext (<see cref="ProfileCrypto.Encrypt(string)"/>). While
        /// the key store is locked nothing can be encrypted: a held secret is written back exactly as it was read, and a
        /// secret typed this session is not saved (logged), never written as plain text.
        /// </summary>
        private string SealSecret(string field, string value)
        {
            // Held secrets exist only when the store was locked as the profile loaded, so the key is already looked up.
            if (_heldSecrets != null && _heldSecrets.TryGetValue(field, out var held) && MasterKeyStore.IsLocked)
            {
                if (!string.Equals(value, held.Loaded, StringComparison.Ordinal))
                    Gordian.Core.Diagnostics.GordianLog.Warn(Gordian.Core.Diagnostics.LogCategories.Profile,
                        $"'{ProfileName}': the {field} can't be saved while the key store is locked; the saved one is kept.");
                return held.Stored;
            }
            if (string.IsNullOrEmpty(value)) return string.Empty;
            if (!MasterKeyStore.IsLocked) return ProfileCrypto.Encrypt(value);
            Gordian.Core.Diagnostics.GordianLog.Warn(Gordian.Core.Diagnostics.LogCategories.Profile,
                $"'{ProfileName}': the {field} can't be saved while the key store is locked; it is not saved.");
            return string.Empty;
        }

        /// <summary>Keeps <paramref name="other"/>'s held secrets (a profile rebuilt by the editor while the store is locked).</summary>
        public void KeepHeldSecretsFrom(AccountProfile other)
        {
            if (other._heldSecrets == null) return;
            _heldSecrets = new Dictionary<string, (string Stored, string Loaded)>(other._heldSecrets);
        }

        /// <summary>
        /// Natively compiles the dynamic, live 6-digit login token.
        /// </summary>
        [JsonIgnore]
        public string CurrentTwoFactorCode => TotpEngine.GenerateCurrentCode(OtpSeed);

        /// <summary>
        /// The one-time password to send at login for the profile's 2FA mode: the computed code, the typed one, or empty.
        /// </summary>
        public string ResolveOneTimeCode() => EffectiveTwoFactorMode switch
        {
            TwoFactorMode.AuthenticatorKey => string.IsNullOrWhiteSpace(OtpSeed) ? string.Empty : CurrentTwoFactorCode,
            TwoFactorMode.EnterAtLaunch => EnteredOneTimeCode.Trim(),
            _ => string.Empty,
        };

        /// <summary>Whether <paramref name="code"/> is a 6-digit one-time password.</summary>
        public static bool IsValidOneTimeCode(string? code) =>
            code is { Length: 6 } && code.All(char.IsAsciiDigit);

        /// <summary>
        /// Why the profile cannot be launched as it is, or null. Checks only what the profile itself holds (the server,
        /// the code for the chosen 2FA mode), not whether the account is already online.
        /// </summary>
        public string? GetLaunchProblem()
        {
            if (SecretsLocked)
                return "has saved passwords that can't be read while the OS key store is locked or refuses access: unlock it (or allow GordianXI access) and restart GordianXI";
            if (SecretsNeedReentry)
                return "has saved passwords or an authenticator key that could not be decrypted: enter them again in its editor";
            if (EffectiveServerType == ProfileServerType.LandSandBoat && string.IsNullOrWhiteSpace(EffectiveServerHost))
                return "has no server host";
            // A retail profile logs in directly (docs/network/retail-login.md): it needs both accounts.
            if (EffectiveServerType == ProfileServerType.Retail)
            {
                if (!Network.Retail.PolIdEncoding.IsValid((PolId ?? string.Empty).Trim().ToUpperInvariant()))
                    return "has no valid POL ID (4 letters, then 4 digits)";
                if (string.IsNullOrEmpty(PolPassword)) return "has no POL password";
                if (string.IsNullOrWhiteSpace(Username) || string.IsNullOrEmpty(Password)) return "has no Square Enix ID and password";
            }
            return EffectiveTwoFactorMode switch
            {
                TwoFactorMode.AuthenticatorKey when !TotpEngine.IsValidSecret(OtpSeed) => "has no valid authenticator key",
                TwoFactorMode.EnterAtLaunch when !IsValidOneTimeCode(EnteredOneTimeCode.Trim()) =>
                    "needs the 6-digit authenticator code entered on its card",
                _ => null,
            };
        }

        /// <summary>
        /// Creates a deep copy of this account profile with an optional new name. The copy is a new profile, so it gets a
        /// new <see cref="Id"/>.
        /// </summary>
        public AccountProfile Clone(string? newProfileName = null)
        {
            return new AccountProfile
            {
                Id = NewId(),
                ProfileName = newProfileName ?? ProfileName,
                CharacterName = CharacterName,
                CharacterSlot = CharacterSlot,
                LoginMode = LoginMode,
                ServerType = ServerType,
                Username = Username,
                PolId = PolId,
                PolPassword = PolPassword,
                GameDirectory = GameDirectory,
                Folder = Folder,
                ServerHost = ServerHost,
                ServerPort = ServerPort,
                DataPort = DataPort,
                ViewPort = ViewPort,
                LobbyTransport = LobbyTransport,
                Password = Password,
                OtpSeed = OtpSeed,
                TwoFactor = TwoFactor,
                IsSelectedForLaunch = IsSelectedForLaunch,
                LegacyCameraZoom = LegacyCameraZoom,
                Lobby = Lobby.Clone(),
                SecretsNeedReentry = SecretsNeedReentry,
                _heldSecrets = _heldSecrets == null ? null : new Dictionary<string, (string Stored, string Loaded)>(_heldSecrets)
            };
        }

        /// <summary>
        /// Computes the relative file path for this profile within the profiles directory.
        /// </summary>
        public string GetRelativeFilePath()
        {
            string cleanName = string.Concat(ProfileName.Split(Path.GetInvalidFileNameChars()));
            if (string.IsNullOrWhiteSpace(Folder))
            {
                return $"{cleanName}.json";
            }

            string[] parts = Folder.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
            return Path.Combine(Path.Combine(parts), $"{cleanName}.json");
        }

        public void SaveToFile(string folderPath)
        {
            string relPath = GetRelativeFilePath();
            string targetPath = Path.Combine(folderPath, relPath);
            string? targetDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(targetDir) && !Directory.Exists(targetDir))
            {
                Directory.CreateDirectory(targetDir);
            }

            string json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(targetPath, json);
        }

        public void DeleteFile(string folderPath)
        {
            string relPath = GetRelativeFilePath();
            string targetPath = Path.Combine(folderPath, relPath);
            if (File.Exists(targetPath))
            {
                File.Delete(targetPath);
            }

            // Clean up any legacy root file if moving out of root or renaming
            string cleanName = string.Concat(ProfileName.Split(Path.GetInvalidFileNameChars()));
            string rootPath = Path.Combine(folderPath, $"{cleanName}.json");
            if (!string.Equals(targetPath, rootPath, StringComparison.OrdinalIgnoreCase) && File.Exists(rootPath))
            {
                File.Delete(rootPath);
            }
        }

        public static AccountProfile? LoadFromFile(string filePath, string? baseDirectory = null)
        {
            if (!File.Exists(filePath)) return null;

            try
            {
                string json = File.ReadAllText(filePath);
                var profile = JsonSerializer.Deserialize<AccountProfile>(json);
                if (profile != null && !string.IsNullOrEmpty(baseDirectory))
                {
                    string relDir = Path.GetRelativePath(baseDirectory, Path.GetDirectoryName(filePath) ?? baseDirectory);
                    if (relDir != "." && !string.IsNullOrWhiteSpace(relDir) && string.IsNullOrWhiteSpace(profile.Folder))
                    {
                        profile.Folder = relDir.Replace('\\', '/');
                    }
                }
                return profile;
            }
            catch (Exception ex)
            {
                Gordian.Core.Diagnostics.GordianLog.Warn(Gordian.Core.Diagnostics.LogCategories.Profile, $"Failed to load profile from '{filePath}': {ex.Message}");
                return null;
            }
        }
    }
}
