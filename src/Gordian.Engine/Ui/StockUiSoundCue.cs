// src/Gordian.Engine/Ui/StockUiSoundCue.cs
namespace Gordian.Engine.Ui
{
    /// <summary>
    /// The system sounds of the stock UI, valued by their sound effect id (<c>sound/win/se/se000/se0000NN.spw</c>).
    /// The UI raises them as neutral cues; the audio engine plays them on the System bus.
    /// </summary>
    /// <remarks>
    /// Ids and names referenced from the Windower pol-utils sound list (Apache-2.0, as bundled in xi-tools
    /// <c>src/xi/audio/data/SFXInfo.xml</c>, https://github.com/vekien/xi-tools), "Main Sounds" folder <c>se000</c>.
    /// Which UI action plays which sound started as our reading of the names. The target, menu-cancel and event
    /// page sounds were since matched to retail by recording (#705, #706: retail under Ashita on local LSB,
    /// 2026-12-06, sounds found by cross-correlation), and three of them differ from their names; the rest are
    /// still our reading.
    /// </remarks>
    public enum StockUiSoundCue
    {
        /// <summary>The menu cursor moved ("Menu Movement").</summary>
        CursorMove = 1,

        /// <summary>A menu entry was chosen ("Menu Selection").</summary>
        Select = 2,

        /// <summary>
        /// Cancel closed a menu, or ended a key assignment or the Mog House layout. Checked on retail for the main menu and
        /// the target command menu (#705, 2026-12-06: se3 at r 0.93-0.99 for both); the other cancels follow them. The
        /// pol-utils list names it "Dialog Confirmation"; retail plays it for the cancel.
        /// </summary>
        MenuCancel = 3,

        /// <summary>The action is not available ("Unavailable Action").</summary>
        Unavailable = 4,

        /// <summary>Level up.</summary>
        LevelUp = 7,

        /// <summary>Quest completed.</summary>
        QuestComplete = 8,

        /// <summary>
        /// Confirm on a targeted NPC to talk to it ("Target Selection"; retail, #705 and #706, 2026-12-06), and Confirm in the
        /// sub-target cursor (retail, #1073, 2026-12-11). Taking a first target plays <see cref="TargetSwitch"/>, not this.
        /// </summary>
        TargetSelect = 9,

        /// <summary>
        /// A new target, the first one included ("Target Switch"; retail, #705, 2026-12-06: se10 for the first Tab and
        /// each Tab after it); the sub-target cursor moving, or opened by a typed command (retail, #1073, 2026-12-11).
        /// </summary>
        TargetSwitch = 10,

        /// <summary>Confirm on a target opened its command menu ("Target Menu Open"; retail, #705, 2026-12-06).</summary>
        TargetMenuOpen = 11,

        /// <summary>
        /// "Main Menu Page Switch", which retail does not play for the main menu (it plays <see cref="MainMenuOpen"/>, #1074);
        /// GordianXI keeps it for paging an item description (not checked on retail).
        /// </summary>
        PageSwitch = 13,

        /// <summary>The main menu opened or turned its page ("Main Menu Open"; retail, #1074, 2026-12-11).</summary>
        MainMenuOpen = 14,

        /// <summary>
        /// Confirm dismissed an event message page waiting for it (retail, #706, 2026-12-06: se15 at r 0.74 for each
        /// page dismissed, the last one included). The pol-utils list names it "Close Menu", but retail plays
        /// <see cref="MenuCancel"/> when a menu is cancelled.
        /// </summary>
        MessageDismiss = 15,

        /// <summary>
        /// "Message Arrival": PlayOnline's message sound (a friend's message through POL), not the tell sound (the
        /// maintainer's in-game check, 2026-10-07). Nothing raises it yet.
        /// </summary>
        MessageArrival = 39,

        /// <summary>
        /// An incoming tell: <c>se000040</c>, the entry of the client's system sound table (<c>ROM/0/0.DAT</c>
        /// <c>/syst/soun/0040</c>, after Message Arrival's <c>0039</c>). Confirmed as the retail tell sound by the
        /// maintainer's retail check, 2026-10-08, comparing it with <c>/playsound 40</c>.
        /// </summary>
        TellArrival = 40,
    }
}
