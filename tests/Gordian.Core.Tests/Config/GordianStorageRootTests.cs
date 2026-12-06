// tests/Gordian.Core.Tests/Config/GordianStorageRootTests.cs
using System.IO;
using Gordian.Core.Config;
using Xunit;

namespace Gordian.Core.Tests.Config
{
    /// <summary>
    /// Where user data, settings included, goes on each platform (#566, #567): next to the executable, or the platform's
    /// per-user data folder when the executable is in a protected folder. The platform and its folders are injected, so
    /// every case runs on any OS.
    /// </summary>
    public sealed class GordianStorageRootTests
    {
        private const string WinHome = @"C:\Users\Akaden";
        private const string WinAppData = @"C:\Users\Akaden\AppData\Roaming";
        private const string WinLocalAppData = @"C:\Users\Akaden\AppData\Local";
        private const string LinuxHome = "/home/akaden";
        private const string MacHome = "/Users/akaden";

        private static StorageEnvironment Windows(string appDirectory, string? appData = WinAppData) =>
            new(StoragePlatform.Windows, appDirectory, WinHome, appData, WinLocalAppData,
                ProgramFiles: @"C:\Program Files", ProgramFilesX86: @"C:\Program Files (x86)", WindowsDirectory: @"C:\Windows");

        private static StorageEnvironment Linux(string appDirectory, string? xdgData = null, string? xdgConfig = null) =>
            new(StoragePlatform.Linux, appDirectory, LinuxHome, XdgDataHome: xdgData, XdgConfigHome: xdgConfig);

        private static StorageEnvironment Mac(string appDirectory) => new(StoragePlatform.MacOS, appDirectory, MacHome);

        // ---- Windows ----

        [Theory]
        [InlineData(@"C:\Games\GordianXI\")]
        [InlineData(@"D:\FFXI\GordianXI")]
        [InlineData(@"C:\Users\Akaden\Desktop\GordianXI")]
        [InlineData(@"C:\Program FilesX\GordianXI")] // a whole segment only
        public void Windows_UserFolder_IsPortable(string appDirectory)
        {
            StorageEnvironment environment = Windows(appDirectory);

            Assert.False(GordianStorage.IsProtectedSystemDirectory(appDirectory, environment));
            Assert.True(GordianStorage.IsPortable(environment));
            Assert.Equal(appDirectory, GordianStorage.ResolveRootDataDirectory(environment));
        }

        [Theory]
        [InlineData(@"C:\Program Files\GordianXI\")]
        [InlineData(@"c:\program files (x86)\GordianXI")]
        [InlineData(@"C:\Windows\GordianXI")]
        [InlineData(@"C:\Program Files")]
        public void Windows_ProtectedFolder_UsesRoamingAppData(string appDirectory)
        {
            StorageEnvironment environment = Windows(appDirectory);

            Assert.True(GordianStorage.IsProtectedSystemDirectory(appDirectory, environment));
            Assert.Equal(Path.Combine(WinAppData, "GordianXI"), GordianStorage.ResolveRootDataDirectory(environment));
        }

        [Fact]
        public void Windows_ProtectedFolder_WithoutAppData_UsesTheHomeFolder()
        {
            StorageEnvironment environment = Windows(@"C:\Program Files\GordianXI", appData: "");

            Assert.Equal(Path.Combine(WinHome, "GordianXI"), GordianStorage.ResolveRootDataDirectory(environment));
        }

        // ---- Linux ----

        [Theory]
        [InlineData("/home/akaden/Games/GordianXI/")]
        [InlineData("/optional/GordianXI")] // not under /opt
        [InlineData("/usrdata/GordianXI")]
        [InlineData("/mnt/games/GordianXI")]
        public void Linux_UserFolder_IsPortable(string appDirectory)
        {
            StorageEnvironment environment = Linux(appDirectory);

            Assert.False(GordianStorage.IsProtectedSystemDirectory(appDirectory, environment));
            Assert.Equal(appDirectory, GordianStorage.ResolveRootDataDirectory(environment));
        }

        [Theory]
        [InlineData("/opt/gordianxi")]
        [InlineData("/usr/lib/gordianxi/")]
        [InlineData("/usr/local/bin")]
        [InlineData("/var/lib/gordianxi")]
        [InlineData("/etc/gordianxi")]
        public void Linux_SystemFolder_UsesXdgDataHome(string appDirectory)
        {
            StorageEnvironment environment = Linux(appDirectory);

            Assert.True(GordianStorage.IsProtectedSystemDirectory(appDirectory, environment));
            Assert.Equal(Path.Combine(LinuxHome, ".local", "share", "GordianXI"), GordianStorage.ResolveRootDataDirectory(environment));
        }

        [Fact]
        public void Linux_SystemFolder_HonoursAnAbsoluteXdgDataHome()
        {
            Assert.Equal(Path.Combine("/data/akaden", "GordianXI"),
                GordianStorage.ResolveRootDataDirectory(Linux("/opt/gordianxi", xdgData: "/data/akaden")));
        }

        [Fact]
        public void Linux_SystemFolder_IgnoresARelativeXdgDataHome()
        {
            Assert.Equal(Path.Combine(LinuxHome, ".local", "share", "GordianXI"),
                GordianStorage.ResolveRootDataDirectory(Linux("/opt/gordianxi", xdgData: "relative/data")));
        }

        [Fact]
        public void Linux_ADotAppFolder_IsNotProtected()
        {
            // Only macOS treats a .app folder as a bundle.
            Assert.False(GordianStorage.IsProtectedSystemDirectory("/home/akaden/GordianXI.app", Linux("/home/akaden/GordianXI.app")));
        }

        // ---- macOS ----

        [Theory]
        [InlineData("/Users/akaden/Games/GordianXI")]
        [InlineData("/Users/akaden/Desktop/GordianXI/")]
        [InlineData("/Users/akaden/ApplicationsBackup/GordianXI")]
        [InlineData("/Users/akaden/my.app.files/GordianXI")] // ".app" must end a segment
        public void Mac_UserFolder_IsPortable(string appDirectory)
        {
            StorageEnvironment environment = Mac(appDirectory);

            Assert.False(GordianStorage.IsProtectedSystemDirectory(appDirectory, environment));
            Assert.Equal(appDirectory, GordianStorage.ResolveRootDataDirectory(environment));
        }

        [Theory]
        [InlineData("/Applications/GordianXI.app/Contents/MacOS")]
        [InlineData("/Applications/GordianXI")]
        [InlineData("/applications/GordianXI")] // APFS ignores case
        [InlineData("/Users/akaden/Applications/GordianXI.app/Contents/MacOS/")]
        [InlineData("/Users/akaden/Applications/GordianXI")]
        [InlineData("/Users/akaden/Downloads/GordianXI.app/Contents/MacOS")] // any bundle
        [InlineData("/Volumes/Games/GordianXI.APP/Contents/MacOS")]
        [InlineData("/usr/local/bin")]
        [InlineData("/opt/homebrew/bin")]
        [InlineData("/Library/GordianXI")]
        [InlineData("/var/folders/x2/abc123/T/GordianXI")] // the user's temp folder (Path.GetTempPath on macOS)
        [InlineData("/private/var/folders/x2/abc123/T/AppTranslocation/0A1B/d/GordianXI.app/Contents/MacOS")]
        [InlineData("/private/var/folders/x2/abc123/T/GordianXI")]
        public void Mac_BundleOrSystemFolder_UsesApplicationSupport(string appDirectory)
        {
            StorageEnvironment environment = Mac(appDirectory);

            Assert.True(GordianStorage.IsProtectedSystemDirectory(appDirectory, environment));
            Assert.Equal(Path.Combine(MacHome, "Library", "Application Support", "GordianXI"),
                GordianStorage.ResolveRootDataDirectory(environment));
        }

        // ---- Every platform ----

        [Fact]
        public void TheRunningSystemsTempFolder_DoesNotDecideTheseRules()
        {
            // Main's PortableFolder_KeepsDataNextToTheExe used the real temp folder, which is under /var on macOS and so
            // counted as protected there (AkadenTK's macOS run on PR #830). The rules only read the injected platform.
            string temp = Path.Combine(Path.GetTempPath(), "Games", "GordianXI");

            Assert.Equal(temp, GordianStorage.ResolveRootDataDirectory(Windows(temp)));
            Assert.True(GordianStorage.IsProtectedSystemDirectory("/var/folders/x2/T/GordianXI", Mac("/var/folders/x2/T/GordianXI")));
            Assert.True(GordianStorage.IsProtectedSystemDirectory("/var/tmp/GordianXI", Linux("/var/tmp/GordianXI")));
        }

        [Fact]
        public void Linux_PrivateIsNotASystemFolder()
        {
            Assert.False(GordianStorage.IsProtectedSystemDirectory("/private/var/GordianXI", Linux("/private/var/GordianXI")));
        }

        [Fact]
        public void NoHomeFolder_KeepsTheExecutableFolder()
        {
            var environment = new StorageEnvironment(StoragePlatform.Linux, "/opt/gordianxi", Home: null);

            Assert.Equal("/opt/gordianxi", GordianStorage.ResolveRootDataDirectory(environment));
        }

        [Fact]
        public void EmptyFolder_IsNotProtected()
        {
            Assert.False(GordianStorage.IsProtectedSystemDirectory("", Windows(@"C:\Games")));
            Assert.False(GordianStorage.IsProtectedSystemDirectory(" ", Linux("/opt")));
        }
    }
}
