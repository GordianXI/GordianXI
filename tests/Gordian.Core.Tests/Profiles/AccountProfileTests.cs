// tests/Gordian.Core.Tests/Profiles/AccountProfileTests.cs
using System;
using System.IO;
using Gordian.Core.Profiles;
using Xunit;

namespace Gordian.Core.Tests.Profiles
{
    public sealed class AccountProfileTests : IDisposable
    {
        private readonly string _tempDirectory;

        public AccountProfileTests()
        {
            _tempDirectory = Path.Combine(Path.GetTempPath(), "GordianXI_UnitTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDirectory);
        }

        public void Dispose()
        {
            if (Directory.Exists(_tempDirectory))
            {
                try
                {
                    Directory.Delete(_tempDirectory, true);
                }
                catch
                {
                    // Clean up best effort
                }
            }
        }

        [Fact]
        public void SaveToFile_DoesNotExposePlaintextCredentialsOnDisk()
        {
            // Arrange
            const string plaintextPassword = "SuperSecretPassword#2026!";
            const string plaintextOtpSeed = "HXDMVJECJJWSRB3D";

            var profile = new AccountProfile
            {
                ProfileName = "TestWarrior",
                Username = "warrior_main",
                Password = plaintextPassword,
                OtpSeed = plaintextOtpSeed,
                ServerHost = "127.0.0.1"
            };

            // Act
            profile.SaveToFile(_tempDirectory);
            string savedFilePath = Path.Combine(_tempDirectory, "TestWarrior.json");

            // Assert
            Assert.True(File.Exists(savedFilePath), "Profile JSON file was not created on disk.");
            string rawJson = File.ReadAllText(savedFilePath);

            // Plaintext credentials MUST NOT be written to disk
            Assert.DoesNotContain(plaintextPassword, rawJson);
            Assert.DoesNotContain(plaintextOtpSeed, rawJson);

            // Legacy duplicate properties MUST NOT be written to disk
            Assert.DoesNotContain("ProtectedPassword", rawJson);
            Assert.DoesNotContain("ProtectedOtpSeed", rawJson);

            // Encrypted properties MUST be present in JSON
            Assert.Contains("\"Password\":", rawJson);
            Assert.Contains("\"OtpSeed\":", rawJson);
        }

        [Fact]
        public void LoadFromFile_DecryptsCredentialsInMemory()
        {
            // Arrange
            const string plaintextPassword = "AnotherSecretPassword@999";
            const string plaintextOtpSeed = "JBSWY3DPEHPK3PXP";

            var original = new AccountProfile
            {
                ProfileName = "TestMage",
                Username = "black_mage",
                Password = plaintextPassword,
                OtpSeed = plaintextOtpSeed
            };

            original.SaveToFile(_tempDirectory);
            string savedFilePath = Path.Combine(_tempDirectory, "TestMage.json");

            // Act
            var loaded = AccountProfile.LoadFromFile(savedFilePath);

            // Assert
            Assert.NotNull(loaded);
            Assert.Equal("TestMage", loaded.ProfileName);
            Assert.Equal("black_mage", loaded.Username);
            Assert.Equal(plaintextPassword, loaded.Password);
            Assert.Equal(plaintextOtpSeed, loaded.OtpSeed);
        }

        [Fact]
        public void CurrentTwoFactorCode_CalculatesValidSixDigitTotp()
        {
            // Arrange
            var profile = new AccountProfile
            {
                ProfileName = "OtpTest",
                OtpSeed = "HXDMVJECJJWSRB3D"
            };

            // Act
            string totpCode = profile.CurrentTwoFactorCode;

            // Assert
            Assert.NotNull(totpCode);
            Assert.Equal(6, totpCode.Length);
            Assert.True(int.TryParse(totpCode, out _), "TOTP code should be a 6-digit numeric string.");
        }

        [Fact]
        public void ProfileCrypto_RoundTripsSuccessfully()
        {
            // Arrange
            const string originalText = "TestCryptographicPayload-1234567890!@#$%^&*()";

            // Act
            string encrypted = ProfileCrypto.Encrypt(originalText);
            string decrypted = ProfileCrypto.Decrypt(encrypted);

            // Assert
            Assert.NotEqual(originalText, encrypted);
            Assert.Equal(originalText, decrypted);
        }

        [Fact]
        public void ProfileCrypto_EmptyString_ReturnsEmpty()
        {
            Assert.Equal(string.Empty, ProfileCrypto.Encrypt(string.Empty));
            Assert.Equal(string.Empty, ProfileCrypto.Decrypt(string.Empty));
        }

        [Fact]
        public void CharacterName_DecoupledFromProfileName_SerializesAndDeserializesCorrectly()
        {
            var profile = new AccountProfile
            {
                ProfileName = "Local (Cybin)",
                CharacterName = "Cybin",
                Username = "Cybin",
                Password = "SecretPassword123"
            };

            profile.SaveToFile(_tempDirectory);
            string savedFilePath = Path.Combine(_tempDirectory, "Local (Cybin).json");

            var loaded = AccountProfile.LoadFromFile(savedFilePath);

            Assert.NotNull(loaded);
            Assert.Equal("Local (Cybin)", loaded.ProfileName);
            Assert.Equal("Cybin", loaded.CharacterName);
            Assert.NotEqual(loaded.ProfileName, loaded.CharacterName);
        }

        [Fact]
        public void AProfileSavedWithTheLobbySettings_StillLoads()
        {
            // Rounds 1-2 of the #554 test kept the lobby Config window's settings on the profile; they are client-wide now
            // (app_settings.json) and the old field is ignored.
            string path = Path.Combine(_tempDirectory, "Lobby.json");
            File.WriteAllText(path, """{ "ProfileName": "Lobby", "CharacterName": "Knot", "Lobby": { "TitleMusic": 2, "Volume": 40, "LogoutDestination": 1, "BackgroundAspect": 60 } }""");

            var loaded = AccountProfile.LoadFromFile(path);

            Assert.NotNull(loaded);
            Assert.Equal("Knot", loaded.CharacterName);
        }

        [Fact]
        public void Folder_SerializesAndSavesInSubdirectory()
        {
            var profile = new AccountProfile
            {
                ProfileName = "AF00",
                Folder = "Test1",
                Username = "user_af00",
                IsSelectedForLaunch = true
            };

            profile.SaveToFile(_tempDirectory);
            string expectedPath = Path.Combine(_tempDirectory, "Test1", "AF00.json");

            Assert.True(File.Exists(expectedPath));

            var loaded = AccountProfile.LoadFromFile(expectedPath, _tempDirectory);
            Assert.NotNull(loaded);
            Assert.Equal("AF00", loaded.ProfileName);
            Assert.Equal("Test1", loaded.Folder);
            Assert.True(loaded.IsSelectedForLaunch);

            profile.DeleteFile(_tempDirectory);
            Assert.False(File.Exists(expectedPath));
        }

        [Fact]
        public void NestedFolder_SerializesAndSavesInNestedSubdirectories()
        {
            var profile = new AccountProfile
            {
                ProfileName = "HS00",
                Folder = "Test2/Test3",
                Username = "user_hs00",
                IsSelectedForLaunch = false
            };

            profile.SaveToFile(_tempDirectory);
            string expectedPath = Path.Combine(_tempDirectory, "Test2", "Test3", "HS00.json");

            Assert.True(File.Exists(expectedPath));

            var loaded = AccountProfile.LoadFromFile(expectedPath, _tempDirectory);
            Assert.NotNull(loaded);
            Assert.Equal("HS00", loaded.ProfileName);
            Assert.Equal("Test2/Test3", loaded.Folder);
            Assert.False(loaded.IsSelectedForLaunch);

            profile.DeleteFile(_tempDirectory);
            Assert.False(File.Exists(expectedPath));
        }

        [Fact]
        public void CharacterSlot_RoundTripsAndDefaultsToZeroForOlderProfiles()
        {
            var profile = new AccountProfile { ProfileName = "SlotTwo", Username = "u", CharacterSlot = 2 };
            profile.SaveToFile(_tempDirectory);
            Assert.Equal(2, AccountProfile.LoadFromFile(Path.Combine(_tempDirectory, "SlotTwo.json"))!.CharacterSlot);
            Assert.Equal(2, profile.Clone("Copy").CharacterSlot);

            // A profile saved before the field existed has no CharacterSlot key.
            string oldPath = Path.Combine(_tempDirectory, "Old.json");
            File.WriteAllText(oldPath, "{ \"ProfileName\": \"Old\", \"CharacterName\": \"Knot\", \"Username\": \"u\" }");
            var old = AccountProfile.LoadFromFile(oldPath);
            Assert.NotNull(old);
            Assert.Equal(0, old!.CharacterSlot);
            Assert.Equal("Knot", old.CharacterName);
        }
    }
}
