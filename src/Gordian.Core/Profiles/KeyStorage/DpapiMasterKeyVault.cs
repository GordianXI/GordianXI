// src/Gordian.Core/Profiles/KeyStorage/DpapiMasterKeyVault.cs
using System;
using System.IO;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace Gordian.Core.Profiles.KeyStorage
{
    /// <summary>
    /// Windows: the master key encrypted with DPAPI for the current Windows user (<see cref="ProtectedData"/>,
    /// <see cref="DataProtectionScope.CurrentUser"/>), kept in <c>.gordian_key.dpapi</c> in the user's profile folder
    /// (#531). Only that Windows user, signed in, can decrypt it: a copy of the file on another account or machine is
    /// useless. A blob that no longer decrypts (a Windows password reset by an administrator loses the DPAPI keys) is
    /// renamed to <c>.corrupt</c>, never overwritten.
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal sealed class DpapiMasterKeyVault : IMasterKeyVault
    {
        /// <summary>Ties the blob to GordianXI, so another program's DPAPI call can't be handed it by mistake.</summary>
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("GordianXI profile master key");

        private readonly string _path;

        public DpapiMasterKeyVault(string path) => _path = path;

        public string Name => "Windows DPAPI";

        public VaultReadStatus TryRead(out byte[] key, out string? error)
        {
            key = Array.Empty<byte>();
            error = null;
            if (!File.Exists(_path)) return VaultReadStatus.NotFound;
            try
            {
                key = ProtectedData.Unprotect(File.ReadAllBytes(_path), Entropy, DataProtectionScope.CurrentUser);
                return VaultReadStatus.Found;
            }
            catch (CryptographicException ex)
            {
                error = $"'{_path}' does not decrypt for this Windows user: {ex.Message}";
                return VaultReadStatus.Unreadable;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                error = $"'{_path}' could not be read: {ex.Message}";
                return VaultReadStatus.Unreadable;
            }
        }

        public bool TryWrite(byte[] key, out string? error)
        {
            error = null;
            string temp = _path + ".tmp";
            try
            {
                File.WriteAllBytes(temp, ProtectedData.Protect(key, Entropy, DataProtectionScope.CurrentUser));
                File.Move(temp, _path, overwrite: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
            {
                error = ex.Message;
                try { File.Delete(temp); } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
                return false;
            }
        }

        public bool TryQuarantine(out string? keptAs)
        {
            keptAs = MasterKeyResolver.MoveAside(_path);
            return keptAs != null;
        }
    }
}
