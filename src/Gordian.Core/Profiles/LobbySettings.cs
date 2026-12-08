// src/Gordian.Core/Profiles/LobbySettings.cs
using System;

namespace Gordian.Core.Profiles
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
    /// The lobby Config window's settings (#554), saved on the account profile: the lobby runs before a character is
    /// chosen, so no character's config applies there (maintainer decision 2026-12-07).
    /// </summary>
    public sealed class LobbySettings
    {
        /// <summary>The volume sliders' maximum (0-100, as the in-game config page's sliders).</summary>
        public const int VolumeMax = 100;

        /// <summary>The Background Aspect Ratio slider's maximum.</summary>
        public const int AspectMax = 100;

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

        /// <summary>
        /// "Background Aspect Ratio", 0 (Min) to 100 (Max, labelled "(16:9)" in retail). Saved and shown; what it changes on
        /// screen is not known yet (provisional), so it changes nothing.
        /// </summary>
        public int BackgroundAspect
        {
            get => _backgroundAspect;
            set => _backgroundAspect = Math.Clamp(value, 0, AspectMax);
        }

        private int _backgroundAspect = AspectMax;

        /// <summary>A copy.</summary>
        public LobbySettings Clone() => new()
        {
            TitleMusic = TitleMusic,
            Volume = Volume,
            LogoutDestination = LogoutDestination,
            BackgroundAspect = BackgroundAspect,
        };
    }
}
