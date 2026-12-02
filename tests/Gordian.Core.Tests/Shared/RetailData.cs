using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;
using Xunit;

namespace Gordian.Tests.Shared
{
    /// <summary>
    /// Finds the retail FINAL FANTASY XI install that the real-data tests read, so each contributor's tests run against
    /// their own install wherever it is. Tests only ever read from it; nothing here writes to the game folder.
    /// </summary>
    /// <remarks>
    /// Resolution order, first folder holding a <c>ROM</c> directory wins:
    /// <list type="number">
    /// <item>The <c>GORDIAN_FFXI_DIR</c> environment variable. When set it is authoritative: a folder without <c>ROM</c>
    /// (for example <c>GORDIAN_FFXI_DIR=none</c>) disables the real-data tests instead of falling through.</item>
    /// <item>On Windows, the registry the app reads (<c>GameDirectoryDetector</c>): the 32-bit view of
    /// <c>HKLM\SOFTWARE\PlayOnlineUS</c>, <c>PlayOnlineEU</c> or <c>PlayOnline</c> <c>\InstallFolder</c>, value <c>0001</c>.
    /// Registry key mapping referenced from xiloader (https://github.com/LandSandBoat/xiloader).</item>
    /// <item>Common install folders: Program Files (x86) on <c>C:</c>, and the default Wine prefix on Linux and macOS.</item>
    /// </list>
    /// Tests call <see cref="SkipIfMissing"/> so a machine without the data reports them as Skipped rather than passed.
    /// </remarks>
    public static class RetailData
    {
        /// <summary>The environment variable that points the tests at an install, or at nothing to turn them off.</summary>
        public const string EnvironmentVariable = "GORDIAN_FFXI_DIR";

        private static readonly Lazy<string?> s_gameDirectory = new(Resolve);

        /// <summary>The retail install folder (the one holding <c>ROM</c>, <c>ROM2</c>, ...), or null when none was found.</summary>
        public static string? GameDirectory => s_gameDirectory.Value;

        /// <summary>Whether a retail install was found.</summary>
        public static bool Available => GameDirectory is not null;

        /// <summary>
        /// Skips the running test when no retail install was found, and otherwise returns the install folder.
        /// With <paramref name="windowsOnly"/> it also skips off Windows (the D3D11 render tests).
        /// </summary>
        public static string SkipIfMissing(bool windowsOnly = false)
        {
            if (windowsOnly)
            {
                Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows (Direct3D 11).");
            }
            string? dir = GameDirectory;
            Assert.SkipWhen(dir is null, $"Retail FFXI data not found; set {EnvironmentVariable} to the FINAL FANTASY XI folder to run this test.");
            return dir!;
        }

        private static string? Resolve()
        {
            string? fromEnvironment = Environment.GetEnvironmentVariable(EnvironmentVariable);
            if (!string.IsNullOrWhiteSpace(fromEnvironment))
            {
                string trimmed = fromEnvironment.Trim();
                return LooksLikeInstall(trimmed) ? trimmed : null;
            }

            foreach (string candidate in Candidates())
            {
                if (LooksLikeInstall(candidate)) return candidate;
            }
            return null;
        }

        private static IEnumerable<string> Candidates()
        {
            if (OperatingSystem.IsWindows())
            {
                foreach (string dir in RegistryInstallFolders()) yield return dir;

                string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                if (!string.IsNullOrEmpty(programFilesX86))
                {
                    yield return Path.Combine(programFilesX86, "PlayOnline", "SquareEnix", "FINAL FANTASY XI");
                }
                yield return Path.Combine("C:" + Path.DirectorySeparatorChar, "Program Files (x86)", "PlayOnline", "SquareEnix", "FINAL FANTASY XI");
            }
            else
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrEmpty(home))
                {
                    yield return Path.Combine(home, ".wine", "drive_c", "Program Files (x86)", "PlayOnline", "SquareEnix", "FINAL FANTASY XI");
                    yield return Path.Combine(home, ".wine", "drive_c", "Program Files", "PlayOnline", "SquareEnix", "FINAL FANTASY XI");
                }
            }
        }

        private static List<string> RegistryInstallFolders()
        {
            var found = new List<string>();
            if (!OperatingSystem.IsWindows()) return found;
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
                foreach (string subKey in new[] { @"SOFTWARE\PlayOnlineUS\InstallFolder", @"SOFTWARE\PlayOnlineEU\InstallFolder", @"SOFTWARE\PlayOnline\InstallFolder" })
                {
                    using var key = hklm.OpenSubKey(subKey);
                    if (key?.GetValue("0001") is string raw && !string.IsNullOrWhiteSpace(raw)) found.Add(raw.Trim());
                }
            }
            catch (Exception)
            {
                // No registry access: fall through to the common folders.
            }
            return found;
        }

        private static bool LooksLikeInstall(string dir) => Directory.Exists(Path.Combine(dir, "ROM"));
    }
}
