// src/Gordian.Core/Config/StorageEnvironment.cs
using System;
using System.IO;

namespace Gordian.Core.Config
{
    /// <summary>The operating system family <see cref="GordianStorage"/> resolves folders for.</summary>
    public enum StoragePlatform
    {
        Windows,
        MacOS,
        /// <summary>Linux, and any other Unix (its folders follow the XDG conventions).</summary>
        Linux,
    }

    /// <summary>
    /// The paths and platform <see cref="GordianStorage"/> resolves the data root from (#567). <see cref="Current"/> reads
    /// them from the running system; tests build one by hand, so the per-platform rules run on any OS.
    /// </summary>
    /// <param name="Platform">The operating system family.</param>
    /// <param name="AppDirectory">The folder the executable is in (<see cref="AppContext.BaseDirectory"/>).</param>
    /// <param name="Home">The user's home folder (<c>~</c>, <c>%USERPROFILE%</c>).</param>
    /// <param name="ApplicationData">Windows: <c>%APPDATA%</c>. Unused elsewhere.</param>
    /// <param name="LocalApplicationData">Windows: <c>%LOCALAPPDATA%</c>, where earlier builds kept the shell settings. Unused elsewhere.</param>
    /// <param name="XdgDataHome"><c>$XDG_DATA_HOME</c>, when set.</param>
    /// <param name="XdgConfigHome"><c>$XDG_CONFIG_HOME</c>, when set.</param>
    /// <param name="ProgramFiles">Windows: <c>C:\Program Files</c>.</param>
    /// <param name="ProgramFilesX86">Windows: <c>C:\Program Files (x86)</c>.</param>
    /// <param name="WindowsDirectory">Windows: <c>C:\Windows</c>.</param>
    public sealed record StorageEnvironment(
        StoragePlatform Platform,
        string AppDirectory,
        string? Home,
        string? ApplicationData = null,
        string? LocalApplicationData = null,
        string? XdgDataHome = null,
        string? XdgConfigHome = null,
        string? ProgramFiles = null,
        string? ProgramFilesX86 = null,
        string? WindowsDirectory = null)
    {
        /// <summary>The running system's platform and folders.</summary>
        public static StorageEnvironment Current => new(
            OperatingSystem.IsWindows() ? StoragePlatform.Windows
                : OperatingSystem.IsMacOS() ? StoragePlatform.MacOS
                : StoragePlatform.Linux,
            AppContext.BaseDirectory,
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            OperatingSystem.IsWindows() ? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) : null,
            OperatingSystem.IsWindows() ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) : null,
            Environment.GetEnvironmentVariable("XDG_DATA_HOME"),
            Environment.GetEnvironmentVariable("XDG_CONFIG_HOME"),
            OperatingSystem.IsWindows() ? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) : null,
            OperatingSystem.IsWindows() ? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) : null,
            OperatingSystem.IsWindows() ? Environment.GetFolderPath(Environment.SpecialFolder.Windows) : null);

        /// <summary>
        /// The XDG data folder: <c>$XDG_DATA_HOME</c> when it is an absolute path (the XDG spec ignores a relative one),
        /// else <c>~/.local/share</c>. It is what .NET returns for <c>SpecialFolder.LocalApplicationData</c> on Linux, so
        /// earlier builds kept the shell settings in its <c>GordianXI</c> folder.
        /// </summary>
        public string? XdgDataFolder => IsAbsolute(XdgDataHome) ? XdgDataHome
            : string.IsNullOrWhiteSpace(Home) ? null : Path.Combine(Home, ".local", "share");

        /// <summary>
        /// The XDG config folder: <c>$XDG_CONFIG_HOME</c> when absolute, else <c>~/.config</c>. .NET returns it for
        /// <c>SpecialFolder.ApplicationData</c> on Linux and macOS, so an earlier build installed in a protected folder
        /// kept all its data in its <c>GordianXI</c> folder.
        /// </summary>
        public string? XdgConfigFolder => IsAbsolute(XdgConfigHome) ? XdgConfigHome
            : string.IsNullOrWhiteSpace(Home) ? null : Path.Combine(Home, ".config");

        /// <summary>macOS: <c>~/Library/Application Support</c>.</summary>
        public string? MacApplicationSupport => string.IsNullOrWhiteSpace(Home) ? null : Path.Combine(Home, "Library", "Application Support");

        private static bool IsAbsolute(string? path) =>
            !string.IsNullOrWhiteSpace(path) && (path[0] == '/' || Path.IsPathFullyQualified(path));
    }
}
