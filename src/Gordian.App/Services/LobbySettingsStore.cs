// src/Gordian.App/Services/LobbySettingsStore.cs
using System;
using System.IO;
using Gordian.App.Audio;
using Gordian.Core.Diagnostics;
using Gordian.Engine.Ui.Lobby;

namespace Gordian.App.Services
{
    /// <summary>
    /// The lobby Config window's settings for the whole client (#554): read from <c>app_settings.json</c> at startup
    /// (<see cref="AppSettings"/>, section <c>lobby</c>), given to every lobby that opens, applied to the title music and
    /// its volume, and written back each time the window changes one. Client-wide, not per account, as retail keeps them
    /// per install and as the gamepad assignments are (round-3 test, 2026-12-08; the design follows PR #930).
    /// </summary>
    public static class LobbySettingsStore
    {
        private static readonly object Sync = new();
        private static LobbySettings _current = new();

        /// <summary>A copy of the settings in force.</summary>
        public static LobbySettings Current
        {
            get { lock (Sync) return _current.Clone(); }
        }

        /// <summary>The file they are saved to (tests point it at a scratch folder).</summary>
        public static string SettingsPath { get; set; } = AppSettings.DefaultPath;

        /// <summary>Takes the settings read at startup and applies them; writes nothing.</summary>
        public static void Initialize(LobbySettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            lock (Sync) _current = settings.Normalized();
            Apply(settings);
        }

        /// <summary>A change from the Config window: applied at once, then saved. A failed save is logged, never thrown.</summary>
        public static void Update(LobbySettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            var copy = settings.Normalized();
            lock (Sync) _current = copy;
            Apply(copy);
            try
            {
                AppSettings.SaveLobby(SettingsPath, copy);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                GordianLog.Warn(LogCategories.Lobby, $"Could not save the lobby settings to '{SettingsPath}': {ex.Message}");
            }
        }

        private static void Apply(LobbySettings settings)
        {
            GameAudioService.TitleMusicChoice = settings.TitleMusic;
            GameAudioService.LobbyVolume = settings.Volume;
        }
    }
}
