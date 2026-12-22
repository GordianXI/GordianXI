// tests/Gordian.Core.Tests/Config/ClientInstallTimeTests.cs
using System;
using System.IO;
using Gordian.Core.Config;
using Xunit;

namespace Gordian.Core.Tests.Config
{
    /// <summary>The install time C2S 0x0E0 reports, read from a game folder's <c>SYS/ffxiusr.sys</c> (#1582).</summary>
    public sealed class ClientInstallTimeTests : IDisposable
    {
        private readonly string _game = Path.Combine(Path.GetTempPath(), "GordianXI.InstallTime." + Guid.NewGuid().ToString("N"));

        public ClientInstallTimeTests() => Directory.CreateDirectory(_game);

        public void Dispose() => Directory.Delete(_game, recursive: true);

        private void Write(string folder, string file, string hex)
        {
            Directory.CreateDirectory(Path.Combine(_game, folder));
            File.WriteAllBytes(Path.Combine(_game, folder, file), Convert.FromHexString(hex));
        }

        [Theory]
        [InlineData("SYS", "ffxiusr.sys")]
        [InlineData("sys", "FFXIUSR.SYS")] // a copy on a case-sensitive disk
        public void ReadsTheFirstFourBytes(string folder, string file)
        {
            Write(folder, file, "AA59D464FFFFFFFF");
            Assert.Equal(0x64D459AAu, ClientInstallTime.Read(_game));
        }

        [Theory]
        [InlineData("")]
        [InlineData("AA59D4")]
        [InlineData("00000000FFFFFFFF")]
        public void AFileWithoutATime_IsNull(string hex)
        {
            Write("SYS", "ffxiusr.sys", hex);
            Assert.Null(ClientInstallTime.Read(_game));
        }

        [Fact]
        public void AMissingFile_IsNullAndIsNotCreated()
        {
            Assert.Null(ClientInstallTime.Read(_game));
            Assert.Empty(Directory.GetFileSystemEntries(_game));
            Assert.Null(ClientInstallTime.Read(Path.Combine(_game, "missing")));
            Assert.Null(ClientInstallTime.Read(null));
        }
    }
}
