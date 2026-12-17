// src/Gordian.Engine/Ui/StockUiJobChange.cs
using System;
using System.Collections.Generic;
using System.Globalization;
using Gordian.Core.Resources.Ui;

namespace Gordian.Engine.Ui
{
    /// <summary>The character's jobs as the Change Jobs windows need them (S2C 0x01B).</summary>
    /// <param name="Main">The main job's id.</param>
    /// <param name="Support">The support job's id, 0 for none.</param>
    /// <param name="Unlocked">A bit per job id that can be changed to; bit 0 is the support job itself.</param>
    /// <param name="Levels">Every job's level by job id.</param>
    public readonly record struct StockUiJobs(int Main, int Support, uint Unlocked, IReadOnlyList<byte> Levels)
    {
        public bool IsUnlocked(int job) => job is > 0 and < 32 && (Unlocked & (1u << job)) != 0;

        /// <summary>Whether the character may have a support job at all (LandSandBoat unlocks it as job 0).</summary>
        public bool HasSupportJob => (Unlocked & 1) != 0 || Support != 0;

        public int LevelOf(int job) => Levels != null && job > 0 && job < Levels.Count ? Levels[job] : 0;

        /// <summary>
        /// Whether the client asks the server for a job: one that is unlocked and neither the main nor the support job now.
        /// Retail does nothing for either of those two, in both lists, so it never asks for the swap LandSandBoat's 0x100
        /// handler has for a main job equal to the support job (retail on local LSB, 2026-12-15, #1284: Corsair and Ninja picked
        /// as main on COR/NIN, Red Mage as main on PLD/RDM and as support on WHM/RDM; no packet each time).
        /// </summary>
        public bool CanChangeTo(int job) => IsUnlocked(job) && job != Main && job != Support;
    }

    /// <summary>
    /// Change Jobs (#1284), the moogle's menu in the Mog House (<c>myroom</c>) and away from it (<c>mogext</c>), from the English
    /// menu DAT (39542, ROM/119/51) and the retail client on local LSB, 2026-12-15:
    /// <list type="bullet">
    /// <item><c>jobchang</c> (16,256, 112 x 40, bottom left): Main Job (help 273, title 65) and Support Job (274, 66). Opening it
    /// prints the moogle's "Chaaange...job! Kupopopooo!" (ROM/27/76 #50, the client's own line; no packet). Before the character has a support job its
    /// row is greyed (darkened: the DAT has no greyed label for it); the cursor still stands on it, and Confirm only buzzes (se4; maintainer's retail check,
    /// 2026-12-16).</item>
    /// <item><c>jobcselu</c> (268 x 186, title 67 "Change Jobs", help 275 "Select the job you want to change to."): the 22 jobs in
    /// two columns, a button per job id, the level beside each. Its frame is authored at the top left (16,48); retail stands it
    /// where <c>jobchang</c> was, bottom edge on bottom edge. The main job's level is yellow and the support job's light blue in
    /// both lists. Jobs from Paladin on carry a kind-4 label (<c>windowps</c> #333) for a job not unlocked. Both lists share one
    /// remembered cursor.</item>
    /// <item>Picking a job sends C2S 0x100 and goes back to <c>jobchang</c> at once.</item>
    /// </list>
    /// <c>jobcsel</c> is the same window under another name; retail's use of it is not known.
    /// </summary>
    public static class StockUiJobChange
    {
        public const string Menu = "jobchang", ListMenu = "jobcselu";
        public const int MainButton = 1, SupportButton = 2;

        /// <summary>The moogle's line as Change Jobs opens (ROM/27/76).</summary>
        public const int MoogleMessage = 50;
        public const string MoogleFallback = "Chaaange...job! Kupopopooo!";

        /// <summary>Whose line it is: the client puts the name before the table's text.</summary>
        public const string MooglePrefix = "Moogle : ";

        /// <summary>The colour code the line opens with, for when the table is not loaded.</summary>
        public const byte MoogleColourCode = 0x8D;

        /// <summary>The list's bottom edge in layout px: <c>jobchang</c>'s (256 + 40).</summary>
        public const int ListBottom = 296;

        // "L.99" right-aligned beside the label: measured at UI scale 1 (retail, 2026-12-15): the digits end 118 px right of the
        // label's left edge, a digit is 8.5 px and "L." 9.5.
        private const float LevelRight = 118, LevelDigitWidth = 8.5f, LevelPrefixWidth = 9.5f;

        /// <summary>The level's colour for the main and the support job (half-scale): #D4D444 and #6EBBDE on screen where the others peak at #D2D2D6.</summary>
        public static readonly UiColor MainLevelTint = new(0x80, 0x80, 0x29, 0x80), SupportLevelTint = new(0x43, 0x72, 0x85, 0x80);

        /// <summary>The levels beside the labels; none for a job not unlocked (PROVISIONAL: a locked job's row is not captured).</summary>
        public static Dictionary<int, StockUiSideText> LevelTexts(UiMenuDefinition menu, in StockUiJobs jobs)
        {
            var texts = new Dictionary<int, StockUiSideText>();
            foreach (var button in menu.Buttons)
            {
                int job = button.ButtonId;
                if (!jobs.IsUnlocked(job)) continue;
                string digits = jobs.LevelOf(job).ToString(CultureInfo.InvariantCulture);
                UiColor? tint = job == jobs.Main ? MainLevelTint : job == jobs.Support ? SupportLevelTint : null;
                texts[job] = new StockUiSideText("L." + digits, button.X + LevelRight - LevelPrefixWidth - LevelDigitWidth * digits.Length, Tint: tint);
            }
            return texts;
        }

        /// <summary>The rows of <c>jobchang</c> drawn greyed: Support Job until the character may have one.</summary>
        public static HashSet<int>? GreyedRows(in StockUiJobs jobs) => jobs.HasSupportJob ? null : new HashSet<int> { SupportButton };

        /// <summary>The jobs drawn with their locked label.</summary>
        public static HashSet<int>? LockedJobs(UiMenuDefinition menu, in StockUiJobs jobs)
        {
            HashSet<int>? locked = null;
            foreach (var button in menu.Buttons)
            {
                if (!jobs.IsUnlocked(button.ButtonId)) (locked ??= new()).Add(button.ButtonId);
            }
            return locked;
        }
    }
}
