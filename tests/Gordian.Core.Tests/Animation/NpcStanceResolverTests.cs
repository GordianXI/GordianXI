// tests/Gordian.Core.Tests/Animation/NpcStanceResolverTests.cs
using System.Collections.Generic;
using Gordian.Core.Animation;
using Gordian.Core.Resources.Models;
using Xunit;

namespace Gordian.Core.Tests.Animation
{
    public class NpcStanceResolverTests
    {
        private static EntityModel CreateModelWithClips(params string[] clipNames)
        {
            var model = new EntityModel { Name = "TestMob" };
            foreach (var name in clipNames)
            {
                var clip = new AnimationClip
                {
                    Name = name,
                    NumFrames = 30,
                    KeyFrameDuration = 1.0f
                };
                model.Animations[name] = clip;
            }
            return model;
        }

        [Fact]
        public void ResolveEffectiveStance_Uragnite_TogglesShellAtSub5()
        {
            var uragnite = CreateModelWithClips("shel", "idl0", "btl0", "wlk0", "run0", "1tl0", "gud0", "atm5");

            // AnimationSub 0 or 4 is out of shell
            Assert.Equal(0, NpcStanceResolver.ResolveEffectiveStance(uragnite, 0));
            Assert.Equal(0, NpcStanceResolver.ResolveEffectiveStance(uragnite, 4));

            // AnimationSub 5 is in shell
            Assert.Equal(1, NpcStanceResolver.ResolveEffectiveStance(uragnite, 5));

            // Target clips
            var openClip = NpcStanceResolver.ResolveTargetClip(uragnite, AnimationCategory.Combat, 0);
            Assert.NotNull(openClip);
            Assert.Equal("btl0", openClip.Name);

            var shellClip = NpcStanceResolver.ResolveTargetClip(uragnite, AnimationCategory.Combat, 1);
            Assert.NotNull(shellClip);
            Assert.Equal("1tl0", shellClip.Name);
        }

        [Fact]
        public void ResolveEffectiveStance_Omega_TogglesBipedAtSub1_AndHasTransitions()
        {
            var omega = CreateModelWithClips(
                "omeg", "idl0", "btl0", "wlk0", "run0",
                "1dl0", "1tl0", "1lk0", "1un0",
                "sp00", "sp10", "ded0", "de10"
            );

            // Stance 0 (Quadruped)
            Assert.Equal(0, NpcStanceResolver.ResolveEffectiveStance(omega, 0));
            Assert.Equal("idl0", NpcStanceResolver.ResolveTargetClip(omega, AnimationCategory.Idle, 0)?.Name);
            Assert.Equal("btl0", NpcStanceResolver.ResolveTargetClip(omega, AnimationCategory.Combat, 0)?.Name);
            Assert.Equal("wlk0", NpcStanceResolver.ResolveTargetClip(omega, AnimationCategory.Walk, 0)?.Name);
            Assert.Equal("run0", NpcStanceResolver.ResolveTargetClip(omega, AnimationCategory.Run, 0)?.Name);

            // Stance 1 (Bipedal)
            Assert.Equal(1, NpcStanceResolver.ResolveEffectiveStance(omega, 1));
            Assert.Equal("1dl0", NpcStanceResolver.ResolveTargetClip(omega, AnimationCategory.Idle, 1)?.Name);
            Assert.Equal("1tl0", NpcStanceResolver.ResolveTargetClip(omega, AnimationCategory.Combat, 1)?.Name);
            Assert.Equal("1lk0", NpcStanceResolver.ResolveTargetClip(omega, AnimationCategory.Walk, 1)?.Name);
            Assert.Equal("1un0", NpcStanceResolver.ResolveTargetClip(omega, AnimationCategory.Run, 1)?.Name);

            // Transitions: 0 -> 1 is sp00 (stand-up), 1 -> 0 is sp10 (drop-down)
            var transStand = NpcStanceResolver.ResolveTransitionClip(omega, 0, 1);
            Assert.NotNull(transStand);
            Assert.Equal("sp00", transStand.Name);

            var transDrop = NpcStanceResolver.ResolveTransitionClip(omega, 1, 0);
            Assert.NotNull(transDrop);
            Assert.Equal("sp10", transDrop.Name);
        }

        [Fact]
        public void ResolveEffectiveStance_Hpemde_TogglesOpenMouthAndDiving()
        {
            var hpemde = CreateModelWithClips(
                "hebi", "idl0", "btl0", "wlk0", "run0",
                "1dl0", "1tl0", "1lk0", "1un0",
                "2dl0", "2tl0", "2lk0", "2un0",
                "sp00", "sp10", "sp20", "sp30", "dd00", "dd10"
            );

            // Sub 0 or 6 is normal
            Assert.Equal(0, NpcStanceResolver.ResolveEffectiveStance(hpemde, 0));
            Assert.Equal(0, NpcStanceResolver.ResolveEffectiveStance(hpemde, 6));

            // Sub 3 is open mouth
            Assert.Equal(1, NpcStanceResolver.ResolveEffectiveStance(hpemde, 3));
            Assert.Equal("1dl0", NpcStanceResolver.ResolveTargetClip(hpemde, AnimationCategory.Idle, 1)?.Name);

            // Sub 5 is diving / submerged
            Assert.Equal(2, NpcStanceResolver.ResolveEffectiveStance(hpemde, 5));
            Assert.Equal("2dl0", NpcStanceResolver.ResolveTargetClip(hpemde, AnimationCategory.Idle, 2)?.Name);
            Assert.Equal("2lk0", NpcStanceResolver.ResolveTargetClip(hpemde, AnimationCategory.Walk, 2)?.Name);

            // Transitions
            Assert.Equal("sp00", NpcStanceResolver.ResolveTransitionClip(hpemde, 0, 1)?.Name);
            Assert.Equal("sp10", NpcStanceResolver.ResolveTransitionClip(hpemde, 1, 0)?.Name);
            Assert.Equal("sp20", NpcStanceResolver.ResolveTransitionClip(hpemde, 0, 2)?.Name);
            Assert.Equal("sp30", NpcStanceResolver.ResolveTransitionClip(hpemde, 2, 0)?.Name);
        }

        [Fact]
        public void ResolveEffectiveStance_Adamantoise_GuardsAtSub1()
        {
            var turtle = CreateModelWithClips("adam", "idl0", "btl0", "wlk0", "run0", "1tl0", "gid0", "gud0", "sp00", "sp10");

            Assert.Equal(0, NpcStanceResolver.ResolveEffectiveStance(turtle, 0));
            Assert.Equal(0, NpcStanceResolver.ResolveEffectiveStance(turtle, 2)); // Out of shell
            Assert.Equal(1, NpcStanceResolver.ResolveEffectiveStance(turtle, 1)); // Into shell

            // When in guard stance, combat resolves to 1tl0 (or gid0)
            Assert.Equal("1tl0", NpcStanceResolver.ResolveTargetClip(turtle, AnimationCategory.Combat, 1)?.Name);

            // Transitions
            Assert.Equal("sp00", NpcStanceResolver.ResolveTransitionClip(turtle, 0, 1)?.Name);
            Assert.Equal("sp10", NpcStanceResolver.ResolveTransitionClip(turtle, 1, 0)?.Name);
        }

        [Fact]
        public void ResolveEffectiveStance_Gargouille_TogglesFlightAndRoosting()
        {
            var garg = CreateModelWithClips(
                "garg", "idl0", "btl0", "wlk0", "run0",
                "1dl0", "1tl0", "1lk0", "1un0",
                "2dl0", "2tl0",
                "sp00", "sp10", "sp20", "sp30"
            );

            // Sub 4 is Standing / Grounded (Stance 0)
            Assert.Equal(0, NpcStanceResolver.ResolveEffectiveStance(garg, 4));
            Assert.Equal("idl0", NpcStanceResolver.ResolveTargetClip(garg, AnimationCategory.Idle, 0)?.Name);
            Assert.Equal("wlk0", NpcStanceResolver.ResolveTargetClip(garg, AnimationCategory.Walk, 0)?.Name);

            // Sub 5 is Flying (Stance 1)
            Assert.Equal(1, NpcStanceResolver.ResolveEffectiveStance(garg, 5));
            Assert.Equal("1dl0", NpcStanceResolver.ResolveTargetClip(garg, AnimationCategory.Idle, 1)?.Name);
            Assert.Equal("1lk0", NpcStanceResolver.ResolveTargetClip(garg, AnimationCategory.Walk, 1)?.Name);

            // Sub 2 is Roosting (Stance 2)
            Assert.Equal(2, NpcStanceResolver.ResolveEffectiveStance(garg, 2));
            Assert.Equal("2dl0", NpcStanceResolver.ResolveTargetClip(garg, AnimationCategory.Idle, 2)?.Name);

            // Transitions: 0 -> 1 is sp00 (takeoff), 1 -> 0 is sp10 (landing)
            Assert.Equal("sp00", NpcStanceResolver.ResolveTransitionClip(garg, 0, 1)?.Name);
            Assert.Equal("sp10", NpcStanceResolver.ResolveTransitionClip(garg, 1, 0)?.Name);
            Assert.Equal("sp20", NpcStanceResolver.ResolveTransitionClip(garg, 0, 2)?.Name);
            Assert.Equal("sp30", NpcStanceResolver.ResolveTransitionClip(garg, 2, 0)?.Name);
        }

        [Fact]
        public void ResolveEffectiveStance_Imp_TogglesBrokenHornStance()
        {
            var imp = CreateModelWithClips(
                "imp", "idl0", "btl0", "wlk0", "run0",
                "1dl0", "1tl0", "1lk0", "1un0",
                "sp00", "sp10"
            );

            // Sub 4 is Horn Intact (Stance 0)
            Assert.Equal(0, NpcStanceResolver.ResolveEffectiveStance(imp, 4));
            Assert.Equal("idl0", NpcStanceResolver.ResolveTargetClip(imp, AnimationCategory.Idle, 0)?.Name);

            // Sub 5 is Horn Broken (Stance 1)
            Assert.Equal(1, NpcStanceResolver.ResolveEffectiveStance(imp, 5));
            Assert.Equal("1dl0", NpcStanceResolver.ResolveTargetClip(imp, AnimationCategory.Idle, 1)?.Name);
            Assert.Equal("1tl0", NpcStanceResolver.ResolveTargetClip(imp, AnimationCategory.Combat, 1)?.Name);

            // Transitions: 0 -> 1 is sp00 (break), 1 -> 0 is sp10 (restore)
            Assert.Equal("sp00", NpcStanceResolver.ResolveTransitionClip(imp, 0, 1)?.Name);
            Assert.Equal("sp10", NpcStanceResolver.ResolveTransitionClip(imp, 1, 0)?.Name);
        }

        [Fact]
        public void ResolveEffectiveStance_ConventionFallback_DetectsMode1Clips()
        {
            var customMob = CreateModelWithClips("idl0", "1dl0", "btl0", "1tl0");

            Assert.Equal(0, NpcStanceResolver.ResolveEffectiveStance(customMob, 0));
            Assert.Equal(1, NpcStanceResolver.ResolveEffectiveStance(customMob, 1));
            Assert.Equal(0, NpcStanceResolver.ResolveEffectiveStance(customMob, 99)); // Unknown sub defaults to 0
        }

        /// <summary>
        /// #75: a death stored in body-region parts is joined under its stem (ded), which plays before part 0 alone.
        /// </summary>
        [Fact]
        public void ResolveTargetClip_Death_PrefersTheJoinedStem()
        {
            var mob = CreateModelWithClips("idl", "idl0", "ded", "ded0", "de1", "de10");
            Assert.Equal("ded", NpcStanceResolver.ResolveTargetClip(mob, AnimationCategory.Death, 0)!.Name);
            Assert.Equal("de1", NpcStanceResolver.ResolveTargetClip(mob, AnimationCategory.Death, 1)!.Name);
            var single = CreateModelWithClips("idl0", "ded0");
            Assert.Equal("ded0", NpcStanceResolver.ResolveTargetClip(single, AnimationCategory.Death, 0)!.Name);
        }

        /// <summary>
        /// A character model with its race's NPC motion set: the clips a loader would give it, the NPC set's keyed under
        /// <see cref="NpcStanceResolver.NpcIdleClip"/> and the rest, with the clips' own names.
        /// </summary>
        private static EntityModel CreateCharacterWithNpcSet(bool withNpcSet = true)
        {
            var model = CreateModelWithClips("idl", "wlk", "run", "btl", "mvb", "ded", "gdm1", "sp00");
            model.IsCharacter = true;
            if (!withNpcSet) return model;
            model.Animations[NpcStanceResolver.NpcIdleClip] = new AnimationClip { Name = "idl", NumFrames = 15, KeyFrameDuration = 0.3f };
            model.Animations[NpcStanceResolver.NpcWalkClip] = new AnimationClip { Name = "wlk", NumFrames = 17, KeyFrameDuration = 0.5f };
            model.Animations[NpcStanceResolver.NpcRunClip] = new AnimationClip { Name = "run", NumFrames = 11, KeyFrameDuration = 0.5f };
            return model;
        }

        /// <summary>
        /// #967: a race-model NPC sent with sub-animation 1 (5 with the spawn bit, as LandSandBoat sends Gondebaud) stands on
        /// its NPC motion set; 0, 2, 3 and 4 keep the race's own.
        /// </summary>
        [Theory]
        [InlineData(1, NpcStanceResolver.NpcMotionStance)]
        [InlineData(5, NpcStanceResolver.NpcMotionStance)]
        [InlineData(0, 0)]
        [InlineData(4, 0)]
        [InlineData(2, 0)]
        [InlineData(3, 0)]
        public void ResolveEffectiveStance_Character_TakesTheNpcSetOnSubAnimation1(byte sub, byte expected)
        {
            Assert.Equal(expected, NpcStanceResolver.ResolveEffectiveStance(CreateCharacterWithNpcSet(), sub));
        }

        /// <summary>A character model without an NPC motion set (a race with none) stays on its own clips.</summary>
        [Fact]
        public void ResolveEffectiveStance_CharacterWithoutNpcSet_StaysOnStance0()
        {
            Assert.Equal(0, NpcStanceResolver.ResolveEffectiveStance(CreateCharacterWithNpcSet(withNpcSet: false), 1));
        }

        /// <summary>
        /// #967: on the NPC stance the idle, walk and run are the NPC set's (named as the race's, as retail reports them), and
        /// everything else, the battle stance, strafing and death among them, the race's own. The stance-1 lists of the
        /// monster families are not used: they would walk a character on its 2-frame <c>gdm1</c>. No transition clip.
        /// </summary>
        [Fact]
        public void ResolveTargetClip_CharacterOnNpcStance_PlaysTheNpcSetForIdleWalkAndRun()
        {
            var model = CreateCharacterWithNpcSet();
            byte stance = NpcStanceResolver.NpcMotionStance;
            Assert.Same(model.Animations[NpcStanceResolver.NpcIdleClip], NpcStanceResolver.ResolveTargetClip(model, AnimationCategory.Idle, stance));
            Assert.Same(model.Animations[NpcStanceResolver.NpcWalkClip], NpcStanceResolver.ResolveTargetClip(model, AnimationCategory.Walk, stance));
            Assert.Same(model.Animations[NpcStanceResolver.NpcRunClip], NpcStanceResolver.ResolveTargetClip(model, AnimationCategory.Run, stance));
            Assert.Equal("idl", NpcStanceResolver.ResolveTargetClip(model, AnimationCategory.Idle, stance)!.Name);
            Assert.Same(model.Animations["btl"], NpcStanceResolver.ResolveTargetClip(model, AnimationCategory.Combat, stance));
            Assert.Same(model.Animations["mvb"], NpcStanceResolver.ResolveTargetClip(model, AnimationCategory.MoveBackward, stance));
            Assert.Same(model.Animations["ded"], NpcStanceResolver.ResolveTargetClip(model, AnimationCategory.Death, stance));
            Assert.Same(model.Animations["idl"], NpcStanceResolver.ResolveTargetClip(model, AnimationCategory.Idle, 0));
            Assert.Same(model.Animations["wlk"], NpcStanceResolver.ResolveTargetClip(model, AnimationCategory.Walk, 0));
            Assert.Null(NpcStanceResolver.ResolveTransitionClip(model, 0, stance));
            Assert.Null(NpcStanceResolver.ResolveTransitionClip(model, stance, 0));
        }
    }
}
