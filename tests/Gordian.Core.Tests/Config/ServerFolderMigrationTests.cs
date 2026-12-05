// tests/Gordian.Core.Tests/Config/ServerFolderMigrationTests.cs
using System;
using System.IO;
using Gordian.Core.Config;
using Gordian.Core.Profiles;
using Xunit;

namespace Gordian.Core.Tests.Config
{
    /// <summary>
    /// A non-default-port server's old <c>&lt;host&gt;</c> folders move to <c>&lt;host&gt;_&lt;port&gt;</c> once (#683),
    /// and only when no other port uses that host.
    /// </summary>
    public sealed class ServerFolderMigrationTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "GordianXI_ServerFolders_" + Guid.NewGuid().ToString("N"));
        private readonly string _logs;

        public ServerFolderMigrationTests()
        {
            _logs = Path.Combine(_root, "logs");
            Directory.CreateDirectory(_root);
        }

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }

        private static AccountProfile Lsb(int port, string host = "127.0.0.1") =>
            new() { ProfileName = "P" + port, ServerType = ProfileServerType.LandSandBoat, ServerHost = host, ServerPort = port };

        private string CharConfig(params string[] parts) => Path.Combine(_root, CharacterConfigStorage.FolderName, Path.Combine(parts));

        private string Chat(params string[] parts) => Path.Combine(_logs, "chat", Path.Combine(parts));

        private static void Touch(string file)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "x");
        }

        [Fact]
        public void NonDefaultPort_MovesTheHostFolders_Once()
        {
            Touch(CharConfig("127.0.0.1", "Asura", "Gemini", "macros.json"));
            Touch(Chat("127.0.0.1", "Asura", "Gemini", "2026-12-01.log"));
            var profile = Lsb(54331);

            Assert.Equal(2, ServerFolderMigration.MoveLegacyFolders(_root, _logs, profile, new[] { profile }));
            Assert.True(File.Exists(CharConfig("127.0.0.1_54331", "Asura", "Gemini", "macros.json")));
            Assert.True(File.Exists(Chat("127.0.0.1_54331", "Asura", "Gemini", "2026-12-01.log")));
            Assert.False(Directory.Exists(CharConfig("127.0.0.1")));

            // A folder of the old name made again later is not moved over the new one.
            Touch(CharConfig("127.0.0.1", "Asura", "Other", "macros.json"));
            Assert.Equal(0, ServerFolderMigration.MoveLegacyFolders(_root, _logs, profile, new[] { profile }));
            Assert.True(File.Exists(CharConfig("127.0.0.1", "Asura", "Other", "macros.json")));
        }

        [Fact]
        public void DefaultPort_MovesNothing()
        {
            Touch(CharConfig("127.0.0.1", "Asura", "Gemini", "macros.json"));
            var profile = Lsb(54231);
            Assert.Equal(0, ServerFolderMigration.MoveLegacyFolders(_root, _logs, profile, new[] { profile }));
            Assert.True(File.Exists(CharConfig("127.0.0.1", "Asura", "Gemini", "macros.json")));
        }

        [Theory]
        [InlineData(54231)]
        [InlineData(54431)]
        public void HostSharedWithAnotherPort_StaysWhereItIs(int otherPort)
        {
            Touch(CharConfig("127.0.0.1", "Asura", "Gemini", "macros.json"));
            var profile = Lsb(54331);
            Assert.Equal(0, ServerFolderMigration.MoveLegacyFolders(_root, _logs, profile, new[] { profile, Lsb(otherPort) }));
            Assert.True(File.Exists(CharConfig("127.0.0.1", "Asura", "Gemini", "macros.json")));
            Assert.False(Directory.Exists(CharConfig("127.0.0.1_54331")));
        }

        [Fact]
        public void AnotherHostsPorts_DoNotMatter()
        {
            Touch(CharConfig("127.0.0.1", "Asura", "Gemini", "macros.json"));
            var profile = Lsb(54331);
            Assert.Equal(1, ServerFolderMigration.MoveLegacyFolders(_root, _logs, profile, new[] { profile, Lsb(54231, "play.example.com") }));
        }

        /// <summary>Older builds kept a host's casing in the chat log folder.</summary>
        [Fact]
        public void ChatFolder_IsMatchedIgnoringCase()
        {
            Touch(Chat("Play.Example.com", "Asura", "Gemini", "2026-12-01.log"));
            var profile = Lsb(6000, "play.example.com");
            Assert.Equal(1, ServerFolderMigration.MoveLegacyFolders(_root, _logs, profile, new[] { profile }));
            Assert.True(File.Exists(Chat("play.example.com_6000", "Asura", "Gemini", "2026-12-01.log")));
        }
    }
}
