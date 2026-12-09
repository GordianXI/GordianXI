using Gordian.App.Graphics;
using Gordian.Engine.Ui;
using Xunit;
namespace Gordian.App.Tests.Graphics;
public class AutoTranslateMenuTests
{
    // Every character 10 px: widths are easy to read.
    private static float Advance(char c) => 10;

    private static StockUiChatInput.CompletionView View(int count, int selected, int length = 5) =>
        new(true, Enumerable.Range(0, count).Select(i => new StockUiChatInput.CompletionRow(new string('a', length) + i % 10, (uint)i + 1)).ToArray(), selected);

    [Fact]
    public void PagesOfSevenWithTheCounterAndHighlight()
    {
        // Retail (local LSB, 2026-12-08): row 9 of 20 shows rows 8-14 with the bar on the second; 18/20 shows 15-20.
        var layout = StockUiChatWindow.LayoutCompletion(View(20, 8), Advance);
        Assert.Equal(7, layout.Rows.Count);
        Assert.Equal(1, layout.Highlight);
        Assert.Equal("9/20", layout.Counter);
        Assert.Equal("aaaaa7", layout.Rows[0]);
        var last = StockUiChatWindow.LayoutCompletion(View(20, 17), Advance);
        Assert.Equal(6, last.Rows.Count);
        Assert.Equal(("18/20", 3), (last.Counter, last.Highlight));
    }

    [Fact]
    public void WidthFitsTheWidestRowOfTheWholeListUpToTheCap()
    {
        // Retail: "Good morning!" (112 px) makes a 126-px menu; the widest row counts even off the page.
        var rows = new StockUiChatInput.CompletionRow[] { new("ab", 1), new("abc", 2), new("a", 3), new("a", 4), new("a", 5),
            new("a", 6), new("a", 7), new("abcdefghij", 8) };
        Assert.Equal(100 + StockUiChatWindow.CompletionPadding,
            StockUiChatWindow.LayoutCompletion(new(true, rows, 0), Advance).Width);
        var wide = StockUiChatWindow.LayoutCompletion(View(3, 0, length: 30), Advance);
        Assert.Equal(StockUiChatWindow.CompletionMaxWidth, wide.Width);
        // 193 px of text room: 16 characters and the ellipsis.
        Assert.Equal(new string('a', 16) + "...", wide.Rows[0]);
    }

    [Fact]
    public void NoticeIsTheOnlyRowWhenNothingCanBeChosen()
    {
        var layout = StockUiChatWindow.LayoutCompletion(new(true, [], 0, "Unavailable"), Advance);
        Assert.Equal(["Unavailable"], layout.Rows);
        Assert.Equal(-1, layout.Highlight);
    }
}
