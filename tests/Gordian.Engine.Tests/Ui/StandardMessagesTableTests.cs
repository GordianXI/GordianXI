// tests/Gordian.Engine.Tests/Ui/StandardMessagesTableTests.cs
using System;
using System.IO;
using System.Linq;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Tables;
using Gordian.Engine.Events;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>
    /// Tests that read or replace <see cref="StandardMessages.Table"/>, a static every <c>CharacterSession</c> also sets when
    /// it is built: they run on their own, after the parallel tests, so a session built by another test cannot swap the
    /// table mid-test (the style lock test failed now and then in a full run, #756).
    /// </summary>
    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class StandardMessagesTableCollection
    {
        public const string Name = "StandardMessagesTable";
    }

    [Collection(StandardMessagesTableCollection.Name)]
    public sealed class StandardMessagesTableTests
    {
        private static SystemMessage Message(ushort id, string data = "") => new(0, 0, id, 0, data, DateTime.UtcNow);

        private static void WithTable(Func<ushort, SystemMessageParameters, StandardMessages.TableMessage?>? table, Action test)
        {
            var previous = StandardMessages.Table;
            try
            {
                StandardMessages.Table = table;
                test();
            }
            finally
            {
                StandardMessages.Table = previous;
            }
        }

        private static StandardMessages.TableMessage Line(string text, byte? code) => new(new[] { ChatLogText.Plain(text) }, code);

        [Fact]
        public void StyleLockMessages_PrintFromTheSystemMessageTable() => WithTable(
            (id, _) => id == 267 ? Line("Style lock mode enabled.", 121) : null,
            () =>
            {
                Assert.Equal("Style lock mode enabled.", StandardMessages.FormatMessage(Message(267)));
                Assert.Equal("Msg#268", StandardMessages.FormatMessage(Message(268)));
            });

        [Fact]
        public void TheTableWinsOverTheFallbackText_InTheColourOfItsCode() => WithTable(
            (id, _) => id switch
            {
                125 => Line("Your tell was not received. The recipient is either offline or changing areas.", StandardMessages.ErrorPinkCode),
                9 => Line("Target out of range.", StandardMessages.BasicSystemCode),
                89 => Line("Bevel examines you.", 208),
                _ => null,
            },
            () =>
            {
                // One table of 1F colours (StockUiTextColors, #814): 123 the fixed error pink, 121 the Basic system row,
                // 208 the Emotes row (retail moves both with their rows; at the defaults they are #1094's pale yellow and lavender).
                var tell = Assert.Single(StandardMessages.FormatLines(Message(125), DateTime.UtcNow));
                Assert.Equal(StockUiTextColors.ForCode(StandardMessages.ErrorPinkCode), tell.Tint);
                Assert.Null(tell.FontColor);
                var range = Assert.Single(StandardMessages.FormatLines(Message(9), DateTime.UtcNow));
                Assert.Equal((StockUiFontColorId?)StockUiFontColorId.BasicSystem, range.FontColor);
                Assert.Null(range.Tint);
                var examines = Assert.Single(StandardMessages.FormatLines(Message(89), DateTime.UtcNow));
                Assert.Equal(ChatLogChannel.System, examines.Channel);
                Assert.Equal((StockUiFontColorId?)StockUiFontColorId.Emote, examines.FontColor);
                // At the default colours that is #1094's lavender, (0x60, 0x50, 0x80) once the log caps each channel at 0x80.
                var emotes = StockUiFontColors.Get(StockUiFontColorId.Emote).Default.ToUiColor();
                Assert.Equal((0x60, 0x50), (emotes.R, emotes.G));
                Assert.True(emotes.B >= 0x80);
            });

        [Fact]
        public void WithoutTheTable_TheDiceRollReadsAsRetailsLine() => WithTable(null, () =>
        {
            Assert.Equal("Dice roll! Ayame rolls 523!", StandardMessages.FormatMessage(Message(StandardMessages.DiceRollMessage, "string2 Ayame string3 523")));
            Assert.Equal("Msg#88: Para0 5", StandardMessages.FormatMessage(Message(StandardMessages.DiceRollMessage, "Para0 5")));
            Assert.Equal("Your tell was not received. The recipient is either offline or changing areas.", StandardMessages.FormatMessage(Message(125)));
        });

        [Fact]
        public void StyleLockMessages_AreInTheRetailSystemMessageTable()
        {
            // The retail table (ROM/27/76, file 7031) holds MsgStd 267-270 (round 1 printed them as "Msg#267" / "Msg#268").
            var tables = RetailTables();
            Assert.Equal("Style lock mode enabled.", tables.SystemMessages!.GetPlainText(267).Trim());
            Assert.Equal("Style lock mode disabled.", tables.SystemMessages!.GetPlainText(268).Trim());
        }

        [Theory]
        // "Bevel examines you." (#1070): the name is string2; the retail client beside GordianXI, local LSB 2026-12-11.
        [InlineData(89, "string2 Bevel", "Bevel examines you.", "Emote")]
        // The /random roll (#1065), retail's "Dice roll! Gauge rolls 347!".
        [InlineData(88, "string2 Gauge string3 347", "Dice roll! Gauge rolls 347!", "BasicSystem")]
        // A tell to someone offline (#1065), in retail's error pink.
        [InlineData(125, "", "Your tell was not received. The recipient is either offline or changing areas.", "Pink")]
        [InlineData(181, "", "Your tell was not received. The recipient is currently away.", "Pink")]
        [InlineData(21, "", "You are not the party leader.", "Pink")]
        public void SystemMessages_PrintRetailsLine_FromTheRetailTable(ushort id, string data, string expected, string colour)
        {
            var controller = new ClientMessageController(RetailTables());
            WithTable((messageId, parameters) => controller.FormatSystemTableMessage(messageId, parameters), () =>
            {
                var line = Assert.Single(StandardMessages.FormatLines(Message(id, data), DateTime.UtcNow));
                Assert.Equal(expected, line.Text);
                AssertColour(colour, line);
            });
        }

        [Fact]
        public void AMessageOfTwoLines_PrintsTwoLogLines()
        {
            // 142 is "You cannot use that command at the moment." and "Please try again later." on two lines.
            var controller = new ClientMessageController(RetailTables());
            WithTable((messageId, parameters) => controller.FormatSystemTableMessage(messageId, parameters), () =>
            {
                var lines = StandardMessages.FormatLines(Message(142), DateTime.UtcNow);
                Assert.Equal(new[] { "You cannot use that command at the moment.", "Please try again later." }, lines.Select(l => l.Text));
                Assert.All(lines, l => AssertColour("Pink", l));
            });
        }

        /// <summary>
        /// The colour a system table line takes from its <c>1F</c> code (<see cref="StockUiTextColors"/>, #814): a Font Colors row
        /// (the player's colour) or "Pink", the fixed error pink of <c>7B</c> (123).
        /// </summary>
        private static void AssertColour(string colour, ChatLogLine line)
        {
            if (colour == "Pink")
            {
                Assert.Null(line.FontColor);
                Assert.Equal(StockUiTextColors.ForCode(StandardMessages.ErrorPinkCode), line.Tint);
            }
            else
            {
                Assert.Equal(Enum.Parse<StockUiFontColorId>(colour), line.FontColor);
                Assert.Null(line.Tint);
            }
        }

        private static ClientMessageTables RetailTables()
        {
            string path = Path.Combine(RetailData.SkipIfMissing(), "ROM", "27", "76.DAT");
            return new ClientMessageTables(id => id == ClientMessageTables.SystemMessagesFileId ? File.ReadAllBytes(path) : null);
        }
    }
}
