// src/Gordian.Engine/Ui/Lobby/LobbySettings.cs
using System;

namespace Gordian.Engine.Ui.Lobby
{
    /// <summary>
    /// The lobby Config window's Title Music choices (#554), in the window's order left to right (<c>lobycwin</c> buttons
    /// 5, 7-12, 6). Their help lines are ROM/97/36 entries 251-257 and 270.
    /// </summary>
    public enum LobbyTitleMusic
    {
        /// <summary>"The title song for the most recent version of the game installed" (251; the orb icon).</summary>
        Latest,
        /// <summary>"Vana'diel March" from the base game and Rise of the Zilart (252; icon 1).</summary>
        VanadielMarch,
        /// <summary>"Unity" from Chains of Promathia (253; icon 2).</summary>
        Unity,
        /// <summary>"Vana'diel March #4" from Treasures of Aht Urhgan (254; icon 3).</summary>
        VanadielMarch4,
        /// <summary>"Wings of the Goddess" (255; icon 4).</summary>
        WingsOfTheGoddess,
        /// <summary>"A New Direction" from Seekers of Adoulin (256; icon 5).</summary>
        ANewDirection,
        /// <summary>"We Are Vana'diel" (270; icon 6, the PC window's later addition).</summary>
        WeAreVanadiel,
        /// <summary>"At random from the various title songs for each version of the game installed" (257; the globe icon).</summary>
        Random,
    }

    /// <summary>Where Log Out takes the player (the lobby Config window's Logout Destination, #554).</summary>
    public enum LobbyLogoutDestination
    {
        /// <summary>The title menu (ROM/97/36 entry 246; the default, and GordianXI's behaviour before the window existed).</summary>
        TitleScreen,
        /// <summary>The character list (entry 247).</summary>
        SelectCharacter,
    }

    /// <summary>
    /// The lobby Config window's settings (#554): one set for the whole client, as retail keeps them per install and as
    /// GordianXI keeps the gamepad assignments. The App saves them in <c>app_settings.json</c> (section <c>lobby</c>,
    /// <c>LobbySettingsStore</c>; round-3 test, 2026-12-08). Rounds 1-2 kept them on the account profile; a profile that
    /// still has them loads, and the old field is ignored.
    /// </summary>
    public sealed class LobbySettings
    {
        /// <summary>
        /// The volume slider's maximum: 100 steps, one per key press (retail's fill moves 1.92 px of its 192 px bar a
        /// press: PR #930, retail client under Ashita on LSB, 2026-12-08).
        /// </summary>
        public const int VolumeMax = 100;


        /// <summary>The title song (default: the most recent version's).</summary>
        public LobbyTitleMusic TitleMusic { get; set; } = LobbyTitleMusic.Latest;

        /// <summary>
        /// "Title Music and Sound Effects Volume", 0-100: one slider for both in retail's window. Applied to the music and
        /// the sound effect buses while the lobby is up. The default (full) is provisional.
        /// </summary>
        public int Volume
        {
            get => _volume;
            set => _volume = Math.Clamp(value, 0, VolumeMax);
        }

        private int _volume = VolumeMax;

        /// <summary>Where Log Out goes.</summary>
        public LobbyLogoutDestination LogoutDestination { get; set; } = LobbyLogoutDestination.TitleScreen;

        /// <summary>Puts a hand-edited value back in range (an unknown enum number becomes the default).</summary>
        public LobbySettings Normalized()
        {
            var copy = Clone();
            if (!Enum.IsDefined(copy.TitleMusic)) copy.TitleMusic = LobbyTitleMusic.Latest;
            if (!Enum.IsDefined(copy.LogoutDestination)) copy.LogoutDestination = LobbyLogoutDestination.TitleScreen;
            return copy;
        }

        /// <summary>The settings as one log line.</summary>
        public override string ToString() => $"title music {TitleMusic}, volume {Volume}, logout to {LogoutDestination}";

        /// <summary>A copy.</summary>
        public LobbySettings Clone() => new()
        {
            TitleMusic = TitleMusic,
            Volume = Volume,
            LogoutDestination = LogoutDestination,
        };
    }
}
