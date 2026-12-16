// src/Gordian.Engine/Ui/StockUiBattleFilter.cs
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
        /// <summary>A monster claimed by you (not one your party claimed).</summary>
        Foe,
        /// <summary>A member of your alliance's other parties, or their pet.</summary>
        Alliance,
        /// <summary>A member of your own party, Trusts and the members' pets included.</summary>
        Party,
        /// <summary>You or your pet.</summary>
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
        public static BattleFilterKind KindOf(ushort messageId) => messageId < Kinds.Length ? Kinds[messageId] : BattleFilterKind.None;

        /// <summary>
        /// The messages whose damage falls on the actor, such as a counter (33, 14) and spikes (44, 132): their row is the one
        /// of a hit from the target on the actor.
        /// </summary>
        public static bool IsTurnedRound(ushort messageId) => System.Array.BinarySearch(TurnedRound, messageId) >= 0;

        // The row of every battle message up to 695 that prints, read one by one on the retail client (local LandSandBoat,
        // 2026-12-16, #1195; a message from you to another player). Not listed, so never hidden: the 237 no row hides
        // (defeats 6, interruptions 16, KOs 20, skill-ups 38, checks 170 ...), those that printed no line, those not read
        // (9, 11, 50, 105, 371, 372, 380, 381) and all from 696 on (#1366).
        private static readonly ushort[] Started =
        {
            3, 28, 43, 326, 327, 675,
        };

        private static readonly ushort[] Damage =
        {
            1, 2, 67, 77, 110, 152, 157, 160, 161, 162, 163, 164, 165, 167, 169, 185, 187, 196, 197, 223, 225, 226, 227,
            228, 229, 252, 264, 265, 274, 275, 281, 288, 289, 290, 291, 292, 293, 294, 295, 296, 297, 298, 299, 300, 301,
            302, 317, 329, 330, 331, 332, 333, 334, 335, 352, 353, 366, 369, 370, 379, 403, 404, 413, 417, 430, 454, 522,
            533, 534, 576, 577, 603, 605, 641, 642, 648, 650, 652,
        };

        private static readonly ushort[] TurnedRound =
        {
            14, 33, 44, 132, 383, 535, 536, 592, 606,
        };

        private static readonly ushort[] Missed =
        {
            15, 30, 31, 32, 63, 69, 70, 75, 76, 85, 86, 114, 137, 139, 153, 156, 158, 188, 189, 221, 240, 244, 245, 248,
            282, 283, 284, 312, 323, 324, 354, 355, 408, 422, 423, 425, 516, 653, 654, 655, 656, 658, 659,
        };

        private static readonly ushort[] Effects =
        {
            7, 23, 24, 25, 26, 64, 82, 83, 93, 100, 101, 102, 103, 108, 109, 113, 115, 116, 117, 118, 119, 120, 121, 122,
            123, 125, 126, 127, 129, 131, 134, 135, 136, 138, 140, 141, 142, 143, 144, 145, 146, 147, 148, 149, 150, 151,
            159, 166, 168, 186, 194, 203, 204, 205, 206, 224, 230, 231, 236, 237, 238, 241, 242, 243, 263, 266, 267, 268,
            269, 270, 271, 272, 273, 276, 277, 278, 279, 280, 285, 286, 287, 303, 304, 305, 306, 311, 318, 319, 320, 321,
            322, 341, 342, 343, 344, 350, 351, 360, 361, 362, 363, 364, 365, 367, 373, 374, 375, 376, 377, 378, 382, 384,
            385, 386, 387, 388, 389, 390, 391, 392, 393, 394, 395, 396, 397, 398, 399, 400, 401, 402, 405, 406, 407, 409,
            412, 414, 415, 416, 418, 420, 421, 424, 426, 427, 431, 432, 433, 435, 436, 437, 438, 439, 440, 441, 442, 445,
            446, 447, 450, 451, 452, 453, 459, 460, 515, 519, 520, 521, 526, 527, 528, 529, 531, 532, 539, 546, 557, 560,
            567, 570, 571, 572, 585, 586, 587, 588, 589, 591, 593, 594, 595, 596, 597, 598, 599, 600, 602, 604, 607, 608,
            644, 645, 646, 647, 651, 657, 663, 664, 667, 668, 669, 670, 671, 672, 674, 676, 679, 688,
        };

        private static readonly BattleFilterKind[] Kinds = BuildKinds();

        private static BattleFilterKind[] BuildKinds()
        {
            var kinds = new BattleFilterKind[696];
            foreach (ushort id in Started) kinds[id] = BattleFilterKind.Started;
            foreach (ushort id in Damage) kinds[id] = BattleFilterKind.Damage;
            foreach (ushort id in TurnedRound) kinds[id] = BattleFilterKind.Damage;
            foreach (ushort id in Missed) kinds[id] = BattleFilterKind.Miss;
            foreach (ushort id in Effects) kinds[id] = BattleFilterKind.Effect;
            return kinds;
        }
    }
}
