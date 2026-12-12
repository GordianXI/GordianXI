// tests/Gordian.Engine.Tests/Animation/MovingSwingRealPathTests.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Gordian.Core.Animation;
using Gordian.Core.Config;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;
using Gordian.Core.World;
using Gordian.Engine.Actions;
using Gordian.Engine.Animation;
using Gordian.Engine.Input;
using Xunit;

namespace Gordian.Engine.Tests.Animation
{
    /// <summary>
    /// Melee swings while moving on the real path (#511 round 5): the retail model, the locomotion controller locked on and
    /// driven by keys, the classifier, the animation playback and <see cref="EntityAnimationState.EvaluatePose"/>, the pose
    /// the renderer draws. The maintainer's monk is an Elvaan male with hand-to-hand look 484 in both hands (log
    /// 2026-11-13, 0x051 face/race 0x0302); the dual-wield case is a Hume male with two daggers (look 157).
    /// </summary>
    public class MovingSwingRealPathTests
    {
        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;
        private const float Dt = 1f / 144f;

        private static Vector3 Skin(AnimatedMeshVertex v, SkeletonPoseEvaluator.EvaluatedPose pose)
        {
            var p0 = Vector3.Transform(v.Position0, pose.Rotations[v.Joint0]);
            if (v.Joint1 < 0) return pose.Translations[v.Joint0] + p0;
            var p1 = Vector3.Transform(v.Position1, pose.Rotations[v.Joint1]);
            return p0 + v.Weight0 * pose.Translations[v.Joint0] + p1 + v.Weight1 * pose.Translations[v.Joint1];
        }

        /// <summary>
        /// The retail model on the real path: the local player engaged, locked on and moving with <paramref name="key"/> held,
        /// a frame stepping the controller, the classifier and the playback; null without the game install.
        /// </summary>
        private static (EntityModel Model, PlayerEntity Me, Func<AnimationCategory> Frame, AnimationClip? Locomotion)? Setup(
            CharacterRace race, ushort main, ushort sub, GordianKey key, AnimationCategory expected, bool walking)
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var grap = new ushort[9];
            grap[6] = main;
            grap[7] = sub;
            var model = EntityModelLoader.AssembleCharacter(race, 1, grap, rm.LoadDatBytes, rm.LoadDatBytesByFileId)!;

            var world = new WorldState();
            var player = new LocalPlayerState { ServerId = 0x12345678 };
            var me = new PlayerEntity(player.ServerId, 1) { Name = "Me", IsSpawned = true, Hpp = 100 };
            // The animation state runs on a simulated clock that advances Dt a frame (#611): queued swings go stale after two
            // seconds, and on the wall clock a loaded machine stepping these frames slowly dropped the round's later swings.
            long simulated = Stopwatch.GetTimestamp();
            me.Animation.Clock = () => simulated;
            world.UpsertEntity(me);
            var status = new byte[0x60];
            status[38] = 100;
            status[44] = 1;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(status.AsSpan(40), 50u | (50u << 17));
            player.UpdateFromCharStatus(new S2C_0x037_CharStatus(status));
            var input = new InputState();
            Task Send(ReadOnlyMemory<byte> m, bool u) => Task.CompletedTask;
            var service = new PlayerActionService(new SessionProfile(), world, player, new CombatPacketModule(new CombatState(), player, Send),
                new ChatPacketModule(Send), new PartyPacketModule(new PartyState(), Send), new EntityPacketModule(world, player, Send),
                new LifecyclePacketModule(new SessionProfile(), Send), Send);
            var controller = new PlayerLocomotionController(input, InputProfile.CreateCompact(), world, player, service);
            var mob = new WorldEntity(0x9999, 2, EntityType.Monster) { Position = new Vector3(0f, 0f, 10f), IsSpawned = true };
            world.UpsertEntity(mob);
            service.SetTarget(mob);
            service.UiSettings.SetValue(Gordian.Engine.Ui.StockUiSettingKey.AutoLockOnEngage, 0);
            service.Combat!.Engage(mob.ServerId, mob.TargetIndex);
            service.SetLockOn(true);
            controller.CameraYaw = 270f;

            AnimationCategory Frame()
            {
                simulated += (long)(Dt * Stopwatch.Frequency);
                controller.Update(TimeSpan.FromSeconds(Dt));
                var category = AnimationStateClassifier.Classify(me, service.Combat!.IsEngaged, isLocalPlayer: true);
                me.Animation.Advance(Dt, category, me.AnimationSub, model);
                return category;
            }

            input.IsWalking = walking;
            input.SetKeyDown(key);
            for (int i = 0; i < 100; i++) Frame();
            Assert.Equal(expected, me.Animation.Current);
            // #1084: strafes at 3.75 yalms/s, steps back and walks at a third of the run (5.0), runs at the run
            byte speed = expected switch
            {
                AnimationCategory.CombatMoveLeft or AnimationCategory.CombatMoveRight => 38,
                AnimationCategory.CombatMoveBackward => 17,
                _ => walking ? (byte)17 : (byte)50,
            };
            Assert.Equal(speed, me.Speed);
            var locomotion = NpcStanceResolver.ResolveTargetClip(model, expected);
            Assert.Same(locomotion, me.Animation.CurrentClip);
            return (model, me, Frame, locomotion);
        }

        /// <summary>
        /// Round 9 (retail-verified, the maintainer's capture of 2026-11-13): while moving, every hand-to-hand hit plays the main
        /// hand's moving attack (Elvaan male atf0 / atb0 / atl0 / atr0), off-hand hits and kicks included. The packs have no
        /// moving off-hand punch, and retail does not borrow the standing one.
        /// </summary>
        [Theory]
        [InlineData(GordianKey.D, AnimationCategory.CombatMoveRight, "atr0", false)]
        [InlineData(GordianKey.S, AnimationCategory.CombatMoveBackward, "atb0", false)]
        [InlineData(GordianKey.A, AnimationCategory.CombatMoveLeft, "atl0", true)]
        public void AMovingHandToHandRound_UsesTheMainHandsMovingAttack(GordianKey key, AnimationCategory expected, string moving, bool walking)
        {
            if (Setup(CharacterRace.ElvaanMale, 484, 484, key, expected, walking) is not var (model, me, Frame, locomotion)) return;
            for (ushort h = 0; h < 4; h++) me.Animation.EnqueueAction(Swing(me, h)); // main, off hand, kick, kick

            var routines = new HashSet<string>();
            for (int i = 0; i < 144 * 5; i++)
            {
                Frame();
                if (me.Animation.ActiveRoutine is not { } routine) continue;
                routines.Add(routine.Name);
                Assert.Same(locomotion, me.Animation.LowerBodyClip);
            }
            Assert.Equal(new[] { moving }, routines.ToArray());
        }

        private static ActionRequest Swing(PlayerEntity me, ushort subKind) => new()
        {
            ActorId = me.ServerId, Motion = ActionMotion.Swing, Category = ActionCategory.BasicAttack, SubKind = subKind,
            ReceivedTimestamp = me.Animation.Now
        };

        /// <summary>
        /// Round 8: the main-hand weapon (its grip re-parented into the right hand) stays rigidly in the hand through swings and
        /// hit reactions, standing and strafing.
        /// </summary>
        [Theory]
        [InlineData(GordianKey.D, AnimationCategory.CombatMoveRight, true)]
        [InlineData(GordianKey.D, AnimationCategory.CombatMoveRight, false)]
        public void TheMainHandWeapon_StaysInTheHand_ThroughSwingsAndHitReactions(GordianKey key, AnimationCategory strafe, bool moving) =>
            AssertWeaponStaysInHand(key, strafe, moving, weaponSlot: 0, handReference: 127);

        /// <summary>
        /// #546: the off-hand claw of a hand-to-hand weapon (its mount joint re-parented into the left hand, reference 126) stays
        /// rigidly in the left hand through swings and hit reactions, standing and strafing. Before the fix it was carried by
        /// the clips' own mount track and drifted up to about 0.2 yalm in swings and 0.6 yalm in hit reactions.
        /// </summary>
        [Theory]
        [InlineData(GordianKey.D, AnimationCategory.CombatMoveRight, true)]
        [InlineData(GordianKey.D, AnimationCategory.CombatMoveRight, false)]
        public void TheOffHandWeapon_StaysInTheHand_ThroughSwingsAndHitReactions(GordianKey key, AnimationCategory strafe, bool moving) =>
            AssertWeaponStaysInHand(key, strafe, moving, weaponSlot: 1, handReference: 126);

        /// <summary>
        /// #548 round 1: while strafing and attacking, the head keeps looking where the strafe looks, with the swing's own head
        /// motion on top. The moving swings twist the chest up to about 140 degrees at the strike while the head turns far
        /// less; placed on the strafe's chest the head flicked up to 95 degrees off (Elvaan male backward, 76 left), jumping
        /// up to 49 degrees in two frames at 144 fps, "parallel with my shoulder" for a couple of frames in the maintainer's
        /// test. With the head turned with the body it stays within 45 degrees (Elvaan male strafing right 43, the others
        /// 19-30) and moves at most 12 degrees in a frame (the strike's own whip; before, up to about 25).
        /// </summary>
        [Theory]
        [InlineData(CharacterRace.ElvaanMale, (ushort)484, GordianKey.D, AnimationCategory.CombatMoveRight)]
        [InlineData(CharacterRace.ElvaanMale, (ushort)484, GordianKey.A, AnimationCategory.CombatMoveLeft)]
        [InlineData(CharacterRace.ElvaanMale, (ushort)484, GordianKey.S, AnimationCategory.CombatMoveBackward)]
        [InlineData(CharacterRace.HumeMale, (ushort)157, GordianKey.D, AnimationCategory.CombatMoveRight)]
        [InlineData(CharacterRace.Galka, (ushort)484, GordianKey.A, AnimationCategory.CombatMoveLeft)]
        [InlineData(CharacterRace.TaruMale, (ushort)484, GordianKey.D, AnimationCategory.CombatMoveRight)]
        public void ASwingWhileStrafing_KeepsTheHeadOnTheStrafesLook(CharacterRace race, ushort weapon, GordianKey key, AnimationCategory strafe)
        {
            if (Setup(race, weapon, weapon, key, strafe, false) is not var (model, me, Frame, locomotion)) return;
            var skeleton = model.Skeleton!;
            var overrides = model.ParentOverrides!;
            int head = skeleton.References[5].Index;
            static float Degrees(Quaternion q) => 2f * MathF.Acos(Math.Min(1f, Math.Abs(Quaternion.Normalize(q).W))) * 180f / MathF.PI;

            float most = 0f, fastest = 0f, previous = 0f;
            int swingFrames = 0;
            var buffers = new AnimationPoseBuffers();
            for (int f = 0; f < 144 * 4; f++)
            {
                if (f % 144 == 10) me.Animation.EnqueueAction(Swing(me, (ushort)(f / 144 % 2)));
                Frame();
                // The renderer poses into the character's reused buffers (#724): the same pose, every frame, moving swing or not.
                var reused = me.Animation.EvaluatePose(skeleton, overrides, buffers);
                var fresh = me.Animation.EvaluatePose(skeleton, overrides);
                Assert.Equal(fresh.Rotations, reused.Rotations);
                Assert.Equal(fresh.Translations, reused.Translations);
                Assert.Equal(fresh.Scales, reused.Scales);
                if (me.Animation.LowerBodyClip is not { } lowerBody) continue;
                swingFrames++;
                var pose = me.Animation.EvaluatePose(skeleton, overrides);
                var strafing = SkeletonPoseEvaluator.EvaluatePose(skeleton, lowerBody, me.Animation.LowerBodyElapsedSeconds, true, overrides);
                float off = Degrees(pose.Rotations[head] * Quaternion.Inverse(strafing.Rotations[head]));
                most = Math.Max(most, off);
                if (swingFrames > 1) fastest = Math.Max(fastest, Math.Abs(off - previous));
                previous = off;
            }
            Assert.True(swingFrames > 250, $"{swingFrames} swing frames");
            Assert.True(most < 45f, $"the head turned {most:F0} degrees off the strafe's look");
            Assert.True(fastest < 15f, $"the head jumped {fastest:F1} degrees in one frame");
        }

        private static void AssertWeaponStaysInHand(GordianKey key, AnimationCategory strafe, bool moving, int weaponSlot, int handReference)
        {
            if (Setup(CharacterRace.ElvaanMale, 484, 484, key, strafe, false) is not var (model, me, Frame, _)) return;
            var skeleton = model.Skeleton!;
            var overrides = model.ParentOverrides!;
            int rightHand = skeleton.References[handReference].Index;
            var claw = model.AnimatedMeshGroups.Where(g => g.WeaponSlot == weaponSlot).SelectMany(g => g.Vertices).Take(40).ToArray();
            Assert.NotEmpty(claw);
            // Standing, the frames step the animation alone, on a simulated clock of their own (#611).
            long standing = me.Animation.Now;
            if (!moving) me.Animation.Clock = () => standing;
            Func<AnimationCategory> step = moving ? Frame : () =>
            {
                standing += (long)(Dt * Stopwatch.Frequency);
                me.Animation.Advance(Dt, AnimationCategory.Combat, 0, model);
                return AnimationCategory.Combat;
            };
            for (int i = 0; i < 60; i++) step();
            Vector3 InHand(SkeletonPoseEvaluator.EvaluatedPose pose, AnimatedMeshVertex v) =>
                Vector3.Transform(Skin(v, pose) - pose.Translations[rightHand], Quaternion.Inverse(pose.Rotations[rightHand]));
            var first = me.Animation.EvaluatePose(skeleton, overrides);
            var held = claw.Select(v => InHand(first, v)).ToArray();
            float drift = 0f;
            for (int f = 0; f < 144 * 5; f++)
            {
                if (f % 144 == 10) me.Animation.EnqueueAction(Swing(me, (ushort)(f / 144 % 2)));
                if (f % 144 == 100) me.Animation.EnqueueReaction(new HitReaction(default, 1f, 0, f % 288 == 100, default, 0, 0, 0, me.Animation.Now, default, default));
                step();
                var pose = me.Animation.EvaluatePose(skeleton, overrides);
                for (int k = 0; k < claw.Length; k++) drift = Math.Max(drift, Vector3.Distance(InHand(pose, claw[k]), held[k]));
            }
            Assert.True(drift < 0.002f, $"weapon slot {weaponSlot} drifted {drift:F3} yalm from the hand");
        }

        [Theory]
        [InlineData(CharacterRace.ElvaanMale, (ushort)484, (ushort)484, GordianKey.D, AnimationCategory.CombatMoveRight)]
        [InlineData(CharacterRace.ElvaanMale, (ushort)484, (ushort)484, GordianKey.A, AnimationCategory.CombatMoveLeft)]
        [InlineData(CharacterRace.ElvaanMale, (ushort)484, (ushort)484, GordianKey.S, AnimationCategory.CombatMoveBackward)]
        [InlineData(CharacterRace.ElvaanMale, (ushort)484, (ushort)484, GordianKey.W, AnimationCategory.CombatRun)]
        [InlineData(CharacterRace.HumeMale, (ushort)157, (ushort)157, GordianKey.D, AnimationCategory.CombatMoveRight)]
        [InlineData(CharacterRace.HumeMale, (ushort)157, (ushort)157, GordianKey.S, AnimationCategory.CombatMoveBackward)]
        // Walking (round 5 correction): the same, at the walk's pace.
        [InlineData(CharacterRace.ElvaanMale, (ushort)484, (ushort)484, GordianKey.W, AnimationCategory.CombatWalk, true)]
        [InlineData(CharacterRace.ElvaanMale, (ushort)484, (ushort)484, GordianKey.D, AnimationCategory.CombatMoveRight, true)]
        [InlineData(CharacterRace.ElvaanMale, (ushort)484, (ushort)484, GordianKey.A, AnimationCategory.CombatMoveLeft, true)]
        [InlineData(CharacterRace.ElvaanMale, (ushort)484, (ushort)484, GordianKey.S, AnimationCategory.CombatMoveBackward, true)]
        [InlineData(CharacterRace.HumeMale, (ushort)157, (ushort)157, GordianKey.W, AnimationCategory.CombatWalk, true)]
        public void ASwingWhileMoving_KeepsTheLegs_AndTheWeaponsInTheHands(CharacterRace race, ushort main, ushort sub, GordianKey key, AnimationCategory expected,
            bool walking = false)
        {
            if (Setup(race, main, sub, key, expected, walking) is not var (model, me, Frame, locomotion)) return;
            var skeleton = model.Skeleton!;

            // An auto-attack round: three hits, main and off hand.
            for (int h = 0; h < 3; h++)
            {
                me.Animation.EnqueueAction(new ActionRequest
                {
                    ActorId = me.ServerId, Motion = ActionMotion.Swing, Category = ActionCategory.BasicAttack, SubKind = (ushort)(h % 2),
                    ReceivedTimestamp = me.Animation.Now
                });
            }

            var overrides = model.ParentOverrides;
            var weapons = model.AnimatedMeshGroups.Where(g => g.WeaponSlot is 0 or 1).SelectMany(g => g.Vertices).ToArray();
            Assert.NotEmpty(weapons);
            int leftHand = skeleton.References[126].Index, rightHand = skeleton.References[127].Index;
            var legJoints = Enumerable.Range(0, skeleton.Count).Where(j => !LocomotionLayering.IsUpperBody(skeleton, j, overrides)).ToArray();
            Assert.Contains(LocomotionLayering.Pelvis(skeleton), legJoints);
            int swingFrames = 0;
            for (int i = 0; i < 144 * 3; i++)
            {
                Assert.Equal(expected, Frame());
                if (me.Animation.ActiveRoutine is not { } routine || !routine.Name.StartsWith("at", StringComparison.Ordinal) && !routine.Name.StartsWith("bt", StringComparison.Ordinal)) continue;
                swingFrames++;

                // The legs: exactly the walk, run, strafe or back step, on its own clock.
                Assert.Same(locomotion, me.Animation.LowerBodyClip);
                var shown = me.Animation.EvaluatePose(skeleton, overrides);
                var legs = SkeletonPoseEvaluator.EvaluatePose(skeleton, locomotion, me.Animation.LowerBodyElapsedSeconds, true, overrides);
                // The torso too: the spine up to the chest keeps the locomotion's twist (round 6: it turned square to the mob).
                foreach (int j in legJoints.Concat(Enumerable.Range(0, skeleton.Count).Where(j => LocomotionLayering.IsSpine(skeleton, j))))
                {
                    Assert.Equal(legs.Rotations[j], shown.Rotations[j]);
                    Assert.Equal(legs.Translations[j], shown.Translations[j]);
                }

                // The weapons: where the swing holds them, relative to the hands (outside the cross-fade into the swing).
                if (me.Animation.IsBlending) continue;
                var swing = SkeletonPoseEvaluator.EvaluatePose(skeleton, me.Animation.CurrentClip, me.Animation.ElapsedSeconds, me.Animation.LoopsCurrentClip, overrides);
                int chest = LocomotionLayering.Chest(skeleton);
                var turn = Quaternion.Normalize(shown.Rotations[chest] * Quaternion.Inverse(swing.Rotations[chest]));
                foreach (var v in weapons)
                {
                    Vector3 inSwing = Skin(v, swing), inShown = Skin(v, shown);
                    Assert.True(Vector3.Distance(Vector3.Transform(inSwing - swing.Translations[leftHand], turn), inShown - shown.Translations[leftHand]) < 0.002f
                        || Vector3.Distance(Vector3.Transform(inSwing - swing.Translations[rightHand], turn), inShown - shown.Translations[rightHand]) < 0.002f);
                }
            }
            Assert.True(swingFrames > 60, $"{swingFrames} swing frames");
        }
    }
}
