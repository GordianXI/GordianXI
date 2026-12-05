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

        [Fact]
        public void HealthyProfile_DoesNotWriteTheMark()
        {
            string json = JsonSerializer.Serialize(new AccountProfile { ProfileName = "Fine", Password = "x" });
            Assert.DoesNotContain(nameof(AccountProfile.SecretsNeedReentry), json);
        }
    }
}
