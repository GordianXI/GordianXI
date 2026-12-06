// src/Gordian.Core/Profiles/MasterKeyStore.cs
using System;
using System.IO;
using System.Threading;
using Gordian.Core.Profiles.KeyStorage;

namespace Gordian.Core.Profiles
{
    /// <summary>
    /// The master key the profile secrets are encrypted under (<see cref="ProfileCrypto"/>), found or made once per run by
    /// <see cref="MasterKeyResolver"/> (#531): in the OS key store when there is one (DPAPI on Windows, the Keychain on
    /// macOS, the Secret Service on Linux), else in the key file <c>~/.gordian_key</c> as earlier builds kept it. An
    /// existing key file is moved into the store. The key itself is internal to Core: nothing outside it can read it.
    /// </summary>
    public static class MasterKeyStore
    {
        /// <summary>The name the key is filed under in the Keychain (service) and the Secret Service (attribute value).</summary>
        private const string TargetCredentialName = "GordianXI_MasterAppKey";

        /// <summary>The fallback key file, and the name the DPAPI blob is derived from.</summary>
        private const string KeyFileName = ".gordian_key";

        private static readonly Lazy<MasterKeyResolution> Resolved = new(ResolveForThisSystem, LazyThreadSafetyMode.ExecutionAndPublication);
        private static MasterKeyResolution? s_override;

        /// <summary>The key; throws while <see cref="IsLocked"/>, when there is none to use.</summary>
        internal static byte[] MasterKey => Current.Key
            ?? throw new InvalidOperationException("The OS key store refused the profile master key this session.");

        private static MasterKeyResolution Current => s_scopedOverride.Value ?? s_override ?? Resolved.Value;

        /// <summary>A test's own override, seen only by that test's flow, so tests running in parallel never see it.</summary>
        private static readonly AsyncLocal<MasterKeyResolution?> s_scopedOverride = new();

        /// <summary>
        /// Whether the OS key store holds the key but refused it this session (locked and the unlock cancelled, access
        /// denied, or no way to ask): no secret can be encrypted or decrypted, and the profiles keep theirs exactly as saved
        /// (<see cref="AccountProfile.SecretsLocked"/>). Finds the key if not done yet.
        /// </summary>
        public static bool IsLocked => Current.Locked;

        /// <summary>Where the key is kept: an OS key store's name or the key file's path. Finds the key if not done yet.</summary>
        public static string Location => Current.Location;

        /// <summary>
        /// What went wrong finding the key (an unreadable key set aside), for the launcher to show; null when nothing did,
        /// or when no secret has been encrypted or decrypted yet (this never finds the key itself).
        /// </summary>
        public static string? Problem => s_scopedOverride.Value?.Problem ?? s_override?.Problem ?? (Resolved.IsValueCreated ? Resolved.Value.Problem : null);

        /// <summary>Tests only: use <paramref name="key"/> and never touch the user's key store or key file.</summary>
        internal static void UseKeyForTests(byte[] key) => s_override = new MasterKeyResolution(key, "test", null);

        /// <summary>Tests only: until disposed, this test acts as if the key store refused the key this session.</summary>
        internal static IDisposable LockedStoreForTests()
        {
            s_scopedOverride.Value = new MasterKeyResolution(null, "test store", "The test store is locked.", Locked: true);
            return new ResetScope();
        }

        private sealed class ResetScope : IDisposable
        {
            public void Dispose() => s_scopedOverride.Value = null;
        }

        private static MasterKeyResolution ResolveForThisSystem()
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string keyFile = Path.Combine(home, KeyFileName);
            return MasterKeyResolver.Resolve(PlatformVault(keyFile), keyFile);
        }

        /// <summary>This system's key store, or null when GordianXI has none for it.</summary>
        private static IMasterKeyVault? PlatformVault(string keyFile)
        {
            if (OperatingSystem.IsWindows()) return new DpapiMasterKeyVault(keyFile + ".dpapi");
            if (OperatingSystem.IsMacOS()) return new MacKeychainMasterKeyVault(TargetCredentialName);
            if (OperatingSystem.IsLinux()) return new LibsecretMasterKeyVault(TargetCredentialName);
            return null;
        }
    }
}
