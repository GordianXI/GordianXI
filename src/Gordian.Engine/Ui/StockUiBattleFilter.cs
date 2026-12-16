// src/Gordian.Engine/Ui/StockUiBattleFilter.cs
using System.Collections.Generic;
using Gordian.Core.Network.Packets;

namespace Gordian.Engine.Ui
{
    /// <summary>What a battle message reports, as the Chat Filters' battle rows group them.</summary>
    public enum BattleFilterKind : byte
    {
        /// <summary>No battle row hides it (defeats, KOs, refusals, checks, experience, skill-ups).</summary>
        None,
        /// <summary>"Special actions started on/by ...": starts casting, readies.</summary>
        Started,
        /// <summary>"Special action effects on/by ...": cures, drains, statuses gained and lost, abilities and items used.</summary>
        Effect,
        /// <summary>"Attacks by ..." / "Damage ... take": anything that takes HP, spells and weapon skills included.</summary>
        Damage,
        /// <summary>"Missed attacks by ..." / "Attacks evaded by ...": misses, dodges, parries, shadows, resists, no effect.</summary>
        Miss,
    }

    /// <summary>Who one side of a battle message is to the player, as the Chat Filters' battle rows name them.</summary>
    public enum BattleFilterSide : byte
    {
        /// <summary>Not a player and none of the others: unclaimed monsters, NPCs, entities not known here.</summary>
        Npc,
        /// <summary>A player outside your party and alliance.</summary>
        Other,
        /// <summary>A monster claimed by you.</summary>
        Foe,
        Alliance,
        /// <summary>A member of your own party, Trusts included.</summary>
        Party,
        You,
    }

    /// <summary>
    /// Which Chat Filters row hides a battle message (S2C 0x028 and 0x029). Measured on the retail client (local LandSandBoat,
    /// 2026-12-15, #1195) by giving it made-up battle messages between a player, a party member, an alliance member, a Trust,
    /// claimed and unclaimed monsters, another player and an NPC under every combination of rows needed to single one out.
    /// <para>
    /// Exactly one row decides each line, so a line shows unless that row is ON. The first of these that fits picks it: the
    /// target is you, the actor is you; then actor before target for the party, the alliance, a foe and other players; else
    /// the NPCs' rows. So a monster's hit on you is "Damage you take" whatever the foes' rows say, a party member's hit on
    /// your foe is "Attacks by party", and that foe's hit on a stranger is "Attacks by foes".
    /// </para>
    /// </summary>
    public static class StockUiBattleFilter
    {
        private readonly record struct Rows(ChatFilter1 Started1, ChatFilter2 Started2, ChatFilter1 Effect1, ChatFilter2 Effect2,
            ChatFilter1 Attack1, ChatFilter2 Attack2, ChatFilter1 Missed1, ChatFilter2 Missed2,
            ChatFilter1 Taken1, ChatFilter2 Taken2, ChatFilter1 Evaded1, ChatFilter2 Evaded2);

        private static Rows RowsOf(BattleFilterSide side) => side switch
        {
            BattleFilterSide.You => new(ChatFilter1.SpecialActionsStartedByYou, 0, ChatFilter1.SpecialActionEffectsByYou, 0,
                ChatFilter1.AttacksByYou, 0, ChatFilter1.MissedAttacksByYou, 0, ChatFilter1.DamageYouTake, 0, ChatFilter1.AttacksYouEvade, 0),
            BattleFilterSide.Party => new(ChatFilter1.SpecialActionsStartedByParty, 0, ChatFilter1.SpecialActionEffectsByParty, 0,
                ChatFilter1.AttacksByParty, 0, ChatFilter1.MissedAttacksByParty, 0, ChatFilter1.DamageTakenByParty, 0, ChatFilter1.AttacksEvadedByParty, 0),
            BattleFilterSide.Alliance => new(ChatFilter1.SpecialActionsStartedByAllies, 0, ChatFilter1.SpecialActionEffectsByAllies, 0,
                ChatFilter1.AttacksByAllies, 0, ChatFilter1.MissedAttacksByAllies, 0, ChatFilter1.DamageTakenByAllies, 0, ChatFilter1.AttacksEvadedByAllies, 0),
            BattleFilterSide.Foe => new(0, ChatFilter2.SpecialActionsStartedByFoes, 0, ChatFilter2.SpecialActionEffectsByFoes,
                0, ChatFilter2.AttacksByFoes, 0, ChatFilter2.MissedAttacksByFoes, 0, ChatFilter2.DamageTakenByFoes, 0, ChatFilter2.AttacksEvadedByFoes),
            BattleFilterSide.Other => new(0, ChatFilter2.SpecialActionsStartedByOthers, 0, ChatFilter2.SpecialActionEffectsByOthers,
                ChatFilter1.AttacksByOthers, 0, ChatFilter1.MissedAttacksByOthers, 0, 0, ChatFilter2.DamageTakenByOthers, 0, ChatFilter2.AttacksEvadedByOthers),
            // The NPCs have no "damage taken" or "evaded" row: a line only they are in is always theirs as the actor.
            _ => new(ChatFilter1.SpecialActionsStartedByNpcs, 0, ChatFilter1.SpecialActionEffectsByNpcs, 0,
                ChatFilter1.AttacksByNpcs, 0, ChatFilter1.MissedAttacksByNpcs, 0, 0, 0, 0, 0),
        };

        /// <summary>The filter bits (one set, in one of the two words) that hide a line of this kind between these two.</summary>
        public static (ChatFilter1 Filter1, ChatFilter2 Filter2) RowFor(BattleFilterKind kind, BattleFilterSide actor, BattleFilterSide target)
        {
            if (kind == BattleFilterKind.None) return (0, 0);
            bool byActor;
            if (target == BattleFilterSide.You) byActor = false;
            else byActor = actor >= target; // the nearer of the two to you, the actor on a tie
            var rows = RowsOf(byActor ? actor : target);
            return kind switch
            {
                BattleFilterKind.Started => (rows.Started1, rows.Started2),
                BattleFilterKind.Effect => (rows.Effect1, rows.Effect2),
                BattleFilterKind.Damage => byActor ? (rows.Attack1, rows.Attack2) : (rows.Taken1, rows.Taken2),
                _ => byActor ? (rows.Missed1, rows.Missed2) : (rows.Evaded1, rows.Evaded2),
            };
        }

        /// <summary>
        /// Whether the filter words hide battle message <paramref name="messageId"/> between the packet's actor and target (for
        /// an S2C 0x028 reaction too: the action's actor and target, not the reaction's).
        /// </summary>
        public static bool Hides(ushort messageId, BattleFilterSide actor, BattleFilterSide target, uint filter1, uint filter2)
        {
            if ((filter1 | filter2) == 0) return false;
            var row = IsTurnedRound(messageId) ? RowFor(KindOf(messageId), target, actor) : RowFor(KindOf(messageId), actor, target);
            return (filter1 & (uint)row.Filter1) != 0 || (filter2 & (uint)row.Filter2) != 0;
        }

        /// <summary>The kind of a battle message; <see cref="BattleFilterKind.None"/> for one no battle row hides.</summary>
        public static BattleFilterKind KindOf(ushort messageId) => Kinds.TryGetValue(messageId, out var kind) ? kind : BattleFilterKind.None;

        /// <summary>The messages whose damage falls on the actor: a counter (33) and spikes (44).</summary>
        public static bool IsTurnedRound(ushort messageId) => messageId is 33 or 44;

        /// <summary>
        /// Only messages whose row was read on retail (2026-12-15) are listed. Message 6 (defeats), 16 (casting interrupted), 20
        /// (KO), 38 (skill-up) and 170 (check) were read too, and no row hides them.
        /// </summary>
        private static readonly Dictionary<ushort, BattleFilterKind> Kinds = new()
        {
            [1] = BattleFilterKind.Damage,    // hits
            [33] = BattleFilterKind.Damage,   // is countered, takes damage
            [44] = BattleFilterKind.Damage,   // spikes
            [185] = BattleFilterKind.Damage,  // weapon skill
            [15] = BattleFilterKind.Miss,     // misses
            [32] = BattleFilterKind.Miss,     // dodges
            [75] = BattleFilterKind.Miss,     // the spell has no effect
            [85] = BattleFilterKind.Miss,     // resists the spell
            [43] = BattleFilterKind.Started,  // readies
            [327] = BattleFilterKind.Started, // starts casting on
            [7] = BattleFilterKind.Effect,    // casts, recovers HP
            [100] = BattleFilterKind.Effect,  // uses an ability
            [206] = BattleFilterKind.Effect,  // effect wears off
            [236] = BattleFilterKind.Effect,  // casts, is (status)
        };
    }
}
