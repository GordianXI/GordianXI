// tests/Gordian.Engine.Tests/Graphics/SceneEffectPlayerTests.cs
using System.IO;
using System.Linq;
using System.Numerics;
using Gordian.Engine.Graphics;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Events;
using Xunit;

namespace Gordian.Engine.Tests.Graphics
{
    /// <summary>
    /// The effect routines of Port Jeuno event 324's scene files (#192), played from the installed game: the blink
    /// (51402), the sky flash (51327) and the director's <c>fall</c> (51328). Skipped without the game install.
    /// </summary>
    public class SceneEffectPlayerTests
    {
        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;

        private static readonly ZoneParticleFrame ActorFrame = new(new Vector3(0, -2, -10), 0.5f, Vector3.One, Vector3.UnitZ);
        private static readonly ZoneParticleFrame CameraFrame = new(Vector3.Zero, 0.5f, Vector3.One, Vector3.UnitZ);

        private static (SceneEffectPlayer Player, ActorEffectSet Effects)? Open(int fileId)
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var effects = rm.GetSceneEffects(fileId);
            Assert.NotNull(effects);
            var resource = EventSceneResource.Parse(rm.LoadDatBytesByFileId(fileId)!);
            return (new SceneEffectPlayer(resource, effects!), effects!);
        }

        private static string[] Live(SceneEffectPlayer player) =>
            player.Instance.Emitters.Where(e => e.Emitter.Particles.Count > 0).Select(e => e.Layer.Name).OrderBy(n => n).ToArray();

        private static void Run(SceneEffectPlayer player, int frames)
        {
            for (int i = 0; i < frames; i += 5) player.Update(5, ActorFrame, CameraFrame);
        }

        [Fact]
        public void Blink_BlackCardHoldsUntilOpenReplacesIt_ThenKillClearsTheScreen()
        {
            if (Open(51402) is not var (player, effects)) return;
            // The blink's cards sit in front of the camera (setup flag 0x04), kept for scene files.
            Assert.All(effects.Layers, l => Assert.True(SceneEffectPlayer.IsCameraSpace(l.Emitter!)));

            Assert.True(player.Start(1, "bl00"));
            Run(player, 600);
            Assert.Equal(new[] { "bk00" }, Live(player)); // bk00 never expires: the screen stays black

            // open: 0x3F replaces the black card with bk01 (150 frames), md00 and the eye-shaped mask mb00 start with it.
            Assert.True(player.Start(2, "open"));
            Run(player, 20);
            Assert.Equal(new[] { "bk01", "mb00", "md00" }, Live(player));
            Run(player, 200);
            Assert.Equal(new[] { "mb00" }, Live(player)); // the open eye holds until clos replaces it
            Run(player, 400);
            Assert.Empty(Live(player));
            Assert.True(player.IsIdle);

            Assert.True(player.Start(3, "bl00"));
            Run(player, 10);
            Assert.True(player.Start(4, "kill"));
            Run(player, 5);
            Assert.Empty(Live(player));
        }

        [Fact]
        public void SkyFlash_RunsItsSubRoutines_AndStopEndsTheLoopingOnes()
        {
            if (Open(51327) is not var (player, _)) return;
            // mai2 starts cas1 and kie0 at once, stops loop at 370 and starts edxx; at 411 tama starts repeating.
            Assert.True(player.Start(1, "mai2"));
            Run(player, 20);
            Assert.Contains("dp02", Live(player)); // kie0's first generator
            Run(player, 400);
            Assert.True(player.RunningCount >= 1); // tama repeats
            Run(player, 300);
            Assert.Contains("bp06", Live(player)); // tama's generators keep coming

            // stop: 0x5F loop at once and 0x5F tama after 160 frames.
            Assert.True(player.Start(2, "stop"));
            Run(player, 200);
            Assert.Equal(0, player.RunningCount);
            Run(player, 400);
            Assert.True(player.IsIdle);
        }

        [Fact]
        public void TaskStop_EndsOnlyItsOwnRoutine()
        {
            if (Open(51327) is not var (player, _)) return;
            // mai1 starts strt at 242 and loop (repeating) at 322; stopping mai1 later leaves loop running.
            Assert.True(player.Start(7, "mai1"));
            Run(player, 330);
            player.Stop(7);
            Run(player, 200);
            Assert.Equal(1, player.RunningCount);
            Assert.Contains("un00", Live(player));
        }

        [Fact]
        public void Sparkles_AutoRunningGeneratorsWaitForTheirSpawn_EmitUntilKilled_AndFadeInRange()
        {
            // File 70443 (0xCD p = 8): s002 spawns tub5 / tub6 (auto-running, in front of the camera), kil2 kills them.
            if (Open(70443) is not var (player, _)) return;
            Run(player, 60);
            Assert.Empty(Live(player)); // nothing in a scene file runs by itself
            Assert.True(player.Start(6, "s002"));
            Run(player, 400); // well past their 120-frame life: they keep coming
            Assert.Equal(new[] { "tub5", "tub6" }, Live(player));
            // The colour rate (-16 on 0x58) dims the sparkles over their life instead of clearing them at once.
            Assert.All(player.Instance.Emitters.SelectMany(e => e.Emitter.Particles), p => Assert.InRange(p.TextureFactor.X, 0.01f, 1f));
            Assert.True(player.Start(27, "kil2"));
            Run(player, 5);
            Assert.Empty(Live(player));
        }

        [Fact]
        public void BlinkMask_IsBornClosed_OpensOverItsWeightCurves_AndClosReplacesIt()
        {
            // open spawns mb00 (weighted mesh mb, 600-frame life): weight 0 (the open lids) 0 -> 0.854 at 0.229 -> 0.7,
            // weight 1 (closed) 0.96 -> 0.24 (#204).
            if (Open(51402) is not var (player, effects)) return;
            Assert.All(effects.Layers.Where(l => l.Name.StartsWith("mb")), l => Assert.NotNull(l.WeightedMesh));
            Assert.True(player.Start(1, "bl00"));
            Run(player, 10);
            Assert.True(player.Start(2, "open"));
            player.Update(1, ActorFrame, CameraFrame);
            ZoneParticle Mask(string name) => player.Instance.Emitters.Single(e => e.Layer.Name == name).Emitter.Particles.Single();

            // Born with its weights: closed from its first drawn frame.
            var weights = Mask("mb00").MeshWeights;
            Assert.NotNull(weights);
            Assert.InRange(weights[0], -0.01f, 0.01f);
            Assert.InRange(weights[1], 0.9f, 0.96f);

            Run(player, 200);
            weights = Mask("mb00").MeshWeights!;
            Assert.Equal(0.7f, weights[0], 2);
            Assert.Equal(0.24f, weights[1], 2);

            // clos swaps in mb02, which closes the lids again (weight 0 0.7 -> 0, weight 1 0.24 -> 1).
            Assert.True(player.Start(3, "clos"));
            Run(player, 155);
            Assert.DoesNotContain("mb00", Live(player));
            weights = Mask("mb02").MeshWeights!;
            Assert.InRange(weights[0], 0f, 0.05f);
            Assert.InRange(weights[1], 0.9f, 1f);
        }

        [Fact]
        public void Fall_SpawnsItsGeneratorsHighAboveTheActor()
        {
            if (Open(51328) is not var (player, _)) return;
            Assert.True(player.Start(1, "fall"));
            Run(player, 40);
            var live = Live(player);
            Assert.Contains("gl00", live);
            Assert.Contains("bl00", live); // the one camera-following card of the file
            // Raw DAT axes: -Y is up; the flash sits about 229 above the director.
            var glow = player.Instance.Emitters.First(e => e.Layer.Name == "gl05").Emitter;
            Assert.Equal(-229f, glow.Template.RawBasePosition.Y, 0);
            Assert.NotEmpty(glow.Particles);
            Assert.False(SceneEffectPlayer.IsCameraSpace(glow.Template));
        }

        /// <summary>
        /// Upper Jeuno 10221 (#237): Tenzen's sword glow is <c>p1on</c> of file 70831 (<c>gwep</c> and three sparks emitting
        /// for good), and <c>p1of</c>, started 61 frames later as its own task, stops them with op 0x2D, so the glow is
        /// gone once the last particles have lived out their lives.
        /// </summary>
        [Fact]
        public void TenzenSwordGlow_EndsWhenP1ofStopsItsGenerators()
        {
            if (Open(70831) is not var (player, _)) return;
            player.Start(1, "p1on");
            for (int i = 0; i < 61; i++) player.Update(1, ActorFrame, CameraFrame);
            Assert.Contains("gwep", Live(player));
            player.Start(2, "p1of");
            Run(player, 300);
            Assert.Empty(Live(player));
        }

        /// <summary>
        /// Northern San d'Oria 898 (#238): the player's summoning glow is <c>star</c> of file 70609 (generators emitting for
        /// good) and <c>stop</c>, its own task 177 frames later, stops them with op 0x2D, so nothing is left once the
        /// last particles have lived out their lives (the in-game test of 2026-10-03 predates op 0x2D, #132).
        /// </summary>
        [Fact]
        public void SummonGlow_EndsWhenStopStopsItsGenerators()
        {
            if (Open(70609) is not var (player, _)) return;
            player.Start(1, "star");
            for (int i = 0; i < 177; i++) player.Update(1, ActorFrame, CameraFrame);
            Assert.Contains("lgl1", Live(player));
            player.Start(2, "stop");
            Run(player, 600);
            Assert.Empty(Live(player));
        }

        /// <summary>
        /// Windurst Woods 588 (#233 round 2): Apururu's spell (package 5059 <c>mai1</c>) spawns its gold sparks
        /// (<c>g002</c>, the child of the spinning <c>g01a</c>) at the points of list <c>apur</c> (initializer 0x4E). Before
        /// that op was read they all spawned on one spot, so the game showed a single orb where retail shows a ring of sparks
        /// rising around her hand (retail capture <c>233-windurst-woods-cs588.mp4</c>).
        /// </summary>
        [Fact]
        public void ApururuSpellSparks_SpawnAtTheirPointList()
        {
            if (Open(5059) is not var (player, _)) return;
            var sparks = player.Instance.Emitters.First(e => e.Layer.Name == "g002").Emitter;
            Assert.NotNull(sparks.Template.SpawnPoints);
            player.Start(1, "mai1");
            for (int i = 0; i < 100; i++) player.Update(1, ActorFrame, CameraFrame);
            var spots = player.Instance.Emitters.Where(e => e.Layer.Name == "g002")
                .SelectMany(e => e.Emitter.Particles)
                .Select(p => (MathF.Round(p.WorldPosition.X, 2), MathF.Round(p.WorldPosition.Y, 2), MathF.Round(p.WorldPosition.Z, 2)))
                .Distinct().Count();
            Assert.True(spots >= 4, $"the sparks should start at different points, got {spots} distinct spots");
        }
    }
}
