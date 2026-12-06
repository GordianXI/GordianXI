// tests/Gordian.Core.Tests/Profiles/ProfileSecretsTests.cs
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Gordian.Core.Profiles;
using Xunit;

namespace Gordian.Core.Tests.Profiles
{
    /// <summary>
    /// Loading profile secrets (#531): legacy plain text is read only when it can't be one of our ciphertexts, and a
    /// ciphertext that doesn't decrypt loads as empty and marks the profile, never as the ciphertext itself.
    /// </summary>
    public sealed class ProfileSecretsTests : IDisposable
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "GordianXI_Secrets_" + Guid.NewGuid().ToString("N"));

        public ProfileSecretsTests() => Directory.CreateDirectory(_folder);

        public void Dispose()
        {
            if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
        }

        /// <summary>A value encrypted under some other master key: what a profile holds after its key is lost.</summary>
        private static string ForeignCiphertext(string secret) => ProfileCrypto.Encrypt(secret, RandomNumberGenerator.GetBytes(32));

        private static string ProfileJson(string password, string otpSeed = "", string name = "P") =>
            $$"""{ "ProfileName": "{{name}}", "ServerHost": "127.0.0.1", "Username": "user", "Password": "{{password}}", "OtpSeed": "{{otpSeed}}" }""";

        [Theory]
        [InlineData("hunter2")]
        [InlineData("Passw0rd!Passw0r")]
        [InlineData("JBSWY3DPEHPK3PXP")] // a base32 authenticator key is valid base64, but far too short to be ours
        [InlineData("abcd")]
        public void LegacyPlainText_IsReadAsItIs(string secret)
        {
            Assert.False(ProfileCrypto.LooksLikeCiphertext(secret));
            var profile = JsonSerializer.Deserialize<AccountProfile>(ProfileJson(secret, secret))!;
            Assert.Equal(secret, profile.Password);
            Assert.Equal(secret, profile.OtpSeed);
            Assert.False(profile.SecretsNeedReentry);
        }

        [Fact]
        public void OurCiphertext_RoundTrips()
        {
            string stored = ProfileCrypto.Encrypt("hunter2");
            Assert.True(ProfileCrypto.LooksLikeCiphertext(stored));
            var profile = JsonSerializer.Deserialize<AccountProfile>(ProfileJson(stored))!;
            Assert.Equal("hunter2", profile.Password);
            Assert.False(profile.SecretsNeedReentry);
        }

        [Fact]
        public void UndecryptableValue_LoadsEmpty_AndMarksTheProfile()
        {
            string stored = ForeignCiphertext("hunter2");
            Assert.False(ProfileCrypto.TryDecrypt(stored, out string plain));
            Assert.Equal(string.Empty, plain);

            var profile = JsonSerializer.Deserialize<AccountProfile>(ProfileJson(stored, ProfileCrypto.Encrypt("JBSWY3DPEHPK3PXP")))!;
            Assert.Equal(string.Empty, profile.Password);
            Assert.NotEqual(stored, profile.Password);
            Assert.Equal("JBSWY3DPEHPK3PXP", profile.OtpSeed);
            Assert.True(profile.SecretsNeedReentry);
            Assert.Contains("could not be decrypted", profile.GetLaunchProblem());
        }

        [Fact]
        public void OnlyTheProfileWithTheUndecryptableValue_IsMarked()
        {
            var doc = new ProfileStoreDocument();
            string json = $$"""{ "Profiles": [ {{ProfileJson(ForeignCiphertext("x1"), name: "Broken")}}, {{ProfileJson(ProfileCrypto.Encrypt("fine"), name: "Fine")}} ] }""";
            File.WriteAllText(Path.Combine(_folder, ProfileStorageService.StoreFileName), json);

            var loaded = ProfileStorageService.Load(_folder);
            Assert.True(loaded.Profiles.Single(p => p.ProfileName == "Broken").SecretsNeedReentry);
            var fine = loaded.Profiles.Single(p => p.ProfileName == "Fine");
            Assert.False(fine.SecretsNeedReentry);
            Assert.Equal("fine", fine.Password);
        }

        /// <summary>
        /// The store keeps a copy of the file before the undecryptable secrets are saved as empty, and the mark survives
        /// the save (the empty value alone would no longer fail).
        /// </summary>
        [Fact]
        public void UndecryptableStore_IsCopied_AndTheMarkIsSaved()
        {
            string json = $$"""{ "Profiles": [ {{ProfileJson(ForeignCiphertext("x1"), name: "Broken")}} ] }""";
            string storePath = Path.Combine(_folder, ProfileStorageService.StoreFileName);
            File.WriteAllText(storePath, json);

            var loaded = ProfileStorageService.Load(_folder); // assigns an id and saves
            string copy = Path.Combine(_folder, ProfileStorageService.UndecryptableCopyFileName);
            Assert.Equal(json, File.ReadAllText(copy));

            ProfileStorageService.Save(_folder, loaded);
            var again = ProfileStorageService.Load(_folder);
            var broken = again.Profiles.Single();
            Assert.True(broken.SecretsNeedReentry);
            Assert.Equal(string.Empty, broken.Password);
            Assert.True(broken.Clone().SecretsNeedReentry);
            // The first copy is kept.
            Assert.Equal(json, File.ReadAllText(copy));
        }

        /// <summary>
        /// With the key store locked or refusing access (PR #830): secrets load as empty without being marked for
        /// re-entry, the profile can't launch, and saving writes every stored value back exactly as it was. No
        /// <c>.undecryptable</c> copy is made.
        /// </summary>
        [Fact]
        public void LockedStore_LeavesTheSavedSecretsUntouched()
        {
            string cipher = ProfileCrypto.Encrypt("hunter2");
            string json = $$"""{ "Profiles": [ {{ProfileJson(cipher, "JBSWY3DPEHPK3PXP", name: "Waiting")}} ] }""";
            string storePath = Path.Combine(_folder, ProfileStorageService.StoreFileName);
            File.WriteAllText(storePath, json);

            using (MasterKeyStore.LockedStoreForTests())
            {
                var loaded = ProfileStorageService.Load(_folder); // assigns an id and saves
                var profile = loaded.Profiles.Single();
                Assert.Equal(string.Empty, profile.Password);
                Assert.Equal("JBSWY3DPEHPK3PXP", profile.OtpSeed); // legacy plain text needs no key
                Assert.True(profile.SecretsLocked);
                Assert.False(profile.SecretsNeedReentry);
                Assert.Contains("key store is locked", profile.GetLaunchProblem());
                Assert.False(File.Exists(Path.Combine(_folder, ProfileStorageService.UndecryptableCopyFileName)));

                // Typed over while locked: never saved, the old values go back as they were.
                profile.Password = "typed while locked";
                profile.Clone().SaveToFile(_folder);
                ProfileStorageService.Save(_folder, loaded);
                string saved = File.ReadAllText(storePath);
                using var parsed = JsonDocument.Parse(saved);
                var savedProfile = parsed.RootElement.GetProperty("Profiles")[0];
                Assert.Equal(cipher, savedProfile.GetProperty("Password").GetString());
                Assert.Equal("JBSWY3DPEHPK3PXP", savedProfile.GetProperty("OtpSeed").GetString());
                Assert.DoesNotContain("typed while locked", saved);
                Assert.DoesNotContain(nameof(AccountProfile.SecretsNeedReentry), saved);
            }

            // Unlocked again: the same file decrypts.
            var unlocked = ProfileStorageService.Load(_folder).Profiles.Single();
            Assert.Equal("hunter2", unlocked.Password);
            Assert.False(unlocked.SecretsLocked);
        }

        /// <summary>A secret typed into a new profile while the store is locked is not saved, and never as plain text.</summary>
        [Fact]
        public void LockedStore_NeverWritesANewSecretAsPlainText()
        {
            using (MasterKeyStore.LockedStoreForTests())
            {
                string json = JsonSerializer.Serialize(new AccountProfile { ProfileName = "New", Password = "fresh secret" });
                Assert.DoesNotContain("fresh secret", json);
            }
        }

        [Fact]
        public void HealthyProfile_DoesNotWriteTheMark()
        {
            string json = JsonSerializer.Serialize(new AccountProfile { ProfileName = "Fine", Password = "x" });
            Assert.DoesNotContain(nameof(AccountProfile.SecretsNeedReentry), json);
        }
    }
}
