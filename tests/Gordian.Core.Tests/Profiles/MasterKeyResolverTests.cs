// tests/Gordian.Core.Tests/Profiles/MasterKeyResolverTests.cs
using System;
using System.IO;
using System.Security.Cryptography;
using Gordian.Core.Profiles.KeyStorage;
using Xunit;

namespace Gordian.Core.Tests.Profiles
{
    /// <summary>
    /// Finding the profile master key (#531): an OS key store first, the key file as the fallback, an existing key file
    /// moved into the store only once the store reads it back, and an unreadable key never overwritten.
    /// </summary>
    public sealed class MasterKeyResolverTests : IDisposable
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "GordianXI_MasterKey_" + Guid.NewGuid().ToString("N"));
        private readonly string _keyFile;

        public MasterKeyResolverTests()
        {
            Directory.CreateDirectory(_folder);
            _keyFile = Path.Combine(_folder, ".gordian_key");
        }

        public void Dispose()
        {
            if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
        }

        /// <summary>An in-memory key store whose failures each test sets.</summary>
        private sealed class FakeVault : IMasterKeyVault
        {
            public byte[]? Stored;
            public VaultReadStatus? ForcedStatus;
            public bool WriteFails;
            public bool ReadBackWrong;
            public bool CanQuarantine = true;
            public int Writes;
            public byte[]? Quarantined;
            public int QuarantineAttempts;

            public string Name => "the fake store";

            public VaultReadStatus TryRead(out byte[] key, out string? error)
            {
                key = Array.Empty<byte>();
                error = ForcedStatus is VaultReadStatus.Unreadable or VaultReadStatus.Unavailable or VaultReadStatus.Refused ? "forced" : null;
                if (ForcedStatus is { } forced) return forced;
                if (Stored == null) return VaultReadStatus.NotFound;
                key = ReadBackWrong ? RandomNumberGenerator.GetBytes(32) : (byte[])Stored.Clone();
                return VaultReadStatus.Found;
            }

            public bool TryWrite(byte[] key, out string? error)
            {
                error = WriteFails ? "refused" : null;
                if (WriteFails) return false;
                Writes++;
                Stored = (byte[])key.Clone();
                ForcedStatus = null;
                return true;
            }

            public bool TryQuarantine(out string? keptAs)
            {
                QuarantineAttempts++;
                keptAs = CanQuarantine ? "the fake store's corrupt slot" : null;
                if (!CanQuarantine) return false;
                Quarantined = Stored;
                Stored = null;
                ForcedStatus = null;
                return true;
            }
        }

        private byte[] WriteKeyFile(string? text = null)
        {
            byte[] key = RandomNumberGenerator.GetBytes(32);
            File.WriteAllText(_keyFile, text ?? Convert.ToHexString(key));
            return key;
        }

        [Fact]
        public void NoStore_CreatesTheKeyFile_AndReadsItBack()
        {
            var first = MasterKeyResolver.Resolve(null, _keyFile);
            Assert.Equal(32, first.Key!.Length);
            Assert.Equal(_keyFile, first.Location);
            Assert.Null(first.Problem);
            Assert.Equal(Convert.ToHexString(first.Key), File.ReadAllText(_keyFile));
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(_keyFile));

            var second = MasterKeyResolver.Resolve(null, _keyFile);
            Assert.Equal(first.Key, second.Key);
        }

        [Fact]
        public void UnavailableStore_KeepsTheKeyFile()
        {
            byte[] key = WriteKeyFile();
            var vault = new FakeVault { ForcedStatus = VaultReadStatus.Unavailable };
            var result = MasterKeyResolver.Resolve(vault, _keyFile);
            Assert.Equal(key, result.Key);
            Assert.Equal(_keyFile, result.Location);
            Assert.Null(result.Problem);
            Assert.True(File.Exists(_keyFile));
            Assert.Equal(0, vault.Writes);
        }

        [Fact]
        public void KeyFile_IsMovedIntoTheStore_ThenDeleted()
        {
            byte[] key = WriteKeyFile();
            var vault = new FakeVault();
            var result = MasterKeyResolver.Resolve(vault, _keyFile);
            Assert.Equal(key, result.Key);
            Assert.Equal(key, vault.Stored);
            Assert.Equal("the fake store", result.Location);
            Assert.False(File.Exists(_keyFile));

            // The next run reads the store.
            Assert.Equal(key, MasterKeyResolver.Resolve(vault, _keyFile).Key);
            Assert.Equal(1, vault.Writes);
        }

        [Fact]
        public void KeyFile_IsKept_WhenTheStoreRefusesIt()
        {
            byte[] key = WriteKeyFile();
            var result = MasterKeyResolver.Resolve(new FakeVault { WriteFails = true }, _keyFile);
            Assert.Equal(key, result.Key);
            Assert.Equal(_keyFile, result.Location);
            Assert.Equal(Convert.ToHexString(key), File.ReadAllText(_keyFile));
        }

        [Fact]
        public void KeyFile_IsKept_WhenTheStoreDoesNotReadBackTheSameKey()
        {
            byte[] key = WriteKeyFile();
            var result = MasterKeyResolver.Resolve(new FakeVault { ReadBackWrong = true }, _keyFile);
            Assert.Equal(key, result.Key);
            Assert.Equal(_keyFile, result.Location);
            Assert.True(File.Exists(_keyFile));
        }

        [Fact]
        public void NoKeyAnywhere_CreatesOneInTheStore_AndNoFile()
        {
            var vault = new FakeVault();
            var result = MasterKeyResolver.Resolve(vault, _keyFile);
            Assert.Equal(vault.Stored, result.Key);
            Assert.False(File.Exists(_keyFile));
        }

        [Fact]
        public void LeftoverKeyFile_WithTheStoresKey_IsDeleted()
        {
            byte[] key = WriteKeyFile();
            var vault = new FakeVault { Stored = key };
            Assert.Equal(key, MasterKeyResolver.Resolve(vault, _keyFile).Key);
            Assert.False(File.Exists(_keyFile));
        }

        [Fact]
        public void LeftoverKeyFile_WithADifferentKey_IsLeftAlone()
        {
            WriteKeyFile();
            byte[] storeKey = RandomNumberGenerator.GetBytes(32);
            var vault = new FakeVault { Stored = storeKey };
            Assert.Equal(storeKey, MasterKeyResolver.Resolve(vault, _keyFile).Key);
            Assert.True(File.Exists(_keyFile));
        }

        [Theory]
        [InlineData("not a key at all")]
        [InlineData("ABCD")]
        public void CorruptKeyFile_IsKeptAsCorrupt_AndReported(string contents)
        {
            WriteKeyFile(contents);
            var result = MasterKeyResolver.Resolve(null, _keyFile);
            Assert.NotNull(result.Problem);
            Assert.Contains(".corrupt", result.Problem);
            Assert.Equal(contents, File.ReadAllText(_keyFile + ".corrupt"));
            // The new key went to a new file, not over the old one.
            Assert.Equal(Convert.ToHexString(result.Key!), File.ReadAllText(_keyFile));
        }

        [Fact]
        public void CorruptKeyFile_NeverReplacesAnEarlierCorruptCopy()
        {
            File.WriteAllText(_keyFile + ".corrupt", "first");
            WriteKeyFile("second");
            MasterKeyResolver.Resolve(new FakeVault(), _keyFile);
            Assert.Equal("first", File.ReadAllText(_keyFile + ".corrupt"));
            Assert.Equal("second", File.ReadAllText(_keyFile + ".corrupt2"));
        }

        [Fact]
        public void UnreadableStoreEntry_IsSetAside_BeforeANewKeyIsStored()
        {
            byte[] old = RandomNumberGenerator.GetBytes(32);
            var vault = new FakeVault { Stored = old, ForcedStatus = VaultReadStatus.Unreadable };
            var result = MasterKeyResolver.Resolve(vault, _keyFile);
            Assert.NotNull(result.Problem);
            Assert.Equal(old, vault.Quarantined);
            Assert.Equal(vault.Stored, result.Key);
            Assert.NotEqual(old, result.Key);
        }

        [Fact]
        public void UnreadableStoreEntry_ThatCantBeSetAside_IsNeverOverwritten()
        {
            byte[] old = RandomNumberGenerator.GetBytes(32);
            var vault = new FakeVault { Stored = old, ForcedStatus = VaultReadStatus.Unreadable, CanQuarantine = false };
            var result = MasterKeyResolver.Resolve(vault, _keyFile);
            Assert.NotNull(result.Problem);
            Assert.Equal(0, vault.Writes);
            Assert.Equal(old, vault.Stored);
            Assert.Equal(_keyFile, result.Location);
            Assert.Equal(Convert.ToHexString(result.Key!), File.ReadAllText(_keyFile));
        }

        /// <summary>The real DPAPI store (Windows only): round-trips, and a damaged blob is unreadable and set aside.</summary>
        [Fact]
        public void Dpapi_RoundTrips_AndSetsADamagedBlobAside()
        {
            if (!OperatingSystem.IsWindows()) return;
            string blob = _keyFile + ".dpapi";
            var vault = new DpapiMasterKeyVault(blob);
            Assert.Equal(VaultReadStatus.NotFound, vault.TryRead(out _, out _));

            byte[] key = WriteKeyFile();
            var result = MasterKeyResolver.Resolve(vault, _keyFile);
            Assert.Equal(key, result.Key);
            Assert.Equal("Windows DPAPI", result.Location);
            Assert.False(File.Exists(_keyFile));
            Assert.NotEqual(key, File.ReadAllBytes(blob)[..32]);

            File.WriteAllBytes(blob, new byte[] { 1, 2, 3 });
            Assert.Equal(VaultReadStatus.Unreadable, vault.TryRead(out _, out _));
            var replaced = MasterKeyResolver.Resolve(vault, _keyFile);
            Assert.NotNull(replaced.Problem);
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(blob + ".corrupt"));
            Assert.Equal(VaultReadStatus.Found, vault.TryRead(out byte[] stored, out _));
            Assert.Equal(replaced.Key, stored);
        }

        /// <summary>
        /// A store that holds the key but refuses it this session (a cancelled unlock, Deny, no way to ask; PR #830):
        /// no key at all, no key file made, nothing written to or moved in the store, an existing file left as it is.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void RefusedStore_MakesNoKey_AndTouchesNothing(bool keyFileExists)
        {
            string? fileText = keyFileExists ? Convert.ToHexString(WriteKeyFile()) : null;
            byte[] stored = RandomNumberGenerator.GetBytes(32);
            var vault = new FakeVault { Stored = stored, ForcedStatus = VaultReadStatus.Refused };

            var result = MasterKeyResolver.Resolve(vault, _keyFile);

            Assert.True(result.Locked);
            Assert.Null(result.Key);
            Assert.Contains("locked or refused access", result.Problem);
            Assert.Equal(0, vault.Writes);
            Assert.Equal(0, vault.QuarantineAttempts);
            Assert.Equal(stored, vault.Stored);
            if (keyFileExists) Assert.Equal(fileText, File.ReadAllText(_keyFile));
            else Assert.False(File.Exists(_keyFile));
            Assert.Empty(Directory.GetFiles(_folder, "*.corrupt*"));
        }

        /// <summary>An existing key file that anyone can read (644) is set to owner-only (600) when it is used (PR #830).</summary>
        [Fact]
        public void ExistingKeyFile_IsRestrictedToItsOwner()
        {
            if (OperatingSystem.IsWindows()) return;
            byte[] key = WriteKeyFile();
            File.SetUnixFileMode(_keyFile, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            Assert.Equal(key, MasterKeyResolver.Resolve(null, _keyFile).Key);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(_keyFile));
        }

        [Fact]
        public void StoreEntryOfTheWrongLength_IsTreatedAsUnreadable()
        {
            var vault = new FakeVault { Stored = new byte[16] };
            var result = MasterKeyResolver.Resolve(vault, _keyFile);
            Assert.NotNull(result.Problem);
            Assert.Equal(new byte[16], vault.Quarantined);
            Assert.Equal(32, result.Key!.Length);
        }
    }
}
