using System;
using Gordian.Core.Resources;
using Gordian.Engine.Ui;
using Gordian.Engine.Input;
using Gordian.Tests.Shared;
using Xunit;
namespace Gordian.Engine.Tests.Ui;
public class AutoTranslateInputTests
{
    internal static AutoTranslateCatalog Catalog() => AutoTranslateDatBuilder.Fixture();
    [Fact]
    public void TabSelectsWithoutSendAndEditingRemovesIdentity()
    {
        var input = new StockUiChatInput { Catalog = Catalog() };
        int sends = 0; input.Submitted += (_, _) => sends++;
        input.Open(); input.InsertText("/p Syn"); input.HandleKey(GordianKey.Tab, InputModifiers.None);
        Assert.False(input.Completion.IsOpen); // one Tab must accept, not require Enter
        Assert.Equal("/p Synthetic greeting!", input.Text);
        Assert.Single(input.RichText.Phrases); Assert.True(input.IsOpen); Assert.Equal(0, sends);
        input.HandleKey(GordianKey.Backspace, InputModifiers.None);
        Assert.Equal("/p Synthetic greeting", input.Text); Assert.Empty(input.RichText.Phrases);
    }

    [Theory]
    [InlineData("/s ")]
    [InlineData("")]
    public void ALineWithAPhraseStopsAt120CommandOrNot(string command)
    {
        // Retail: "/s ", "All right!" and 107 characters went out, and the phrase and 110 without a command; a phrase
        // counts by its label (local LSB, 2026-12-19, #1419).
        var input = new StockUiChatInput { Catalog = Catalog() };
        input.Open(); input.InsertText(command + "Syn"); input.HandleKey(GordianKey.Tab, InputModifiers.None);
        Assert.Single(input.RichText.Phrases);
        input.InsertText(new string('x', 200));
        Assert.Equal(StockUiChatInput.MaxLength, input.Text.Length);
    }

    [Fact]
    public void APhraseIsNotAddedPastTheCapAndEditingItAwayGivesTheCommandItsLengthBack()
    {
        var input = new StockUiChatInput { Catalog = Catalog() };
        input.Open(); input.InsertText("/s " + new string('x', 120) + " Syn");
        input.HandleKey(GordianKey.Tab, InputModifiers.None);
        Assert.Empty(input.RichText.Phrases);
        Assert.EndsWith(" Syn", input.Text);

        input.Close(); input.Open(); input.InsertText("/s Syn"); input.HandleKey(GordianKey.Tab, InputModifiers.None);
        input.HandleKey(GordianKey.Backspace, InputModifiers.None);
        Assert.Empty(input.RichText.Phrases);
        input.InsertText(new string('x', 200));
        Assert.Equal(StockUiChatInput.CommandMaxLength, input.Text.Length);
    }

    [Theory]
    [InlineData("/p Syn", 6)]
    [InlineData("/tell Fixture Syn", 21)]
    [InlineData("!zone Syn", 12)]
    public async System.Threading.Tasks.Task SelectedPhraseTravelsThroughRouterAndRealPacketBuilder(string draft, int offset)
    {
        byte[]? sent = null;
        var module = new Gordian.Core.Network.Packets.ChatPacketModule((packet, _) =>
        { sent = packet.ToArray(); return System.Threading.Tasks.Task.CompletedTask; });
        var chat = new StockUiChat(); chat.Input.Catalog = Catalog();
        chat.ExecuteRich = async (parsed, text) =>
        {
            if (parsed.Kind == Gordian.Core.Network.ChatCommandResultKind.SendTell)
                await module.SendTellAsync(parsed.Recipient, text);
            else await module.SendChatAsync(parsed.SpeechKind, text);
            return Gordian.Engine.Actions.PlayerActionResult.Ok("", parsed.Kind);
        };
        chat.Input.Open(); chat.Input.InsertText(draft);
        chat.Input.HandleKey(GordianKey.Tab, InputModifiers.None);
        await chat.SubmitAsync(chat.Input.RichText, ChatInputMode.Say);
        Assert.NotNull(sent);
        Assert.Equal(new byte[] {253, 2, 2, 1, 5, 253}, sent.AsSpan(offset, 6).ToArray());
        Assert.Equal("{Synthetic greeting!}", Gordian.Core.Network.ChatText.Decode(sent.AsSpan(offset), Catalog()));
    }

    [Fact]
    public void HistoryRetainsIdentityButTypingIdenticalTextDoesNot()
    {
        var input = new StockUiChatInput { Catalog = Catalog() };
        input.Open(); input.InsertText("Synthetic gr"); input.HandleKey(GordianKey.Tab, 0);
        input.HandleKey(GordianKey.Enter, 0); input.Open(); input.HandleKey(GordianKey.Up, 0);
        Assert.Single(input.RichText.Phrases);
        input.HandleKey(GordianKey.Home, 0); input.InsertText("x ");
        Assert.Equal(2, Assert.Single(input.RichText.Phrases).Start);
        input.HandleKey(GordianKey.Right, 0); input.HandleKey(GordianKey.Right, 0); input.HandleKey(GordianKey.Right, 0);
        input.InsertText("!"); Assert.Empty(input.RichText.Phrases);
        input.Close(); input.Open(); input.InsertText("Synthetic greeting!"); Assert.Empty(input.RichText.Phrases);
    }
    [Fact]
    public void CategoryCancellationAndNumberEntryPreserveDraft()
    {
        var input = new StockUiChatInput { Catalog = Catalog() };
        input.Open(); input.HandleKey(GordianKey.Tab, 0);
        Assert.Equal(0u, Assert.Single(input.Completion.Rows).Key);
        input.HandleKey(GordianKey.Enter, 0); Assert.NotEqual(0u, Assert.Single(input.Completion.Rows).Key);
        input.HandleKey(GordianKey.Escape, 0); Assert.True(input.IsOpen); Assert.Equal("", input.Text);
        input.InsertText("no match"); input.HandleKey(GordianKey.Tab, 0); Assert.Equal(0u, Assert.Single(input.Completion.Rows).Key);
        input.HandleKey(GordianKey.Escape, 0); Assert.Equal("no match", input.Text); Assert.True(input.IsOpen);
        input.OpenNumber(2, _ => { }); input.InsertText("12"); input.HandleKey(GordianKey.Tab, 0);
        Assert.False(input.Completion.IsOpen); Assert.Equal("12", input.Text);
    }
    [Fact]
    public async System.Threading.Tasks.Task ExpansionPreservesPhrasesAndRejectsOversizeOrCommandSyntax()
    {
        var chat = new StockUiChat();
        Gordian.Core.Network.ChatText? sent = null;
        chat.ExecuteRich = (_, text) => { sent = text; return System.Threading.Tasks.Task.FromResult(Gordian.Engine.Actions.PlayerActionResult.Ok("")); };
        chat.ExpandTokens = s => s.Replace("<t>", "Fixture target");
        var rich = new Gordian.Core.Network.ChatText("/p <t> Synthetic greeting!", [new(7, 19, 0x05010202)]);
        await chat.SubmitAsync(rich, ChatInputMode.Say);
        Assert.NotNull(sent); Assert.Equal("Fixture target Synthetic greeting!", sent.Text); Assert.Single(sent.Phrases);
        sent = null; chat.ExpandTokens = _ => new string('x', 129);
        await chat.SubmitAsync(rich, ChatInputMode.Say); Assert.Null(sent);
        await chat.SubmitAsync(new Gordian.Core.Network.ChatText("/tell Fixture body", [new(6, 7, 0x05010202)]), ChatInputMode.Say);
        Assert.Null(sent);
    }

    [Fact]
    public void MissingCatalogExplainsUnavailableInsteadOfInventingCandidates()
    {
        var input = new StockUiChatInput(); input.Open(); input.HandleKey(GordianKey.Tab, 0);
        Assert.Empty(input.Completion.Rows); Assert.Contains("unavailable", input.Completion.Notice);
    }

    [Fact]
    public void QuotedChatPrefixRetainsQuotesAndSuffix()
    {
        var input = new StockUiChatInput { Catalog = Catalog() };
        input.Open(); input.InsertText("/p \"Syn\""); input.HandleKey(GordianKey.Left, 0);
        input.HandleKey(GordianKey.Tab, 0); Assert.False(input.Completion.IsOpen);
        Assert.Equal("/p \"Synthetic greeting!\"", input.Text);
        Assert.Equal(4, Assert.Single(input.RichText.Phrases).Start);
    }

    [Theory]
    [InlineData("/logout")]
    [InlineData("!fixture")]
    public async System.Threading.Tasks.Task LeadingPhraseLabelIsNotCommandSyntax(string label)
    {
        var chat = new StockUiChat();
        Gordian.Core.Network.ChatText? sent = null;
        chat.ExecuteRich = (_, text) => { sent = text; return System.Threading.Tasks.Task.FromResult(Gordian.Engine.Actions.PlayerActionResult.Ok("")); };
        await chat.SubmitAsync(new Gordian.Core.Network.ChatText(label, [new(0, label.Length, 0x05010202)]), ChatInputMode.Party);
        Assert.NotNull(sent); Assert.Single(sent.Phrases);
    }

    private static AutoTranslateCatalog Retail() => AutoTranslateDatBuilder.Catalog(
        ("Greetings", ["Nice to meet you.", "Good morning!", "Good bye.", "Thank you.", "All right!", "You're welcome.",
            "Good night!", "Hello!", "Excuse me...", "Good job!"]),
        ("Questions", ["How?"]),
        ("Trade", ["You can have this.", "Thanks!"]));

    private static string[] Labels(StockUiChatInput input) => input.Completion.Rows.Select(r => r.Label).ToArray();

    [Fact]
    public void MatchesAndCategoryPhrasesAreAlphabeticalCategoriesKeepDictionaryOrder()
    {
        // Retail on local LSB, 2026-12-08: "you" lists "You can have this." before "You're welcome." (a space sorts
        // before an apostrophe, across categories); Greetings opens on "All right!"; categories keep the DAT's order.
        var input = new StockUiChatInput { Catalog = Retail() };
        input.Open(); input.InsertText("you"); input.HandleKey(GordianKey.Tab, 0);
        Assert.Equal(["You can have this.", "You're welcome."], Labels(input));
        input.HandleKey(GordianKey.Escape, 0); input.InsertText(" "); input.HandleKey(GordianKey.Tab, 0);
        Assert.Equal(["Greetings", "Questions", "Trade"], Labels(input));
        input.HandleKey(GordianKey.Enter, 0);
        Assert.Equal(["All right!", "Excuse me...", "Good bye.", "Good job!", "Good morning!", "Good night!", "Hello!",
            "Nice to meet you.", "Thank you.", "You're welcome."], Labels(input));
    }

    [Fact]
    public void HighlightedRowIsPreviewedInPlaceOfTheWordAndEscapePutsTheWordBack()
    {
        var input = new StockUiChatInput { Catalog = Retail() };
        input.Open(); input.InsertText("hi goo"); input.HandleKey(GordianKey.Tab, 0);
        var view = input.View;
        Assert.Equal("hi Good bye.", view.Text);
        Assert.Equal((3, 9, 12), (view.PreviewStart, view.PreviewLength, view.Caret));
        Assert.Equal("hi goo", input.Text);
        input.HandleKey(GordianKey.Down, 0);
        Assert.Equal("hi Good job!", input.View.Text);
        input.HandleKey(GordianKey.Escape, 0);
        Assert.False(input.Completion.IsOpen); Assert.Equal("hi goo", input.View.Text); Assert.Equal(0, input.View.PreviewLength);
    }

    [Fact]
    public void NoMatchOpensTheCategoriesInPlaceOfTheWord()
    {
        var input = new StockUiChatInput { Catalog = Retail() };
        input.Open(); input.InsertText("hi xyz"); input.HandleKey(GordianKey.Tab, 0);
        Assert.Equal("Greetings", Labels(input)[0]);
        Assert.Equal("hi Greetings", input.View.Text);
        input.HandleKey(GordianKey.Enter, 0); input.HandleKey(GordianKey.Enter, 0);
        Assert.Equal("hi All right!", input.Text);
        Assert.Equal(new Gordian.Core.Network.ChatPhraseSpan(3, 10, 0x05010202), Assert.Single(input.RichText.Phrases));
    }

    [Fact]
    public void ChosenPhraseIsDrawnWithoutBraces()
    {
        var input = new StockUiChatInput { Catalog = Retail() };
        input.Open(); input.InsertText("say hel"); input.HandleKey(GordianKey.Tab, 0); input.InsertText("!");
        var view = input.View;
        Assert.Equal("say Hello!!", view.Text);
        Assert.Equal((4, 6), (Assert.Single(view.Phrases).Start, view.Phrases[0].Length));
        Assert.Equal(11, view.Caret);
    }

    // The Greetings category of Retail(): ten phrases, so a page of 7 and a second page of 3.
    private static StockUiChatInput Greetings()
    {
        var input = new StockUiChatInput { Catalog = Retail() };
        input.Open(); input.HandleKey(GordianKey.Tab, 0); input.HandleKey(GordianKey.Enter, 0);
        return input;
    }

    [Fact]
    public void RowsWrapAtBothEnds()
    {
        var input = Greetings();
        input.HandleKey(GordianKey.Up, 0); Assert.Equal(9, input.Completion.Selected);
        input.HandleKey(GordianKey.Down, 0); Assert.Equal(0, input.Completion.Selected);
        input.HandleKey(GordianKey.Tab, 0); Assert.Equal(1, input.Completion.Selected);
    }

    [Fact]
    public void PagesMoveSevenRowsAndStopAtTheEnds()
    {
        var input = Greetings();
        input.HandleKey(GordianKey.Down, 0);
        input.HandleKey(GordianKey.PageDown, 0); Assert.Equal(8, input.Completion.Selected);
        input.HandleKey(GordianKey.PageDown, 0); Assert.Equal(9, input.Completion.Selected);
        input.HandleKey(GordianKey.PageUp, 0); Assert.Equal(2, input.Completion.Selected);
        input.HandleKey(GordianKey.PageUp, 0); Assert.Equal(0, input.Completion.Selected);
    }

    [Fact]
    public void TypingIsIgnoredWhileTheMenuIsOpenAndSpaceMovesOn()
    {
        var input = Greetings();
        input.InsertText("x"); input.InsertText("pasted text");
        Assert.Equal(0, input.Completion.Selected); Assert.Equal("", input.Text); Assert.True(input.Completion.IsOpen);
        input.InsertText(" ");
        Assert.Equal(1, input.Completion.Selected); Assert.Equal("", input.Text);
    }

    [Fact]
    public void PreviewMovesTheChosenPhrasesAfterTheWord()
    {
        var input = new StockUiChatInput { Catalog = Retail() };
        input.Open(); input.InsertText("hel"); input.HandleKey(GordianKey.Tab, 0);
        input.HandleKey(GordianKey.Home, 0); input.InsertText("goo ");
        input.HandleKey(GordianKey.Left, 0); input.HandleKey(GordianKey.Tab, 0);
        var view = input.View;
        Assert.Equal("Good bye. Hello!", view.Text);
        Assert.Equal((10, 6), (Assert.Single(view.Phrases).Start, view.Phrases[0].Length));
        Assert.Equal("goo Hello!", input.Text);
        Assert.Equal(4, Assert.Single(input.RichText.Phrases).Start);
    }

    [Fact]
    public void NoMatchRightAfterAChosenPhraseLeavesThePhraseAlone()
    {
        var input = new StockUiChatInput { Catalog = Retail() };
        input.Open(); input.InsertText("hel"); input.HandleKey(GordianKey.Tab, 0);
        input.InsertText("xyz"); input.HandleKey(GordianKey.Tab, 0);
        var view = input.View;
        Assert.Equal("Greetings", input.Completion.Rows[0].Label);
        Assert.Equal((6, 9), (view.PreviewStart, view.PreviewLength));
        Assert.Equal("Hello!Greetings", view.Text);
        Assert.Equal((0, 6), (Assert.Single(view.Phrases).Start, view.Phrases[0].Length));
    }

    [Fact]
    public void BackspaceInACategoryReturnsToTheCategories()
    {
        var input = new StockUiChatInput { Catalog = Retail() };
        input.Open(); input.InsertText("ok "); input.HandleKey(GordianKey.Tab, 0);
        input.HandleKey(GordianKey.Down, 0); input.HandleKey(GordianKey.Enter, 0);
        Assert.Equal(["How?"], Labels(input));
        input.HandleKey(GordianKey.Backspace, 0);
        Assert.Equal("Questions", input.Completion.Rows[input.Completion.Selected].Label);
        Assert.Equal("ok ", input.Text);
        input.HandleKey(GordianKey.Backspace, 0);
        Assert.False(input.Completion.IsOpen); Assert.Equal("ok", input.Text);
    }
}
