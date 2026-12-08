// tests/Gordian.App.Tests/Graphics/StockUiPeopleWindowRetailDataTests.cs
using Gordian.App.Graphics;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// The search list against the retail DATs (#642, #643), without a GPU: the jobs column's monospaced cells line every row's
    /// slash and bracket up, its glyphs fit their cells, the truncation note's reference mark has a glyph (as do the log font's
    /// wave dash and the race shorthand's ♂ and ♀), and the sprites the window draws (the anonymous icon, the bar's arrow) are
    /// where it looks for them.
    /// </summary>
    public sealed class StockUiPeopleWindowRetailDataTests
    {
        private static UiResourceLibrary? LoadLibrary()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(RetailData.GameDirectory!);
            rm.InitializeFileTable();
            return UiResourceLibrary.Load(rm);
        }

        private static StockUiLogFont LoadLogFont()
        {
            var library = LoadLibrary();
            Assert.NotNull(library);
            var font = StockUiLogFont.FromLibrary(library!);
            Assert.NotNull(font);
            return font!;
        }

        /// <summary>Where each character of <paramref name="jobs"/> starts, in frame pixels, as the window lays the column out.</summary>
        private static float[] CellStarts(StockUiLogFont font, string jobs)
        {
            var starts = new float[jobs.Length + 1];
            for (int i = 0; i < jobs.Length; i++) starts[i + 1] = starts[i] + StockUiPeopleWindow.JobsCellOf(font, jobs[i]);
            return starts;
        }

        [Fact]
        public void JobsColumn_LinesUpEveryRowsSlashBracketAndRace()
        {
            // Retail, 2026-12-03: "[RDM75/NIN37]Hum", "[THF09/     ]Elv" and an anonymous "[     /     ]" share their columns.
            var font = LoadLogFont();
            string full = StockUiPeople.JobsColumn(5, 75, 13, 37, 1, null), noSub = StockUiPeople.JobsColumn(6, 9, 0, 4, 3, null);
            string anonymous = StockUiPeople.AnonymousJobsColumn;
            var a = CellStarts(font, full);
            foreach (string row in new[] { noSub, anonymous })
            {
                var b = CellStarts(font, row);
                Assert.Equal(a[full.IndexOf('/')], b[row.IndexOf('/')]);
                Assert.Equal(a[full.IndexOf(']')], b[row.IndexOf(']')]);
            }
            Assert.Equal(a[full.Length], CellStarts(font, noSub)[noSub.Length]); // the race too
            // 14 cells and the two brackets end before the emblem (retail: 16 characters over 106 px, image-54).
            Assert.InRange(a[full.Length], 100, StockUiPeopleWindow.RankBoxX - StockUiPeopleWindow.JobsX - 2);
        }

        [Fact]
        public void JobsColumn_GlyphsFitTheirCells()
        {
            var font = LoadLogFont();
            const float InkGap = 2; // the advance runs 2 px past the ink
            // The job codes' letters, the digits and the slash fill at most their cell, except W (9.1 px), which runs about a pixel
            // into each neighbour's margin.
            foreach (char c in "ABCDEFGHIJKLMNOPQRSTUVXYZ0123456789/")
                Assert.True((font.GetAdvance(c) - InkGap) * StockUiPeopleWindow.JobsScale <= StockUiPeopleWindow.JobsCellWidth, $"'{c}' is wider than its cell");
            Assert.True((font.GetAdvance('W') - InkGap) * StockUiPeopleWindow.JobsScale <= StockUiPeopleWindow.JobsCellWidth + 2.5f);
        }

        [Fact]
        public void LogFont_DrawsTheReferenceMark()
        {
            // moji cell 197 (CP932 0x81A6) opens the search's truncation note, "(※ Note: The list of people found has been truncated.)" (#643).
            Assert.InRange(LoadLogFont().GetAdvance('※'), 8, 18);
        }

        [Fact]
        public void LogFont_DrawsTheWaveDash()
        {
            // moji cell 128 (CP932 0x8160): the Trusts' lines use it, "You can entrust e～verything to the meticulous Kupipi!" (#815).
            Assert.InRange(LoadLogFont().GetAdvance('～'), 8, 18);
        }

        [Fact]
        public void LogFont_DrawsTheSexSigns()
        {
            // moji cells 168 (♂, CP932 0x8189) and 169 (♀, 0x818A): the item info window's race shorthand, "All ♂", "H♀" (#893).
            // On the native sheet their ink runs over columns 1-14 and 2-12 of the cell (16 and 14 px advances).
            var font = LoadLogFont();
            Assert.InRange(font.GetAdvance('♂'), 12, 18);
            Assert.InRange(font.GetAdvance('♀'), 12, 18);
        }

        [Fact]
        public void Sprites_AreTheAnonymousIconAndTheBarsArrow()
        {
            var library = LoadLibrary();
            Assert.NotNull(library);
            // keytops3 #96: the 32-px "?" first, then its "Invisible" caption, which the row leaves out (#642).
            Assert.True(library!.TryGetGroup(StockUiPeopleWindow.AnonymousIconGroup, out var keytops));
            var icon = keytops.Images[StockUiPeopleWindow.AnonymousIconImage].Parts;
            Assert.True(icon.Length > 1);
            Assert.Equal(32, icon[0].TopRight.X - icon[0].TopLeft.X);
            // numctrl #1: the number control's 10 x 12 right arrow, one part (#643).
            Assert.True(library.TryGetGroup(StockUiPeopleWindow.HeaderArrowGroup, out var numctrl));
            var arrow = Assert.Single(numctrl.Images[StockUiPeopleWindow.HeaderArrowImage].Parts);
            Assert.Equal((10, 12), (arrow.TopRight.X - arrow.TopLeft.X, arrow.BottomLeft.Y - arrow.TopLeft.Y));
        }
    }
}
