// src/Gordian.Core/Animation/NpcStanceResolver.cs
using System;
using System.Collections.Generic;
using Gordian.Core.Resources.Models;

namespace Gordian.Core.Animation
{
    /// <summary>
    /// Generalized NPC stance and animation resolver.
    /// Supports multi-stance mob families (e.g. Uragnite open/shell, Omega quadruped/biped,
    /// Hpemde normal/open/diving, Adamantoise normal/shell guard) through convention-based
    /// auto-discovery of clip families and protocol AnimationSub mapping.
    /// Clean-room implementation referencing LandSandBoat family mixins (https://github.com/LandSandBoat/server)
    /// and xi-model-viewer animation chunk specifications (https://github.com/vekien/xi-model-viewer).
    /// </summary>
    public static class NpcStanceResolver
    {
        /// <summary>
        /// Whether the model's stance follows its state routines: it has the idle-state routine <c>ids0</c> (the furnaces'
        /// <c>init</c> links <c>mse0</c>, which picks <c>ids0</c>-<c>ids3</c> by the actor's state; each sets the stance with
        /// op 0x8C: 0 <c>idl</c>, 1 <c>1dl</c>, 2 <c>2dl</c>, 3 <c>3dl</c>). See <see cref="Resources.Graphics.ActorEffectSet.StateTriggered"/>.
        /// </summary>
        public static bool IsStateDriven(EntityModel model) => model.RawMotionRoutines.ContainsKey(Gordian.Core.Resources.Graphics.ActorEffectSet.IdleStateRoutine);

        /// <summary>
        /// Bit 2 of the sub-animation (MonStat 4-7), the spawn bit: the state is set without its transition. LandSandBoat's
        /// spawn update writes 4 into packet byte 0x2A whenever the entity has a sub-animation, then ORs the sub-animation in
        /// (entity_update.cpp), so an entity that appears in a state carries the bit. It is honoured only there: an entity
        /// first seen in a state rests in it (<c>EntityAnimationState</c>'s new-model path plays no routine). On an entity
        /// already in view the bit says nothing, and a change of state plays its routine with or without it: the maintainer's
        /// local LandSandBoat log (2026-12-01, Treasure Casket 0x0107428D) shows 4, 5 as it is opened and 6, and the retail
        /// log of #582 round 3 carries the bit on every casket update (#707).
        /// </summary>
        public const byte StateWithoutTransitionBit = 0x04;

        /// <summary>
        /// A state-driven model's stance: the state is the sub-animation's low two bits (<see cref="StateWithoutTransitionBit"/>
        /// aside), and the stance is the one the model's idle-state routine for that state (<c>ids&lt;state&gt;</c>) sets with
        /// op 0x8C (<see cref="Resources.Models.RawMotionRoutine.Stance"/>). Stance 1 or 2 is kept when the model has its
        /// <c>1dl</c> / <c>2dl</c>; anything else is the default stance <c>idl</c>. A model whose routines set no stance falls back
        /// to the state itself (1 or 2, with the same check).
        /// <para>
        /// Treasure caskets (#582): the blue and brown caskets (models 965 / 966, files 2265 / 2266) rest closed on <c>idl</c>
        /// (the lid, joint 2, shut) and open on <c>1dl</c> (the lid turned -120 degrees about X). Their <c>ids0</c> sets stance 0
        /// and both <c>ids1</c> and <c>ids2</c> set stance 1, so states 1 and 2 rest open; <c>mse1</c> reaches <c>ids1</c>
        /// through <c>sp00</c>, which plays the 15-key opening clip <c>op0</c> for 93 ticks with the glow <c>ef00</c>, while
        /// <c>mse2</c> goes straight to <c>ids2</c>. Retail (the maintainer's log, 2026-11-15, Valkurm casket 0x01073201) sends
        /// 4 as the casket appears, 5 as it is first opened and 6 once that event ends, and the casket stays open for the
        /// next event. LandSandBoat's script (scripts/globals/caskets.lua) sets 4, then 1 when it is opened and 0 as it
        /// despawns, yet on the wire the maintainer's local LandSandBoat log (2026-12-01, Treasure Casket 0x0107428D) shows
        /// the same 4, 5, 6 as retail. The first rule (state 2 without a <c>2dl</c> rests closed) shut the lid at 6. The
        /// casket is in view when it opens, so 5 plays <c>sp00</c> although it carries <see cref="StateWithoutTransitionBit"/>
        /// (#707); one that comes into range already open rests open without it.
        /// </para>
        /// <para>
        /// The Synergy Furnace (model 2348, file 52643) rests with its cap raised in retail (the maintainer's Whitegate capture,
        /// 2026-10-17: lid open at rest, closed while in use), which is <c>1dl0</c> (joint 3, the cap, 0.74 yalms higher and
        /// tilted 0.61 rad against <c>idl0</c> / <c>2dl0</c> / <c>3dl0</c>; its appearance clip <c>pop0</c> ends there). Its
        /// <c>ids0</c>-<c>ids3</c> set stances 0-3; LandSandBoat's captured NPC data sends every furnace with sub-animation 5
        /// (state 1), so it rests on <c>1dl0</c>. Nyzul Isle's Armoury Crates (model 965 too) get 13 after their 0x038 opening
        /// routine (scripts/globals/nyzul/armoury_crate.lua): state 1, open.
        /// </para>
        /// *Inference*: that the client picks the idle-state routine by the low two bits of MonStat (XiPackets names the field
        /// only), and which actor field the state routines read (+0x3A / +0x3C) is not known.
        /// </summary>
        internal static byte ResolveStateDrivenStance(EntityModel model, byte animationSub)
        {
            var anims = model.Animations;
            int state = animationSub & 0x03;
            int stance = model.RawMotionRoutines.TryGetValue($"ids{state}", out var idle) && idle.Stance is int set ? set : state;
            if (stance == 2 && (anims.ContainsKey("2dl0") || anims.ContainsKey("2dl"))) return 2;
            if (stance == 1 && (anims.ContainsKey("1dl0") || anims.ContainsKey("1dl"))) return 1;
            return 0;
        }

        /// <summary>
        /// The routine a state-driven model plays going from state <paramref name="fromStance"/> to <paramref name="toStance"/>:
        /// the transition routine its <c>mse&lt;to&gt;</c> links (op 0x57). The furnace names one per previous state (<c>mse1</c>
        /// links <c>sp01</c>, <c>sp21</c>, <c>sp31</c>), so <c>sp&lt;from&gt;&lt;to&gt;</c> is taken first; a casket's <c>mse1</c>
        /// links only <c>sp00</c>, taken when it is the only one. It plays as a routine, so its sounds and linked effects come
        /// with it: the casket's <c>sp00</c> plays sound 8245 at tick 0 and the glow <c>ef00</c> at tick 24 (#710, #707). Null
        /// when the model has no such routine. Only a change on an entity already in view asks for it, whatever
        /// <see cref="StateWithoutTransitionBit"/> says.
        /// </summary>
        internal static MotionRoutine? ResolveStateTransitionRoutine(EntityModel model, byte fromStance, byte toStance)
        {
            if (fromStance == toStance) return null;
            if (!model.RawMotionRoutines.TryGetValue($"mse{toStance}", out var select)) return null;

            var links = new List<string>();
            foreach (var command in select.Commands)
            {
                if (command.Op == 0x57 && command.Reference.Length == 4 && command.Reference.StartsWith("sp", StringComparison.Ordinal)) links.Add(command.Reference);
            }
            if (links.Count == 0) return null;

            string? chosen;
            char target = (char)('0' + toStance);
            if (links.TrueForAll(l => l[3] == target))
            {
                // Named by the previous and the new state (the furnace's sp01 / sp21 / sp31).
                string named = $"sp{fromStance}{toStance}";
                chosen = links.Contains(named) ? named : null;
            }
            else
            {
                // Numbered in turn (a casket's sp00; model 1157's mse1 sp40 / sp10 / sp30): one per previous state, in
                // ascending order without the new state itself. *Inference* from the furnace's named links, which follow that order.
                int index = fromStance < toStance ? fromStance : fromStance - 1;
                chosen = index >= 0 && index < links.Count ? links[index] : null;
            }
            return chosen != null && model.MotionRoutines.TryGetValue(chosen, out var routine) && routine.Segments.Count > 0 ? routine : null;
        }

        /// <summary>
        /// The routine a model that is not state-driven plays as it enters <paramref name="state"/> (the sub-animation's low two
        /// bits): <c>ini&lt;state&gt;</c> for states 1-3, <c>init</c> for state 0; null when the model has none or it plays no clip.
        /// <para>
        /// Worms (models 424-427, #710): <c>ini1</c> sinks into the ground (<c>sp1</c> for 100 ticks, sound 7025 at tick 16) and
        /// <c>init</c> comes back up (<c>sp0</c> from tick 36 for 150 ticks, sound 7024 at tick 30). Retail on LandSandBoat (West
        /// Ronfaure's Tunnel Worms, 2026-12-01, with Ashita's packet log): a worm burrows with sub-animation 1 and TargetOff, roams
        /// hidden (status 3 in its position updates), is shown again with TargetOff cleared while still on 1, and gets 0 about
        /// 2.1 s later. Retail sinks it on 1 and brings it up about 0.8 s after it is shown again, not on the later 0.
        /// </para>
        /// <para>
        /// 282 monster models carry <c>ini1</c>-<c>ini3</c> (scan of model ids 1-3999, 2026-12-01), the caskets among them, whose
        /// <c>ini1</c> links <c>mse1</c> and so <c>sp00</c>. That the client plays <c>ini&lt;n&gt;</c> as the state becomes n is an
        /// *Inference* from the worms and the caskets; the maintainer chose to apply it to every model (#710).
        /// </para>
        /// </summary>
        internal static MotionRoutine? ResolveStateEntryRoutine(EntityModel model, int state)
        {
            if (state is < 0 or > 3) return null;
            return model.MotionRoutines.TryGetValue(StateEntryRoutines[state], out var routine) && routine.Segments.Count > 0 ? routine : null;
        }

        /// <summary>The state routines by state, so the names are not built on each state change.</summary>
        private static readonly string[] StateEntryRoutines = { "init", "ini1", "ini2", "ini3" };

        /// <summary>The key of a character model's NPC idle (<c>EntityModelLoader.ApplyNpcMotionSet</c>, #967).</summary>
        public const string NpcIdleClip = "npc:idl";

        /// <summary>The key of a character model's NPC walk (<c>EntityModelLoader.ApplyNpcMotionSet</c>, #967).</summary>
        public const string NpcWalkClip = "npc:wlk";

        /// <summary>The key of a character model's NPC run (<c>EntityModelLoader.ApplyNpcMotionSet</c>, #967).</summary>
        public const string NpcRunClip = "npc:run";

        /// <summary>
        /// A character model's stance on its race's NPC motion set (#967): a race-model NPC sent with sub-animation 1 (the
        /// low two bits, <see cref="StateWithoutTransitionBit"/> aside: LandSandBoat sends Gondebaud as 5) idles, walks and
        /// runs on <see cref="NpcIdleClip"/>, <see cref="NpcWalkClip"/> and <see cref="NpcRunClip"/> instead of the race's
        /// own clips. Retail (Southern San d'Oria, Gondebaud, 2026-12-09, the capture plugin on local LandSandBoat): with
        /// sub-animation 1 his idle is <c>idl0</c> looping every 93 ticks, in a stance near his talk clips'; sent 0 after a
        /// zone-in, it is the race's 128-tick <c>idl0</c>, turned to his side. Changing it without a respawn changed nothing
        /// there; here the next update applies it. A player has no sub-animation (only S2C 0x00E sets it), so this is only
        /// ever an NPC. LandSandBoat's NPC data sends 1 to 2,305 race-model NPCs and 0 to 4,760 (2026-12-09).
        /// *Inference*: that the walk and run come with the idle, from the same file under the same names.
        /// </summary>
        public const byte NpcMotionStance = 1;

        /// <summary>
        /// Resolves the effective stance index (0 = default, 1 = alternate/standing/defense, 2 = submerged/specialized)
        /// based on the model's available animation clips and the entity's network AnimationSub byte. A character model
        /// has one other stance, <see cref="NpcMotionStance"/>.
        /// </summary>
        public static byte ResolveEffectiveStance(EntityModel model, byte animationSub)
        {
            if (model == null || model.Animations.Count == 0) return 0;
            var anims = model.Animations;

            if (model.IsCharacter) return (animationSub & 0x03) == 1 && anims.ContainsKey(NpcIdleClip) ? NpcMotionStance : (byte)0;

            // 0. State-driven models (the crafting furnaces): their state routines pick the stance, not a family pattern.
            if (IsStateDriven(model)) return ResolveStateDrivenStance(model, animationSub);

            // 1. Check for Uragnite and defense/shell sub-animation 5 pattern: inShell = 5, outOfShell = 4
            // Protocol specification referenced from LandSandBoat scripts/mixins/families/uragnite.lua
            if (animationSub == 5 && (anims.ContainsKey("shel") || anims.ContainsKey("1tl0") || anims.ContainsKey("1tl") || anims.ContainsKey("gid0") || anims.ContainsKey("gid") || anims.ContainsKey("gud0") || anims.ContainsKey("gud")))
            {
                // Note: If Hpemde has 2dl0/2tl0, sub 5 is diving (stance 2), handled below
                if (!anims.ContainsKey("2dl0") && !anims.ContainsKey("2tl0") && !anims.ContainsKey("sp20"))
                {
                    return 1;
                }
            }
            if (animationSub == 4 && (anims.ContainsKey("shel") || anims.ContainsKey("1tl0") || anims.ContainsKey("1tl")))
            {
                return 0;
            }

            // 2. Check for Adamantoise / Tortoise family pattern: inShell = 1, outOfShell = 0 or 2
            // Protocol specification referenced from LandSandBoat scripts/zones/Valley_of_Sorrows/mobs/Aspidochelone.lua
            if (anims.ContainsKey("adam") || anims.ContainsKey("gid0") || (anims.ContainsKey("gud0") && anims.ContainsKey("1tl0") && anims.ContainsKey("atm5")))
            {
                if (animationSub == 1) return 1;
                if (animationSub == 0 || animationSub == 2) return 0;
            }

            // 3. Check for Gargouille family pattern: standing/perched = 4 (stance 0), flying = 5 (stance 1), roosting = 2 (stance 2)
            // Protocol specification referenced from LandSandBoat scripts/mixins/families/gargouille.lua
            if (anims.ContainsKey("garg"))
            {
                if (animationSub == 5) return 1; // Flying
                if (animationSub == 4 || animationSub == 0) return 0; // Standing / Grounded
                if (animationSub == 2) return 2; // Roosting
            }

            // 4. Check for Imp family pattern: horn intact = 4 (stance 0), horn broken = 5 (stance 1)
            // Protocol specification referenced from LandSandBoat scripts/mixins/families/imp.lua
            if (anims.ContainsKey("imp"))
            {
                if (animationSub == 5 || animationSub == 1) return 1; // Horn broken / agitated
                if (animationSub == 4 || animationSub == 0) return 0; // Horn intact
            }

            // 5. Check for Hpemde family pattern: open mouth = 3, diving = 5, normal/surface = 0 or 6
            // Protocol specification referenced from LandSandBoat scripts/mixins/families/hpemde.lua
            if (anims.ContainsKey("hebi") || (!anims.ContainsKey("garg") && (anims.ContainsKey("2dl0") || anims.ContainsKey("2tl0")) && anims.ContainsKey("sp20") && anims.ContainsKey("sp30")))
            {
                if (animationSub == 3) return 1; // Open mouth
                if (animationSub == 5) return 2; // Diving / submerged
                if (animationSub == 0 || animationSub == 6) return 0; // Normal / surfaced
            }

            // 6. Check for Omega bipedal stance pattern: biped = 1, quadruped = 0
            // Protocol specification referenced from LandSandBoat Apollyon / Proto-Omega skill lists
            if (anims.ContainsKey("omeg") || (anims.ContainsKey("1dl0") && anims.ContainsKey("1lk0") && anims.ContainsKey("1un0")))
            {
                if (animationSub == 1) return 1;
                if (animationSub == 0) return 0;
            }

            // 7. Convention-based auto-discovery fallback:
            // If the model possesses mode 1 clips (1dl/1tl) and animationSub is 1, route to stance 1.
            if (animationSub == 1 && (anims.ContainsKey("1dl0") || anims.ContainsKey("1dl") || anims.ContainsKey("1tl0") || anims.ContainsKey("1tl") || anims.ContainsKey("gid0")))
            {
                return 1;
            }

            // If the model possesses mode 2 clips (2dl/2tl) and animationSub is 2, route to stance 2.
            if (animationSub == 2 && (anims.ContainsKey("2dl0") || anims.ContainsKey("2dl") || anims.ContainsKey("2tl0") || anims.ContainsKey("2tl")))
            {
                return 2;
            }

            return 0;
        }

        /// <summary>
        /// Resolves the appropriate continuous animation clip for an entity given its category and stance index.
        /// </summary>
        public static AnimationClip? ResolveTargetClip(EntityModel model, AnimationCategory category, byte stanceIndex = 0)
        {
            if (model == null || model.Animations.Count == 0) return null;
            var anims = model.Animations;

            // Resting (/heal) and sitting (/sit) loop the model's seated clip (#343); a model without one stands idle.
            if (RestPosture.IsSeated(category))
            {
                if (RestPosture.LoopClip(model, category) is { } seated) return seated;
                category = AnimationCategory.Idle;
            }

            // Death is universal across stances unless specialized death clips exist. Stems come before their part 0:
            // a death stored in body-region parts (ded0 legs, ded1 upper body...) is joined under the stem (#75).
            if (category == AnimationCategory.Death)
            {
                return stanceIndex switch
                {
                    1 => TryGetClip(anims, "de1", "de10", "dd1", "dd10", "ded", "ded0", "dth", "dth0"),
                    2 => TryGetClip(anims, "de2", "de20", "dd2", "dd20", "ded", "ded0", "dth", "dth0"),
                    _ => TryGetClip(anims, "ded", "ded0", "dth", "dth0")
                };
            }

            // A race-model NPC on its NPC motion set: its idle, walk and run, the race's own clips for the rest.
            if (model.IsCharacter)
            {
                AnimationClip? npcClip = stanceIndex != NpcMotionStance ? null : category switch
                {
                    AnimationCategory.Idle => TryGetClip(anims, NpcIdleClip),
                    AnimationCategory.Walk => TryGetClip(anims, NpcWalkClip),
                    AnimationCategory.Run => TryGetClip(anims, NpcRunClip),
                    _ => null,
                };
                if (npcClip != null) return npcClip;
                stanceIndex = 0;
            }

            // Stance 1: Alternative / Flying / Second Form
            if (stanceIndex == 1)
            {
                return category switch
                {
                    AnimationCategory.Combat => TryGetClip(anims, "1tl", "1tl0", "gid", "gid0", "gud", "gud0", "btl", "btl0", "idl", "idl0"),
                    AnimationCategory.CombatWalk or AnimationCategory.Walk => TryGetClip(anims, "gdm", "gdm1", "1lk", "1lk0", "1tl", "1tl0", "gid", "gid0", "gud", "gud0", "wlk", "wlk0"),
                    AnimationCategory.CombatRun or AnimationCategory.Run
                        or AnimationCategory.CombatMoveBackward or AnimationCategory.MoveBackward
                        or AnimationCategory.CombatMoveLeft or AnimationCategory.MoveLeft
                        or AnimationCategory.CombatMoveRight or AnimationCategory.MoveRight => TryGetClip(anims, "gdm", "gdm1", "1un", "1un0", "1lk", "1lk0", "1tl", "1tl0", "gid", "gid0", "gud", "gud0", "run", "run0"),
                    _ => TryGetClip(anims, "1dl", "1dl0", "1tl", "1tl0", "gid", "gid0", "gud", "gud0", "idl", "idl0", "std", "std0")
                };
            }

            // Stance 2: Submerged / Diving / Third Form
            if (stanceIndex == 2)
            {
                return category switch
                {
                    AnimationCategory.Combat => TryGetClip(anims, "2tl", "2tl0", "btl", "btl0", "idl", "idl0"),
                    AnimationCategory.CombatWalk or AnimationCategory.Walk => TryGetClip(anims, "2lk", "2lk0", "wlk", "wlk0"),
                    AnimationCategory.CombatRun or AnimationCategory.Run
                        or AnimationCategory.CombatMoveBackward or AnimationCategory.MoveBackward
                        or AnimationCategory.CombatMoveLeft or AnimationCategory.MoveLeft
                        or AnimationCategory.CombatMoveRight or AnimationCategory.MoveRight => TryGetClip(anims, "2un", "2un0", "2lk", "2lk0", "run", "run0"),
                    _ => TryGetClip(anims, "2dl", "2dl0", "2tl", "2tl0", "idl", "idl0", "std", "std0")
                };
            }

            // Stance 0: Standard Default Stance
            return category switch
            {
                AnimationCategory.Combat => TryGetClip(anims, "btl", "btl0", "cmb", "cmb0", "idl", "idl0"),
                AnimationCategory.CombatWalk => TryGetClip(anims, "cwlk", "wlk", "wlk0", "crun", "run", "run0", "btl", "btl0", "idl", "idl0"),
                AnimationCategory.CombatRun => TryGetClip(anims, "crun", "run", "run0", "cwlk", "wlk", "wlk0", "btl", "btl0", "idl", "idl0"),
                AnimationCategory.CombatMoveBackward => TryGetClip(anims, "cmvb", "mvb", "mvb0", "crun", "run", "run0", "cwlk", "wlk", "wlk0", "btl", "btl0"),
                AnimationCategory.CombatMoveLeft => TryGetClip(anims, "cmvl", "mvl", "mvl0", "crun", "run", "run0", "cwlk", "wlk", "wlk0", "btl", "btl0"),
                AnimationCategory.CombatMoveRight => TryGetClip(anims, "cmvr", "mvr", "mvr0", "crun", "run", "run0", "cwlk", "wlk", "wlk0", "btl", "btl0"),
                AnimationCategory.Walk => TryGetClip(anims, "wlk", "wlk0", "run", "run0", "idl", "idl0"),
                AnimationCategory.Run => TryGetClip(anims, "run", "run0", "wlk", "wlk0", "idl", "idl0"),
                AnimationCategory.MoveBackward => TryGetClip(anims, "mvb", "mvb0", "run", "run0", "wlk", "wlk0", "idl", "idl0"),
                AnimationCategory.MoveLeft => TryGetClip(anims, "mvl", "mvl0", "run", "run0", "wlk", "wlk0", "idl", "idl0"),
                AnimationCategory.MoveRight => TryGetClip(anims, "mvr", "mvr0", "run", "run0", "wlk", "wlk0", "idl", "idl0"),
                _ => TryGetClip(anims, "idl", "idl0", "std", "std0")
            };
        }

        /// <summary>
        /// Resolves an explicit one-shot stance transition clip (e.g. sp00 stand-up, sp10 drop-down)
        /// when shifting from fromStance to toStance, or null if no dedicated transition clip exists. A state-driven model
        /// changes state through its transition routine instead (<see cref="ResolveStateTransitionRoutine"/>).
        /// </summary>
        public static AnimationClip? ResolveTransitionClip(EntityModel model, byte fromStance, byte toStance)
        {
            // A character model changes between its own clips and its NPC motion set by blending.
            if (model == null || model.Animations.Count == 0 || fromStance == toStance || model.IsCharacter) return null;
            var anims = model.Animations;

            // Transition 0 -> 1 (e.g. Quadruped to Biped, Out to In Shell, Normal to Open Mouth)
            if (fromStance == 0 && toStance == 1)
            {
                return TryGetClip(anims, "sp00", "sp0");
            }

            // Transition 1 -> 0 (e.g. Biped to Quadruped, In to Out of Shell, Open to Closed Mouth)
            if (fromStance == 1 && toStance == 0)
            {
                return TryGetClip(anims, "sp10", "sp1");
            }

            // Transition 0 -> 2 (e.g. Surface to Dive)
            if (fromStance == 0 && toStance == 2)
            {
                return TryGetClip(anims, "sp20", "sp2");
            }

            // Transition 2 -> 0 (e.g. Dive to Surface)
            if (fromStance == 2 && toStance == 0)
            {
                return TryGetClip(anims, "sp30", "sp3");
            }

            return null;
        }

        private static AnimationClip? TryGetClip(IReadOnlyDictionary<string, AnimationClip> anims, params string[] candidateNames)
        {
            foreach (var name in candidateNames)
            {
                if (anims.TryGetValue(name, out var clip))
                {
                    return clip;
                }
            }
            return null;
        }
    }
}
