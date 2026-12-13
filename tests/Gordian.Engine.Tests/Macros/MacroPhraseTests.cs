using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Gordian.Core.Network;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources;
using Gordian.Engine.Actions;
using Gordian.Engine.Input;
using Gordian.Engine.Macros;
using Gordian.Engine.Ui;
using Gordian.Tests.Shared;
using Xunit;

namespace Gordian.Engine.Tests.Macros
{
    /// <summary>
    /// Auto-translate phrases in macros (#388): the line model and its 60-byte limit, the macro file, the retail import, the
    /// runner and the chat path a line takes, and the editor field's Tab completion. Synthetic dictionaries only.
    /// </summary>
    public class MacroPhraseTests
    {
        // Group 13: fixed phrases FD 02 02 0D nn FD (nn = 1, 2, ...).
        private static AutoTranslateCatalog Catalog(params string[] labels) =>
            AutoTranslateCatalog.Parse(AutoTranslateDatBuilder.Build([("Fixture", labels)], firstGroup: 13));

        private static uint Key(int i = 0) => (uint)((i + 1) << 24) | 0x000d0202;

        private static ChatText Line(string before, string label, string after, int key = 0) =>
            new(before + label + after, [new ChatPhraseSpan(before.Length, label.Length, Key(key))]);

        [Fact]
        public void Macro_KeepsAPhraseAndItsIdentity()
        {
            var line = Line("/ma ", "Stone", " <t>");
            var macro = new Macro("Stone", [line]);
            Assert.Equal("/ma Stone <t>", macro.Lines[0]);
            var phrase = Assert.Single(macro.RichLines[0].Phrases);
            Assert.Equal((4, 5, Key()), (phrase.Start, phrase.Length, phrase.Key));
            // Same text without the phrase is a different macro.
            Assert.NotEqual(macro, new Macro("Stone", ["/ma Stone <t>"]));
            Assert.Equal(macro, new Macro("Stone", [Line("/ma ", "Stone", " <t>")]));
            Assert.Equal("/ma {Stone} <t>", macro.RichLines[0].Display);
        }

        [Fact]
        public void ClipLine_CountsAPhraseAsItsSixBytes()
        {
            // 54 characters and a phrase are the retail file's 60 bytes; one more character drops the phrase whole.
            var fits = Line(new string('a', 54), "A long phrase label", string.Empty);
            Assert.Equal(60, MacroLibrary.LineLength(fits));
            Assert.Single(MacroLibrary.ClipLine(fits).Phrases);
            var over = Line(new string('a', 55), "Hi", "tail");
            var clipped = MacroLibrary.ClipLine(over);
            Assert.Empty(clipped.Phrases);
            Assert.Equal(new string('a', 55), clipped.Text);
            // Plain text after a phrase is cut at the limit.
            var tail = MacroLibrary.ClipLine(Line("/p ", "Hi", new string('b', 60)));
            Assert.Equal(60, MacroLibrary.LineLength(tail));
            Assert.Single(tail.Phrases);
        }

        [Fact]
        public void Store_SavesThePhrasesAndLoadsThemBack()
        {
            var library = new MacroLibrary();
            library.Set(new MacroSlot(0, 0, MacroPalette.Ctrl, 0), new Macro("Stone", [Line("/ma ", "Stone", " <t>"), new ChatText("/echo plain")]));
            string json = MacroStore.ToJson(library);
            Assert.Contains("\"Phrases\"", json);
            Assert.Contains("\"Code\": \"02020D01\"", json);
            var loaded = MacroStore.FromJson(json).Get(new MacroSlot(0, 0, MacroPalette.Ctrl, 0));
            Assert.Equal(library.Get(new MacroSlot(0, 0, MacroPalette.Ctrl, 0)), loaded);
            Assert.Equal(Key(), Assert.Single(loaded.RichLines[0].Phrases).Key);
            Assert.Empty(loaded.RichLines[1].Phrases);
        }

        [Fact]
        public void Store_LoadsFilesFromBeforePhrasesAndDropsBadOnes()
        {
            // A file saved before #388: no Phrases at all.
            const string old = """
                { "Book": 1, "Set": 1, "Books": [ { "Number": 1, "Sets": [ { "Number": 1, "Macros": [
                  { "Key": "Ctrl1", "Title": "Provoke", "Lines": [ "/ja \"Provoke\" <t>" ] } ] } ] } ] }
                """;
            var macro = MacroStore.FromJson(old).Get(new MacroSlot(0, 0, MacroPalette.Ctrl, 0));
            Assert.Equal("/ja \"Provoke\" <t>", macro.Lines[0]);
            Assert.Empty(macro.RichLines[0].Phrases);

            // A phrase past the end of its line, or with a code chat cannot carry, stays plain text.
            const string bad = """
                { "Book": 1, "Set": 1, "Books": [ { "Number": 1, "Sets": [ { "Number": 1, "Macros": [
                  { "Key": "Ctrl1", "Lines": [ "/p Hi", "/p Yo" ],
                    "Phrases": [ { "Line": 1, "Start": 3, "Length": 9, "Code": "02020D01" },
                                 { "Line": 2, "Start": 3, "Length": 2, "Code": "07020D01" },
                                 { "Line": 2, "Start": 3, "Length": 2, "Code": "nothex!!" } ] } ] } ] } ] }
                """;
            var kept = MacroStore.FromJson(bad).Get(new MacroSlot(0, 0, MacroPalette.Ctrl, 0));
            Assert.Equal(["/p Hi", "/p Yo"], kept.Lines.Take(2));
            Assert.All(kept.RichLines, line => Assert.Empty(line.Phrases));
        }

        [Fact]
        public void RetailSetFile_KeepsPhrasesWithADictionaryAndWritesTheirCodes()
        {
            byte[] file = RetailMacroFiles.EncodeSet([new Macro("Hi", ["x"])]);
            // "/p " FD 02 02 0D 01 FD " <t>", then an unknown English phrase (0D 09) and a Japanese one (language 1).
            byte[] line =
            [
                (byte)'/', (byte)'p', (byte)' ', 0xFD, 0x02, 0x02, 0x0D, 0x01, 0xFD, (byte)' ', (byte)'<', (byte)'t', (byte)'>', (byte)' ',
                0xFD, 0x02, 0x02, 0x0D, 0x09, 0xFD, 0xFD, 0x02, 0x01, 0x0D, 0x01, 0xFD, 0,
            ];
            line.CopyTo(file, 28);
            var decoded = RetailMacroFiles.DecodeSet(file, Catalog("Hello!"), out int dropped);
            var rich = decoded![0].RichLines[0];
            Assert.Equal("/p Hello! <t> " + RetailMacroFiles.UnknownPhraseLabel, rich.Text);
            Assert.Equal([Key(), Key(8)], rich.Phrases.Select(p => p.Key));
            Assert.Equal(1, dropped); // the Japanese one

            // Without a dictionary the phrases are left out, as before #388.
            Assert.Equal("/p  <t> ", RetailMacroFiles.DecodeSet(file, out int all)![0].Lines[0]);
            Assert.Equal(3, all);

            // Writing the macro back gives the same codes.
            byte[] again = RetailMacroFiles.EncodeSet(decoded);
            Assert.Equal(line.AsSpan(0, 20).ToArray(), again.AsSpan(28, 20).ToArray());
            Assert.True(RetailMacroFiles.HasValidChecksum(again));
        }

        [Fact]
        public void RetailImport_CountsTheKeptPhrases()
        {
            string dir = Path.Combine(Path.GetTempPath(), "gordian-retail-macro-phrases-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var set = new Macro[MacroLibrary.MacrosPerSet];
                Array.Fill(set, Macro.Empty);
                set[0] = new Macro("Stone", [Line("/ma ", "Stone", " <t>")]);
                File.WriteAllBytes(Path.Combine(dir, "mcr.dat"), RetailMacroFiles.EncodeSet(set));
                var library = new MacroLibrary();
                var result = RetailMacroFiles.Import(dir, library, Catalog("Stone"));
                Assert.Equal((1, 0), (result.KeptPhrases, result.DroppedPhrases));
                Assert.Equal(set[0], library.Get(new MacroSlot(0, 0, MacroPalette.Ctrl, 0)));
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        }

        [Fact]
        public void ExtractWait_ReadsOnlyTheTextBetweenPhrases()
        {
            var line = new ChatText("/p Hello <wait 2> wait <wait1>", [new ChatPhraseSpan(3, 5, Key()), new ChatPhraseSpan(18, 4, Key(1))]);
            var rest = MacroRunner.ExtractWait(line, out double seconds);
            Assert.Equal(3, seconds, 3);
            Assert.Equal("/p Hello wait", rest.Text);
            Assert.Equal([(3, 5), (9, 4)], rest.Phrases.Select(p => (p.Start, p.Length)));
        }

        [Fact]
        public async Task Runner_SendsAPhraseLineThroughTheChatAsItsSixByteCode()
        {
            var chat = new StockUiChat();
            chat.Input.Catalog = Catalog("Hello!", "Stone", "Cure II");
            var bodies = new List<ChatText>();
            var plain = new List<string>();
            chat.ExecuteRich = (_, body) => { bodies.Add(body); return Task.FromResult(PlayerActionResult.Ok("")); };
            chat.Execute = (line, _) => { plain.Add(line); return Task.FromResult(PlayerActionResult.Ok("")); };
            var runner = new MacroRunner
            {
                SubmitRichLine = line => chat.SubmitAsync(line, ChatInputMode.Say),
                Delay = (_, token) => { token.ThrowIfCancellationRequested(); return Task.CompletedTask; },
            };
            await runner.Run(new Macro("Test",
            [
                Line("/p ", "Hello!", " <wait 1>"),
                Line("/ma ", "Stone", " <t>", 1),
                Line("/ma ", "Cure II", " <me>", 2),
                new ChatText("/echo plain"),
            ]));

            var party = Assert.Single(bodies);
            Assert.Equal("Hello!", party.Text);
            var bytes = new byte[128];
            int count = party.Encode(bytes);
            Assert.Equal(new byte[] { 0xFD, 0x02, 0x02, 0x0D, 0x01, 0xFD }, bytes.AsSpan(0, count).ToArray());
            // A spell phrase names the spell (quoted when it has a space); the plain line goes the plain way.
            Assert.Equal(["/ma Stone <t>", "/ma \"Cure II\" <me>", "/echo plain"], plain);
        }

        [Fact]
        public async Task ActionPhrase_TheDictionaryDoesNotNameIsRefused()
        {
            var chat = new StockUiChat();
            chat.Input.Catalog = Catalog("Stone");
            int actions = 0;
            chat.Execute = (_, _) => { actions++; return Task.FromResult(PlayerActionResult.Ok("")); };
            // The label typed over the phrase is not the dictionary's name for its code.
            await chat.SubmitAsync(Line("/ma ", "Firaga", " <t>"), ChatInputMode.Say);
            Assert.Equal(0, actions);
            var rows = new List<ChatLogLine>();
            chat.Log.CopyTab(StockUiLogTab.Window1, 0, 10, rows);
            Assert.Equal("This auto-translate phrase cannot name a command's target.", rows.Last().Text);
        }

        [Fact]
        public void EditorField_CompletesAPhraseWithTabAndCommitsIt()
        {
            var field = new StockUiTextField();
            ChatText? committed = null;
            field.OpenRich(new ChatText(string.Empty), MacroLibrary.MaxLineLength, MacroLibrary.PhraseLength, Catalog("Stone", "Stoneskin"),
                (line, _) => committed = line);
            field.InsertText("/ma Stones");
            field.HandleKey(GordianKey.Tab, InputModifiers.None); // a single match: chosen at once
            field.InsertText(" <t>");
            Assert.Equal("/ma Stoneskin <t>", field.Text);
            Assert.Equal([(4, 9)], field.View.Phrases.Select(p => (p.Start, p.Length)));

            // Two matches open the menu; Enter picks, Escape only closes the menu.
            field.HandleKey(GordianKey.Home, InputModifiers.None);
            field.InsertText("Sto ");
            field.HandleKey(GordianKey.Left, InputModifiers.None);
            field.HandleKey(GordianKey.Tab, InputModifiers.None);
            Assert.True(field.View.Completion.IsOpen);
            Assert.Equal(["Stone", "Stoneskin"], field.View.Completion.Rows.Select(r => r.Label));
            field.HandleKey(GordianKey.Escape, InputModifiers.None);
            Assert.True(field.IsOpen);
            Assert.False(field.View.Completion.IsOpen);
            field.HandleKey(GordianKey.Tab, InputModifiers.None);
            field.HandleKey(GordianKey.Enter, InputModifiers.None);
            Assert.True(field.IsOpen);
            Assert.Equal("Stone /ma Stoneskin <t>", field.Text);

            field.HandleKey(GordianKey.Enter, InputModifiers.None);
            Assert.False(field.IsOpen);
            Assert.Equal([Key(), Key(1)], committed!.Phrases.Select(p => p.Key));
        }

        [Fact]
        public void EditorField_StopsAtTheLinesSixtyBytes()
        {
            var field = new StockUiTextField();
            field.OpenRich(Line(new string('a', 50), "Stone", string.Empty), MacroLibrary.MaxLineLength, MacroLibrary.PhraseLength,
                Catalog("Stone"), (_, _) => { });
            field.InsertText("0123456789");
            // 50 characters and a phrase (6) leave room for 4.
            Assert.Equal(new string('a', 50) + "Stone0123", field.Text);
            for (int i = 0; i < 4; i++) field.HandleKey(GordianKey.Backspace, InputModifiers.None);
            field.InsertText(" Sto");
            Assert.Equal(60, MacroLibrary.LineLength(field.RichText));
            field.HandleKey(GordianKey.Tab, InputModifiers.None);
            // The phrase would take 6 where "Sto" took 3: the choice is refused and the word stays typed.
            Assert.Equal(new string('a', 50) + "Stone Sto", field.Text);
            Assert.Single(field.RichText.Phrases);
        }

        [Fact]
        public void EditorField_ConfirmPicksTheMenusRowBeforeMovingOn()
        {
            // The macro editor's fields go on to the field below on Enter / Confirm (#1081); with the menu open, Confirm (the
            // gamepad's) picks the row first, as Enter does.
            var field = new StockUiTextField();
            int step = int.MinValue;
            field.OpenRich(new ChatText(string.Empty), MacroLibrary.MaxLineLength, MacroLibrary.PhraseLength, Catalog("Stone", "Stoneskin"),
                (_, s) => step = s, enterStep: 1);
            field.InsertText("Sto");
            field.HandleKey(GordianKey.Tab, InputModifiers.None);
            field.Confirm();
            Assert.True(field.IsOpen);
            Assert.Equal("Stone", field.Text);
            field.Confirm();
            Assert.False(field.IsOpen);
            Assert.Equal(1, step);
        }

        [Fact]
        public void PlainField_TakesNoPhrases()
        {
            var field = new StockUiTextField();
            string? committed = null;
            field.Open("WAR", MacroLibrary.MaxTitleLength, (text, _) => committed = text);
            field.HandleKey(GordianKey.Tab, InputModifiers.None);
            Assert.False(field.View.Completion.IsOpen);
            field.HandleKey(GordianKey.Enter, InputModifiers.None);
            Assert.Equal("WAR", committed);
        }
    }
}
