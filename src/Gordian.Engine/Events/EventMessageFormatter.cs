// src/Gordian.Engine/Events/EventMessageFormatter.cs
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Gordian.Core.Resources.Tables;
using Gordian.Engine.Ui;

namespace Gordian.Engine.Events
{
    /// <summary>What a dialog message's codes substitute: the numbers, names and entities of the moment.</summary>
    public interface IEventMessageContext
    {
        /// <summary>Number parameter n (a packet's num[n], or an event's work value).</summary>
        int GetNumber(int index);

        /// <summary>The player's name (0x08).</summary>
        string PlayerName { get; }

        /// <summary>The speaking entity's name (0x09), empty when there is none.</summary>
        string NpcName { get; }

        /// <summary>
        /// The name of party / alliance member n of a 0x19 n code (0 the player, 1-5 the other members of the player's
        /// party, 6-11 and 12-17 the alliance's other two parties), or null.
        /// </summary>
        string? GetEntityName(int index);

        /// <summary>
        /// The name of the thing a 0x01 block refers to: <paramref name="kind"/> is its type byte and
        /// <paramref name="id"/> the thing's id. The formatter asks only for '#' (0x23) item name, 0x24 item log name
        /// (singular), 0x25 item log name (plural), '3' (0x33) key item name, '5' (0x35) key item plural, '8' (0x38) zone
        /// name, 0x17 weather adjective, 0x18 weather noun, 'A' (0x41) Records of Eminence objective; the other kinds are
        /// mapped onto these first. Null when unknown.
        /// </summary>
        string? ResolveName(byte kind, int id);

        /// <summary>Whether the player is female (picks 0x7F 0x85 "[his/her]"), or null when unknown.</summary>
        bool? PlayerIsFemale => null;

        /// <summary>String parameter n of a 0x1C n code (an event's S2C 0x033 strings), or null.</summary>
        string? GetEventString(int index) => null;

        /// <summary>
        /// Event name slot <paramref name="index"/> (<see cref="EventWorkZone.NameSlots"/>, which opcode 0xC3 fills), or null
        /// when the message has no event behind it, the index is not a slot or no 0xC3 has filled the slot. Read by the 0x01 kinds 0x84 (its name) and
        /// 0x85 (a pick by its value).
        /// </summary>
        EventNameSlot? GetNameSlot(int index) => null;

        /// <summary>The name of the entity with this server id (a 0x18 n code reads the id from number n), or null.</summary>
        string? GetEntityNameById(uint serverId) => null;

        /// <summary>The time zone the date codes (0x7F 0xA0-0xAA) are shown in: the machine's local zone, as retail does.</summary>
        TimeZoneInfo TimeZone => TimeZoneInfo.Local;

        /// <summary>
        /// Message entity <paramref name="slot"/> of the client's own tables (emotes, system messages): 0 the emote's caster,
        /// 1 its target. Named by the 0x01 kinds 0x10 / 0x11; their sex and article pick 0x7F 0x90 / 0x91 and 0x7F 0x88.
        /// Null when the message has no such entity.
        /// </summary>
        MessageEntity? GetMessageEntity(int slot) => null;

        /// <summary>The compass direction the 0x1D code prints ("north"...), or null when not known.</summary>
        string? Heading => null;

        /// <summary>
        /// Whether a 0x04 number code that prints 1 prints the article "a" / "an" instead, as the retail client does in its
        /// system messages about items ("You synthesized a ponze of shell powder", checked against a retail capture,
        /// 2026-10-07). Off for the dialog tables, where a 0x04 is a plain number.
        /// </summary>
        bool CountOneIsArticle => false;

        /// <summary>
        /// The name of the skill, spell or ability with id <paramref name="id"/> an action-name code asks for
        /// (<see cref="EventMessageSegmentKind.ActionName"/>: 0x05 skill, 0x10 spell, 0x16 weapon skill / monster ability,
        /// 0x8F job ability), or null when not known (the code then prints nothing).
        /// </summary>
        string? ResolveActionName(byte code, int id) => null;

        /// <summary>
        /// The text of the 0x7F 0x84 code (xi-tools ABILITY_MODIFIERS): an action result's "Resist! ", "Magic Burst! "...
        /// before the second line of a battle message, or empty.
        /// </summary>
        string ModifierText => string.Empty;
    }

    /// <summary>
    /// An entity a client message names (<see cref="IEventMessageContext.GetMessageEntity"/>): its name, its sex (null when
    /// not known: a monster, a fixed model) and whether its name takes "the" (a monster's does, a player's does not).
    /// </summary>
    public readonly record struct MessageEntity(string Name, bool? IsFemale = null, bool TakesArticle = false)
    {
        /// <summary>
        /// An entity's sex from its race look's race byte (riding above the face model: 1/2 Hume, 3/4 Elvaan, 5/6 Tarutaru
        /// male/female, 7 Mithra, 8 Galka), or null for a fixed model (most monsters) or before the look is known.
        /// </summary>
        public static bool? SexOf(Gordian.Core.World.WorldEntity? entity)
        {
            if (entity == null || entity.Appearance.ModelId != 0) return null;
            return ((entity.Appearance.FaceModel >> 8) & 0xFF) switch
            {
                1 or 3 or 5 or 8 => false,
                2 or 4 or 6 or 7 => true,
                _ => null,
            };
        }
    }

    /// <summary>
    /// Turns a decoded dialog message into log lines, and a query into its comment lines and options, with the
    /// codes substituted from an <see cref="IEventMessageContext"/>.
    /// A 0x01 name block's first value is the index of the number parameter that holds the thing's id (LandSandBoat
    /// sends the item id as the first parameter of ITEM_OBTAINED, whose text names item parameter 0).
    /// </summary>
    public static class EventMessageFormatter
    {
        /// <summary>The item kind byte of a 0x01 name block.</summary>
        public const byte ItemKind = (byte)'#';
        /// <summary>An item's singular log name ("pile of chocobo bedding"), after an article (0x01 kind 0x24).</summary>
        public const byte ItemLogNameKind = 0x24;
        /// <summary>An item's plural log name ("piles of chocobo bedding", 0x01 kind 0x25).</summary>
        public const byte ItemPluralKind = 0x25;
        public const byte KeyItemKind = (byte)'3';
        /// <summary>A key item's plural name ("traverser stones", 0x01 kind 0x35).</summary>
        public const byte KeyItemPluralKind = (byte)'5';
        public const byte ZoneKind = (byte)'8';
        /// <summary>A weather's noun by weather id ("rain", "dust storms": 0x01 kind 0x18 of the forecast lines).</summary>
        public const byte WeatherKind = 0x18;
        /// <summary>A weather's adjective by weather id ("rainy", "windy": 0x01 kind 0x17, the forecast lines' "will be ...").</summary>
        public const byte WeatherAdjectiveKind = 0x17;
        /// <summary>A status effect's name by status id (0x01 kind 0x13 of the basic-message table: "gains the effect of ...").</summary>
        public const byte StatusKind = 0x13;
        /// <summary>A status effect's adjective by status id (0x01 kind 0x14: "is no longer ...").</summary>
        public const byte StatusAdjectiveKind = 0x14;

        /// <summary>
        /// A Unity leader's name (0x01 kind 0x89; value 1-11 = Pieuje ... Sylvie, d_msg ROM/165/61 rows 419-429). Unity
        /// messages (file 7039) open with it; retail shows it as the line's speaker, <c>{Yoran-Oran} ...</c>.
        /// </summary>
        public const byte UnityLeaderKind = 0x89;

        /// <summary>
        /// A Trust's line by message id (0x01 kind 0x88): the Trust message table, <c>ROM/311/74</c> row = id (#815). Basic
        /// message 711, "({entity 0}) {88 number 0}", is how a Trust speaks to its party; retail prints Kupipi's summon line
        /// (id 201) as "(Kupipi) You can entrust e～verything to the meticulous Kupipi!" (retail client on local
        /// LandSandBoat, 2026-12-06).
        /// </summary>
        public const byte TrustMessageKind = 0x88;

        /// <summary>
        /// The name in an event name slot (0x01 kind 0x84, <see cref="IEventMessageContext.GetNameSlot"/>): the raised
        /// chocobo's name in the chocobo raising lines ("Lately, {84} has been making an awful fuss at night.", Bastok Mines
        /// 13187; #1009, #1042). The trainers' events copy event string 0 (LandSandBoat sends the chocobo's full name there,
        /// <c>startEventString(509, fullName, ...)</c> in <c>xi.chocoboRaising.onTrigger</c>, <c>scripts/globals/hobbies/chocobo_raising/event_playout.lua</c>;
        /// "Chocobo" while it is unnamed) into slot 0 with opcode 0xC3 when they start, and the tags name slot 0; later
        /// slots hold other names (a rival's). <b>Beyond xi-tools:</b> its kind list does not name 0x84.
        /// </summary>
        public const byte NameSlotKind = 0x84;

        /// <summary>A merit's name by number (0x7F 0xB0: the merit id / 2, as LandSandBoat's S2C 0x029 carries it).</summary>
        public const byte MeritKind = 0xB0;

        /// <summary>A job point category's name by number (0x7F 0xB1: job x 32 + k).</summary>
        public const byte JobPointKind = 0xB1;

        /// <summary>
        /// A Records of Eminence objective's name by objective id: 0x01 kind 0x41 in the basic-message table (messages 697,
        /// 704, 705), kind 0x40 in the zone tables (402 lines, every one naming an objective; Rabao 11914 "Y-you have yet
        /// to complete the Records of Eminence objective ...?").
        /// </summary>
        public const byte RoeObjectiveKind = (byte)'A';

        /// <summary>The 0x01 kind with no value (01 01 01) that stands for the article of the item tag after it.</summary>
        public const byte ArticleKind = 0x01;

        /// <summary>The 0x01 kind with no value (01 01 10) naming message entity 0; 0x11 names entity 1.</summary>
        public const byte MessageEntityKind = 0x10;

        /// <summary>The Vana'diel epoch the date codes count from: 2001-12-31 15:00 UTC (2002-01-01 00:00 JST).</summary>
        private static readonly DateTimeOffset VanadielEpochUtc = new(2001, 12, 31, 15, 0, 0, TimeSpan.Zero);

        /// <summary>Every line of the message (choices included, one per line).</summary>
        public static List<string> FormatLines(EventMessage message, IEventMessageContext context) => Texts(FormatRichLines(message, context));

        /// <summary><see cref="FormatLines"/> with each line's styled runs (#633).</summary>
        public static List<ChatLogText> FormatRichLines(EventMessage message, IEventMessageContext context)
        {
            var (comments, choices) = FormatRichQuery(message, context, null);
            comments.AddRange(choices);
            return comments;
        }

        private static List<string> Texts(List<ChatLogText> lines)
        {
            var texts = new List<string>(lines.Count);
            foreach (var line in lines) texts.Add(line.Text);
            return texts;
        }

        /// <summary>
        /// The lines before the choice list, and the choices (empty without a 0x0B code), each with its styled runs
        /// (<see cref="FormatRichQuery"/>) and the item it names: the id of its first item tag (kinds 0x23-0x2A), 0 for a choice
        /// that names none (#1033: the Sparks exchange's rows, which the item info window describes). A key item's name is put
        /// in quote marks, which take its colour: retail's elite training list (West Ronfaure Field Manual, zone message 11485,
        /// 2026-12-09, #814) draws "Elite Training: Introduction"(100) so, its key item tags (<c>01 05 33</c>) lavender between
        /// quote glyphs, where the log writes the same tag ("Obtained key item: ...") without quotes. The glyphs are drawn as
        /// <c>"</c> (PROVISIONAL, as for the client's 87 B2 / 87 B3 quotes).
        /// </summary>
        public static (List<ChatLogText> Comments, List<(ChatLogText Text, ushort ItemId)> Choices) FormatQueryOptions(EventMessage message,
            IEventMessageContext context)
        {
            var items = new List<ushort>();
            var (comments, choices) = FormatRichQuery(message, context, items, quoteKeyItems: true);
            var options = new List<(ChatLogText, ushort)>(choices.Count);
            for (int i = 0; i < choices.Count; i++) options.Add((choices[i], items[i]));
            return (comments, options);
        }

        /// <summary>
        /// The lines before the choice list, and the choices (empty without a 0x0B code), each with its styled runs (#633): the
        /// text a <c>1F c</c> colour code or a <c>1E n</c> highlight covers, and every substitution tagged with what it is (an
        /// item, a key item, a spell, an ability, a name, a number; <see cref="ChatLogRunCategory"/>), each with its colour from
        /// <see cref="StockUiTextColors"/>. A colour code holds until the next one, across the message's line breaks; a
        /// highlight until <c>1E 01</c>. <paramref name="choiceItems"/>, when given, gets each choice's item id.
        /// </summary>
        private static (List<ChatLogText> Comments, List<ChatLogText> Choices) FormatRichQuery(EventMessage message, IEventMessageContext context,
            List<ushort>? choiceItems, bool quoteKeyItems = false)
        {
            var comments = new List<ChatLogText>();
            var choices = new List<ChatLogText>();
            var line = new StringBuilder();
            var runs = new List<ChatLogRun>();
            bool inChoices = false;
            int caseMode = 0;
            byte? colourCode = null, highlight = null;
            ushort lineItem = 0;

            void Flush()
            {
                var text = new ChatLogText(line.ToString(), runs.ToArray());
                line.Clear();
                runs.Clear();
                if (inChoices)
                {
                    choices.Add(text);
                    choiceItems?.Add(lineItem);
                }
                else if (text.Text.Length > 0 || comments.Count > 0) comments.Add(text);
                lineItem = 0;
            }

            // Text in the current colour code / highlight, or a substitution of a category (its own colour first).
            void Append(string text, ChatLogRunCategory category = ChatLogRunCategory.None)
            {
                if (string.IsNullOrEmpty(text)) return;
                int start = line.Length;
                line.Append(text);
                var (runCategory, code) = category != ChatLogRunCategory.None && StockUiTextColors.ForCategory(category) != null ? (category, (byte)0)
                    : highlight is { } h ? (ChatLogRunCategory.Highlight, h)
                    : colourCode is { } c ? (ChatLogRunCategory.Code, c)
                    : (category, (byte)0);
                if (runCategory == ChatLogRunCategory.None) return;
                var run = new ChatLogRun(start, text.Length, Color: StockUiTextColors.Resolve(runCategory, code), Category: runCategory, Code: code,
                    FontColor: runCategory == ChatLogRunCategory.Code ? StockUiTextColors.FontColorForCode(code) : null);
                if (runs.Count > 0 && runs[^1] is var last && last.End == start && last with { Length = run.Length, Start = run.Start } == run)
                {
                    runs[^1] = last with { Length = last.Length + run.Length };
                }
                else
                {
                    runs.Add(run);
                }
            }

            // A substitution, capitalised when a 0x7F 0x80 1 code stands before it.
            void Substitute(string text, ChatLogRunCategory category = ChatLogRunCategory.None)
            {
                if (caseMode == 1 && text.Length > 0) text = char.ToUpperInvariant(text[0]) + text.Substring(1);
                caseMode = 0;
                if (quoteKeyItems && category == ChatLogRunCategory.KeyItem && text.Length > 0) text = $"\"{text}\"";
                Append(text, category);
            }

            var segments = message.Segments;
            for (int s = 0; s < segments.Count; s++)
            {
                var segment = segments[s];
                switch (segment.Kind)
                {
                    case EventMessageSegmentKind.Text:
                        Append(HalfWidthParentheses(segment.Text));
                        break;
                    case EventMessageSegmentKind.LineBreak:
                        Flush();
                        break;
                    case EventMessageSegmentKind.ChoicesStart:
                        if (line.Length > 0) Flush();
                        inChoices = true;
                        break;
                    case EventMessageSegmentKind.Colour:
                        // 1F c: the text after it is drawn in colour c. 1F 01 is the reset seen after the inline uses.
                        colourCode = segment.Argument is > 0 and not 0x01 ? (byte)segment.Argument : null;
                        break;
                    case EventMessageSegmentKind.Unknown when segment.Code == HighlightCode:
                        // 1E n: 1E 05 ... 1E 01 around a word of a dialog line ("Your 1E 05 EF Badge 1E 01 vanishes!").
                        highlight = segment.Argument is > 1 and < 0x100 ? (byte)segment.Argument : null;
                        break;
                    case EventMessageSegmentKind.Number:
                        Substitute(FormatNumber(segment.Code, context.GetNumber(segment.Argument)), ChatLogRunCategory.Number);
                        break;
                    case EventMessageSegmentKind.DateField:
                        Substitute(FormatDateField(segment.Code, context.GetNumber(segment.Argument), context.TimeZone), ChatLogRunCategory.Number);
                        break;
                    case EventMessageSegmentKind.Name:
                        if (segment.Code == ArticleKind && segment.Values is not { Count: > 0 }
                            || (segment.Code == 0x04 && context.CountOneIsArticle && segment.Values is { Count: > 0 } countValues && context.GetNumber(countValues[0]) == 1))
                        {
                            Substitute(Article(segments, s, context));
                        }
                        else
                        {
                            var category = NameCategory(segment);
                            if (category == ChatLogRunCategory.Item && lineItem == 0) lineItem = ItemIdOf(segment, context);
                            Substitute(FormatName(segment, context), category);
                        }
                        break;
                    case EventMessageSegmentKind.Selector:
                    {
                        var alternatives = segment.Alternatives;
                        if (alternatives is { Count: > 0 })
                        {
                            int number = context.GetNumber(segment.Argument);
                            // 0x7F 0x92 / 0x86 "[singular/plural]": the first when the number is 1 (xi-tools docs/events/authoring.md).
                            // 0x7F 0x87 n "[hits/hit]": the form for one entity, the only kind a message entity is here.
                            int pick = segment.Code is 0x92 or 0x86 ? (number == 1 ? 0 : 1) : segment.Code == 0x87 ? 0 : number;
                            Substitute(alternatives[Math.Clamp(pick, 0, alternatives.Count - 1)]);
                        }
                        break;
                    }
                    case EventMessageSegmentKind.NameSlotSelector when segment.Alternatives is { Count: > 0 } slotWords:
                        // 0x01 kind 0x85 "[male/female]": by the name slot's value, as 0x0C picks (#1042); the list as written
                        // when the slot is not filled.
                        Substitute(context.GetNameSlot(segment.Argument) is { } nameSlot
                            ? slotWords[Math.Clamp(nameSlot.Value, 0, slotWords.Count - 1)]
                            : $"[{string.Join('/', slotWords)}]");
                        break;
                    case EventMessageSegmentKind.GenderSelector when segment.Alternatives is { Count: >= 2 } words:
                        Substitute(context.PlayerIsFemale is bool female ? words[female ? 1 : 0] : $"[{string.Join('/', words)}]");
                        break;
                    case EventMessageSegmentKind.EntityGenderSelector when segment.Alternatives is { Count: >= 2 } words:
                        Substitute(context.GetMessageEntity(segment.Argument)?.IsFemale is bool isFemale
                            ? words[isFemale ? 1 : 0]
                            : $"[{string.Join('/', words)}]");
                        break;
                    case EventMessageSegmentKind.ArticleSelector when segment.Alternatives is { Count: >= 2 } articles:
                        // No entity, or one without an article: the second word (empty in "[the /]").
                        Append(context.GetMessageEntity(segment.Argument) is { TakesArticle: true } ? articles[0] : articles[1]);
                        break;
                    case EventMessageSegmentKind.Heading:
                        Substitute(context.Heading ?? string.Empty);
                        break;
                    case EventMessageSegmentKind.Unknown when segment.Code == 0x84:
                        Append(context.ModifierText);
                        break;
                    case EventMessageSegmentKind.ActionName:
                    {
                        int action = context.GetNumber(segment.Argument);
                        Substitute(context.ResolveActionName(segment.Code, action) ?? context.ResolveName(segment.Code, action) ?? string.Empty,
                            segment.Code switch { 0x10 => ChatLogRunCategory.Spell, 0x16 or 0x8F => ChatLogRunCategory.Ability, _ => ChatLogRunCategory.None });
                        break;
                    }
                    case EventMessageSegmentKind.PlayerName:
                        Substitute(context.PlayerName, ChatLogRunCategory.Name);
                        break;
                    case EventMessageSegmentKind.NpcName:
                        Substitute(context.NpcName, ChatLogRunCategory.Name);
                        break;
                    case EventMessageSegmentKind.EntityName:
                    {
                        string? name = segment.Code switch
                        {
                            0x19 => context.GetEntityName(segment.Argument),
                            0x18 => context.GetEntityNameById(unchecked((uint)context.GetNumber(segment.Argument))),
                            _ => null, // 0x7F 0x93: whose name is not known
                        };
                        Substitute(name ?? string.Empty, ChatLogRunCategory.Name);
                        break;
                    }
                    case EventMessageSegmentKind.EventString:
                        Substitute(context.GetEventString(segment.Argument) ?? string.Empty);
                        break;
                    case EventMessageSegmentKind.CaseMode:
                        caseMode = segment.Argument;
                        break;
                }
            }
            if (line.Length > 0 || (inChoices && choices.Count == 0)) Flush();
            // Trailing empty lines (a prompt after a line break) are not rows.
            while (comments.Count > 0 && comments[^1].Text.Length == 0) comments.RemoveAt(comments.Count - 1);
            while (choices.Count > 0 && choices[^1].Text.Length == 0)
            {
                choices.RemoveAt(choices.Count - 1);
                choiceItems?.RemoveAt(choiceItems.Count - 1);
            }
            return (comments, choices);
        }

        /// <summary>The value of a 0x01 tag that holds the id it names: the second for the counted kinds 0x29 / 0x2A (count, item), else the first.</summary>
        private static int IdValueIndex(in EventMessageSegment segment) => segment.Code is 0x29 or 0x2A && segment.Values is { Count: >= 2 } ? 1 : 0;

        /// <summary>The item an item tag names (<see cref="IdValueIndex"/>), 0 for none.</summary>
        private static ushort ItemIdOf(in EventMessageSegment segment, IEventMessageContext context)
        {
            var values = segment.Values;
            if (values is not { Count: > 0 }) return 0;
            int id = context.GetNumber(values[IdValueIndex(segment)]);
            return id is > 0 and <= ushort.MaxValue ? (ushort)id : (ushort)0;
        }

        /// <summary>The in-line highlight code (<c>1E n</c>; xi-tools gives it one argument byte).</summary>
        public const byte HighlightCode = 0x1E;

        /// <summary>What a 0x01 tag names (<see cref="ChatLogRunCategory"/>), which picks its run's colour.</summary>
        private static ChatLogRunCategory NameCategory(in EventMessageSegment segment) => segment.Code switch
        {
            >= 0x23 and <= 0x2A => ChatLogRunCategory.Item,
            0x33 or 0x35 or 0x36 => ChatLogRunCategory.KeyItem,
            0x03 or 0x04 => ChatLogRunCategory.Number,
            MessageEntityKind or MessageEntityKind + 1 when segment.Values is not { Count: > 0 } => ChatLogRunCategory.Name,
            _ => ChatLogRunCategory.None,
        };

        /// <summary>
        /// The full-width parentheses of the event text (CP932 0x8169 / 0x816A) as the stock fonts show them: the home point
        /// list's "Teleport where?（Northern San d'Oria）" is "Teleport where? (Northern San d'Oria)" in retail (round 1 of
        /// #168, maintainer's capture): the full-width cell's blank left half reads as a space.
        /// </summary>
        public static string HalfWidthParentheses(string text) =>
            text.IndexOf('（') < 0 && text.IndexOf('）') < 0 ? text : text.Replace("（", " (").Replace("）", ")");

        /// <summary>
        /// A number as its code writes it: 0x0A plain, 0x94 two digits ("{0A 00}:{7F 94 01}" is a clock time), 0x99 four
        /// digits, 0x95 hexadecimal (upper case), 0x96 binary. The forms follow xi-tools' names for the codes
        /// (TWO_DIGIT_VALUE, FOUR_DIGIT_VALUE, HEX_VALUE, BINARY_VALUE) and the corpus lines that use them. The
        /// basic-message table (file 7027) adds 0x9B, the number in tenths ("skill rises {7F 9B 01} points", retail
        /// "rises 0.1 points"), and 0xB4, an amount of gil with thousands separators ("obtains {7F B4 00}.", retail "obtains
        /// 300 gil."; the Auction House's bid line, system message 177 / 188, retail "You buy the 12 fire crystals for 1,080
        /// gil.", local LSB 2026-12-08, #947), and 0x14, seconds as a time, hours unpadded ("Time left: ({14 00})", retail
        /// "Time left: (0:03:25)" for 205 s, local LSB 2026-12-11, #1119).
        /// </summary>
        public static string FormatNumber(byte code, int value) => code switch
        {
            0x14 => FormatTime(value),
            0x94 => value.ToString("D2", CultureInfo.InvariantCulture),
            0x99 => value.ToString("D4", CultureInfo.InvariantCulture),
            0x95 => value.ToString("X", CultureInfo.InvariantCulture),
            0x96 => Convert.ToString(value, 2),
            0x9B => (value < 0 ? "-" : string.Empty) + (Math.Abs((long)value) / 10).ToString(CultureInfo.InvariantCulture) + "."
                    + (Math.Abs((long)value) % 10).ToString(CultureInfo.InvariantCulture),
            0xB4 => value.ToString("N0", CultureInfo.InvariantCulture) + " gil",
            _ => value.ToString(CultureInfo.InvariantCulture),
        };

        private static string FormatTime(int seconds)
        {
            var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
            return string.Create(CultureInfo.InvariantCulture, $"{(int)time.TotalHours}:{time.Minutes:D2}:{time.Seconds:D2}");
        }

        /// <summary>
        /// One field of a date held as seconds since the Vana'diel epoch, 2001-12-31 15:00 UTC (LandSandBoat sends the
        /// Mog Locker lease end that way), shown in the player's local time zone <paramref name="zone"/> (local time when
        /// null). Confirmed against retail on 2026-10-03: the Mog Garden lease line (zone 280, message 7538, which
        /// LandSandBoat's Green Thumb Moogle sends: "A1/A2/A0 at A3:A9:AA (Earth Time)") with 781790400 reads
        /// "10/9/2026 at 20:00:00" on a US Pacific (UTC-7) machine. So 0xA0 is the year, 0xA1 the month, 0xA2 the day,
        /// 0xA3-0xA5 hour, minute, second, unpadded; 0xA6-0xAA month, day, hour, minute, second with two digits (0xA9 /
        /// 0xAA confirmed, 0xA4-0xA8 corpus readings only). The order is the message's own: the city lease lines write
        /// "A0/A1/A2" (year first).
        /// </summary>
        public static string FormatDateField(byte code, int seconds, TimeZoneInfo? zone = null)
        {
            var utc = VanadielEpochUtc.AddSeconds(seconds);
            var date = TimeZoneInfo.ConvertTime(utc, zone ?? TimeZoneInfo.Local);
            return code switch
            {
                0xA0 => date.Year.ToString(CultureInfo.InvariantCulture),
                0xA1 => date.Month.ToString(CultureInfo.InvariantCulture),
                0xA2 => date.Day.ToString(CultureInfo.InvariantCulture),
                0xA3 => date.Hour.ToString(CultureInfo.InvariantCulture),
                0xA4 => date.Minute.ToString(CultureInfo.InvariantCulture),
                0xA5 => date.Second.ToString(CultureInfo.InvariantCulture),
                0xA6 => date.Month.ToString("D2", CultureInfo.InvariantCulture),
                0xA7 => date.Day.ToString("D2", CultureInfo.InvariantCulture),
                0xA8 => date.Hour.ToString("D2", CultureInfo.InvariantCulture),
                0xA9 => date.Minute.ToString("D2", CultureInfo.InvariantCulture),
                0xAA => date.Second.ToString("D2", CultureInfo.InvariantCulture),
                _ => string.Empty,
            };
        }

        /// <summary>
        /// The text of a 0x01 tag. Item kinds 0x23-0x2A (xi-tools docs/dialog/format.md): 0x23, 0x24, 0x26 and 0x27 the item's
        /// singular log name (0x23 too, as retail prints it, #1033; xi-tools calls 0x23 the name), 0x25 and 0x28 its plural log
        /// name (0x28 as retail prints it, #1249), 0x29 / 0x2A (two values: count parameter, item
        /// parameter) the singular or plural log name by the count; 0x03 / 0x04 a number; 0x33 / 0x36 a key item's name,
        /// 0x35 its plural; 0x37 / 0x38 a zone's name; 0x17 a weather's adjective, 0x18 its noun; 0x40 / 0x41 a Records of
        /// Eminence objective's name; 0x84 the name in the event name slot the value names (the raised chocobo's name); 0x88 a Trust's
        /// line. Others, and names the context cannot resolve, print as &lt;kind id&gt;.
        /// </summary>
        private static string FormatName(EventMessageSegment segment, IEventMessageContext context)
        {
            var values = segment.Values;
            byte kind = segment.Code;
            // 0x10 / 0x11 with no value: message entity 0 / 1 (the emote table's caster and target).
            if (kind is MessageEntityKind or MessageEntityKind + 1 && values is not { Count: > 0 })
            {
                return context.GetMessageEntity(kind - MessageEntityKind)?.Name ?? string.Empty;
            }
            if (kind == NameSlotKind)
            {
                int index = values is { Count: > 0 } ? values[0] : 0;
                // A slot no 0xC3 filled: the event string of that number, the chocobo's name in LandSandBoat's trainer events.
                return context.GetNameSlot(index)?.Name ?? context.GetEventString(index) ?? $"<{kind:X2}:{index}>";
            }
            int first = values is { Count: > 0 } ? context.GetNumber(values[0]) : 0;
            int id = values is { Count: > 0 } ? context.GetNumber(values[IdValueIndex(segment)]) : 0;
            byte resolveAs = kind;
            switch (kind)
            {
                case 0x03:
                case 0x04:
                    return first.ToString(CultureInfo.InvariantCulture);
                case 0x26:
                case 0x27:
                    resolveAs = ItemLogNameKind;
                    break;
                case 0x28:
                    // "You don't have any 0x28." (system message 39): retail prints the plural there (#1249).
                    resolveAs = ItemPluralKind;
                    break;
                case 0x29:
                case 0x2A:
                    if (values is { Count: >= 2 })
                    {
                        resolveAs = first == 1 ? ItemLogNameKind : ItemPluralKind;
                    }
                    else
                    {
                        resolveAs = ItemLogNameKind;
                    }
                    break;
                case 0x36:
                    resolveAs = KeyItemKind;
                    break;
                case 0x37:
                    resolveAs = ZoneKind;
                    break;
                case 0x40:
                    resolveAs = RoeObjectiveKind;
                    break;
            }
            // A kind that is not a printable character (0x17, 0x84...) shows as hex, never as a control character.
            return context.ResolveName(resolveAs, id) ?? (kind is >= 0x20 and < 0x7F ? $"<{(char)kind}{id}>" : $"<{kind:X2}:{id}>");
        }

        /// <summary>
        /// The article an 01 01 01 tag stands for: "a" or "an" by the first letter of the item tag that follows it ("You
        /// dig up 01 01 01 &lt;0x24 item&gt;" = "You dig up a chunk of copper ore"), the rule retail's shop lines follow
        /// (<see cref="Ui.StockUiShop.DescribeCount"/>). "a" when no item follows or its name is not known.
        /// </summary>
        private static string Article(IReadOnlyList<EventMessageSegment> segments, int index, IEventMessageContext context)
        {
            for (int s = index + 1; s < segments.Count; s++)
            {
                var next = segments[s];
                if (next.Kind == EventMessageSegmentKind.LineBreak) break;
                if (next.Kind != EventMessageSegmentKind.Name) continue;
                if (next.Code is < 0x23 or > 0x2A) break;
                string name = FormatName(next, context);
                bool vowel = name.Length > 0 && "aeiouAEIOU".IndexOf(name[0]) >= 0;
                return vowel ? "an" : "a";
            }
            return "a";
        }
    }

    /// <summary>
    /// A context with fixed numbers, for messages that carry everything they show: the zone messages (0x036 / 0x02A /
    /// 0x027 / 0x043 / 0x03B), the system messages (0x053) and the emote lines (0x05A). <see cref="Strings"/>,
    /// <see cref="Entities"/> and <see cref="HeadingText"/> are set by the messages that have them.
    /// </summary>
    public sealed class SimpleMessageContext : IEventMessageContext
    {
        /// <summary>The string parameters of the 0x1C codes (0x027's names, 0x043's name), or null.</summary>
        public IReadOnlyList<string>? Strings { get; init; }

        /// <summary>The message entities (0 caster, 1 target) of the 0x01 kinds 0x10 / 0x11, or null.</summary>
        public IReadOnlyList<MessageEntity?>? Entities { get; init; }

        /// <summary>The compass direction of the 0x1D code, or null.</summary>
        public string? HeadingText { get; init; }

        /// <summary>The event name slots the 0x01 kinds 0x84 / 0x85 read, or null.</summary>
        public IReadOnlyList<EventNameSlot>? NameSlots { get; init; }

        public EventNameSlot? GetNameSlot(int index) =>
            NameSlots != null && index >= 0 && index < NameSlots.Count && NameSlots[index].IsFilled ? NameSlots[index] : null;

        public string? GetEventString(int index) =>
            Strings != null && index >= 0 && index < Strings.Count && !string.IsNullOrEmpty(Strings[index]) ? Strings[index] : null;

        public MessageEntity? GetMessageEntity(int slot) => Entities != null && slot >= 0 && slot < Entities.Count ? Entities[slot] : null;

        public string? Heading => HeadingText;

        /// <summary>A 0x04 number code that prints 1 prints "a" / "an" (<see cref="IEventMessageContext.CountOneIsArticle"/>).</summary>
        public bool CountOneIsArticle { get; init; }

        /// <summary>Names the action-name codes (code, id), or null (<see cref="IEventMessageContext.ResolveActionName"/>).</summary>
        public Func<byte, int, string?>? ActionNames { get; init; }

        public string? ResolveActionName(byte code, int id) => ActionNames?.Invoke(code, id);

        /// <summary>The 0x7F 0x84 modifier text (<see cref="IEventMessageContext.ModifierText"/>).</summary>
        public string ModifierText { get; init; } = string.Empty;

        private readonly IReadOnlyList<int> _numbers;
        private readonly Func<int, string?>? _partyMemberName;
        private readonly Func<uint, string?>? _entityNameById;

        public SimpleMessageContext(IReadOnlyList<int>? numbers = null, string playerName = "", string npcName = "",
            Func<byte, int, string?>? resolveName = null, Func<int, string?>? partyMemberName = null,
            Func<uint, string?>? entityNameById = null, TimeZoneInfo? timeZone = null)
        {
            TimeZone = timeZone ?? TimeZoneInfo.Local;
            _numbers = numbers ?? Array.Empty<int>();
            PlayerName = playerName;
            NpcName = npcName;
            ResolveNameFunc = resolveName;
            _partyMemberName = partyMemberName;
            _entityNameById = entityNameById;
        }

        public Func<byte, int, string?>? ResolveNameFunc { get; }
        public TimeZoneInfo TimeZone { get; }
        public string PlayerName { get; }
        public string NpcName { get; }
        public int GetNumber(int index) => index >= 0 && index < _numbers.Count ? _numbers[index] : 0;
        public string? GetEntityName(int index) => _partyMemberName?.Invoke(index);
        public string? GetEntityNameById(uint serverId) => _entityNameById?.Invoke(serverId);
        public string? ResolveName(byte kind, int id) => ResolveNameFunc?.Invoke(kind, id);
    }
}
