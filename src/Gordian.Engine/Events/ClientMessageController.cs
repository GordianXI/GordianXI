// src/Gordian.Engine/Events/ClientMessageController.cs
using System;
using System.Collections.Generic;
using Gordian.Core.Animation;
using Gordian.Core.Diagnostics;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;
using Gordian.Engine.Animation;
using Gordian.Engine.Ui;
using Gordian.Core.World;

namespace Gordian.Engine.Events
{
    /// <summary>
    /// Prints the messages the client's own tables hold (<see cref="ClientMessageTables"/>) and plays the emotes of
    /// everyone in range:
    /// <list type="bullet">
    /// <item>S2C 0x053 system messages: the system message table's text with the packet's two numbers, to the log's
    /// system channel.</item>
    /// <item>S2C 0x05A emotes, our own included (the server echoes C2S 0x05D to everyone in range and to us): the emote
    /// table's line ("Name waves to Target.") to the emote channel unless the mode is motion-only, and the race's emote
    /// motion on the caster (<see cref="EmoteMotion.PlayerMotion"/>; a job emote with its particles) unless the mode is
    /// text-only.</item>
    /// </list>
    /// Handlers run on the network thread: the log and the animation queue are thread-safe, and the DATs are read once.
    /// </summary>
    public sealed class ClientMessageController
    {
        private readonly ClientMessageTables _tables;
        private readonly Func<int, byte[]?>? _fileLoader;
        private readonly ActionMotionLibrary _library;
        private readonly object _bankSync = new();
        private readonly Dictionary<(CharacterRace Race, int Slot), EventMotionBank?> _emoteBanks = new();

        private WorldState? _world;
        private LocalPlayerState? _player;
        private StockUiChat? _chat;
        private Func<string> _playerName = () => string.Empty;

        /// <summary>
        /// A controller reading its tables through <paramref name="tables"/> (default: the app's file-id loader), the emote
        /// motions through <paramref name="fileLoader"/> (default: <see cref="ZoneDatLoader.Load"/>) and the job emotes
        /// through <paramref name="library"/> (default: <see cref="ActionMotionLibrary.Shared"/>).
        /// </summary>
        public ClientMessageController(ClientMessageTables? tables = null, Func<int, byte[]?>? fileLoader = null, ActionMotionLibrary? library = null)
        {
            _tables = tables ?? new ClientMessageTables();
            _fileLoader = fileLoader;
            _library = library ?? ActionMotionLibrary.Shared;
        }

        /// <summary>Looks an item up (the session's item table), for the weapon <c>/hurray</c> draws; null plays the unarmed one.</summary>
        public Func<ushort, ItemRecord?>? ItemLookup { get; set; }

        /// <summary>Resolves the names of the items a message names, instead of <see cref="EventDialogController.NameResolver"/> (tests).</summary>
        public Func<byte, int, string?>? NameResolver { get; set; }

        /// <summary>Subscribes to a session's system messages and emotes.</summary>
        public void Attach(PlayerCommandState commands, WorldState world, LocalPlayerState player, StockUiChat chat, Func<string> playerName)
        {
            ArgumentNullException.ThrowIfNull(commands);
            _world = world ?? throw new ArgumentNullException(nameof(world));
            _player = player ?? throw new ArgumentNullException(nameof(player));
            _chat = chat ?? throw new ArgumentNullException(nameof(chat));
            _playerName = playerName ?? throw new ArgumentNullException(nameof(playerName));
            commands.SystemMessageReceived += OnSystemMessage;
            commands.EmotePerformed += OnEmote;
        }

        #region System messages (S2C 0x053)

        /// <summary>The lines of a system message, or the standard message text when the table is not available.</summary>
        public IReadOnlyList<string> FormatSystemMessage(SystemMessageInfo message) => FormatSystemMessageRich(message).ConvertAll(l => l.Text);

        /// <summary>
        /// <see cref="FormatSystemMessage"/> with each line's styled runs (the table's colour codes, #633). The packet carries
        /// no names, so string parameter 0 (the table's <c>1C 00</c>) is the player's own name: message 19, LSB's
        /// <c>OBTAINS_GIL</c> for a treasure chest's gil, is "{string0} obtains {gil}." and retail prints the player's name
        /// there (#1421). Messages 24-26 use <c>1C 00</c> for another player's name, but those are the trade lines, which the
        /// trade window prints from S2C 0x021 / 0x022, not from this packet.
        /// </summary>
        public List<ChatLogText> FormatSystemMessageRich(SystemMessageInfo message)
        {
            var decoded = _tables.SystemMessages?.GetMessage(message.MessageId);
            if (decoded == null)
            {
                // No DAT (tests, a broken install): the few standard texts the client knows, else the id.
                return new List<ChatLogText> { ChatLogText.Plain(StandardMessages.TryGetMessage(message.MessageId, out string known) ? known : $"Msg#{message.MessageId}") };
            }
            string playerName = _playerName();
            var context = new SimpleMessageContext(new[] { unchecked((int)message.Para), unchecked((int)message.Para2) }, playerName, string.Empty,
                EventDialogController.NameResolver)
            {
                Strings = new[] { playerName },
            };
            return EventMessageFormatter.FormatRichLines(decoded, context);
        }

        /// <summary>
        /// The lines of system message <paramref name="messageId"/> of the client's own table (ROM/27/76, file id 7031) with
        /// the given number parameters (and string parameters, e.g. a crafter's name as string 2), as the message
        /// codes ask for them: items by id, a count of 1 as "a" / "an". Null when the table or the message is not
        /// available, so the caller can fall back to its own text.
        /// </summary>
        public IReadOnlyList<string>? FormatTableMessage(int messageId, IReadOnlyList<int> numbers, IReadOnlyList<string>? strings = null) =>
            FormatTableMessageRich(messageId, numbers, strings)?.ConvertAll(l => l.Text);

        /// <summary>
        /// <see cref="FormatTableMessage"/> as one log line: the lines joined with a space and trimmed (a bid's answer, an
        /// S2C 0x009 message the client's short list does not know). Null when the table or the message is not available.
        /// </summary>
        public string? FormatTableLine(int messageId, IReadOnlyList<int> numbers, IReadOnlyList<string>? strings = null) =>
            FormatTableMessage(messageId, numbers, strings) is { } lines ? string.Join(" ", lines).Trim() : null;

        /// <summary><see cref="FormatTableMessage"/> with each line's styled runs (the item's name as an item run, #633).</summary>
        public List<ChatLogText>? FormatTableMessageRich(int messageId, IReadOnlyList<int> numbers, IReadOnlyList<string>? strings = null)
        {
            var decoded = _tables.SystemMessages?.GetMessage(messageId);
            if (decoded == null) return null;
            var context = new SimpleMessageContext(numbers, _playerName(), string.Empty, NameResolver ?? EventDialogController.NameResolver)
            {
                Strings = strings,
                CountOneIsArticle = true,
            };
            return EventMessageFormatter.FormatRichLines(decoded, context);
        }

        /// <summary>
        /// An S2C 0x009 message from the system message table: its parameters' numbers (<c>Para0</c>-<c>Para3</c>) and
        /// names (<c>string2</c> and <c>string3</c> as string parameters 2 and 3, the table's <c>1C 02</c> / <c>1C 03</c>:
        /// "{string2} examines you.", "Dice roll! {string2} rolls {string3}!"), and the colour code the message opens with.
        /// Null when the table or the message is not available.
        /// </summary>
        public StandardMessages.TableMessage? FormatSystemTableMessage(int messageId, SystemMessageParameters parameters)
        {
            var decoded = _tables.SystemMessages?.GetMessage(messageId);
            if (decoded == null) return null;
            var lines = FormatTableMessageRich(messageId, new[] { parameters.Para0, parameters.Para1, parameters.Para2, parameters.Para3 },
                new[] { string.Empty, string.Empty, parameters.String2, parameters.String3 });
            return lines == null ? null : new StandardMessages.TableMessage(lines, OpeningColourCode(decoded));
        }

        /// <summary>
        /// The colour code (<c>1F c</c>) system message <paramref name="messageId"/> opens with, which sets its line's colour
        /// (<see cref="StandardMessages.TableLine"/>); null when the table, the message or the code is not there.
        /// </summary>
        public byte? TableColourCode(int messageId) =>
            _tables.SystemMessages?.GetMessage(messageId) is { } decoded ? OpeningColourCode(decoded) : null;

        private static byte? OpeningColourCode(EventMessage message)
        {
            foreach (var segment in message.Segments)
            {
                if (segment.Kind == EventMessageSegmentKind.Colour) return segment.Argument is > 0 and < 0x100 ? (byte)segment.Argument : null;
                if (segment.Kind == EventMessageSegmentKind.Text && segment.Text.Length > 0) return null;
            }
            return null;
        }

        private void OnSystemMessage(SystemMessageInfo message)
        {
            var chat = _chat;
            if (chat == null) return;
            foreach (var line in FormatSystemMessageRich(message))
            {
                if (line.Text.Length > 0) chat.Log.Add(new ChatLogLine(ChatLogChannel.System, line, DateTime.Now));
            }
        }

        #endregion

        #region Emotes (S2C 0x05A)

        /// <summary>
        /// The log line of an emote: the emote table's message <c>2 * id</c> with a target, <c>2 * id + 1</c> without
        /// (<see cref="ClientMessageTables.EmoteMessageId"/>), with the caster and target as message entities 0 and 1.
        /// Empty when the table is missing or the emote has no line (the table's empty slots, e.g. ids 39-42).
        /// </summary>
        public IReadOnlyList<string> FormatEmote(EmoteEcho emote) => FormatEmoteRich(emote).ConvertAll(l => l.Text);

        /// <summary><see cref="FormatEmote"/> with each line's styled runs (#633).</summary>
        public List<ChatLogText> FormatEmoteRich(EmoteEcho emote)
        {
            var decoded = _tables.EmoteMessages?.GetMessage(ClientMessageTables.EmoteMessageId(emote.EmoteId, emote.HasTarget));
            if (decoded == null) return new List<ChatLogText>();
            var caster = FindEntity(emote.CasterId, emote.CasterIndex);
            var target = emote.HasTarget ? FindEntity(emote.TargetId, emote.TargetIndex) : null;
            var context = new SimpleMessageContext(null, _playerName(), string.Empty, EventDialogController.NameResolver)
            {
                Entities = new MessageEntity?[]
                {
                    Describe(emote.CasterId, caster),
                    emote.HasTarget ? Describe(emote.TargetId, target) : null,
                },
                HeadingText = caster != null ? CompassName(caster.Direction) : null,
            };
            return EventMessageFormatter.FormatRichLines(decoded, context);
        }

        private void OnEmote(EmoteEcho emote)
        {
            // Emotes ON hides every emote line, your own and the job emotes' too; the motion still plays. The "Job-specific
            // emote" row changes neither (retail client on local LSB, 2026-12-16, #1195).
            if (emote.ShowsText && _chat is { } chat && !chat.HidesOthers(ChatLogChannel.Emote))
            {
                foreach (var line in FormatEmoteRich(emote))
                {
                    if (line.Text.Length > 0) chat.Log.Add(new ChatLogLine(ChatLogChannel.Emote, line, DateTime.Now));
                }
            }
            if (emote.PlaysMotion) PlayEmoteMotion(emote);
        }

        /// <summary>
        /// Plays the emote's motion on the caster (<see cref="EmoteMotion.PlayerMotion"/>): a body-only emote as an event motion
        /// from the race's emote block, loaded once per race and slot; a job emote as a presentation (the body, its
        /// particles and its sounds toward the emote's target, as an action's presentation plays). <c>/hurray</c> picks its draw from the weapon
        /// in <c>Param</c> (an item id, XiPackets world/server/0x005A). Fixed-model entities and emotes retail plays no motion
        /// for play nothing. Returns whether a motion was queued.
        /// </summary>
        public bool PlayEmoteMotion(EmoteEcho emote)
        {
            var entity = FindEntity(emote.CasterId, emote.CasterIndex);
            if (entity == null) return false;
            var appearance = entity.DrawnAppearance;
            var race = (CharacterRace)((appearance.FaceModel >> 8) & 0xFF);
            if (appearance.ModelId > 0 || race == CharacterRace.Unknown) return false;
            int skill = emote.EmoteId == (ushort)EmoteId.Hurray && emote.Param != 0 ? ItemLookup?.Invoke(emote.Param)?.Skill ?? 0 : 0;
            if (EmoteMotion.PlayerMotion(emote.EmoteId, emote.Param, skill) is not { } motion) return false;
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (motion.IsPackage) return PlayPackage(entity, emote, race, motion, now);
            var bank = EmoteBank(race, motion);
            if (bank == null) return false;
            entity.Animation.AddEventMotionBank(bank);
            entity.Animation.EnqueueAction(new ActionRequest
            {
                ActorId = entity.ServerId,
                Motion = ActionMotion.EventMotion,
                Routine = EmoteMotion.PlayerRoutineName(motion),
                ReceivedTimestamp = now,
            });
            return true;
        }

        private bool PlayPackage(WorldEntity entity, EmoteEcho emote, CharacterRace race, EmoteMotion.PlayerEmoteMotion motion, long now)
        {
            int block = EmoteMotion.EmoteBlockFileId(race);
            if (block == 0) return false;
            var asset = _library.ResolveEmotePackage(block + motion.FileIndex, $"em{motion.Routine:D2}", block + EmoteMotion.WaistBlockOffset + motion.FileIndex);
            if (asset == null) return false;
            uint target = emote.HasTarget && FindEntity(emote.TargetId, emote.TargetIndex) is { } found ? found.ServerId : entity.ServerId;
            // As an action's presentation: the body plays the package's main, and the effect tracker starts its particles
            // and generator sounds from the request (ActionEffectTracker, ActionSoundTracker).
            entity.Animation.EnqueueAction(new ActionRequest
            {
                ActorId = entity.ServerId,
                Motion = ActionMotion.None,
                Asset = asset,
                TargetId = target,
                ReceivedTimestamp = now,
            });
            return true;
        }

        private EventMotionBank? EmoteBank(CharacterRace race, EmoteMotion.PlayerEmoteMotion motion)
        {
            lock (_bankSync)
            {
                if (_emoteBanks.TryGetValue((race, motion.Slot), out var cached)) return cached;
                EventMotionBank? bank = null;
                var loader = _fileLoader ?? ZoneDatLoader.Load;
                try
                {
                    bank = loader == null ? null : EmoteMotion.LoadPlayerBank(race, motion, loader);
                }
                catch (Exception ex)
                {
                    GordianLog.Warn(LogCategories.Emote, $"Emote slot {motion.Slot} of {race} could not be read: {ex.Message}");
                }
                // Not cached without a loader: the app sets it after the session starts.
                if (loader != null) _emoteBanks[(race, motion.Slot)] = bank;
                return bank;
            }
        }

        private WorldEntity? FindEntity(uint serverId, ushort index)
        {
            var world = _world;
            if (world == null) return null;
            if (serverId != 0 && world.TryGetByServerId(serverId, out var entity) && entity != null) return entity;
            return index != 0 && world.TryGetByTargetIndex(index, out entity) ? entity : null;
        }

        /// <summary>
        /// A message entity: the name (ours for our own id), the sex from a race look (null for fixed models), and the
        /// article (<see cref="WorldEntity.TakesArticle"/>: monsters and pets without the NamedFlag). PROVISIONAL: NPCs take
        /// none (retail's rule for them is not checked).
        /// </summary>
        private MessageEntity Describe(uint serverId, WorldEntity? entity)
        {
            bool self = _player != null && serverId != 0 && serverId == _player.ServerId;
            string name = self ? _playerName() : !string.IsNullOrEmpty(entity?.Name) ? entity!.Name : string.Empty;
            return new MessageEntity(name, MessageEntity.SexOf(entity), entity?.TakesArticle ?? false);
        }

        /// <summary>
        /// The compass point of a wire heading (0 east, 64 south, 128 west, 192 north, clockwise), for the 0x1D code of the
        /// untargeted <c>/point</c> line. PROVISIONAL: the words and the eight-point rounding are not checked against retail.
        /// </summary>
        public static string CompassName(byte direction) => ((direction + 16) / 32 % 8) switch
        {
            0 => "east",
            1 => "southeast",
            2 => "south",
            3 => "southwest",
            4 => "west",
            5 => "northwest",
            6 => "north",
            _ => "northeast",
        };

        #endregion
    }
}
