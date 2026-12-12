// tests/Gordian.Engine.Tests/Events/EventPresentationTests.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Gordian.Engine.Events;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Events;
using Xunit;

namespace Gordian.Engine.Tests.Events
{
    /// <summary>
    /// Scene resource DATs (camera Routes and routines) and the event presentation that plays them (#165).
    /// </summary>
    public class EventPresentationTests
    {
        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;

        private static ResourceManager? OpenGame()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            return rm;
        }

        private static CameraRoute Route(params CameraKey[] keys) => new() { Name = "c000", Keys = keys, Mode = 0 };

        private static CameraKey Key(float x, float time, float focal = 350f) => new(new Vector3(x, 0, 0), focal, new Vector3(x, 0, 2), 0f, time);

        /// <summary>A scene resource DAT: evte, the given sections (type, name, payload), end.</summary>
        private static byte[] SceneDat(params (byte Type, string Name, byte[] Payload)[] sections)
        {
            var bytes = new List<byte>();
            void Section(byte type, string name, byte[] payload)
            {
                int size = 16 + payload.Length;
                size = (size + 15) / 16 * 16;
                var header = new byte[16];
                System.Text.Encoding.ASCII.GetBytes(name.PadRight(4)).CopyTo(header, 0);
                uint word = (uint)type | (uint)(size / 16) << 7;
                BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), word);
                bytes.AddRange(header);
                bytes.AddRange(payload);
                bytes.AddRange(new byte[size - 16 - payload.Length]);
            }
            Section(0x01, "evte", new byte[16]);
            foreach (var (type, name, payload) in sections) Section(type, name, payload);
            Section(0x00, "end", Array.Empty<byte>());
            return bytes.ToArray();
        }

        private static byte[] RoutePayload(int mode, params CameraKey[] keys)
        {
            var payload = new byte[CameraRoute.HeaderSize + keys.Length * CameraRoute.KeySize];
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(0x10), (ushort)keys.Length);
            BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(0x14), mode);
            for (int i = 0; i < keys.Length; i++)
            {
                int baseAt = CameraRoute.HeaderSize + i * CameraRoute.KeySize;
                void F(int at, float v) => BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(baseAt + at), v);
                F(0, keys[i].Eye.X); F(4, keys[i].Eye.Y); F(8, keys[i].Eye.Z); F(12, keys[i].FocalLength);
                F(16, keys[i].LookAt.X); F(20, keys[i].LookAt.Y); F(24, keys[i].LookAt.Z); F(28, keys[i].Roll); F(32, keys[i].Time);
            }
            return payload;
        }

        /// <summary>A routine payload: header (commands at +0x40 of the section), then the commands, then the end marker.</summary>
        private static byte[] RoutinePayload(int total, params byte[][] commands)
        {
            var payload = new List<byte>(new byte[0x30]);
            var head = payload.ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(0x14), 0x40);
            BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(0x1C), total);
            payload = new List<byte>(head);
            foreach (var c in commands) payload.AddRange(c);
            payload.AddRange(new byte[] { 0x00, 0x02, 0, 0, 0, 0, 0, 0 });
            return payload.ToArray();
        }

        private static byte[] Command(byte op, int dwords, int delay, int duration, byte[] data)
        {
            var c = new byte[dwords * 4];
            c[0] = op;
            c[1] = (byte)dwords;
            BinaryPrimitives.WriteUInt16LittleEndian(c.AsSpan(4), (ushort)delay);
            BinaryPrimitives.WriteUInt16LittleEndian(c.AsSpan(6), (ushort)duration);
            data.CopyTo(c, 8);
            return c;
        }

        [Fact]
        public void Route_TwoKeys_MovesInAStraightLine_AndHoldsItsEnds()
        {
            var route = Route(Key(0, 0), Key(10, 1));
            Assert.Equal(0f, route.Evaluate(0f).Eye.X, 3);
            Assert.Equal(5f, route.Evaluate(0.5f).Eye.X, 3);
            Assert.Equal(10f, route.Evaluate(2f).Eye.X, 3);
        }

        [Fact]
        public void Route_ManyKeys_PassesThroughEveryKey()
        {
            var route = Route(Key(0, 0), Key(4, 0.25f), Key(6, 0.75f), Key(10, 1));
            Assert.Equal(4f, route.Evaluate(0.25f).Eye.X, 3);
            Assert.Equal(6f, route.Evaluate(0.75f).Eye.X, 3);
            float mid = route.Evaluate(0.5f).Eye.X;
            Assert.InRange(mid, 4f, 6f);
        }

        [Fact]
        public void Route_FocalLengthGivesTheFieldOfView()
        {
            // 2 atan2(192, 350): the client's default, about 57.5 degrees.
            Assert.Equal(57.5f, Key(0, 0).FieldOfView * 180f / MathF.PI, 1);
        }

        [Theory]
        [InlineData(0, 0.25f, 0.25f)]
        [InlineData(1, 0.5f, 0.75f)]
        [InlineData(2, 0.5f, 0.25f)]
        [InlineData(4, 0.5f, 0.5f)]
        [InlineData(4, 0.25f, 0.15625f)]
        public void Ease_FollowsTheMode(int mode, float t, float expected) => Assert.Equal(expected, CameraRoute.Ease(t, mode), 4);

        [Fact]
        public void ActorRelativeRoute_IsPlacedAtTheActor()
        {
            var route = new CameraRoute { Flags = 1, Keys = new[] { new CameraKey(new Vector3(-4, 0, 0), 350, Vector3.Zero, 0, 0) } };
            var pose = route.Evaluate(0, new Vector3(100, -5, 20));
            Assert.Equal(new Vector3(96, -5, 20), pose.Eye);
            Assert.Equal(new Vector3(100, -5, 20), pose.LookAt);
        }

        [Fact]
        public void Shot_PlaysItsRouteOverItsDuration_ThenHoldsTheEnd_UntilTheCameraIsReleased()
        {
            var dat = SceneDat(
                (0x06, "c001", RoutePayload(0, Key(0, 0), Key(10, 1))),
                (0x07, "s001", RoutinePayload(60, Command(0x04, 6, 0, 60, System.Text.Encoding.ASCII.GetBytes("c001")))));
            var resource = EventSceneResource.Parse(dat);
            Assert.True(resource.TryGetRoutine("s001", out var routine));
            Assert.Equal(60, routine.TotalFrames);
            var command = Assert.Single(routine.Commands);
            Assert.Equal((SceneCommandKind.Camera, 0, 60, "c001"), (command.Kind, command.StartFrame, command.Duration, command.Reference));

            double now = 100;
            var presentation = new EventPresentation { Clock = () => now };
            Assert.False(presentation.TryGetCamera(out _));
            presentation.SetCameraHeld(true);
            presentation.Play(1, resource, routine, Vector3.Zero);
            Assert.True(presentation.TryGetCamera(out var start));
            Assert.Equal(0f, start.Eye.X, 3);
            now += 0.5;
            Assert.True(presentation.TryGetCamera(out var half));
            Assert.Equal(5f, half.Eye.X, 3);
            now += 5;
            Assert.True(presentation.TryGetCamera(out var held));
            Assert.Equal(10f, held.Eye.X, 3);

            presentation.SetCameraHeld(false);
            Assert.False(presentation.TryGetCamera(out _));
        }

        /// <summary>
        /// A shot in a routine the task's routine starts (0x03) plays from that routine's start (#459): Lower Delkfutt's
        /// Tower's event 37 runs one task, 51252's <c>main</c>, whose shots <c>c001</c>-<c>c004</c> are in <c>cut1</c>-<c>cut4</c>.
        /// </summary>
        [Fact]
        public void ShotInAStartedRoutine_PlaysFromThatRoutinesStart()
        {
            var dat = SceneDat(
                (0x06, "c000", RoutePayload(0, Key(-5, 0), Key(-5, 1))),
                (0x06, "c001", RoutePayload(0, Key(0, 0), Key(10, 1))),
                (0x07, "cut1", RoutinePayload(90, Command(0x01, 2, 30, 0, Array.Empty<byte>()), Command(0x04, 6, 0, 60, System.Text.Encoding.ASCII.GetBytes("c001")))),
                (0x07, "main", RoutinePayload(200,
                    Command(0x04, 6, 60, 0, System.Text.Encoding.ASCII.GetBytes("c000")),
                    Command(0x03, 4, 0, 0, System.Text.Encoding.ASCII.GetBytes("cut1")))));
            var resource = EventSceneResource.Parse(dat);
            Assert.True(resource.TryGetRoutine("main", out var main));
            Assert.Equal(60, main.Commands.Single(c => c.Kind == SceneCommandKind.StartRoutine).StartFrame);

            double now = 100;
            var presentation = new EventPresentation { Clock = () => now };
            presentation.SetCameraHeld(true);
            presentation.Play(1, resource, main, Vector3.Zero);
            Assert.True(presentation.TryGetCamera(out var first));
            Assert.Equal(-5f, first.Eye.X, 3);
            now += 2.0; // main frame 120 = cut1 frame 60: half way through c001
            Assert.True(presentation.TryGetCamera(out var half));
            Assert.Equal(5f, half.Eye.X, 3);
        }

        [Fact]
        public void Route_OneKeyWithEasing_MovesFromTheStartPoseToItsKey()
        {
            var route = new CameraRoute { Mode = 4, Keys = new[] { Key(10, 0, focal: 192f) } };
            Assert.True(route.MovesFromCurrentPose);
            var start = new CameraRoutePose(Vector3.Zero, new Vector3(0, 0, 2), 1.0f, 0.2f);
            var half = route.EvaluateFrom(start, 0.5f);
            Assert.Equal(5f, half.Eye.X, 3);
            Assert.Equal(5f, half.LookAt.X, 3);
            Assert.Equal(0.1f, half.Roll, 3);
            // Mode 4 eases in and out: a quarter of the way in time is 0.15625 of the way.
            Assert.Equal(1.5625f, route.EvaluateFrom(start, 0.25f).Eye.X, 3);
            var end = route.EvaluateFrom(start, 1f);
            Assert.Equal(10f, end.Eye.X, 3);
            Assert.Equal(MathF.PI / 2f, end.FieldOfView, 3);
            // One key without an easing (mode 0) and routes of two keys play as before.
            Assert.False(new CameraRoute { Mode = 0, Keys = new[] { Key(10, 0) } }.MovesFromCurrentPose);
            Assert.False(new CameraRoute { Mode = 4, Keys = new[] { Key(0, 0), Key(10, 1) } }.MovesFromCurrentPose);
        }

        /// <summary>
        /// Lower Delkfutt's Tower's event 39 opening (#613): <c>w000</c> cuts to <c>e000</c> (one key, 0 frames) and
        /// <c>w001</c>, started on the same tick, plays <c>e001</c> (one key, mode 4) over 200 frames. The camera glides
        /// from <c>e000</c> to <c>e001</c> as retail's does, instead of jumping to <c>e001</c> and holding it.
        /// </summary>
        [Fact]
        public void OneKeyMoveShot_GlidesFromTheShotItReplaces()
        {
            var dat = SceneDat(
                (0x06, "e000", RoutePayload(4, Key(0, 0))),
                (0x06, "e001", RoutePayload(4, Key(10, 0))),
                (0x07, "w000", RoutinePayload(0, Command(0x04, 6, 0, 0, System.Text.Encoding.ASCII.GetBytes("e000")))),
                (0x07, "w001", RoutinePayload(60, Command(0x04, 6, 0, 60, System.Text.Encoding.ASCII.GetBytes("e001")))));
            var resource = EventSceneResource.Parse(dat);
            resource.TryGetRoutine("w000", out var cut);
            resource.TryGetRoutine("w001", out var move);
            double now = 100;
            var presentation = new EventPresentation { Clock = () => now };
            presentation.SetCameraHeld(true);
            presentation.Play(1, resource, cut, Vector3.Zero);
            presentation.Play(2, resource, move, Vector3.Zero);
            Assert.True(presentation.TryGetCamera(out var start));
            Assert.Equal(0f, start.Eye.X, 3);
            now += 0.5;
            Assert.True(presentation.TryGetCamera(out var half));
            Assert.Equal(5f, half.Eye.X, 3);
            now += 5;
            Assert.True(presentation.TryGetCamera(out var held));
            Assert.Equal(10f, held.Eye.X, 3);
        }

        /// <summary>
        /// A one-key move stopped (0x52) before any frame has drawn it still stops where the glide had reached, not on its key.
        /// </summary>
        [Fact]
        public void OneKeyMoveStoppedBeforeItWasDrawn_KeepsTheGlidePose()
        {
            var dat = SceneDat(
                (0x06, "e000", RoutePayload(4, Key(0, 0))),
                (0x06, "e001", RoutePayload(4, Key(10, 0))),
                (0x07, "w000", RoutinePayload(0, Command(0x04, 6, 0, 0, System.Text.Encoding.ASCII.GetBytes("e000")))),
                (0x07, "w001", RoutinePayload(60, Command(0x04, 6, 0, 60, System.Text.Encoding.ASCII.GetBytes("e001")))));
            var resource = EventSceneResource.Parse(dat);
            resource.TryGetRoutine("w000", out var cut);
            resource.TryGetRoutine("w001", out var move);
            double now = 100;
            var presentation = new EventPresentation { Clock = () => now };
            presentation.SetCameraHeld(true);
            presentation.Play(1, resource, cut, Vector3.Zero);
            presentation.Play(2, resource, move, Vector3.Zero);
            now += 0.5;
            presentation.Stop(2);
            now += 5;
            Assert.True(presentation.TryGetCamera(out var pose));
            Assert.Equal(5f, pose.Eye.X, 3);
        }

        /// <summary>
        /// A one-key move that replaces another one-key move no frame has drawn yet starts where that move had glided to,
        /// not at its key.
        /// </summary>
        [Fact]
        public void OneKeyMoveAfterAnUndrawnMove_StartsWhereThatMoveHadReached()
        {
            var dat = SceneDat(
                (0x06, "e000", RoutePayload(4, Key(0, 0))),
                (0x06, "e001", RoutePayload(4, Key(10, 0))),
                (0x06, "e002", RoutePayload(4, Key(20, 0))),
                (0x07, "w000", RoutinePayload(0, Command(0x04, 6, 0, 0, System.Text.Encoding.ASCII.GetBytes("e000")))),
                (0x07, "w001", RoutinePayload(60, Command(0x04, 6, 0, 60, System.Text.Encoding.ASCII.GetBytes("e001")))),
                (0x07, "w002", RoutinePayload(90, Command(0x01, 2, 30, 0, Array.Empty<byte>()), Command(0x04, 6, 0, 60, System.Text.Encoding.ASCII.GetBytes("e002")))));
            var resource = EventSceneResource.Parse(dat);
            resource.TryGetRoutine("w000", out var cut);
            resource.TryGetRoutine("w001", out var first);
            resource.TryGetRoutine("w002", out var second);
            double now = 100;
            var presentation = new EventPresentation { Clock = () => now };
            presentation.SetCameraHeld(true);
            presentation.Play(1, resource, cut, Vector3.Zero);
            presentation.Play(2, resource, first, Vector3.Zero);
            presentation.Play(3, resource, second, Vector3.Zero);
            // No frame until the second move starts (0.5 s in): the first had reached half way (mode 4 at 0.5).
            now += 0.5;
            Assert.True(presentation.TryGetCamera(out var start));
            Assert.Equal(5f, start.Eye.X, 3);
            now += 5;
            Assert.True(presentation.TryGetCamera(out var end));
            Assert.Equal(20f, end.Eye.X, 3);
        }

        [Fact]
        public void OneKeyShotWithoutEasing_HoldsItsKey()
        {
            var dat = SceneDat(
                (0x06, "c000", RoutePayload(0, Key(0, 0))),
                (0x06, "c001", RoutePayload(0, Key(10, 0))),
                (0x07, "s000", RoutinePayload(0, Command(0x04, 6, 0, 0, System.Text.Encoding.ASCII.GetBytes("c000")))),
                (0x07, "s001", RoutinePayload(60, Command(0x04, 6, 0, 60, System.Text.Encoding.ASCII.GetBytes("c001")))));
            var resource = EventSceneResource.Parse(dat);
            resource.TryGetRoutine("s000", out var still);
            resource.TryGetRoutine("s001", out var held);
            double now = 100;
            var presentation = new EventPresentation { Clock = () => now };
            presentation.SetCameraHeld(true);
            presentation.Play(1, resource, still, Vector3.Zero);
            Assert.True(presentation.TryGetCamera(out _));
            presentation.Play(2, resource, held, Vector3.Zero);
            now += 0.5;
            Assert.True(presentation.TryGetCamera(out var pose));
            Assert.Equal(10f, pose.Eye.X, 3);
        }

        [Fact]
        public void OneKeyMoveWithNoShotBefore_HoldsItsKey()
        {
            var dat = SceneDat(
                (0x06, "c002", RoutePayload(1, Key(20, 0))),
                (0x07, "s002", RoutinePayload(60, Command(0x04, 6, 0, 60, System.Text.Encoding.ASCII.GetBytes("c002")))));
            var resource = EventSceneResource.Parse(dat);
            resource.TryGetRoutine("s002", out var move);
            double now = 100;
            var presentation = new EventPresentation { Clock = () => now };
            presentation.SetCameraHeld(true);
            presentation.Play(1, resource, move, Vector3.Zero);
            Assert.True(presentation.TryGetCamera(out var first));
            Assert.Equal(20f, first.Eye.X, 3);
            now += 0.5;
            Assert.True(presentation.TryGetCamera(out var later));
            Assert.Equal(20f, later.Eye.X, 3);
        }

        /// <summary>
        /// Lower Delkfutt's Tower's event 36 (#613, file 30760): <c>x001</c> cuts to <c>d001</c> at the corridor's arch and
        /// <c>x000</c> moves from there to <c>d000</c>'s one key over 270 frames, the dolly past the pillars retail shows
        /// (<c>!cs 36</c>, 2026-12-06). Skipped without the retail install.
        /// </summary>
        [Fact]
        public void LowerDelkfuttEvent36_OpeningShotMovesFromTheArchToItsKey()
        {
            var rm = OpenGame();
            if (rm == null) return;
            var bytes = rm.LoadDatBytesByFileId(30760);
            if (bytes == null) return;
            var resource = EventSceneResource.Parse(bytes);
            Assert.True(resource.TryGetRoute("d000", out var d000));
            Assert.True(resource.TryGetRoute("d001", out var d001));
            Assert.True(d000.MovesFromCurrentPose);
            Assert.False(d001.MovesFromCurrentPose);
            Assert.True(resource.TryGetRoutine("x000", out var x000));
            Assert.Equal(270, x000.Commands.Single(c => c.Kind == SceneCommandKind.Camera).Duration);
            var arch = d001.Evaluate(0f);
            var halfway = d000.EvaluateFrom(arch, 0.5f);
            // Half way in time is half way along with mode 4: the eye is between the arch (z -93.4) and d000 (z -58.8).
            Assert.InRange(halfway.Eye.Z, -77f, -75f);
            Assert.Equal(d000.Keys[0].Eye.Z, d000.EvaluateFrom(arch, 1f).Eye.Z, 3);
        }

        [Fact]
        public void StoppedShot_KeepsThePoseItReached()
        {
            var dat = SceneDat(
                (0x06, "c001", RoutePayload(0, Key(0, 0), Key(10, 1))),
                (0x07, "s001", RoutinePayload(60, Command(0x04, 6, 0, 60, System.Text.Encoding.ASCII.GetBytes("c001")))));
            var resource = EventSceneResource.Parse(dat);
            resource.TryGetRoutine("s001", out var routine);
            double now = 0;
            var presentation = new EventPresentation { Clock = () => now };
            presentation.Play(7, resource, routine, Vector3.Zero);
            now = 0.25;
            presentation.Stop(7);
            now = 5;
            Assert.True(presentation.TryGetCamera(out var pose));
            Assert.Equal(2.5f, pose.Eye.X, 3);
        }

        [Fact]
        public void Fades_MoveFromTheColourOnScreen_AndTheInterfaceFadesApart()
        {
            // fdo: 0F to black over 60 frames; fdi: 0F back to 0x80 over 60; fao: 51 to black.
            var dat = SceneDat(
                (0x07, "fdo1", RoutinePayload(60, Command(0x0F, 3, 60, 60, new byte[] { 0, 0, 0, 0x80 }))),
                (0x07, "fdi1", RoutinePayload(60, Command(0x0F, 3, 60, 60, new byte[] { 0x80, 0x80, 0x80, 0 }))),
                (0x07, "fao1", RoutinePayload(60, Command(0x51, 3, 60, 60, new byte[] { 0, 0, 0, 0x80 }))));
            var resource = EventSceneResource.Parse(dat);
            double now = 0;
            var presentation = new EventPresentation { Clock = () => now };
            resource.TryGetRoutine("fdo1", out var fdo);
            resource.TryGetRoutine("fdi1", out var fdi);
            resource.TryGetRoutine("fao1", out var fao);

            presentation.Play(1, resource, fdo, Vector3.Zero);
            now = 0.5;
            Assert.Equal(0.5f, presentation.SceneColor.X, 3);
            Assert.Equal(1f, presentation.InterfaceOpacity, 3);
            now = 1.5;
            Assert.Equal(0f, presentation.SceneColor.X, 3);

            presentation.Play(2, resource, fdi, Vector3.Zero);
            presentation.Play(3, resource, fao, Vector3.Zero);
            now = 2.0;
            Assert.Equal(0.5f, presentation.SceneColor.Y, 3);
            Assert.Equal(0.5f, presentation.InterfaceOpacity, 3);
            now = 3.0;
            Assert.Equal(Vector3.One, presentation.SceneColor);
            Assert.Equal(0f, presentation.InterfaceOpacity, 3);

            presentation.Reset();
            Assert.Equal(1f, presentation.InterfaceOpacity, 3);
        }

        private static byte[] Name(string fourCc, int padTo = 4) => System.Text.Encoding.ASCII.GetBytes(fourCc).Concat(new byte[padTo - 4]).ToArray();

        [Fact]
        public void EffectCommands_DecodeTheirGeneratorsAndRoutines()
        {
            // As in Port Jeuno 324's scene files (#192): 0x3F names two generators, each in an 8-byte slot.
            var dat = SceneDat((0x07, "test", RoutinePayload(100,
                Command(0x02, 4, 0, 160, Name("bk02")),
                Command(0x3F, 7, 10, 0, Name("mb00", 8).Concat(Name("mb02", 8)).ToArray()),
                Command(0x1E, 4, 0, 0, Name("bk00")),
                Command(0x03, 4, 0, 0, Name("strt")),
                Command(0x73, 5, 0, 0, Name("loop", 12)),
                Command(0x5F, 4, 0, 0, Name("tama")),
                Command(0x72, 3, 0, 6, new byte[] { 0x3A, 0x30, 0x44, 0x80 }),
                Command(0x60, 8, 0, 0, Name("8158", 24)))));
            var routine = EventSceneResource.Parse(dat).Routines["test"];
            Assert.True(routine.HasEffects);
            var c = routine.Commands;
            Assert.Equal((SceneCommandKind.SpawnGenerator, "bk02", 0, 160), (c[0].Kind, c[0].Reference, c[0].StartFrame, c[0].Duration));
            Assert.Equal((SceneCommandKind.ReplaceGenerator, "mb00", "mb02"), (c[1].Kind, c[1].Reference, c[1].Reference2));
            Assert.Equal((SceneCommandKind.KillGenerator, "bk00", 10), (c[2].Kind, c[2].Reference, c[2].StartFrame));
            Assert.Equal((SceneCommandKind.StartRoutine, "strt"), (c[3].Kind, c[3].Reference));
            Assert.Equal((SceneCommandKind.LoopRoutine, "loop"), (c[4].Kind, c[4].Reference));
            Assert.Equal((SceneCommandKind.StopRoutine, "tama"), (c[5].Kind, c[5].Reference));
            Assert.Equal(SceneCommandKind.ScreenFlash, c[6].Kind);
            Assert.Equal(new Vector3(0x44, 0x30, 0x3A) / 255f, EventPresentation.FlashColorOf(c[6].Color));
            Assert.Equal((SceneCommandKind.Sound, "8158"), (c[7].Kind, c[7].Reference)); // a sound (#167)
            Assert.False(c[6].IsEffect);
        }

        /// <summary>A 0x3D sound pointer section's payload: the magic, then the sound id.</summary>
        private static byte[] SoundPointer(int soundId)
        {
            var payload = new byte[16];
            System.Text.Encoding.ASCII.GetBytes("SeSep").CopyTo(payload, 0);
            BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(8), soundId);
            return payload;
        }

        /// <summary>
        /// The event's end drops the sounds still to come and a held sound that is due (it would loop on after the audio
        /// stopped the scene's loops), but hands out a sound command already due (#757: 30905 <c>qstc</c>, the
        /// quest-complete jingle, starts on the cipher event's last tick).
        /// </summary>
        [Fact]
        public void Reset_KeepsADueSoundCommand_AndDropsLaterOnesAndHeldSounds()
        {
            var dat = SceneDat(
                (0x3D, "0008", SoundPointer(8)),
                (0x3D, "0009", SoundPointer(9)),
                (0x3D, "2088", SoundPointer(2088)),
                (0x07, "qstc", RoutinePayload(0, Command(0x60, 8, 0, 0, Name("0008", 24)), Command(0x8A, 4, 0, 0, Name("2088")))),
                (0x07, "late", RoutinePayload(60,
                    Command(0x72, 3, 30, 0, new byte[] { 0, 0, 0, 0x80 }), // a delay applies to the commands after it
                    Command(0x60, 8, 0, 0, Name("0009", 24)))));
            var resource = EventSceneResource.Parse(dat);
            double now = 0;
            var presentation = new EventPresentation { Clock = () => now };
            presentation.Play(1, resource, resource.Routines["late"], Vector3.Zero, 1, 1, 1, 0f);
            presentation.Play(2, resource, resource.Routines["qstc"], Vector3.Zero, 1, 1, 1, 0f);
            int resets = presentation.SoundResets;
            presentation.Reset();
            Assert.Equal(resets + 1, presentation.SoundResets);
            now = 10;
            var sounds = new List<EventPresentation.SceneSound>();
            presentation.TakeDueSounds(sounds);
            Assert.Equal(8, Assert.Single(sounds).SoundId); // 0009 was half a second away
        }

        [Fact]
        public void WhiteFade_AddsWhiteOverTheScene_AndFadesBack()
        {
            // who1 / whi1 of file 30905: 0x72 to FF FF FF over 60 frames, then back to 00.
            var dat = SceneDat(
                (0x07, "who1", RoutinePayload(60, Command(0x72, 3, 60, 60, new byte[] { 0xFF, 0xFF, 0xFF, 0x80 }))),
                (0x07, "whi1", RoutinePayload(60, Command(0x72, 3, 60, 60, new byte[] { 0, 0, 0, 0x80 }))));
            var resource = EventSceneResource.Parse(dat);
            double now = 0;
            var presentation = new EventPresentation { Clock = () => now };
            Assert.Equal(Vector3.Zero, presentation.SceneFlash);
            presentation.Play(1, resource, resource.Routines["who1"], Vector3.Zero);
            now = 0.5;
            Assert.Equal(0.5f, presentation.SceneFlash.X, 3);
            Assert.Equal(Vector3.One, presentation.SceneColor); // the scene itself is not darkened
            now = 2;
            Assert.Equal(Vector3.One, presentation.SceneFlash);
            presentation.Play(2, resource, resource.Routines["whi1"], Vector3.Zero);
            now = 2.25;
            Assert.Equal(0.75f, presentation.SceneFlash.Z, 3);
            now = 4;
            Assert.Equal(Vector3.Zero, presentation.SceneFlash);
            presentation.Play(3, resource, resource.Routines["who1"], Vector3.Zero);
            now = 5;
            presentation.Reset();
            Assert.Equal(Vector3.Zero, presentation.SceneFlash);
        }

        [Fact]
        public void EffectLog_RecordsTasksThatRunGenerators_TheirStops_AndTheEnd()
        {
            var dat = SceneDat(
                (0x07, "bl00", RoutinePayload(3, Command(0x02, 4, 3, 2, Name("bk00")))),
                (0x07, "fdo1", RoutinePayload(60, Command(0x0F, 3, 60, 60, new byte[] { 0, 0, 0, 0x80 }))));
            var resource = EventSceneResource.Parse(dat);
            var presentation = new EventPresentation { Clock = () => 0 };
            presentation.Play(4, resource, resource.Routines["bl00"], new Vector3(1, 2, 3), 51402, 0x0100_0001, 0x0100_0002, 1.5f);
            presentation.Play(5, resource, resource.Routines["fdo1"], Vector3.Zero, 30904, 0x0100_0001, 0, 0f); // no effects: not logged
            presentation.Stop(5);
            presentation.Stop(4);
            presentation.Stop(4); // already stopped

            var log = new List<SceneEffectEvent>();
            long last = presentation.CopySceneEffects(0, log);
            Assert.Equal(2, log.Count);
            var start = log[0];
            Assert.Equal((SceneEffectEventKind.Start, 4, 51402, "bl00", 0x0100_0001u, 0x0100_0002u), (start.Kind, start.TaskId, start.FileId, start.Routine, start.CasterServerId, start.TargetServerId));
            Assert.Equal((new Vector3(1, 2, 3), 1.5f), (start.Origin, start.Heading));
            Assert.Same(resource, start.Resource);
            Assert.Equal((SceneEffectEventKind.Stop, 4), (log[1].Kind, log[1].TaskId));

            presentation.Reset();
            log.Clear();
            Assert.Equal(last + 1, presentation.CopySceneEffects(last, log));
            Assert.Equal(SceneEffectEventKind.Reset, Assert.Single(log).Kind);
        }

        /// <summary>
        /// Op 0x0E moves the blur like a fade (the A byte the share kept, B G R the tint, the float the zoom) and op 0x10
        /// starts a cross-dissolve from the frame before it (#205).
        /// </summary>
        [Fact]
        public void BlurAndCrossDissolve_AreScheduledLikeTheFades()
        {
            static byte[] Blur(uint bgra, float zoom)
            {
                var data = new byte[12];
                BinaryPrimitives.WriteUInt32LittleEndian(data, bgra);
                BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(4), zoom);
                return data;
            }
            var dat = SceneDat(
                (0x07, "blon", RoutinePayload(15, Command(0x0E, 5, 15, 15, Blur(0x30A0A0A0, 0.98f)))),
                (0x07, "blof", RoutinePayload(15, Command(0x0E, 5, 15, 15, Blur(0x00808080, 1.0f)))),
                (0x07, "ovl1", RoutinePayload(60, Command(0x10, 2, 60, 60, Array.Empty<byte>()))));
            var resource = EventSceneResource.Parse(dat);
            var command = Assert.Single(resource.Routines["blon"].Commands);
            Assert.Equal((SceneCommandKind.Blur, 0x30A0A0A0u, 0.98f), (command.Kind, command.Color, command.Factor));
            Assert.Equal(SceneCommandKind.CrossDissolve, Assert.Single(resource.Routines["ovl1"].Commands).Kind);

            double now = 10;
            var presentation = new EventPresentation { Clock = () => now };
            Assert.False(presentation.Blur.IsActive);
            Assert.Equal((0, 0f), presentation.CrossDissolve);

            presentation.Play(1, resource, resource.Routines["blon"], Vector3.Zero);
            now += 7.5 / 60;
            var half = presentation.Blur;
            Assert.Equal(0.1875f, half.Amount, 3); // half-way to 0x30 / 0x80
            Assert.Equal(0.99f, half.Zoom, 3);
            now += 1;
            var on = presentation.Blur;
            Assert.Equal((0.375f, 1.25f, 0.98f), (on.Amount, on.Tint.X, on.Zoom));

            presentation.Play(2, resource, resource.Routines["blof"], Vector3.Zero);
            now += 1;
            Assert.False(presentation.Blur.IsActive);
            Assert.Equal(Vector3.One, presentation.Blur.Tint);

            presentation.Play(3, resource, resource.Routines["ovl1"], Vector3.Zero);
            var (sequence, opacity) = presentation.CrossDissolve;
            Assert.True(sequence > 0);
            Assert.Equal(1f, opacity);
            now += 0.5;
            Assert.Equal((sequence, 0.5f), (presentation.CrossDissolve.Sequence, MathF.Round(presentation.CrossDissolve.Opacity, 3)));
            presentation.Play(4, resource, resource.Routines["ovl1"], Vector3.Zero);
            Assert.True(presentation.CrossDissolve.Sequence > sequence); // a new dissolve holds a new frame
            now += 2;
            Assert.Equal((0, 0f), presentation.CrossDissolve);

            presentation.Play(5, resource, resource.Routines["blon"], Vector3.Zero);
            presentation.Reset();
            now += 1;
            Assert.False(presentation.Blur.IsActive);
        }

        /// <summary>
        /// The Port Bastok intro's shots (scene resource p = 136, file 30840) and the shared fades (p = 200, file 30904)
        /// from the installed game: each shot routine plays the Route of its number, and the fades carry the colours the
        /// presentation reads.
        /// </summary>
        [Fact]
        public void RetailSceneResources_Decode()
        {
            var rm = OpenGame();
            if (rm == null) return;
            var shots = EventSceneResource.Parse(rm.LoadDatBytesByFileId(EventSceneResource.GetFileId(136))!);
            Assert.True(shots.TryGetRoutine("s002", out var s002));
            Assert.Equal(1080, s002.TotalFrames);
            var move = Assert.Single(s002.Commands, c => c.Kind == SceneCommandKind.Camera);
            Assert.Equal(("c002", 0, 1080), (move.Reference, move.StartFrame, move.Duration));
            Assert.True(shots.TryGetRoute("c002", out var c002));
            Assert.All(c002.Keys, k => Assert.InRange(k.FocalLength, 100f, 2000f));
            Assert.Equal(0f, c002.Keys[0].Time);
            Assert.Equal(1f, c002.Keys[^1].Time);

            // The opening shot starts black and fades in as its camera move starts.
            Assert.True(shots.TryGetRoutine("s00s", out var opening));
            var fades = opening.Commands.Where(c => c.Kind == SceneCommandKind.SceneFade).ToList();
            Assert.Equal(2, fades.Count);
            Assert.Equal(Vector3.Zero, EventPresentation.ColorOf(fades[0].Color));
            Assert.Equal(Vector3.One, EventPresentation.ColorOf(fades[1].Color));

            // Every shot routine that plays a route finds it in the same file.
            int moves = 0;
            foreach (var routine in shots.Routines.Values)
            {
                foreach (var c in routine.Commands.Where(c => c.Kind == SceneCommandKind.Camera))
                {
                    Assert.True(shots.TryGetRoute(c.Reference, out _), $"{routine.Name} -> {c.Reference}");
                    moves++;
                }
            }
            Assert.True(moves > 30);

            var common = EventSceneResource.Parse(rm.LoadDatBytesByFileId(EventSceneResource.GetFileId(200))!);
            Assert.True(common.TryGetRoutine("fdo1", out var fdo1));
            var fadeOut = Assert.Single(fdo1.Commands, c => c.Kind == SceneCommandKind.SceneFade);
            Assert.Equal((60, Vector3.Zero), (fadeOut.Duration, EventPresentation.ColorOf(fadeOut.Color)));
            Assert.True(common.TryGetRoutine("fdi2", out var fdi2));
            Assert.Equal(Vector3.One, EventPresentation.ColorOf(Assert.Single(fdi2.Commands, c => c.Kind == SceneCommandKind.SceneFade).Color));
            Assert.True(common.TryGetRoutine("fao1", out var fao1));
            Assert.Single(fao1.Commands, c => c.Kind == SceneCommandKind.InterfaceFade);

            // The blur and cross-dissolve routines (#205).
            var blurOn = Assert.Single(common.Routines["blon"].Commands, c => c.Kind == SceneCommandKind.Blur);
            Assert.Equal((15, 0x30A0A0A0u), (blurOn.Duration, blurOn.Color));
            Assert.Equal(0.98f, blurOn.Factor, 3);
            Assert.Equal(0x00808080u, Assert.Single(common.Routines["blof"].Commands, c => c.Kind == SceneCommandKind.Blur).Color);
            Assert.Equal(60, Assert.Single(common.Routines["ovl1"].Commands, c => c.Kind == SceneCommandKind.CrossDissolve).Duration);
            Assert.Equal(120, Assert.Single(common.Routines["ovl2"].Commands, c => c.Kind == SceneCommandKind.CrossDissolve).Duration);
        }

        /// <summary>
        /// Shots for the capture's camera rule: <c>s000</c> a still one-key shot, then routines that play <c>c001</c> (two
        /// keys) over 60 frames, as a still, or after a 30-frame wait; <c>e001</c>, one key with easing (a move from the pose
        /// before it); and <c>c002</c>, one key with no easing (it holds its key).
        /// </summary>
        private static EventSceneResource CaptureShots() => EventSceneResource.Parse(SceneDat(
            (0x06, "c000", RoutePayload(0, Key(-5, 0))),
            (0x06, "c001", RoutePayload(0, Key(0, 0), Key(10, 1))),
            (0x06, "c002", RoutePayload(0, Key(20, 0))),
            (0x06, "e001", RoutePayload(4, Key(10, 0))),
            (0x07, "s000", RoutinePayload(0, Command(0x04, 6, 0, 0, Name("c000")))),
            (0x07, "move", RoutinePayload(60, Command(0x04, 6, 0, 60, Name("c001")))),
            (0x07, "stil", RoutinePayload(0, Command(0x04, 6, 0, 0, Name("c001")))),
            (0x07, "late", RoutinePayload(90, Command(0x01, 2, 30, 0, Array.Empty<byte>()), Command(0x04, 6, 0, 60, Name("c001")))),
            (0x07, "glid", RoutinePayload(60, Command(0x04, 6, 0, 60, Name("e001")))),
            (0x07, "hold", RoutinePayload(60, Command(0x04, 6, 0, 60, Name("c002"))))));

        /// <summary>
        /// The capture's <c>camera</c> field (<c>docs/events/capture-mode.md</c>): moving while the shot on screen is a route
        /// of more than one key, or a one-key move from the pose before it, that has not reached its end. Each case first
        /// shows the still <c>s000</c>, then plays the routine under test and samples it <paramref name="after"/> seconds later.
        /// </summary>
        [Theory]
        [InlineData("move", 0.0, true)]   // two keys, at its start
        [InlineData("move", 0.5, true)]   // half way
        [InlineData("move", 1.0, false)]  // at its end: it holds its last key
        [InlineData("move", 5.0, false)]  // held long after
        [InlineData("stil", 0.5, false)]  // two keys played as a still (duration 0) hold the first
        [InlineData("glid", 0.5, true)]   // one key with easing: moves from s000's pose
        [InlineData("glid", 1.0, false)]
        [InlineData("hold", 0.5, false)]  // one key, no easing: holds its key over its duration
        [InlineData("late", 0.25, false)] // its shot starts after 30 frames: s000 is still on screen
        [InlineData("late", 0.75, true)]
        public void IsCameraMovingAt_FollowsTheShotOnScreen(string routine, double after, bool moving)
        {
            var resource = CaptureShots();
            double now = 100;
            var presentation = new EventPresentation { Clock = () => now };
            presentation.SetCameraHeld(true);
            presentation.Play(1, resource, resource.Routines["s000"], Vector3.Zero);
            now += 1;
            presentation.Play(2, resource, resource.Routines[routine], Vector3.Zero);
            Assert.Equal(moving, presentation.IsCameraMovingAt(now + after));
        }

        [Fact]
        public void IsCameraMovingAt_NoShot_IsStill()
        {
            var presentation = new EventPresentation { Clock = () => 100 };
            Assert.False(presentation.IsCameraMovingAt(100));
        }

        [Fact]
        public void IsCameraMovingAt_AOneKeyMoveWithNoShotBefore_IsStill()
        {
            // With nothing to move from, the move holds its key (OneKeyMoveWithNoShotBefore_HoldsItsKey): the camera is still.
            var resource = CaptureShots();
            double now = 100;
            var presentation = new EventPresentation { Clock = () => now };
            presentation.SetCameraHeld(true);
            presentation.Play(1, resource, resource.Routines["glid"], Vector3.Zero);
            Assert.False(presentation.IsCameraMovingAt(now + 0.5));
        }

        [Fact]
        public void IsCameraMovingAt_AStoppedMove_IsStill()
        {
            var resource = CaptureShots();
            double now = 100;
            var presentation = new EventPresentation { Clock = () => now };
            presentation.SetCameraHeld(true);
            presentation.Play(1, resource, resource.Routines["move"], Vector3.Zero);
            now += 0.25;
            Assert.True(presentation.IsCameraMovingAt(now));
            presentation.Stop(1); // 0x52: the camera stays on the pose it reached
            Assert.False(presentation.IsCameraMovingAt(now));
            Assert.False(presentation.IsCameraMovingAt(now + 0.25));
        }

        [Fact]
        public void IsCameraMovingAt_TheCameraReleased_IsStill()
        {
            var resource = CaptureShots();
            double now = 100;
            var presentation = new EventPresentation { Clock = () => now };
            presentation.SetCameraHeld(true);
            presentation.Play(1, resource, resource.Routines["move"], Vector3.Zero);
            presentation.SetCameraHeld(false); // 0x46 00 ends every camera move
            Assert.False(presentation.IsCameraMovingAt(now + 0.5));
        }

        /// <summary>The fade routines of the capture's <c>fade</c> field: <c>fdo1</c> / <c>fdi1</c> to black and back, <c>who1</c> / <c>whi1</c> to white and back, each over 60 frames.</summary>
        private static EventSceneResource CaptureFades() => EventSceneResource.Parse(SceneDat(
            (0x07, "fdo1", RoutinePayload(60, Command(0x0F, 3, 0, 60, new byte[] { 0, 0, 0, 0x80 }))),
            (0x07, "fdi1", RoutinePayload(60, Command(0x0F, 3, 0, 60, new byte[] { 0x80, 0x80, 0x80, 0 }))),
            (0x07, "who1", RoutinePayload(60, Command(0x72, 3, 0, 60, new byte[] { 0xFF, 0xFF, 0xFF, 0x80 }))),
            (0x07, "whi1", RoutinePayload(60, Command(0x72, 3, 0, 60, new byte[] { 0, 0, 0, 0x80 })))));

        /// <summary>
        /// The capture's <c>fade</c> field: <paramref name="first"/> plays at 0 and <paramref name="second"/> (when given) at
        /// 1.5 s, after the first has ended; the fade is sampled at <paramref name="at"/>.
        /// </summary>
        [Theory]
        [InlineData("", "", 0.5, ScreenFade.None)]
        [InlineData("fdo1", "", 0.5, ScreenFade.Out)]       // the scene darkens
        [InlineData("fdo1", "", 1.5, ScreenFade.None)]      // done: black is held, nothing fades
        [InlineData("fdo1", "fdi1", 2.0, ScreenFade.In)]    // back from black
        [InlineData("fdi1", "", 0.5, ScreenFade.None)]      // to the colour already on screen: nothing changes
        [InlineData("who1", "", 0.5, ScreenFade.Out)]       // the white fade whitens the screen
        [InlineData("who1", "whi1", 2.0, ScreenFade.In)]    // and comes back
        [InlineData("who1", "", 1.5, ScreenFade.None)]
        public void FadeAt_TellsOutFromIn(string first, string second, double at, ScreenFade expected)
        {
            var resource = CaptureFades();
            double now = 0;
            var presentation = new EventPresentation { Clock = () => now };
            if (first.Length > 0) presentation.Play(1, resource, resource.Routines[first], Vector3.Zero);
            now = 1.5;
            if (second.Length > 0) presentation.Play(2, resource, resource.Routines[second], Vector3.Zero);
            Assert.Equal(expected, presentation.FadeAt(at));
        }

        [Fact]
        public void FadeAt_ASceneFade_GoesBeforeAWhiteFade()
        {
            // The screen is black; fdi1 brings it back while who1 whitens it: the scene fade is the one reported.
            var resource = CaptureFades();
            double now = 0;
            var presentation = new EventPresentation { Clock = () => now };
            presentation.Play(1, resource, resource.Routines["fdo1"], Vector3.Zero);
            now = 1.5;
            presentation.Play(2, resource, resource.Routines["fdi1"], Vector3.Zero);
            presentation.Play(3, resource, resource.Routines["who1"], Vector3.Zero);
            Assert.Equal(ScreenFade.In, presentation.FadeAt(2.0));
        }
    }
}
