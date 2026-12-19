// src/Gordian.Engine/Ui/StockUiCombatLog.cs
using System.Collections.Generic;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Ui;

namespace Gordian.Engine.Ui
{
    /// <summary>What a combat line reports, as the Font Colors and Log pages group battle messages.</summary>
    public enum CombatLogEffect : byte
    {
        /// <summary>Anything else ("Standard battle messages").</summary>
        Standard,
        Recover,
        Lose,
        Beneficial,
        Detrimental,
        Resist,
        Evade,
        Casting,
        CallForHelp,
        /// <summary>Skill-ups (the Basic system messages row: its sample is a skill-up).</summary>
        SkillUp,
        /// <summary>
        /// Experience, limit points and levels: the Basic system messages row, retail's pale yellow (255, 255, 217-231) over
        /// the log, the row's (255, 255, 160) plus the backdrop (local LSB, #849).
        /// </summary>
        Experience,
        /// <summary>A monster check's result (<c>/check</c>): white in retail's log (local LSB, 2026-12-10, #1016).</summary>
        Check,
        /// <summary>
        /// "X uses &lt;ability&gt;.": battle messages 100 (a player's job ability), 101 (a monster's, such as a two-hour) and 115
        /// ("uses Berserk." with its effect line). White in retail's log for a player and a monster alike (local LSB,
        /// 2026-12-11, #1041). Phantom Roll and Double-Up's lines (420-427, the bust and its "loses the effect of" too) and
        /// 441 ("uses Random Deal. Y receives the effect of Random Deal.") likewise, on yourself and a party member (local
        /// LSB, 2026-12-18 and 19, #1422: (255, 255, 255) peaks on retail, (255, 255, 99-115) here before; 422, 423 and 425, a roll's
        /// "No effect on X.", were not seen and are taken to match). Which white row and Log page type retail files them under
        /// is not checked, so they keep the Standard battle messages type.
        /// </summary>
        Ability,
        /// <summary>
        /// A status effect coming or going on its own (S2C 0x029, not an action's line): battle messages 204 ("X is no longer
        /// poisoned."), 206 ("X's Double-Up Chance effect wears off.") and 280 ("X gains the effect of Haste.", as LandSandBoat
        /// sends a GM's <c>!addeffect</c>). White in retail's log on yourself and a party member alike (local LSB, 2026-12-19,
        /// #1422: (255, 255, 255) peaks on retail, (255, 255, 89-115) here before; Haste, poison, paralysis and Double-Up
        /// Chance). PROVISIONAL for a monster's: LandSandBoat sends its wear-off only to the one who applied the effect, and
        /// retail's line was not measured. As for <see cref="Ability"/>, which white row and Log page type retail files them
        /// under is not checked, so they keep the Standard battle messages type.
        /// </summary>
        StatusChange,
        /// <summary>
        /// "X defeats Y.": the standard battle yellow when you defeat it, a For Others row when someone else does (#1016).
        /// PROVISIONAL for a monster's kill: only your own and a party member's were compared with retail.
        /// </summary>
        Defeat,
        /// <summary>
        /// "X falls to the ground." (battle message 20, a KO): your own in the error pink (the fixed colour of code
        /// <c>1F 7B</c>), anyone else's white (#1218). PROVISIONAL for a monster's, pet's or Trust's KO: only characters were
        /// compared with retail.
        /// </summary>
        KnockedOut,
    }

    /// <summary>
    /// Sorts combat lines into the Font Colors rows (For Self / For Others / System) and the Log page's types: the
    /// effect from the battle message id (and an action's resolution), "self" when the line's subject (the target, or
    /// the actor hit by a reaction) is your character.
    /// <para>
    /// The message ids are the 0x028 / 0x029 battle message numbers (the client's message table, as LandSandBoat sends
    /// them; texts as <see cref="CombatLogFormatter"/> prints them). The grouping is GordianXI's reading of the
    /// message texts, since the retail table that maps messages to colours is not decoded; ids not listed are
    /// standard battle messages. Provisional until compared with a retail log in the Font Colors defaults (#53).
    /// </para>
    /// </summary>
    public static class StockUiCombatLog
    {
        /// <summary>Battle message 6, "X defeats Y." (LandSandBoat <c>MsgBasic::DefeatsTarget</c>).</summary>
        public const ushort DefeatMessageId = 6;

        /// <summary>Battle message 20, "X falls to the ground.": a KO (LandSandBoat sends it to the KO'd character and those around).</summary>
        public const ushort KnockedOutMessageId = 20;

        /// <summary>Battle message 249, "The X's strength is impossible to gauge!": a check of a notorious monster.</summary>
        public const ushort CheckImpossibleMessageId = 249;

        private static readonly Dictionary<ushort, CombatLogEffect> Effects = Build();

        private static Dictionary<ushort, CombatLogEffect> Build()
        {
            var d = new Dictionary<ushort, CombatLogEffect>();
            void Add(CombatLogEffect effect, params ushort[] ids)
            {
                foreach (ushort id in ids) d[id] = effect;
            }

            // "recovers N HP / MP" (spells, abilities, items, drains on the drainer are not split out).
            Add(CombatLogEffect.Recover, 7, 24, 25, 102, 103, 224, 263, 276, 318, 367);
            // "takes / hits for N points of damage", drains on the drained, spikes and counters.
            Add(CombatLogEffect.Lose, 1, 2, 33, 44, 67, 110, 157, 161, 162, 163, 185, 187, 227, 229, 252, 264, 317, 352, 353, 576, 577);
            // "gains the effect of" / "receives the effect of".
            Add(CombatLogEffect.Beneficial, 186, 194, 230, 266, 319);
            Add(CombatLogEffect.Ability, 100, 101, 115);
            // Phantom Roll and Double-Up (420-427: the roll's total, its effect or no effect on each target, the bust) and
            // "uses X. Y receives the effect of X." (441, Random Deal): white in retail too (#1422).
            Add(CombatLogEffect.Ability, 420, 421, 422, 423, 424, 425, 426, 427, 441);
            Add(CombatLogEffect.StatusChange, 204, 206, 280);
            Add(CombatLogEffect.Detrimental, 236, 237, 242, 270, 277, 278, 279);
            // "resists the spell", "no effect", "fails to take effect".
            Add(CombatLogEffect.Resist, 75, 85, 114, 189, 284, 655, 656);
            // misses, dodges, parries, evades, shadows.
            Add(CombatLogEffect.Evade, 14, 15, 30, 31, 32, 70, 158, 188, 282, 324, 354);
            Add(CombatLogEffect.Casting, 3, 327);
            Add(CombatLogEffect.CallForHelp, 19);
            Add(CombatLogEffect.SkillUp, 38, 53);
            Add(CombatLogEffect.Experience, 8, 9, 11, 50, 253, 371, 372);
            Add(CombatLogEffect.Check, 170, 171, 172, 173, 174, 175, 176, 177, 178, CheckImpossibleMessageId);
            Add(CombatLogEffect.Defeat, DefeatMessageId);
            Add(CombatLogEffect.KnockedOut, KnockedOutMessageId);
            return d;
        }

        /// <summary>The effect a battle message reports.</summary>
        public static CombatLogEffect EffectOf(ushort messageId) =>
            Effects.TryGetValue(messageId, out var effect) ? effect : CombatLogEffect.Standard;

        /// <summary>The effect an action line reports: a miss, parry or a starting cast whatever its message, else by message id.</summary>
        public static CombatLogEffect EffectOf(in CombatLogLine line)
        {
            if (line.Part == CombatLogLinePart.Primary)
            {
                if (line.Resolution is ActionResolution.Miss or ActionResolution.Parry) return CombatLogEffect.Evade;
                if (line.Category == ActionCategory.MagicStart) return CombatLogEffect.Casting;
            }
            // A weapon skill's added effect is the skillchain line ("Skillchain: Light. ..."): a standard battle message.
            if (line.Part == CombatLogLinePart.AddedEffect && line.Category == ActionCategory.SkillFinish) return CombatLogEffect.Standard;
            if (line.Part != CombatLogLinePart.Primary) return CombatLogEffect.Lose;
            var effect = EffectOf(line.MessageId);
            if (effect == CombatLogEffect.Standard && line.Category is ActionCategory.BasicAttack or ActionCategory.RangedFinish) return CombatLogEffect.Lose;
            return effect;
        }

        /// <summary>
        /// The Font Colors row for an effect on yourself or on someone else (for a defeat, whether you are the one who
        /// defeats); null for check, ability, status change and KO lines (white, or a KO's fixed pink: <see cref="TintOf"/>).
        /// </summary>
        public static StockUiFontColorId? FontColorOf(CombatLogEffect effect, bool self) => effect switch
        {
            CombatLogEffect.Recover => self ? StockUiFontColorId.SelfRecover : StockUiFontColorId.OthersRecover,
            CombatLogEffect.Lose => self ? StockUiFontColorId.SelfDamage : StockUiFontColorId.OthersDamage,
            CombatLogEffect.Beneficial => self ? StockUiFontColorId.SelfBeneficial : StockUiFontColorId.OthersBeneficial,
            CombatLogEffect.Detrimental => self ? StockUiFontColorId.SelfDetrimental : StockUiFontColorId.OthersDetrimental,
            CombatLogEffect.Resist => self ? StockUiFontColorId.SelfNoEffect : StockUiFontColorId.OthersNoEffect,
            CombatLogEffect.Evade => self ? StockUiFontColorId.SelfMiss : StockUiFontColorId.OthersMiss,
            CombatLogEffect.CallForHelp => StockUiFontColorId.CallForHelp,
            CombatLogEffect.SkillUp or CombatLogEffect.Experience => StockUiFontColorId.BasicSystem,
            CombatLogEffect.Check or CombatLogEffect.Ability or CombatLogEffect.StatusChange or CombatLogEffect.KnockedOut => null,
            // Retail on local LSB (2026-12-10, #1016, default Font Colors, a party of two): your own kill is the standard
            // battle yellow, a party member's paler, (255, 255, 210) against (255, 255, 120) over the same log. With the
            // backdrop added (#849), that is the Effects others resist row's (255, 255, 128), not Basic system's 160.
            CombatLogEffect.Defeat => self ? StockUiFontColorId.StandardBattle : StockUiFontColorId.OthersNoEffect,
            // Casting starts and every other battle message: the Standard battle messages row (its sample is a cast).
            _ => StockUiFontColorId.StandardBattle,
        };

        /// <summary>
        /// A colour of its own for an effect on yourself or on someone else, or null for the Font Colors row's. Your own KO is
        /// the error pink: retail on local LSB (2026-12-14, #1218, default Font Colors, Southern San d'Oria) drew "Tally
        /// falls to the ground." on Tally's client at (208+, 75, 88) with the backdrop taken off, green below blue as in the
        /// <c>1F 7B</c> pink, which no default row has (HP/MP you lose is (255, 128, 128)); another character's KO white.
        /// PROVISIONAL: that the pink is fixed, not a row's, is read from its hue at the default Font Colors only.
        /// </summary>
        public static UiColor? TintOf(CombatLogEffect effect, bool self) =>
            effect == CombatLogEffect.KnockedOut && self ? StockUiTextColors.ForCode(StandardMessages.ErrorPinkCode) : null;

        /// <summary>The Log page type for an effect on yourself or on someone else.</summary>
        public static ChatLogType TypeOf(CombatLogEffect effect, bool self) => effect switch
        {
            CombatLogEffect.Recover => self ? ChatLogType.SelfRecover : ChatLogType.OthersRecover,
            CombatLogEffect.Lose => self ? ChatLogType.SelfLose : ChatLogType.OthersLose,
            CombatLogEffect.Beneficial => self ? ChatLogType.SelfBeneficial : ChatLogType.OthersBeneficial,
            CombatLogEffect.Detrimental => self ? ChatLogType.SelfDetrimental : ChatLogType.OthersDetrimental,
            CombatLogEffect.Resist => self ? ChatLogType.SelfResist : ChatLogType.OthersResist,
            CombatLogEffect.Evade => self ? ChatLogType.SelfEvade : ChatLogType.OthersEvade,
            CombatLogEffect.CallForHelp => ChatLogType.CallsForHelp,
            CombatLogEffect.SkillUp or CombatLogEffect.Experience => ChatLogType.BasicSystem,
            // The Log page type follows the colour's row, as the config pages pair them (PROVISIONAL: retail's routing of
            // another's kill is not checked).
            CombatLogEffect.Defeat => self ? ChatLogType.StandardBattle : ChatLogType.OthersResist,
            _ => ChatLogType.StandardBattle,
        };

        /// <summary>A combat log line for a formatted action result.</summary>
        public static ChatLogLine LineFor(in CombatLogLine line, uint localPlayerId, System.DateTime timestamp)
        {
            var effect = EffectOf(line);
            bool self = localPlayerId != 0 && line.TargetId == localPlayerId;
            return new ChatLogLine(ChatLogChannel.Combat, new ChatLogText(line.Text, line.Runs ?? System.Array.Empty<ChatLogRun>()), timestamp,
                FontColorOf(effect, self), TypeOf(effect, self));
        }

        /// <summary>
        /// A combat log line for a battle message (0x029): its subject is the message's target, or for a defeat its actor.
        /// </summary>
        public static ChatLogLine LineFor(string text, ushort messageId, uint actorId, uint targetId, uint localPlayerId, System.DateTime timestamp) =>
            LineFor(ChatLogText.Plain(text), messageId, actorId, targetId, localPlayerId, timestamp);

        /// <summary>
        /// Basic message 711 (LandSandBoat TRUST_PARTY_MESSAGE, S2C 0x02D): a Trust speaking to its party, "(Kupipi) You can
        /// entrust e～verything to the meticulous Kupipi!". Retail draws it in the party chat colour, not a battle colour (local
        /// LSB, 2026-12-06, #815), so it is a party line here. PROVISIONAL: which Log page and chat filter retail puts it under
        /// is not checked.
        /// </summary>
        public const ushort TrustPartyMessageId = 711;

        /// <summary>
        /// Basic messages 200 "Time left until next use: (0:03:25)" and 202 "Time left: (0:03:25)": a recast's time left.
        /// Retail draws 202 after "Unable to use job ability." in the server text violet, not a battle colour (local LSB,
        /// 2026-12-12, #1119), so both are server message lines here; a spell still recasting gets no time line in either
        /// client. PROVISIONAL for 200 (an item's recast) and for the Log page type: neither is checked against retail.
        /// </summary>
        public static bool IsRecastTimeMessage(ushort messageId) => messageId is 200 or 202;

        /// <summary><see cref="LineFor(string, ushort, uint, uint, uint, System.DateTime)"/> with the line's styled runs.</summary>
        public static ChatLogLine LineFor(ChatLogText text, ushort messageId, uint actorId, uint targetId, uint localPlayerId, System.DateTime timestamp)
        {
            if (messageId == TrustPartyMessageId) return new ChatLogLine(ChatLogChannel.Party, text, timestamp);
            if (IsRecastTimeMessage(messageId)) return new ChatLogLine(ChatLogChannel.ServerMessage, text, timestamp);
            var effect = EffectOf(messageId);
            uint subject = effect == CombatLogEffect.Defeat ? actorId : targetId;
            bool self = localPlayerId != 0 && subject == localPlayerId;
            return new ChatLogLine(ChatLogChannel.Combat, text, timestamp, FontColorOf(effect, self), TypeOf(effect, self)) { Tint = TintOf(effect, self) };
        }
    }
}
