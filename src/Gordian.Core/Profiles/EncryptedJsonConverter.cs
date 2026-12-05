// src/Gordian.Core/Profiles/EncryptedJsonConverter.cs
using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Gordian.Core.Profiles
{
    /// <summary>
    /// A System.Text.Json converter that encrypts a secret with <see cref="ProfileCrypto"/> when saving and decrypts it
    /// when loading (#531):
    /// <list type="bullet">
    /// <item>A value that isn't shaped like our ciphertext (<see cref="ProfileCrypto.LooksLikeCiphertext"/>) is legacy
    /// plain text from a profile saved before encryption, and is read as it is; the next save encrypts it.</item>
    /// <item>A value that is shaped like ours but does not decrypt (a lost or different master key) loads as empty, never
    /// as the ciphertext itself, so it is never sent as a credential. The profile being read is marked
    /// (<see cref="AccountProfile.SecretsNeedReentry"/>) so the launcher can ask for the secrets again.</item>
    /// </list>
    /// </summary>
    public sealed class EncryptedJsonConverter : JsonConverter<string>
    {
        /// <summary>
        /// Values that failed to decrypt on this thread since the object being read started
        /// (<see cref="AccountProfile"/> resets it in <c>OnDeserializing</c> and reads it in <c>OnDeserialized</c>).
        /// </summary>
        [ThreadStatic]
        internal static int t_undecryptableValues;

        public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            string? value = reader.GetString();
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            if (!ProfileCrypto.LooksLikeCiphertext(value))
            {
                return value;
            }

            if (ProfileCrypto.TryDecrypt(value, out string plainText))
            {
                return plainText;
            }

            t_undecryptableValues++;
            Gordian.Core.Diagnostics.GordianLog.Warn(Gordian.Core.Diagnostics.LogCategories.Profile,
                "A saved secret does not decrypt under the current master key; it loads as empty and must be entered again.");
            return string.Empty;
        }

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
        {
            if (string.IsNullOrEmpty(value))
            {
                writer.WriteStringValue(string.Empty);
                return;
            }

            // Always write the encrypted ciphertext representation to disk
            string cipherText = ProfileCrypto.Encrypt(value);
            writer.WriteStringValue(cipherText);
        }
    }
}
