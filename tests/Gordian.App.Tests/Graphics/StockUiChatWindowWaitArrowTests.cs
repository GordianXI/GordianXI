// tests/Gordian.App.Tests/Graphics/StockUiChatWindowWaitArrowTests.cs
using System;
using System.Collections.Generic;
using Gordian.App.Graphics;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>The page-wait arrow's row in a log window (#1192, #1360).</summary>
    public class StockUiChatWindowWaitArrowTests
    {
        private static (ChatLogRow Row, ChatLogLine Line) Row(ChatLogChannel channel, string text) =>
            (new ChatLogRow(0, text.Length), new ChatLogLine(channel, text, DateTime.UnixEpoch));

        [Fact]
        public void TheArrowStaysOnTheWaitingLine_WhenALinePrintsBelowIt()
        {
            // Retail kept the arrow after Endracion's line with "Bevel falls to the ground." under it (local LSB, 2026-12-13).
            var rows = new List<(ChatLogRow, ChatLogLine)>
            {
                Row(ChatLogChannel.Combat, "Astrolabe falls to the ground."),
                Row(ChatLogChannel.Dialog, "Endracion : Only citizens of San d'Oria may apply for missions here."),
                Row(ChatLogChannel.Dialog, "Endracion : An earlier line."),
            };
            Assert.Equal(1, StockUiChatWindow.WaitingLineRow(rows, 1));
        }

        [Fact]
        public void TheArrowStaysOnTheWaitingLine_WhenAZoneMessagePrintsBelowIt()
        {
            // #1360: a zone message (S2C 0x036 / 0x02A) prints on the Dialog channel too; the arrow stays on the event's line.
            var rows = new[]
            {
                Row(ChatLogChannel.Dialog, "Cybin caught a monster!"),
                Row(ChatLogChannel.Dialog, "Naji : Good to see you."),
            };
            Assert.Equal(1, StockUiChatWindow.WaitingLineRow(rows, 1));
        }

        [Fact]
        public void TheNewestRowCarriesIt_WhenTheWaitingLineIsNewest_AndNoRowWhenItIsOutOfView()
        {
            Assert.Equal(0, StockUiChatWindow.WaitingLineRow(new[] { Row(ChatLogChannel.Dialog, "Moogle : Welcome, Master!") }, 0));
            Assert.Equal(-1, StockUiChatWindow.WaitingLineRow(new[] { Row(ChatLogChannel.Dialog, "Moogle : Welcome, Master!") }, 1));
        }

        [Fact]
        public void AWrappedWaitingLine_CarriesTheArrowOnItsLastRow()
        {
            var line = new ChatLogLine(ChatLogChannel.Dialog, "Endracion : a long line", DateTime.UnixEpoch);
            var below = new ChatLogLine(ChatLogChannel.Dialog, "Cybin caught a monster!", DateTime.UnixEpoch);
            var rows = new[] { (new ChatLogRow(0, 23), below), (new ChatLogRow(12, 11), line), (new ChatLogRow(0, 12), line) };
            Assert.Equal(1, StockUiChatWindow.WaitingLineRow(rows, 1));
        }

        [Fact]
        public void TheWaitLine_CountsTheLinesBelowTheEventsLine()
        {
            // The event's line took lines 10-11 (mark 10, end 12); two more printed below it.
            Assert.Equal(2, StockUiHud.DialogWaitLine(added: 14, mark: 10, end: 12));
            Assert.Equal(0, StockUiHud.DialogWaitLine(added: 12, mark: 10, end: 12));
            // A window the line did not go to (the event message mode shows it on the screen, or Window 2 leaves out dialog).
            Assert.Equal(-1, StockUiHud.DialogWaitLine(added: 14, mark: 12, end: 12));
        }
    }
}
