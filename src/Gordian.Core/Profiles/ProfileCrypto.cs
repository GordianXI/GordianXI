// src/Gordian.Core/Profiles/ProfileCrypto.cs
using System;
using System.Security.Cryptography;
using System.Text;

namespace Gordian.Core.Profiles
{
    /// <summary>
    /// Encrypts the profile secrets (passwords, authenticator keys) for <c>profiles.json</c>: AES-256-GCM, each value
    /// with its own random salt and nonce and a key derived by PBKDF2-SHA256 from the <see cref="MasterKeyStore"/> key.
    /// A stored value is base64 of salt (16) + nonce (12) + tag (16) + ciphertext.
    /// </summary>
    public static class ProfileCrypto
    {
        private const int NonceSizeInBytes = 12;
        private const int TagSizeInBytes = 16;
        private const int SaltSizeInBytes = 16;
        private const int Pbkdf2Iterations = 100000;

        /// <summary>The bytes every stored value has before its ciphertext: salt, nonce and tag.</summary>
        private const int OverheadSizeInBytes = SaltSizeInBytes + NonceSizeInBytes + TagSizeInBytes;

        /// <summary>Encrypts <paramref name="plainText"/> under the <see cref="MasterKeyStore"/> key, with its own salt and nonce.</summary>
        public static string Encrypt(string plainText) =>
            string.IsNullOrEmpty(plainText) ? string.Empty : Encrypt(plainText, MasterKeyStore.MasterKey);

        /// <summary>
        /// Whether <paramref name="value"/> has the shape of one of our stored values: base64 of more than salt + nonce +
        /// tag bytes (#531). A value that doesn't is legacy plain text from a profile saved before encryption.
        /// </summary>
        public static bool LooksLikeCiphertext(string? value)
        {
            if (string.IsNullOrEmpty(value) || value.Length % 4 != 0) return false;
            var buffer = new byte[value.Length * 3 / 4];
            return Convert.TryFromBase64String(value, buffer, out int written) && written > OverheadSizeInBytes;
        }

        /// <summary>
        /// Decrypts a stored value; false when it is not one of ours or does not decrypt under the current key (a
        /// different or lost master key, a damaged value). Never returns the stored text as the secret.
        /// </summary>
        public static bool TryDecrypt(string value, out string plainText)
        {
            plainText = string.Empty;
            if (string.IsNullOrEmpty(value)) return true;
            return LooksLikeCiphertext(value) && TryDecrypt(value, MasterKeyStore.MasterKey, out plainText);
        }

        internal static bool TryDecrypt(string value, byte[] masterKey, out string plainText)
        {
            plainText = string.Empty;
            if (string.IsNullOrEmpty(value)) return true;
            if (!LooksLikeCiphertext(value)) return false;
            try
            {
                plainText = Decrypt(value, masterKey);
                return true;
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException)
            {
                return false;
            }
        }

        internal static string Encrypt(string plainText, byte[] masterKey)
        {
            byte[] plaintextBytes = Encoding.UTF8.GetBytes(plainText);
            byte[] salt = new byte[SaltSizeInBytes];
            byte[] nonce = new byte[NonceSizeInBytes];
            byte[] tag = new byte[TagSizeInBytes];
            byte[] ciphertext = new byte[plaintextBytes.Length];

            // Fill parameters with unique, cryptographically random entropy data
            RandomNumberGenerator.Fill(salt);
            RandomNumberGenerator.Fill(nonce);

            // A key for this value alone, derived from the master key and the value's salt
            byte[] derivedEncryptionKey = Rfc2898DeriveBytes.Pbkdf2(
                masterKey,
                salt,
                Pbkdf2Iterations,
                HashAlgorithmName.SHA256,
                outputLength: 32
            );

            using (var aesGcm = new AesGcm(derivedEncryptionKey, TagSizeInBytes))
            {
                aesGcm.Encrypt(nonce, plaintextBytes, ciphertext, tag);
            }

            // Pack the unique Salt along with the standard parameters into the serialized string
            byte[] combinedPacket = new byte[salt.Length + nonce.Length + tag.Length + ciphertext.Length];
            Buffer.BlockCopy(salt, 0, combinedPacket, 0, salt.Length);
            Buffer.BlockCopy(nonce, 0, combinedPacket, salt.Length, nonce.Length);
            Buffer.BlockCopy(tag, 0, combinedPacket, salt.Length + nonce.Length, tag.Length);
            Buffer.BlockCopy(ciphertext, 0, combinedPacket, salt.Length + nonce.Length + tag.Length, ciphertext.Length);

            return Convert.ToBase64String(combinedPacket);
        }

        /// <summary>
        /// Decrypts a stored value under the <see cref="MasterKeyStore"/> key. Throws on a value that does not decrypt;
        /// <see cref="TryDecrypt(string, out string)"/> does not.
        /// </summary>
        public static string Decrypt(string base64Ciphertext) =>
            string.IsNullOrEmpty(base64Ciphertext) ? string.Empty : Decrypt(base64Ciphertext, MasterKeyStore.MasterKey);

        internal static string Decrypt(string base64Ciphertext, byte[] masterKey)
        {
            if (string.IsNullOrEmpty(base64Ciphertext)) return string.Empty;

            byte[] combinedPacket = Convert.FromBase64String(base64Ciphertext);

            int overheadSize = SaltSizeInBytes + NonceSizeInBytes + TagSizeInBytes;
            int ciphertextLength = combinedPacket.Length - overheadSize;
            if (ciphertextLength <= 0) return string.Empty;

            byte[] salt = new byte[SaltSizeInBytes];
            byte[] nonce = new byte[NonceSizeInBytes];
            byte[] tag = new byte[TagSizeInBytes];
            byte[] ciphertext = new byte[ciphertextLength];

            // Extract the embedded unique salt structure
            Buffer.BlockCopy(combinedPacket, 0, salt, 0, SaltSizeInBytes);
            Buffer.BlockCopy(combinedPacket, SaltSizeInBytes, nonce, 0, NonceSizeInBytes);
            Buffer.BlockCopy(combinedPacket, SaltSizeInBytes + NonceSizeInBytes, tag, 0, TagSizeInBytes);
            Buffer.BlockCopy(combinedPacket, SaltSizeInBytes + NonceSizeInBytes + TagSizeInBytes, ciphertext, 0, ciphertextLength);

            // Re-derive the exact identical key layout using the embedded unique salt
            byte[] derivedEncryptionKey = Rfc2898DeriveBytes.Pbkdf2(
                masterKey,
                salt,
                Pbkdf2Iterations,
                HashAlgorithmName.SHA256,
                outputLength: 32
            );

            byte[] decryptedBytes = new byte[ciphertextLength];

            using (var aesGcm = new AesGcm(derivedEncryptionKey, TagSizeInBytes))
            {
                aesGcm.Decrypt(nonce, ciphertext, tag, decryptedBytes);
            }

            return Encoding.UTF8.GetString(decryptedBytes);
        }
    }
}
