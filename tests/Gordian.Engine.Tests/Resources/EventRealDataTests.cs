// tests/Gordian.Engine.Tests/Resources/EventRealDataTests.cs
using System.IO;
using System.Linq;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Events;
using Gordian.Core.Resources.Tables;
using Xunit;

namespace Gordian.Engine.Tests.Resources
{
    /// <summary>
    /// Checks the dialog table and event script decoders against a retail install, when one is present
    /// (Southern San d'Oria, zone 230, whose text ids LandSandBoat's IDs.lua documents).
    /// </summary>
    public class EventRealDataTests
    {
        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;
        private const int SouthernSandoria = 230;
        private readonly ITestOutputHelper _output;

        public EventRealDataTests(ITestOutputHelper output) => _output = output;

        private static ResourceManager? Open()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            return rm;
        }

        [Fact]
        public void SouthernSandoria_DialogTable_MatchesLandSandBoatIds()
        {
            var rm = Open();
            if (rm == null) return;
            var bytes = rm.LoadDatBytesByFileId(ZoneDialogTable.GetFileId(SouthernSandoria));
            Assert.NotNull(bytes);
            var table = ZoneDialogTable.Parse(bytes!);
            Assert.NotNull(table);
            _output.WriteLine($"{table!.Count} messages");
            // 16941 until retail patch 30261102_0 added one message between 16172 and 16635 (#529); the ids below do not move.
            Assert.Equal(16942, table.Count);

            // IDs.lua: HOMEPOINT_SET = 24, ITEM_CANNOT_BE_OBTAINED = 6431, ITEM_OBTAINED = 6439, YOU_ACCEPT_THE_MISSION = 7239.
            Assert.Equal("Home point set!", table.GetPlainText(24));
            Assert.StartsWith("You cannot obtain the", table.GetPlainText(6431));
            Assert.Equal("You accept the mission.", table.GetPlainText(7239));

            var obtained = table.GetMessage(6439)!;
            Assert.True(obtained.HasPrompt);
            var item = obtained.Segments.Single(s => s.Kind == EventMessageSegmentKind.Name);
            Assert.Equal((byte)'#', item.Code);
            Assert.Equal(0, item.Argument);

            // Message 2 is a query: a question line, then two choices.
            var query = table.GetMessage(2)!;
            Assert.True(query.HasChoices);
            Assert.Equal("Care to learn about Mog Houses? / Sure! No, thanks.", query.ToPlainText());

            // Every message decodes without running past its bytes (no exceptions, plain text never empty for real lines).
            int empty = 0;
            for (int i = 0; i < table.Count; i++)
            {
                if (table.GetPlainText(i).Length == 0) empty++;
            }
            _output.WriteLine($"{empty} empty messages");
            Assert.True(empty < table.Count / 10);
        }

        /// <summary>Zones 256-299 (Western Adoulin is 256) resolve to their own event, dialog and entity DATs (#71).</summary>
        [Fact]
        public void WesternAdoulin_ZoneFiles_Parse()
        {
            var rm = Open();
            if (rm == null) return;
            const int westernAdoulin = 256;
            var script = ZoneEventScript.Parse(rm.LoadDatBytesByFileId(ZoneEventScript.GetFileId(westernAdoulin))!);
            Assert.NotNull(script);
            Assert.True(script!.Blocks.Count > 100);
            Assert.True(script.TryGetBlock(EventBlock.PlayerActor, out _));

            var dialog = ZoneDialogTable.Parse(rm.LoadDatBytesByFileId(ZoneDialogTable.GetFileId(westernAdoulin))!);
            Assert.NotNull(dialog);
            Assert.True(dialog!.Count > 1000);
            Assert.NotNull(ZoneDialogTable.Parse(rm.LoadDatBytesByFileId(ZoneDialogTable.GetFileId(westernAdoulin, japanese: true))!));

            var entities = ZoneEntityList.Parse(rm.LoadDatBytesByFileId(ZoneEntityList.GetFileId(westernAdoulin))!);
            Assert.NotNull(entities);
            Assert.True(entities!.Count > 100);
            _output.WriteLine($"{script.Blocks.Count} blocks, {dialog.Count} messages, {entities.Count} entities");
        }

        /// <summary>
        /// Retail lines that use the codes fixed for #202 / #74 (corpus scan of 2026-10-03), formatted with the game's own
        /// item and key item names: Phanauet Channel (zone 1) carries the shared system lines, Al Zahbi (48) the Mog Locker.
        /// </summary>
        [Fact]
        public void RetailLines_FormatPluralsItemFormsDatesAndCase()
        {
            var rm = Open();
            if (rm == null) return;
            var channel = ZoneDialogTable.Parse(rm.LoadDatBytesByFileId(ZoneDialogTable.GetFileId(1))!)!;
            var alZahbi = ZoneDialogTable.Parse(rm.LoadDatBytesByFileId(ZoneDialogTable.GetFileId(48))!)!;
            string Line(ZoneDialogTable table, int id, params int[] numbers)
            {
                var context = new Gordian.Engine.Events.SimpleMessageContext(numbers, "Cybin", "", (kind, value) => Gordian.Engine.Events.EventMessageNames.Resolve(rm, kind, value),
                    timeZone: Gordian.Engine.Tests.Events.EventMessageFormatterTests.Pacific);
                var lines = Gordian.Engine.Events.EventMessageFormatter.FormatLines(table.GetMessage(id)!, context);
                _output.WriteLine($"{id}: {string.Join(" | ", lines)}");
                return string.Join(" | ", lines);
            }

            // 01 05 03 (a number) and 01 09 29 (item by count): plural and singular log names.
            Assert.Equal("You obtain 12 fire crystals!", Line(channel, 6401, 4096, 12));
            Assert.Equal("You obtain 1 fire crystal!", Line(channel, 6401, 4096, 1));
            // 01 01 01 (the article) before 01 05 24 (item log name).
            Assert.Equal("You have been rewarded a fire crystal as compensation.", Line(channel, 7059, 4096));
            // 7F 80 01 before a plural item name at the start of a sentence.
            Assert.Equal("Unable to proceed. | Fire crystals are not suitable for use as synergy ingredients.", Line(channel, 38, 4096));
            // 7F 80 01 before a key item name.
            Assert.Equal("Obtained key item: Blue acidity tester.", Line(channel, 6398, 3));
            // 7F 92 n [singular/plural].
            Assert.Equal("Objective: 1 arcana-type creature. | Equipment: Target item must be equipped.", Line(channel, 2327, 1));
            Assert.Equal("Objective: 3 arcana-type creatures. | Equipment: Target item must be equipped.", Line(channel, 2327, 3));

            // Date fields: seconds since 2002-01-01 00:00 JST.
            // Date fields, in local time (here a fixed UTC-7 zone). Retail on 2026-10-03 (US Pacific) shows the lease end
            // 781790400 (2026-10-10 12:00 JST) as "10/9/2026 at 20:00:00" in the Mog Garden line LandSandBoat's Green Thumb
            // Moogle sends (zone 280, MOGLOCKER_MESSAGE_OFFSET + 1 = 7538, codes A1/A2/A0 at A3:A9:AA).
            var garden = ZoneDialogTable.Parse(rm.LoadDatBytesByFileId(ZoneDialogTable.GetFileId(280))!)!;
            Assert.Equal("Your Mog Locker may be used until: | 10/9/2026 at 20:00:00 (Earth Time).", Line(garden, 7538, 781790400));
            // The city lease lines (Southern San d'Oria 6702, MOG_LOCKER_OFFSET) write their codes A0/A1/A2: year first
            // (not checked against retail).
            var sandoria = ZoneDialogTable.Parse(rm.LoadDatBytesByFileId(ZoneDialogTable.GetFileId(SouthernSandoria))!)!;
            Assert.Equal("Your Mog Locker lease is valid until 2026/10/9 20:00:00, kupo.", Line(sandoria, 6702, 781790400));
            Assert.Equal("Your Mog Locker lease is valid until 2026/10/9 20:00:00, kupo.", Line(alZahbi, 7409, 781790400));
            // The Assist Channel line (A1/A2/A0 at A3:A9 (JST)): shown here in local time; whether retail keeps JST for it is
            // not known.
            Assert.Equal("You will be able to use the Assist Channel until 10/9/2026 at 20:00 (JST).", Line(channel, 6380, 781790400));

            // 01 05 40 (a Records of Eminence objective in the zone tables): Jourdenaux in Rabao, event 155, names objective 1;
            // the retail client prints the same line on local LSB (2026-12-05, #817).
            var rabao = ZoneDialogTable.Parse(rm.LoadDatBytesByFileId(ZoneDialogTable.GetFileId(247))!)!;
            Assert.Equal("Y-you have yet to complete the Records of Eminence objective First Step Forward? A dark day for mankind, indeed.",
                Line(rabao, 11914, 1));
        }

        /// <summary>
        /// An item tag of kind 0x23 prints the item's log name, as retail does (#1033, retail client on local LSB 2026-12-10):
        /// ITEM_OBTAINED (Southern San d'Oria 6439, "Obtained: 7F 80 01 {01 05 23 p0}.") reads "Obtained: Scroll of Instant
        /// Warp." and "Obtained: Fighter's mask.", and the Sparks exchange's item rows (message 15548) read "Scroll of Instant
        /// Warp. (10)", each choice knowing its item.
        /// </summary>
        [Fact]
        public void ItemNameTag_PrintsTheLogName_AndQueryRowsKnowTheirItems()
        {
            var rm = Open();
            if (rm == null) return;
            var table = ZoneDialogTable.Parse(rm.LoadDatBytesByFileId(ZoneDialogTable.GetFileId(SouthernSandoria))!)!;
            Gordian.Engine.Events.SimpleMessageContext Context(int[] numbers) =>
                new(numbers, "Ledger", "", (kind, value) => Gordian.Engine.Events.EventMessageNames.Resolve(rm, kind, value));
            Assert.Equal("Obtained: Scroll of Instant Warp.", Assert.Single(Gordian.Engine.Events.EventMessageFormatter.FormatLines(table.GetMessage(6439)!, Context(new[] { 4181 }))));
            Assert.Equal("Obtained: Fighter's mask.", Assert.Single(Gordian.Engine.Events.EventMessageFormatter.FormatLines(table.GetMessage(6439)!, Context(new[] { 12511 }))));

            // The rows name parameters 1, 2, ... and their costs parameters 16, 17, ...; the question the sparks held (0) and the
            // most that may be spent (34).
            var numbers = new int[40];
            numbers[0] = 100000;
            numbers[34] = 100000;
            numbers[1] = 4181;
            numbers[2] = 4182;
            numbers[16] = 10;
            numbers[17] = 10;
            var (comments, choices) = Gordian.Engine.Events.EventMessageFormatter.FormatQueryOptions(table.GetMessage(15548)!, Context(numbers));
            Assert.Equal("Exchange up to 100000 Spa. (Sparks: 100000)", Assert.Single(comments).Text);
            Assert.Equal("Scroll of Instant Warp. (10)", choices[0].Text.Text);
            Assert.Equal((ushort)4181, choices[0].ItemId);
            Assert.Equal("Scroll of Instant Reraise. (10)", choices[1].Text.Text);
            Assert.Equal((ushort)4182, choices[1].ItemId);
            // The name is an item run (green); the rest of the row is not.
            var run = Assert.Single(choices[0].Text.Runs, r => r.Category == Gordian.Engine.Ui.ChatLogRunCategory.Item);
            Assert.Equal("Scroll of Instant Warp", choices[0].Text.Text.Substring(run.Start, run.Length));
            Assert.Equal("None.", choices[^1].Text.Text);
            Assert.Equal((ushort)0, choices[^1].ItemId);
        }

        /// <summary>
        /// YOU_LEARNED_TRUST (Southern San d'Oria 6502, "You learned Trust: {11 01}!"), with the numbers LandSandBoat's
        /// Gondebaud sends after a Valaineral cipher (0, 910), reads as retail prints it on local LSB (2026-12-03, #757).
        /// </summary>
        [Fact]
        public void YouLearnedTrust_NamesTheTrustFromTheSpellTable()
        {
            var rm = Open();
            if (rm == null) return;
            var catalog = Gordian.Engine.Actions.ActionCatalog.Load(rm);
            Assert.NotNull(catalog);
            var table = ZoneDialogTable.Parse(rm.LoadDatBytesByFileId(ZoneDialogTable.GetFileId(SouthernSandoria))!)!;
            var context = new Gordian.Engine.Events.SimpleMessageContext(new[] { 0, 910 })
            {
                ActionNames = (code, id) => Gordian.Engine.Events.EventDialogController.DialogActionName(code, id, catalog),
            };
            var lines = Gordian.Engine.Events.EventMessageFormatter.FormatLines(table.GetMessage(6502)!, context);
            Assert.Equal("You learned Trust: Valaineral!", Assert.Single(lines));
        }

        [Fact]
        public void ZoneNames_ComeFromTheZoneNameTable()
        {
            var rm = Open();
            if (rm == null) return;
            Assert.True(rm.TryGetString(Gordian.Core.Resources.Models.DMsgCategory.ZoneNames, 230, out var name));
            Assert.Equal("Southern San d'Oria", name);
            Assert.True(rm.TryGetString(Gordian.Core.Resources.Models.DMsgCategory.ZoneNamesShort, 231, out var shortName));
            Assert.Equal("N.San d'Oria", shortName);
        }

        [Fact]
        public void CompactZoneNames_AreTheTextTheRetailPartyWindowShows()
        {
            var rm = Open();
            if (rm == null) return;
            var category = Gordian.Core.Resources.Models.DMsgCategory.ZoneNamesCompact;
            Assert.True(rm.TryGetString(category, 230, out var ssandoria));
            Assert.Equal("SSandOria", ssandoria);
            Assert.True(rm.TryGetString(category, 231, out var nsandoria));
            Assert.Equal("NSandOria", nsandoria);
            Assert.True(rm.TryGetString(category, 232, out var psandoria));
            Assert.Equal("PSandOria", psandoria);
            Assert.True(rm.TryGetString(category, 233, out var chateau));
            Assert.Equal("ChatdOrag", chateau);
            for (int id = 230; id < 250; id++)
            {
                Assert.True(rm.TryGetString(category, id, out var text));
                Assert.DoesNotContain(' ', text);
                _output.WriteLine($"{id}: {text}");
            }
        }

        [Fact]
        public void SouthernSandoria_EventScript_HoldsTheScriptedEvents()
        {
            var rm = Open();
            if (rm == null) return;
            var bytes = rm.LoadDatBytesByFileId(ZoneEventScript.GetFileId(SouthernSandoria));
            Assert.NotNull(bytes);
            var script = ZoneEventScript.Parse(bytes!);
            Assert.NotNull(script);
            _output.WriteLine($"{script!.Blocks.Count} blocks, {script.Blocks.Sum(b => b.EventIds.Count)} events");
            Assert.Equal(502, script.Blocks.Count);
            Assert.True(script.TryGetBlock(EventBlock.PlayerActor, out var player));
            Assert.True(player.EventIds.Count > 100);

            // Ailevia's talk event (LandSandBoat Ailevia.lua: startEvent(615)) and the home point menu (HomePoint#1.lua: 8700).
            var ailevia = script.FindEvent(615);
            Assert.NotNull(ailevia);
            Assert.Equal(0x010E607Eu, ailevia!.ActorId);
            Assert.True(ailevia.TryGetEvent(615, out int start, out int end));
            Assert.Equal(0x1E, ailevia.Code[start]); // look at the player and talk
            Assert.True(end > start);

            var homePoint = script.FindEvent(8700);
            Assert.NotNull(homePoint);
            Assert.Equal(0x010E6087u, homePoint!.ActorId);
        }
    }
}
