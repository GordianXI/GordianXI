// src/Gordian.App/Services/InstallTimeStore.cs
using System;
using System.IO;
using Gordian.Core.Config;
using Gordian.Core.Diagnostics;

namespace Gordian.App.Services
{
    /// <summary>
    /// The install time a session reports in C2S 0x0E0 (#1582): the game folder's own (<see cref="ClientInstallTime"/>), or,
    /// for a folder without one, a time generated once and kept in <c>app_settings.json</c> (section <c>installTime</c>).
    /// The legacy client writes the generated time into the game folder instead, which GordianXI must not do; the one
    /// generated time serves every folder that has none.
    /// </summary>
    public static class InstallTimeStore
    {
        private static readonly object Sync = new();
        private static uint? _unsaved;

        /// <summary>The install time for <paramref name="gameDirectory"/>. Never throws for a file it cannot read or write.</summary>
        public static uint Get(string? gameDirectory) => Get(gameDirectory, AppSettings.DefaultPath, DateTimeOffset.UtcNow);

        internal static uint Get(string? gameDirectory, string settingsPath, DateTimeOffset now)
        {
            try
            {
                if (ClientInstallTime.Read(gameDirectory) is { } installed) return installed;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                GordianLog.Warn(LogCategories.Session, $"Could not read the install time in '{gameDirectory}': {ex.Message}. Using GordianXI's own.");
            }

            // Characters launch side by side: the first one generates, the others read its value.
            lock (Sync)
            {
                if (AppSettings.Load(settingsPath).Settings.InstallTime is { } saved) return saved;
                uint generated = _unsaved ?? (uint)now.ToUnixTimeSeconds();
                try
                {
                    AppSettings.SaveInstallTime(settingsPath, generated);
                    _unsaved = null;
                    GordianLog.Info(LogCategories.Session, $"No install time in '{gameDirectory}': generated one in '{settingsPath}'.");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _unsaved = generated; // the same time for the rest of this run
                    GordianLog.Warn(LogCategories.Session, $"Could not save the install time to '{settingsPath}': {ex.Message}");
                }
                return generated;
            }
        }
    }
}
