// src/Gordian.Core/Profiles/KeyStorage/MasterKeyResolver.cs
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Gordian.Core.Diagnostics;

namespace Gordian.Core.Profiles.KeyStorage
{
    /// <summary>The master key in use, where it is kept, and what went wrong finding it (shown to the player).</summary>
    /// <param name="Key">The 32-byte master key, or null when <paramref name="Locked"/>.</param>
    /// <param name="Location">The OS key store's name, or the fallback file's path.</param>
    /// <param name="Problem">A key that could not be read and was set aside, a store that refused it, or null.</param>
    /// <param name="Locked">
    /// The OS key store holds the key but refused it this session (<see cref="VaultReadStatus.Refused"/>): there is no key,
    /// nothing may be encrypted or decrypted, and the profiles' secrets stay exactly as saved.
    /// </param>
    internal sealed record MasterKeyResolution(byte[]? Key, string Location, string? Problem, bool Locked = false);

    /// <summary>
    /// Finds or makes the profile master key (#531). The OS key store (<see cref="IMasterKeyVault"/>) comes first. Without
    /// one, the key stays where earlier builds kept it: 64 hex digits in the key file (<c>~/.gordian_key</c>,
    /// <c>chmod 600</c> on Linux and macOS), with a warning in the log. The secrets themselves are always AES-256-GCM
    /// ciphertext in the profiles either way.
    /// <list type="bullet">
    /// <item>A key file next to a working store is moved into it: the key is written, read back, and the file deleted only
    /// when the read matches.</item>
    /// <item>A key that can't be read (a damaged key file, a DPAPI blob that no longer decrypts) is never overwritten: it is
    /// renamed to <c>.corrupt</c> (the store's own equivalent for an OS store), reported in <see cref="MasterKeyResolution.Problem"/>,
    /// and a new key is made. A store entry that can't be set aside is left alone, and the key goes to the file.</item>
    /// </list>
    /// </summary>
    internal static class MasterKeyResolver
    {
        public const int KeySizeInBytes = 32;

        private const string ReenterHint = "Saved passwords and authenticator keys from before must be entered again.";

        public static MasterKeyResolution Resolve(IMasterKeyVault? vault, string keyFilePath)
        {
            string? problem = null;

            if (vault != null)
            {
                var status = vault.TryRead(out byte[] stored, out string? error);
                if (status == VaultReadStatus.Found && stored.Length == KeySizeInBytes)
                {
                    RetireKeyFile(keyFilePath, stored, vault.Name);
                    return new MasterKeyResolution(stored, vault.Name, null);
                }
                if (status is VaultReadStatus.Found or VaultReadStatus.Unreadable)
                {
                    string why = error ?? $"it holds {stored.Length.ToString(CultureInfo.InvariantCulture)} bytes, not {KeySizeInBytes.ToString(CultureInfo.InvariantCulture)}";
                    if (vault.TryQuarantine(out string? keptAs))
                    {
                        problem = $"The profile master key in {vault.Name} could not be read ({why}); it was kept as {keptAs}. {ReenterHint}";
                        GordianLog.Error(LogCategories.Profile, problem);
                    }
                    else
                    {
                        problem = $"The profile master key in {vault.Name} could not be read ({why}); it was left as it is, and a key file is used until it can be read again. {ReenterHint}";
                        GordianLog.Error(LogCategories.Profile, problem);
                        vault = null;
                    }
                }
                else if (status == VaultReadStatus.Refused)
                {
                    // The key is there but not for this session: make no new key anywhere and touch no file, so the next
                    // unlocked start finds everything as it was (#531, PR #830).
                    string refused = $"The profile master key is in {vault.Name}, which is locked or refused access ({error}). Unlock it (or allow GordianXI access) and restart GordianXI. Until then the saved passwords and authenticator keys stay as they are, and the profiles that use them can't launch.";
                    GordianLog.Warn(LogCategories.Profile, refused);
                    return new MasterKeyResolution(null, vault.Name, refused, Locked: true);
                }
                else if (status == VaultReadStatus.Unavailable)
                {
                    GordianLog.Warn(LogCategories.Profile, $"{vault.Name} is not available ({error}).");
                    vault = null;
                }
            }

            byte[]? fileKey = ReadKeyFile(keyFilePath, ref problem, out bool fileStuck);

            if (vault != null)
            {
                byte[] key = fileKey ?? NewKey();
                if (WriteAndVerify(vault, key, out string? error))
                {
                    if (fileKey != null)
                    {
                        if (TryDelete(keyFilePath, out string? deleteError))
                            GordianLog.Info(LogCategories.Profile, $"Moved the profile master key from '{keyFilePath}' into {vault.Name} and deleted the file.");
                        else
                            GordianLog.Warn(LogCategories.Profile, $"Moved the profile master key into {vault.Name}, but could not delete '{keyFilePath}': {deleteError}");
                    }
                    else
                    {
                        GordianLog.Info(LogCategories.Profile, $"Created a new profile master key in {vault.Name}.");
                    }
                    return new MasterKeyResolution(key, vault.Name, problem);
                }
                GordianLog.Warn(LogCategories.Profile, $"Could not store the profile master key in {vault.Name} ({error}); keeping it in '{keyFilePath}'.");
                if (fileKey != null) return new MasterKeyResolution(fileKey, keyFilePath, problem);
                return KeepInFile(keyFilePath, key, fileStuck, problem);
            }

            if (fileKey != null)
            {
                GordianLog.Warn(LogCategories.Profile, $"No OS key store is available: the profile master key stays in '{keyFilePath}'.");
                return new MasterKeyResolution(fileKey, keyFilePath, problem);
            }
            GordianLog.Warn(LogCategories.Profile, $"No OS key store is available: creating a new profile master key in '{keyFilePath}'.");
            return KeepInFile(keyFilePath, NewKey(), fileStuck, problem);
        }

        /// <summary>
        /// Writes a new key to the key file, unless an unreadable one is stuck there (it could not be renamed): that one is
        /// never overwritten, and the new key lasts this session only.
        /// </summary>
        private static MasterKeyResolution KeepInFile(string path, byte[] key, bool fileStuck, string? problem)
        {
            if (fileStuck)
            {
                GordianLog.Error(LogCategories.Profile, $"'{path}' is unreadable and could not be renamed, so it was not overwritten: secrets saved this session can't be read after a restart.");
                return new MasterKeyResolution(key, "memory only", problem);
            }
            WriteKeyFile(path, key);
            return new MasterKeyResolution(key, path, problem);
        }

        /// <summary>
        /// Renames <paramref name="path"/> to <c>&lt;path&gt;.corrupt</c> (then <c>.corrupt2</c>...), never replacing an
        /// earlier one. Returns the new path, or null when the rename failed.
        /// </summary>
        internal static string? MoveAside(string path)
        {
            try
            {
                string target = path + ".corrupt";
                for (int index = 2; File.Exists(target); index++) target = path + ".corrupt" + index.ToString(CultureInfo.InvariantCulture);
                File.Move(path, target);
                return target;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                GordianLog.Error(LogCategories.Profile, $"Could not rename the unreadable key '{path}': {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// The key in the key file; null when there is none, or when it is unreadable (then renamed and reported;
        /// <paramref name="stuck"/> when the rename failed and the file is still there).
        /// </summary>
        private static byte[]? ReadKeyFile(string path, ref string? problem, out bool stuck)
        {
            stuck = false;
            if (!File.Exists(path)) return null;
            string? why;
            try
            {
                byte[]? key = MasterKeyText.TryDecode(File.ReadAllText(path));
                if (key != null)
                {
                    RestrictToOwner(path);
                    return key;
                }
                why = "it is not 64 hex digits";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                why = ex.Message;
            }

            string? keptAs = MoveAside(path);
            string message = keptAs != null
                ? $"The profile master key file '{path}' could not be read ({why}); it was kept as '{keptAs}'. {ReenterHint}"
                : $"The profile master key file '{path}' could not be read ({why}) or renamed. {ReenterHint}";
            GordianLog.Error(LogCategories.Profile, message);
            problem ??= message;
            stuck = keptAs == null;
            return null;
        }

        /// <summary>A key file left beside a store that already has the key: deleted when it holds the same key, else kept and reported.</summary>
        private static void RetireKeyFile(string path, byte[] storedKey, string vaultName)
        {
            if (!File.Exists(path)) return;
            byte[]? fileKey;
            try
            {
                fileKey = MasterKeyText.TryDecode(File.ReadAllText(path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                GordianLog.Warn(LogCategories.Profile, $"Could not read the old key file '{path}': {ex.Message}. It was left as it is.");
                return;
            }
            if (fileKey != null && CryptographicOperations.FixedTimeEquals(fileKey, storedKey))
            {
                if (TryDelete(path, out string? error))
                    GordianLog.Info(LogCategories.Profile, $"Deleted '{path}': its key is already in {vaultName}.");
                else
                    GordianLog.Warn(LogCategories.Profile, $"Could not delete '{path}' (its key is already in {vaultName}): {error}");
                return;
            }
            GordianLog.Warn(LogCategories.Profile, $"'{path}' holds a different key from the one in {vaultName}; the one in {vaultName} is used and the file was left as it is.");
        }

        private static bool WriteAndVerify(IMasterKeyVault vault, byte[] key, out string? error)
        {
            if (!vault.TryWrite(key, out error)) return false;
            var status = vault.TryRead(out byte[] readBack, out string? readError);
            if (status == VaultReadStatus.Found && readBack.Length == key.Length && CryptographicOperations.FixedTimeEquals(readBack, key)) return true;
            error = $"the key read back did not match ({status}{(readError != null ? ": " + readError : string.Empty)})";
            return false;
        }

        /// <summary>The key file's mode on Linux and macOS: owner read and write only (chmod 600).</summary>
        internal const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        /// <summary>
        /// Sets an existing key file to <see cref="OwnerOnly"/> on Unix when it is anything else (an older build or a copy
        /// may have left it 644), logging the change. Windows files keep the user profile folder's ACL.
        /// </summary>
        private static void RestrictToOwner(string path)
        {
            if (OperatingSystem.IsWindows()) return;
            try
            {
                UnixFileMode mode = File.GetUnixFileMode(path);
                if (mode == OwnerOnly) return;
                File.SetUnixFileMode(path, OwnerOnly);
                GordianLog.Info(LogCategories.Profile, $"Set '{path}' to owner read/write only (was {Convert.ToString((int)mode, 8)}).");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                GordianLog.Warn(LogCategories.Profile, $"Could not restrict '{path}' to its owner: {ex.Message}");
            }
        }

        private static void WriteKeyFile(string path, byte[] key)
        {
            try
            {
                File.WriteAllText(path, MasterKeyText.Encode(key));
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, OwnerOnly);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                GordianLog.Warn(LogCategories.Profile, $"Could not write the profile master key to '{path}': {ex.Message}. Secrets saved this session can't be read after a restart.");
            }
        }

        private static bool TryDelete(string path, out string? error)
        {
            error = null;
            try
            {
                File.Delete(path);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                error = ex.Message;
                return false;
            }
        }

        private static byte[] NewKey() => RandomNumberGenerator.GetBytes(KeySizeInBytes);
    }
}
