// tests/Gordian.App.Tests/Graphics/StockUiAugmentsRealDataTests.cs
using System;
using System.Linq;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;
using Gordian.Core.Resources.Ui;
using Gordian.App.Graphics;
using Gordian.Engine.Ui;
using Gordian.Tests.Shared;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// The augment text built from the retail string and bundle tables (ROM/220/58, ROM/118/114) against what the retail
    /// client printed for the same extra data on local LandSandBoat (#800; Ashita, 2026-12-04/05, side by side with
    /// GordianXI), laid out with the retail log font's measure as the HUD sets it. Skipped without the game install.
    /// Element icons are written as their tokens.
    /// </summary>
    public class StockUiAugmentsRealDataTests
    {
        [Theory]
        [InlineData(16465, "020301180000000000000000000000000000000000000000", new[] { "HP+4" }, "")]
        [InlineData(16465, "0203172019288E1040190000000000000000000000000000", new[] { "Accuracy+5 Attack+6", "\"Store TP\"+3", "\"Blood Pact\" ability delay -4" }, "")]
        [InlineData(16465, "020301080110110844080000000000000000000000000000", new[] { "HP+7 MP+2 Accuracy+2 Attack+2" }, "")]
        [InlineData(16465, "020391088E08270829080000000000000000000000000000", new[] { "\"Store TP\"+2", "\"Counter\"+2", "Enmity+2", "Critical hit rate +2%" }, "")]
        [InlineData(16465, "0203680860086E0862080000000000000000000000000000", new[] { "Pet:", "Evasion+2", "Enmity+2", "Accuracy+2 Rng. Acc.+2", "\"Regen\"+2" }, "")]
        [InlineData(16465, "0203000B010B100B1C0B0000000000000000000000000000", new[] { "{FIR}+6 {ICE}+4 {WND}+2 {ERT}+2 {LTG}+2", "{LIT}+2 {DKN}+2" }, "")]
        [InlineData(16465, "02030E0A260A070A01090000000000000000000000000000", new[] { "STR+2 DEX+1 VIT-1", "Hand-to-Hand skill +2" }, "")]
        [InlineData(16465, "02202900F40105030C070000000000000000000000000000", new[] { "[1]MP+260", "[2]Accuracy+8" }, "<Type:B/Rank:10/RP:60>")]
        [InlineData(16465, "038300007A0548053F000000000000000000000000000000", new[] { "Main hand:", "[1]Sword enhancement spell damage", "+360%", "[2]Elemental weapon skill damage", "+65%", "[3]DMG:+5" }, "<Type:C/Rank:18[25]/NextRP:23850>")]
        [InlineData(16465, "0383000000003C00DD000000000000000000000000000000", new[] { "[1]DMG:+24", "[2]\"Final Heaven\": DMG:+20%", "[3]\"Counter\" damage +30%" }, "<Type:A/Rank:15[15]/NextRP:0>")]
        [InlineData(23761, "03830000910128042C010000000000000000000000000000", new[] { "[1]HP+100", "[2]Shield skill +5", "[3]----------------" }, "<Type:B/Rank:10[15]/NextRP:11200>")]
        [InlineData(19320, "021000000500F40100000000000000000000000000000000", new string[0], "<5 No. 00500>")]
        [InlineData(26423, "020B00000102C40901000000000000000000000000000000", new[] { "Synthesis success rate -5", "For craftsmanship upgrade:", "Craft between 6:00 and 17:59" }, "<Craftsmanship: 83.33%>")]
        [InlineData(2783, "780406000000000000000000000000000000000000000000", new[] { "Vs. dragons: Rng. Acc.+5" }, "<{FIR}▼4>")]
        // The resistances break after the fifth icon at v 1 and 31 (2026-12-05), which sets StockUiAugments.IconWrapExtraPx.
        [InlineData(16465, "0203190B1A0B1B0B1C0B0000000000000000000000000000", new[] { "{FIR}+2 {ICE}+4 {WND}+2 {ERT}+4 {LTG}+2", "{WTR}+4 {LIT}+2 {DKN}+4" }, "")]
        [InlineData(16465, "020319FB1AFB1BFB1CFB0000000000000000000000000000", new[] { "{FIR}+32 {ICE}+64 {WND}+32 {ERT}+64 {LTG}+32", "{WTR}+64 {LIT}+32 {DKN}+64" }, "")]
        [InlineData(16465, "02031D0B1E0B1F0B200B0000000000000000000000000000", new[] { "{FIR}-2 {ICE}-2 {WND}-2 {ERT}-2 {LTG}-2", "{WTR}-2 {LIT}-2 {DKN}-2" }, "")]
        [InlineData(16465, "02031DFB1EFB1FFB20FB0000000000000000000000000000", new[] { "{FIR}-32 {ICE}-32 {WND}-32 {ERT}-32 {LTG}-32", "{WTR}-32 {LIT}-32 {DKN}-32" }, "")]
        public void MatchesTheRetailClient(int itemId, string hex, string[] lines, string footer)
        {
            var rm = new ResourceManager(RetailData.SkipIfMissing());
            rm.InitializeFileTable();
            var library = UiResourceLibrary.Load(rm, 1)!;
            var measure = StockUiTextBoxes.Measure(UiFont.FromLibrary(library)!, StockUiLogFont.FromLibrary(library));
            Assert.True(rm.TryGetItem((uint)itemId, out var record));
            var text = StockUiAugments.Describe(record!, Convert.FromHexString(hex), measure,
                row => rm.TryGetString(DMsgCategory.AugmentStrings, row, out var s) ? s : null, rm.AugmentBundles);
            Assert.Equal(lines, text.Lines.Select(l => Tokens(l.Text)).ToArray());
            Assert.Equal(footer, Tokens(text.Footer));
        }

        private static readonly string[] ElementTokens = { "{FIR}", "{ICE}", "{WND}", "{ERT}", "{LTG}", "{WTR}", "{LIT}", "{DKN}" };

        private static string Tokens(string text) =>
            string.Concat(text.Select(c => ElementGlyphs.ElementOf(c) is int e and >= 0 ? ElementTokens[e] : c.ToString()));
    }
}
