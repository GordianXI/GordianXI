// src/Gordian.Core/Profiles/KeyStorage/IMasterKeyVault.cs
using System;
using System.Text;

namespace Gordian.Core.Profiles.KeyStorage
{
    /// <summary>What reading the master key from an OS key store found (#531).</summary>
    internal enum VaultReadStatus
    {
        /// <summary>The store holds a key; it came back in the <c>key</c> argument.</summary>
        Found,

        /// <summary>The store works and holds no key for GordianXI yet.</summary>
        NotFound,

        /// <summary>
        /// The store holds an entry for GordianXI that is damaged: it does not decrypt (DPAPI after a Windows password
        /// reset) or is not a key. It must never be overwritten unless <see cref="IMasterKeyVault.TryQuarantine"/> moved it
        /// aside first.
        /// </summary>
        Unreadable,

        /// <summary>
        /// The store holds GordianXI's key but won't give it this session: the keyring is locked and its unlock prompt was
        /// cancelled, the player clicked Deny, or the store can't ask now (an SSH session on macOS). Nothing may be created,
        /// moved or saved over; the key is read again at the next start.
        /// </summary>
        Refused,

        /// <summary>The store cannot be used on this system (library missing, no Secret Service running).</summary>
        Unavailable,
    }

    /// <summary>
    /// An OS key store that holds the profile master key (#531): DPAPI on Windows (<see cref="DpapiMasterKeyVault"/>), the
    /// login Keychain on macOS (<see cref="MacKeychainMasterKeyVault"/>) and the Secret Service through libsecret on Linux
    /// (<see cref="LibsecretMasterKeyVault"/>). <see cref="MasterKeyResolver"/> decides what to do with what it finds.
    /// </summary>
    internal interface IMasterKeyVault
    {
        /// <summary>The store's name for logs and messages, e.g. <c>the macOS Keychain</c>.</summary>
        string Name { get; }

        /// <summary>Reads the key. <paramref name="error"/> says why for <see cref="VaultReadStatus.Unreadable"/> and <see cref="VaultReadStatus.Unavailable"/>.</summary>
        VaultReadStatus TryRead(out byte[] key, out string? error);

        /// <summary>Stores <paramref name="key"/>, replacing a readable key or adding one; false with <paramref name="error"/> when it can't.</summary>
        bool TryWrite(byte[] key, out string? error);

        /// <summary>
        /// Moves an unreadable entry aside so a new key can be stored, keeping it for recovery. False when the store
        /// can't (the entry then stays exactly as it is, and the key goes to the fallback file instead).
        /// </summary>
        bool TryQuarantine(out string? keptAs);
    }

    /// <summary>The text form a key store keeps the key in: 64 hex digits.</summary>
    internal static class MasterKeyText
    {
        public static string Encode(byte[] key) => Convert.ToHexString(key);

        public static byte[] EncodeUtf8(byte[] key) => Encoding.ASCII.GetBytes(Encode(key));

        /// <summary>The key in <paramref name="text"/>, or null when it is not 64 hex digits.</summary>
        public static byte[]? TryDecode(string? text)
        {
            string trimmed = (text ?? string.Empty).Trim();
            if (trimmed.Length != MasterKeyResolver.KeySizeInBytes * 2) return null;
            try
            {
                return Convert.FromHexString(trimmed);
            }
            catch (FormatException)
            {
                return null;
            }
        }
    }
}
