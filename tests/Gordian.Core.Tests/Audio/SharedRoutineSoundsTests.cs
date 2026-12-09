// tests/Gordian.Core.Tests/Audio/SharedRoutineSoundsTests.cs
using System;
using System.Collections.Generic;
using System.Linq;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Events;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;
using Xunit;

namespace Gordian.Core.Tests.Audio
{
    /// <summary>The sounds of the shared <c>ROM/0/0</c> routines that chants and releases link (#804).</summary>
    public class SharedRoutineSoundsTests
    {
        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;
        private readonly ITestOutputHelper _output;

        public SharedRoutineSoundsTests(ITestOutputHelper output) => _output = output;

        private static SceneCommand Command(SceneCommandKind kind, byte op, int start, string reference) =>
            new(op, kind, start, 0, reference, 0);

        /// <summary>
        /// A small shared file: a chant circle, its release stop and flash, a flash with a sound command, a parent routine;
        /// its sound generators and pointers read from sections as the file's are, and the flute's shared pointer.
        /// </summary>
        private static EventSceneResource SharedFile()
        {
            var file = EventSceneResource.Parse(PresentationDatBuilder.Dat(
                Resources.ParticleGeneratorDecoderTests.GeneratorSection("gn2s", "5032"), PresentationDatBuilder.SoundPointer("5032", 5032),
                Resources.ParticleGeneratorDecoderTests.GeneratorSection("ge4s", "5017"), PresentationDatBuilder.SoundPointer("5017", 5017),
                PresentationDatBuilder.SoundPointer("5051", 5051), PresentationDatBuilder.SoundPointer("sefl", 21001)));
            file.AddRoutine(new SceneRoutine
            {
                Name = "ner2",
                TotalFrames = 1800,
                Commands = new[]
                {
                    Command(SceneCommandKind.SpawnGenerator, 0x02, 0, "gn2s"),
                    Command(SceneCommandKind.SpawnGenerator, 0x02, 0, "gn20"),
                },
            });
            file.AddRoutine(new SceneRoutine
            {
                Name = "stwh",
                TotalFrames = 1,
                Commands = new[]
                {
                    Command(SceneCommandKind.KillGenerator, 0x1E, 0, "gn2s"),
                    Command(SceneCommandKind.KillGenerator, 0x1E, 0, "gn20"),
                },
            });
            file.AddRoutine(new SceneRoutine { Name = "eis4", TotalFrames = 110, Commands = new[] { Command(SceneCommandKind.SpawnGenerator, 0x02, 0, "ge4s") } });
            file.AddRoutine(new SceneRoutine { Name = "shao", TotalFrames = 150, Commands = new[] { Command(SceneCommandKind.Sound, 0x0A, 0, "5051") } });
            file.AddRoutine(new SceneRoutine { Name = "pare", TotalFrames = 20, Commands = new[] { Command(SceneCommandKind.StartRoutine, 0x03, 12, "eis4") } });
            return file;
        }

        /// <summary>Op 0x3F replaces a generator: the outgoing one's sound is killed and the incoming one's plays, as in a cutscene.</summary>
        [Fact]
        public void ReplaceGenerator_KillsTheOutgoingSound_AndPlaysTheIncoming()
        {
            var file = SharedFile();
            file.AddRoutine(new SceneRoutine
            {
                Name = "swap",
                TotalFrames = 20,
                Commands = new[] { new SceneCommand(0x3F, SceneCommandKind.ReplaceGenerator, 5, 0, "gn2s", 0, "ge4s") },
            });

            var cues = new SharedRoutineSounds(file).Of("swap");

            Assert.Equal(new[] { (5, "gn2s", true, 0), (5, "ge4s", false, 5017) }, cues.Select(c => (c.Tick, c.Generator, c.IsKill, c.Choices.FirstOrDefault())));
        }

        /// <summary>A release's stop routine kills the chant's sound generator at its tick; a kill of a generator without a sound is no cue.</summary>
        [Fact]
        public void StopRoutine_KillsTheChantsSoundGenerator()
        {
            var kill = Assert.Single(new SharedRoutineSounds(SharedFile()).Of("stwh"));
            Assert.Equal((0, "gn2s", true), (kill.Tick, kill.Generator, kill.IsKill));
        }

        [Fact]
        public void SustainedRoutine_HoldsItsSound_AndAShortOneDoesNot()
        {
            var sounds = new SharedRoutineSounds(SharedFile());
            var chant = Assert.Single(sounds.Of("ner2"));
            Assert.Equal((0, 5032, true), (chant.Tick, chant.Choices[0], chant.Held));
            var flash = Assert.Single(sounds.Of("eis4"));
            Assert.Equal((5017, false), (flash.Choices[0], flash.Held));
        }

        [Fact]
        public void StartedRoutines_AddTheirSoundsAtTheirStart()
        {
            var cue = Assert.Single(new SharedRoutineSounds(SharedFile()).Of("pare"));
            Assert.Equal((12, 5017), (cue.Tick, cue.Choices[0]));
        }

        /// <summary>A shared routine's sound commands count; a presentation's come through its motion routines instead.</summary>
        [Fact]
        public void SoundCommands_CountOnlyWhenAsked()
        {
            var file = SharedFile();
            var cue = Assert.Single(new SharedRoutineSounds(file).Of("shao"));
            Assert.Equal((0x0A, 5051), (cue.Op, cue.Choices[0]));
            Assert.Empty(RoutineSoundCollector.CollectScene(file, "shao", commands: false));
            Assert.Empty(RoutineSoundCollector.CollectScene(file, "none", commands: true));
        }

        /// <summary>
        /// Actor routines as the loader resolves them: the face's <c>vsng</c> spawns its own voice generator, a flute player's
        /// <c>lc01</c> the race base's <c>sefl</c> (whose pointer is the shared file's) and a mesh generator, and <c>ksng</c>
        /// kills the voice.
        /// </summary>
        private static Dictionary<string, RawMotionRoutine> ActorRoutines()
        {
            RawMotionRoutine R(string name, params byte[][] commands) => MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(100, commands), name)!;
            var pointers = new Dictionary<string, int> { ["vsng"] = 21005 };
            var audio = new Dictionary<string, string> { ["vsng"] = "vsng", ["sefl"] = "sefl" };
            return new Dictionary<string, RawMotionRoutine>
            {
                ["vsng"] = RoutineSoundCollector.ResolveSoundIds(R("vsng", MotionRoutineBuilder.Link(0x02, "vsng", 0)), pointers, audio),
                ["lc01"] = RoutineSoundCollector.ResolveSoundIds(R("lc01",
                    MotionRoutineBuilder.Link(0x02, "sefl", 0), MotionRoutineBuilder.Link(0x02, "spk0", 5)), pointers, audio),
                ["ksng"] = RoutineSoundCollector.ResolveSoundIds(R("ksng", MotionRoutineBuilder.Link(0x1E, "vsng", 10)), pointers, audio),
            };
        }

        /// <summary>
        /// #805: an actor routine's spawn (op 0x02) of a sound generator plays its pointer's sound: the DAT's own (the face's
        /// <c>vsng</c>), or names the pointer when it is not in the DAT (the race base's flute <c>sefl</c>); its kill (0x1E) is
        /// a cue for that generator; a spawn of a generator without a sound is dropped.
        /// </summary>
        [Fact]
        public void ActorGenerators_SpawnAndKillTheirSounds()
        {
            var routines = ActorRoutines();

            var voice = Assert.Single(RoutineSoundCollector.Collect(routines, "vsng"));
            Assert.Equal((21005, "vsng", false), (voice.Choices[0], voice.Generator, voice.IsKill));
            var flute = Assert.Single(RoutineSoundCollector.Collect(routines, "lc01"));
            Assert.Equal(("sefl", 0), (flute.SharedPointer, flute.Choices.Count));
            var kill = Assert.Single(RoutineSoundCollector.Collect(routines, "ksng"));
            Assert.Equal((0, "vsng", true), (kill.Tick, kill.Generator, kill.IsKill));
        }

        /// <summary>#805: a sound naming a pointer of the shared <c>ROM/0/0</c> (the flute's <c>sefl</c>) plays that pointer's sound.</summary>
        [Fact]
        public void SharedPointers_ResolveToTheSharedFilesSounds()
        {
            var flute = RoutineSoundCollector.Collect(ActorRoutines(), "lc01");
            var resolved = Assert.Single(RoutineSoundCollector.ResolveSharedPointers(flute, new SharedRoutineSounds(SharedFile()).Pointer));
            Assert.Equal(21001, resolved.Choices[0]);
        }

        /// <summary>
        /// Retail (#805): a song's release kills the singing voice partway in (<c>ls00</c> runs the face's <c>ksng</c> at tick
        /// 60, which kills <c>vsng</c> at once), and a flute player's chant (<c>lc01</c>) plays the race base's
        /// <c>sefl</c>, whose pointer is the shared <c>ROM/0/0</c>'s 21001, which its release kills at tick 25.
        /// </summary>
        [Fact]
        public void Retail_SongVoiceAndFlute_SoundUntilTheReleaseKillsThem()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var singer = EntityModelLoader.AssembleCharacter(CharacterRace.HumeMale, 1, new ushort[9], rm.LoadDatBytes, rm.LoadDatBytesByFileId)!;
            Assert.Contains(singer.GetRoutineSounds("ls00"), c => c.IsKill && c.Generator == "vsng" && c.Tick == 60);

            var flutist = EntityModel.WithRangedType(singer.MotionSet ?? singer, 1);
            var shared = rm.GetSharedRoutineSounds()!;
            var chant = RoutineSoundCollector.ResolveSharedPointers(flutist.GetRoutineSounds("caso"), shared.Pointer);
            _output.WriteLine("flute caso: " + string.Join(", ", chant.Select(c => $"{c.Tick}:{string.Join("/", c.Choices)}:{c.Generator}")));
            Assert.Contains(chant, c => c.Generator == "sefl" && c.Choices.Contains(21001));
            Assert.Contains(flutist.GetRoutineSounds("ls01"), c => c.IsKill && c.Generator == "sefl" && c.Tick == 25);
        }

        /// <summary>A shared routine's viewer variants of one target sound (0x0B, 0x4A, 0x53 at one tick) each play (#875).</summary>
        [Fact]
        public void TargetSoundVariants_EachPlay()
        {
            var file = SharedFile();
            file.AddRoutine(new SceneRoutine
            {
                Name = "hitv",
                TotalFrames = 40,
                Commands = new[] { Command(SceneCommandKind.Sound, 0x53, 2, "5051"), Command(SceneCommandKind.Sound, 0x0B, 2, "5051") },
            });
            Assert.Equal(2, new SharedRoutineSounds(file).Of("hitv").Count);
        }

        [Fact]
        public void AddSharedSounds_PlacesThemAtTheirCueTicks_AfterTheRoutinesOwn()
        {
            var shared = new SharedRoutineSounds(SharedFile());
            var own = new[] { new RoutineSoundCue(5, new[] { 6000 }, 0x0A), new RoutineSoundCue(40, new[] { 6001 }, 0x0A) };
            var effects = new[] { new RoutineEffectCue(5, "eis4"), new RoutineEffectCue(0, "ner2") };
            var all = RoutineSoundCollector.AddSharedSounds(own, effects, shared.Of);
            Assert.Equal(new[] { (0, 5032), (5, 6000), (5, 5017), (40, 6001) }, all.Select(c => (c.Tick, c.Choices[0])));
        }

        /// <summary>
        /// Model routines and spell effects are not shared routines, and an unknown routine has no sounds; with nothing to
        /// add the list is the same one.
        /// </summary>
        [Fact]
        public void AddSharedSounds_IgnoresModelRoutinesAndSpellEffects()
        {
            var shared = new SharedRoutineSounds(SharedFile());
            var own = new[] { new RoutineSoundCue(0, new[] { 6000 }, 0x0A) };
            var effects = new[] { new RoutineEffectCue(0, "ner2", IsModelRoutine: true), new RoutineEffectCue(0, string.Empty, 921), new RoutineEffectCue(0, "none") };
            Assert.Same(own, RoutineSoundCollector.AddSharedSounds(own, effects, shared.Of));
        }

        /// <summary>
        /// Retail (Hume male base motion and <c>ROM/0/0</c>, 2026-12-04): each chant's circle holds its sound through the cast,
        /// each release's flash plays its own; the song chant <c>caso</c> has none.
        /// </summary>
        [Theory]
        [InlineData("cawh", 5032, true)]
        [InlineData("cabk", 5015, true)]
        [InlineData("casm", 5037, true)]
        [InlineData("canj", 5036, true)]
        [InlineData("cabl", 5050, true)]
        [InlineData("cafa", 5061, true)]
        [InlineData("lc10", 5053, true)]
        [InlineData("lc11", 5055, true)]
        [InlineData("shwh", 5017, false)]
        [InlineData("shbk", 5009, false)]
        [InlineData("shsm", 5016, false)]
        [InlineData("shnj", 5035, false)]
        [InlineData("shbl", 5051, false)]
        [InlineData("shfa", 5062, false)]
        [InlineData("shso", 5038, false)]
        [InlineData("ls10", 5054, false)]
        [InlineData("ls11", 5056, false)]
        public void Retail_ChantsAndReleases_PlayTheirSharedRoutinesSounds(string routine, int sound, bool held)
        {
            var cue = Assert.Single(RetailSounds(routine), c => c.Choices.Contains(sound));
            Assert.Equal(held, cue.Held);
        }

        /// <summary>
        /// A player's song chant (<c>caso</c> → <c>lc00</c>) sings with the face's voice (#805): <c>lc00</c> runs the face's
        /// <c>vsng</c> (op 0x57) at tick 60, which spawns its sound generator <c>vsng</c> (Hume male face 1: 21005); its notes
        /// <c>ner5</c> carry no sound. Retail plays 21005 about 1.1 s into the chant (rig, 2026-12-04).
        /// </summary>
        [Fact]
        public void Retail_SongChant_SingsWithTheFacesVoice()
        {
            var cue = Assert.Single(RetailSounds("caso"));
            Assert.Equal((60, 21005, "vsng"), (cue.Tick, cue.Choices[0], cue.Generator));
        }

        /// <summary>A presentation's own long routines are not held: only the shared routines' are (#804).</summary>
        [Fact]
        public void PresentationRoutines_AreNotHeld()
        {
            var file = SharedFile();
            Assert.False(Assert.Single(RoutineSoundCollector.CollectScene(file, "ner2", commands: false)).Held);
        }

        private IReadOnlyList<RoutineSoundCue> RetailSounds(string routine)
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var model = EntityModelLoader.AssembleCharacter(CharacterRace.HumeMale, 1, new ushort[9], rm.LoadDatBytes, rm.LoadDatBytesByFileId)!;
            var all = RoutineSoundCollector.AddSharedSounds(model.GetRoutineSounds(routine), model.GetRoutineEffects(routine), rm.GetSharedRoutineSounds()!.Of);
            _output.WriteLine($"{routine}: {string.Join(", ", all.Select(c => $"{c.Tick}:{string.Join("/", c.Choices)}{(c.Held ? " held" : "")}"))}");
            return all;
        }
    }
}
