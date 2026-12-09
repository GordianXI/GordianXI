using System;
using System.Buffers.Binary;
using System.Linq;
using System.Threading.Tasks;
using Gordian.Core.Network;
using Gordian.Core.Resources;
using Gordian.Engine.Actions;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Ui;

public class PhraseCommandTests
{
    internal static AutoTranslateCatalog Catalog(params string[] labels) =>
        AutoTranslateCatalog.Parse(AutoTranslateDatBuilder.Build([("Fixture commands", labels)], firstGroup: 13));
    internal static uint Key(int i = 0) => (uint)((i + 1) << 24) | 0x000d0202;

    [Theory]
    [InlineData("/party")]
    [InlineData("/p")]
    [InlineData("/tell")]
    [InlineData("/echo")]
    public async Task CommandPhrasePreservesBinaryBodyAndLiteralRecipient(string verb)
    {
        var chat = new StockUiChat(); chat.Input.Catalog = Catalog(verb, "Synthetic body");
        ChatText? sent = null; ChatCommandResult? routed = null;
        chat.ExecuteRich = (parsed, body) => { routed = parsed; sent = body; return Task.FromResult(PlayerActionResult.Ok("")); };
        string prefix = verb + (verb == "/tell" ? " Fixture " : " ");
        var line = new ChatText(prefix + "Synthetic body", [new(0, verb.Length, Key()), new(prefix.Length, 14, Key(1))]);
        await chat.SubmitAsync(line, ChatInputMode.Say);
        if (verb == "/echo") { Assert.Null(sent); var rows = new System.Collections.Generic.List<ChatLogLine>(); chat.Log.CopyTab(StockUiLogTab.Window1, 0, 10, rows); Assert.Equal("{Synthetic body}", rows.Last().Text); return; }
        Assert.NotNull(sent); Assert.Equal("Synthetic body", sent.Text);
        var bytes = new byte[128]; int count = sent.Encode(bytes);
        Assert.Equal(new byte[] {253, 2, 2, 13, 2, 253}, bytes.AsSpan(0, count).ToArray());
        if (verb == "/tell") Assert.Equal("Fixture", routed!.Recipient);
    }

    [Fact]
    public async Task ServerCommandKeepsItsPhraseArgumentOnTheWire()
    {
        // LSB's !zone takes a zone name phrase as its argument and reads the FD marker bytes after "!zone " (#779).
        var chat = new StockUiChat(); chat.Input.Catalog = Catalog("Synthetic zone");
        chat.CharacterName = () => "Fixture";
        int actions = 0; ChatText? sent = null; ChatCommandResult? routed = null;
        chat.Execute = (_, _) => { actions++; return Task.FromResult(PlayerActionResult.Ok("")); };
        chat.ExecuteRich = (parsed, body) => { routed = parsed; sent = body; return Task.FromResult(PlayerActionResult.Ok("")); };
        await chat.SubmitAsync(new ChatText("  !zone Synthetic zone", [new(8, 14, Key())]), ChatInputMode.Party);
        Assert.Equal(0, actions);
        Assert.Equal(ChatCommandResultKind.ServerCommand, routed!.Kind);
        Assert.Equal(Gordian.Core.Network.Packets.ChatSendKind.Say, routed.SpeechKind);
        Assert.Equal("!zone Synthetic zone", sent!.Text);
        var bytes = new byte[128]; int count = sent.Encode(bytes);
        Assert.Equal("!zone "u8.ToArray().Concat(new byte[] {253, 2, 2, 13, 1, 253}), bytes.AsSpan(0, count).ToArray());
        var rows = new System.Collections.Generic.List<ChatLogLine>(); chat.Log.CopyTab(StockUiLogTab.Window1, 0, 10, rows);
        Assert.Equal("Fixture : !zone {Synthetic zone}", rows.Last().Text);
    }

    [Fact]
    public async Task SessionSendsServerCommandPhraseLineAsSayPacket()
    {
        // The session's own send path, not a fake: a !command with a phrase leaves as C2S 0x0B5 say text (#779).
        var sent = new System.Collections.Generic.List<byte[]>();
        var net = new SessionNetworkManager("127.0.0.1", 54230)
        { OutboundChunkOverride = (data, _) => { lock (sent) sent.Add(data.ToArray()); return Task.CompletedTask; } };
        using var session = new Gordian.Engine.Sessions.CharacterSession($"PhraseCommand{Guid.NewGuid():N}"[..15], 1001, "fixture", net);
        session.Chat.Input.Catalog = Catalog("Synthetic zone");
        await session.Chat.SubmitAsync(new ChatText("!zone Synthetic zone", [new(6, 14, Key())]), ChatInputMode.Say);
        var packet = Assert.Single(sent, p => (BinaryPrimitives.ReadUInt16LittleEndian(p) & 0x1FF) == 0x0B5);
        Assert.Equal((byte)Gordian.Core.Network.Packets.ChatSendKind.Say, packet[4]);
        Assert.Equal("!zone "u8.ToArray().Concat(new byte[] {253, 2, 2, 13, 1, 253, 0}), packet.AsSpan(6, 13).ToArray());
        var rows = new System.Collections.Generic.List<ChatLogLine>(); session.Chat.Log.CopyTab(StockUiLogTab.Window1, 0, 10, rows);
        Assert.DoesNotContain(rows, r => r.Text.Contains("Unsupported", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SessionRefusesAPhraseLineWhileUnconscious()
    {
        // A line with a phrase skips ExecuteCommandAsync, so the chat checks it itself (#843): say and !commands are
        // refused with retail's line, party chat still goes out.
        var sent = new System.Collections.Generic.List<byte[]>();
        var net = new SessionNetworkManager("127.0.0.1", 54231)
        { OutboundChunkOverride = (data, _) => { lock (sent) sent.Add(data.ToArray()); return Task.CompletedTask; } };
        using var session = new Gordian.Engine.Sessions.CharacterSession($"PhraseKo{Guid.NewGuid():N}"[..15], 1002, "fixture", net);
        session.Chat.Input.Catalog = Catalog("Synthetic zone");
        var status = new byte[0x60];
        status[44] = Gordian.Core.World.LocalPlayerState.StatusDead;
        session.LocalPlayer.UpdateFromCharStatus(new Gordian.Core.Network.Packets.S2C_0x037_CharStatus(status));

        await session.Chat.SubmitAsync(new ChatText("!zone Synthetic zone", [new(6, 14, Key())]), ChatInputMode.Say);
        await session.Chat.SubmitAsync(new ChatText("Synthetic zone", [new(0, 14, Key())]), ChatInputMode.Say);
        Assert.DoesNotContain(sent, p => (BinaryPrimitives.ReadUInt16LittleEndian(p) & 0x1FF) == 0x0B5);
        var rows = new System.Collections.Generic.List<ChatLogLine>(); session.Chat.Log.CopyTab(StockUiLogTab.Window1, 0, 10, rows);
        Assert.Equal(2, rows.Count(r => r.Text == PlayerActionService.UnconsciousRefusal));

        await session.Chat.SubmitAsync(new ChatText("Synthetic zone", [new(0, 14, Key())]), ChatInputMode.Party);
        var party = Assert.Single(sent, p => (BinaryPrimitives.ReadUInt16LittleEndian(p) & 0x1FF) == 0x0B5);
        Assert.Equal((byte)Gordian.Core.Network.Packets.ChatSendKind.Party, party[4]);
    }

    [Fact]
    public async Task ServerCommandPhraseLineIsSentWithoutPlaceholderExpansion()
    {
        // As a plain !command: the server gets the arguments as typed.
        var chat = new StockUiChat(); chat.Input.Catalog = Catalog("Synthetic zone");
        chat.ExpandTokens = s => s.Replace("<t>", "Fixture target");
        ChatText? sent = null;
        chat.ExecuteRich = (_, body) => { sent = body; return Task.FromResult(PlayerActionResult.Ok("")); };
        await chat.SubmitAsync(new ChatText("!fixture <t> Synthetic zone", [new(13, 14, Key())]), ChatInputMode.Say);
        Assert.Equal("!fixture <t> Synthetic zone", sent!.Text);
        Assert.Equal(13, Assert.Single(sent.Phrases).Start);
    }

    [Fact]
    public async Task FailedServerCommandSendIsLoggedAsAnError()
    {
        var chat = new StockUiChat(); chat.Input.Catalog = Catalog("Synthetic zone");
        chat.ExecuteRich = (_, _) => Task.FromResult(PlayerActionResult.Warn("Fixture refusal."));
        await chat.SubmitAsync(new ChatText("!zone Synthetic zone", [new(6, 14, Key())]), ChatInputMode.Say);
        var rows = new System.Collections.Generic.List<ChatLogLine>(); chat.Log.CopyTab(StockUiLogTab.Window1, 0, 10, rows);
        Assert.Equal("Fixture refusal.", rows.Last().Text);
    }

    [Theory]
    [InlineData("/party /shutdown", 7, 9, true)]
    [InlineData("hello /shutdown", 6, 9, true)]
    [InlineData("/shutdownExtra", 0, 9, true)]
    [InlineData("/shutdown", 0, 5, true)]
    [InlineData("/tell /shutdown body", 6, 9, false)]
    [InlineData("/ma /shutdown <me>", 4, 9, false)]
    public async Task NonCommandPositionCannotExecute(string text, int start, int length, bool chatExpected)
    {
        var chat = new StockUiChat(); chat.Input.Catalog = Catalog("/shutdown");
        int actions = 0; ChatText? sent = null;
        chat.Execute = (_, _) => { actions++; return Task.FromResult(PlayerActionResult.Ok("")); };
        chat.ExecuteRich = (_, body) => { sent = body; return Task.FromResult(PlayerActionResult.Ok("")); };
        await chat.SubmitAsync(new ChatText(text, [new(start, length, Key())]), ChatInputMode.Party);
        Assert.Equal(0, actions); Assert.Equal(chatExpected, sent != null);
        if (sent != null) Assert.Single(sent.Phrases);
    }

    [Theory]
    [InlineData("/logout")]
    [InlineData("!fixture")]
    public async Task MismatchedCanonicalIdentityNeverExecutes(string text)
    {
        var chat = new StockUiChat(); chat.Input.Catalog = Catalog("/shutdown");
        int actions = 0; ChatText? sent = null;
        chat.Execute = (_, _) => { actions++; return Task.FromResult(PlayerActionResult.Ok("")); };
        chat.ExecuteRich = (_, body) => { sent = body; return Task.FromResult(PlayerActionResult.Ok("")); };
        await chat.SubmitAsync(new ChatText(text, [new(0, text.Length, Key())]), ChatInputMode.Party);
        Assert.Equal(0, actions); Assert.NotNull(sent); Assert.Single(sent.Phrases);
    }

    [Fact]
    public void MultipleMatchesStillRequireSelectionAndNeverSubmit()
    {
        var input = new StockUiChatInput { Catalog = Catalog("/shutdown", "/shout") };
        int sends = 0; input.RichSubmitted += (_, _) => sends++;
        input.Open(); input.InsertText("/sh"); input.HandleKey(Gordian.Engine.Input.GordianKey.Tab, 0);
        Assert.Equal(2, input.Completion.Rows.Count); Assert.Equal("/sh", input.Text);
        input.HandleKey(Gordian.Engine.Input.GordianKey.Enter, 0);
        Assert.Equal("/shout", input.Text); Assert.Single(input.RichText.Phrases); // the list is alphabetical
        Assert.True(input.IsOpen); Assert.Equal(0, sends);
    }

    [Theory]
    [InlineData("/shutdown", "")]
    [InlineData("/shutdown", " on")]
    [InlineData("/logout", " off")]
    public async Task ExplicitCanonicalLeadingCommandUsesOrdinaryDispatcher(string verb, string suffix)
    {
        var chat = new StockUiChat(); chat.Input.Catalog = Catalog(verb);
        string? executed = null; int sends = 0;
        chat.Execute = (line, _) => { executed = line; return Task.FromResult(PlayerActionResult.Ok("fixture")); };
        chat.ExecuteRich = (_, _) => { sends++; return Task.FromResult(PlayerActionResult.Ok("")); };
        await chat.SubmitAsync(new ChatText(verb + suffix, [new(0, verb.Length, Key())]), ChatInputMode.Tell);
        Assert.Equal(verb + suffix, executed); Assert.Equal(0, sends);
    }
}
