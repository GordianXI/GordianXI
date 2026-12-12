// tests/Gordian.App.Tests/Graphics/StockUiItemInfoRetailDataTests.cs
using Gordian.Core.Resources;
using Gordian.Core.Resources.Ui;
using Gordian.App.Graphics;
using Gordian.Engine.Ui;
using Gordian.Tests.Shared;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// The log font's spacing and the item info window's wrap against the retail client on local LSB (#823; Ashita,
    /// 2026-12-07 and 2026-12-10), with the retail log font as the HUD builds it. Skipped without the game install.
    /// </summary>
    public class StockUiItemInfoRetailDataTests
    {
        private static (StockUiLogFont Font, System.Func<string, float> Measure) Load()
        {
            var rm = new ResourceManager(RetailData.SkipIfMissing());
            rm.InitializeFileTable();
            var library = UiResourceLibrary.Load(rm, 1)!;
            var logFont = StockUiLogFont.FromLibrary(library)!;
            return (logFont, StockUiTextBoxes.Measure(UiFont.FromLibrary(library)!, logFont));
        }

        /// <summary>Each glyph's advance as retail spaces it: the period of six in a row in its log (2026-12-10).</summary>
        [Theory]
        [InlineData('!', 7)]
        [InlineData('(', 8)]
        [InlineData(')', 8)]
        [InlineData('.', 5)]
        [InlineData('[', 8)]
        [InlineData('\\', 8)]
        [InlineData(']', 8)]
        [InlineData('`', 7)]
        [InlineData('|', 6)]
        [InlineData('l', 5)]
        [InlineData('r', 6)]
        [InlineData('V', 11)]
        [InlineData('W', 14)]
        [InlineData('w', 11)]
        [InlineData('a', 9)]
        [InlineData('m', 12)]
        [InlineData('i', 5)]
        [InlineData('"', 7)]
        [InlineData(' ', 7)]
        [InlineData('1', 9)]
        public void LogFont_SpacesEachGlyphAsRetail(char c, int advance)
        {
            Assert.Equal(advance, Load().Font.GetAdvance(c));
        }

        /// <summary>
        /// The footer's line against retail's 366-px window (#823): with no next page the footer's ink ends on column 358 (the
        /// Blind ring's footer); with one, the ▼'s ink runs 346-358 and the footer's ink ends on 338 (the Nyame helm's).
        /// </summary>
        [Fact]
        public void ItemInfo_FooterAndPageArrow_EndWhereRetailsDo()
        {
            var font = Load().Font;
            const float Width = 366;
            // A glyph's ink ends InkGap (2) before its advance; '>' is not one of the retail exceptions.
            Assert.Equal(358, StockUiItemInfoWindow.FooterLine(Width, hasMore: false).FooterRight - 2);
            var (footerRight, arrowX) = StockUiItemInfoWindow.FooterLine(Width, hasMore: true);
            Assert.Equal(338, footerRight - 2);
            // The ▼ (cell 196) has its ink from one past its pen to three before its advance.
            Assert.Equal(346, arrowX!.Value + 1);
            Assert.Equal(358, arrowX.Value + font.GetAdvance('▼') - 3);
        }

        /// <summary>Lines retail keeps whole in the item info window, and lines it breaks (#823, #800).</summary>
        [Theory]
        [InlineData("Lv.1 WAR/THF/PLD/DRK/BRD/RNG/SAM/", true)]           // Bronze knife
        [InlineData("Enchantment (AL only): Dec. likelihood", true)]      // Brewer's escutcheon
        [InlineData("gradually deals light elemental damage.", true)]     // Scroll of Dia
        [InlineData("A diary written by Ferreous Coffin that", true)]     // Ferreous's diary
        [InlineData("war hammer became coated with a thick", false)]      // Ferreous's diary: "thick" goes on
        [InlineData("[2]Elemental weapon skill damage +65%", false)]      // augmented Bronze knife: "+65%" goes on
        public void ItemInfo_FitsALineWhereRetailDoes(string line, bool fits)
        {
            Assert.Equal(fits, Load().Measure(line) <= StockUiItemDescription.TextWidth);
        }
    }
}
