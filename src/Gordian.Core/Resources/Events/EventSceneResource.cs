// src/Gordian.Core/Resources/Events/EventSceneResource.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Numerics;
using System.Text;
using Gordian.Core.Resources.Containers;

namespace Gordian.Core.Resources.Events
{
    /// <summary>One key of a <see cref="CameraRoute"/>: where the camera stands and looks at a point of the move.</summary>
    /// <param name="Eye">Camera position (DAT / internal axes: Y is the height, -Y up).</param>
    /// <param name="FocalLength">Focal length; the vertical field of view is <c>2 atan2(192, focal)</c> (350 is about 57.5 degrees).</param>
    /// <param name="LookAt">The point the camera looks at.</param>
    /// <param name="Roll">Roll around the view direction, radians.</param>
    /// <param name="Time">Where the key sits in the move, 0 (start) to 1 (end).</param>
    public readonly record struct CameraKey(Vector3 Eye, float FocalLength, Vector3 LookAt, float Roll, float Time)
    {
        /// <summary>The vertical field of view of <see cref="FocalLength"/>, radians.</summary>
        public float FieldOfView => FocalLength > 0 ? 2f * MathF.Atan2(192f, FocalLength) : 2f * MathF.Atan2(192f, 350f);
    }

    /// <summary>A camera pose sampled from a route (internal axes).</summary>
    public readonly record struct CameraRoutePose(Vector3 Eye, Vector3 LookAt, float FieldOfView, float Roll);

    /// <summary>
    /// A cutscene camera move: Section 0x06 ("Route") of a scene resource DAT. A 32-byte header (+0x00 flags, +0x10
    /// key count, +0x14 easing mode 0-4) and 48-byte keys: eye (3 floats), focal length, look-at (3 floats), roll,
    /// normalized time, 12 bytes of padding.
    /// <para>
    /// Layout referenced from xi-tools (https://github.com/vekien/xi-tools, docs/events/scene_dat_writer.md,
    /// camera_scene_ids.md and cutscenes.md: decoded over 22.5k retail routes). Not established there, so chosen here:
    /// the easing of the modes follows the five smoothing kinds a client reimplementation names (xi-tools
    /// cutscenes.md, "How the camera works": linear, decelerate, accelerate, decelerate to the midpoint then accelerate,
    /// accelerate and decelerate); two keys are joined by a line, more by a Catmull-Rom curve through the keys; flag
    /// bit 0 (seen on a ship shot and on the shared twelve-direction orbit shots, whose points lie a few yalms around
    /// the origin) places the route relative to the task's first actor.
    /// </para>
    /// <para>
    /// A route with one key and an easing mode (1-4) played over a duration moves from the pose the camera has when it
    /// starts to that key (<see cref="MovesFromCurrentPose"/>, <see cref="EvaluateFrom"/>; #613). Lower Delkfutt's Tower's
    /// events 36, 38 and 39 (file 30760) cut to one route with a still (<c>d001</c>, <c>b000</c>, <c>e000</c>, 0 frames)
    /// and then play a one-key mode 4 route over 200-270 frames (<c>d000</c>, <c>b001</c>, <c>e001</c>); retail's camera
    /// glides between the two over that time (<c>!cs 36</c>, LandSandBoat, 2026-12-06). xi-tools' notes on a client
    /// reimplementation name camera tasks that start at the current position (cutscenes.md, <c>START_AT_CURRENT_POS</c>).
    /// PROVISIONAL: only mode 4 is measured. That modes 1-3 move the same way, that a one-key mode 0 route played over a
    /// duration (6,694 of the 8,470 such commands in the scene files) holds its key, and that a move with no shot before
    /// it holds its key (retail may start it from the player's camera) are not checked against retail.
    /// </para>
    /// </summary>
    public sealed class CameraRoute
    {
        public const int HeaderSize = 0x20;
        public const int KeySize = 0x30;

        public string Name { get; init; } = string.Empty;

        /// <summary>The header's first word; bit 0 = relative to the task's first actor (see the class notes).</summary>
        public uint Flags { get; init; }

        /// <summary>The easing mode 0-4 (see the class notes).</summary>
        public int Mode { get; init; }

        public IReadOnlyList<CameraKey> Keys { get; init; } = Array.Empty<CameraKey>();

        /// <summary>Whether the points are offsets from the task's first actor rather than zone positions.</summary>
        public bool IsActorRelative => (Flags & 1) != 0;

        /// <summary>
        /// Whether a play of this route over a duration moves from the camera's pose at its start to the route's one key
        /// (one key and an easing mode 1-4; see the class notes) rather than holding the key.
        /// </summary>
        public bool MovesFromCurrentPose => Keys.Count == 1 && Mode is >= 1 and <= 4;

        /// <summary>
        /// The pose at <paramref name="progress"/> of a move from <paramref name="start"/> (the camera's pose when the
        /// route started) to the route's last key, eased by <see cref="Mode"/>; eye, look-at, field of view and roll move
        /// in a straight line. <paramref name="origin"/> places the key of an actor-relative route, as in
        /// <see cref="Evaluate"/>.
        /// </summary>
        public CameraRoutePose EvaluateFrom(CameraRoutePose start, float progress, Vector3 origin = default)
        {
            if (Keys.Count == 0) return start;
            var end = Pose(Keys[^1], IsActorRelative ? origin : Vector3.Zero);
            float u = Ease(Math.Clamp(float.IsFinite(progress) ? progress : 1f, 0f, 1f), Mode);
            return new CameraRoutePose(Vector3.Lerp(start.Eye, end.Eye, u), Vector3.Lerp(start.LookAt, end.LookAt, u),
                Lerp(start.FieldOfView, end.FieldOfView, u), Lerp(start.Roll, end.Roll, u));
        }

        public static CameraRoute? Decode(ReadOnlySpan<byte> payload, string name)
        {
            if (payload.Length < HeaderSize) return null;
            uint flags = BinaryPrimitives.ReadUInt32LittleEndian(payload);
            int count = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(0x10));
            int mode = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(0x14));
            if (count <= 0 || HeaderSize + count * KeySize > payload.Length) return null;
            var keys = new CameraKey[count];
            for (int i = 0; i < count; i++)
            {
                var key = payload.Slice(HeaderSize + i * KeySize, KeySize);
                keys[i] = new CameraKey(ReadVector(key), ReadFloat(key, 0x0C), ReadVector(key.Slice(0x10)), ReadFloat(key, 0x1C), ReadFloat(key, 0x20));
            }
            return new CameraRoute { Name = name, Flags = flags, Mode = mode, Keys = keys };
        }

        /// <summary>
        /// The pose at <paramref name="progress"/> (0 = start, 1 = end of the move), eased by <see cref="Mode"/>;
        /// <paramref name="origin"/> is added to the points of an actor-relative route.
        /// </summary>
        public CameraRoutePose Evaluate(float progress, Vector3 origin = default)
        {
            var keys = Keys;
            if (keys.Count == 0) return new CameraRoutePose(origin, origin + Vector3.UnitZ, new CameraKey().FieldOfView, 0);
            Vector3 offset = IsActorRelative ? origin : Vector3.Zero;
            float t = Ease(Math.Clamp(float.IsFinite(progress) ? progress : 1f, 0f, 1f), Mode);
            if (keys.Count == 1 || t <= keys[0].Time) return Pose(keys[0], offset);
            if (t >= keys[^1].Time) return Pose(keys[^1], offset);

            int i = 0;
            while (i < keys.Count - 2 && t > keys[i + 1].Time) i++;
            var a = keys[i];
            var b = keys[i + 1];
            float span = b.Time - a.Time;
            float u = span > 1e-6f ? (t - a.Time) / span : 1f;
            if (keys.Count == 2)
            {
                return new CameraRoutePose(Vector3.Lerp(a.Eye, b.Eye, u) + offset, Vector3.Lerp(a.LookAt, b.LookAt, u) + offset,
                    Lerp(a.FieldOfView, b.FieldOfView, u), Lerp(a.Roll, b.Roll, u));
            }
            var before = keys[Math.Max(0, i - 1)];
            var after = keys[Math.Min(keys.Count - 1, i + 2)];
            return new CameraRoutePose(
                CatmullRom(before.Eye, a.Eye, b.Eye, after.Eye, u) + offset,
                CatmullRom(before.LookAt, a.LookAt, b.LookAt, after.LookAt, u) + offset,
                CatmullRom(before.FieldOfView, a.FieldOfView, b.FieldOfView, after.FieldOfView, u),
                CatmullRom(before.Roll, a.Roll, b.Roll, after.Roll, u));
        }

        /// <summary>
        /// The <see cref="Evaluate"/> progress at <paramref name="fraction"/> of the eye's path length (0-1). Keys are evenly
        /// spaced in time but not in distance, so a vessel, which moves at constant speed along its path, needs this mapping.
        /// </summary>
        public float ProgressAtDistance(float fraction)
        {
            float[] lengths = _pathLengths ??= MeasurePath();
            float want = Math.Clamp(fraction, 0f, 1f) * lengths[^1];
            if (lengths[^1] <= 0f) return fraction;
            int found = Array.BinarySearch(lengths, want);
            if (found >= 0) return found / (float)PathSamples;
            int above = ~found;
            if (above <= 0) return 0f;
            if (above > PathSamples) return 1f;
            float span = lengths[above] - lengths[above - 1];
            return (above - 1 + (span > 0f ? (want - lengths[above - 1]) / span : 0f)) / PathSamples;
        }

        private const int PathSamples = 1024;

        private float[]? _pathLengths;

        private float[] MeasurePath()
        {
            var lengths = new float[PathSamples + 1];
            Vector3 previous = Evaluate(0f).Eye;
            for (int i = 1; i <= PathSamples; i++)
            {
                Vector3 eye = Evaluate(i / (float)PathSamples).Eye;
                lengths[i] = lengths[i - 1] + (eye - previous).Length();
                previous = eye;
            }
            return lengths;
        }

        /// <summary>The progress curve of an easing mode (see the class notes).</summary>
        public static float Ease(float t, int mode) => mode switch
        {
            1 => 1f - (1f - t) * (1f - t),
            2 => t * t,
            3 => t < 0.5f ? 0.5f * (1f - (1f - 2f * t) * (1f - 2f * t)) : 0.5f + 0.5f * (2f * t - 1f) * (2f * t - 1f),
            4 => t * t * (3f - 2f * t),
            _ => t,
        };

        private static CameraRoutePose Pose(CameraKey key, Vector3 offset) => new(key.Eye + offset, key.LookAt + offset, key.FieldOfView, key.Roll);

        private static float Lerp(float a, float b, float u) => a + (b - a) * u;

        private static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float u) =>
            new(CatmullRom(p0.X, p1.X, p2.X, p3.X, u), CatmullRom(p0.Y, p1.Y, p2.Y, p3.Y, u), CatmullRom(p0.Z, p1.Z, p2.Z, p3.Z, u));

        private static float CatmullRom(float p0, float p1, float p2, float p3, float u)
        {
            float u2 = u * u, u3 = u2 * u;
            return 0.5f * (2f * p1 + (p2 - p0) * u + (2f * p0 - 5f * p1 + 4f * p2 - p3) * u2 + (3f * p1 - p0 - 3f * p2 + p3) * u3);
        }

        private static float ReadFloat(ReadOnlySpan<byte> span, int offset) => BinaryPrimitives.ReadSingleLittleEndian(span.Slice(offset));

        private static Vector3 ReadVector(ReadOnlySpan<byte> span) => new(ReadFloat(span, 0), ReadFloat(span, 4), ReadFloat(span, 8));
    }

    /// <summary>What a scene routine command does, as far as the event presentation plays it.</summary>
    public enum SceneCommandKind : byte
    {
        /// <summary>
        /// Anything not played here: markers, motion clips 0x05 (the event dialog plays those as gestures, #238), and the
        /// ops of #206 that xi-tools names in its routine table (xi-tools <c>src/xi/ability/xi_inspect.py</c> and
        /// docs/fx/effect_system.md): 0x15 / 0x22 stand-in copies of the actor, 0x40-0x48 and 0x54 a texture wrapped
        /// over the actor (texture, UV floats, colour fade), 0x7F specular power (docs/events/schedulers-and-motions.md).
        /// </summary>
        Other,

        /// <summary>Op 0x04: plays the camera route <see cref="SceneCommand.Reference"/> over the command's duration.</summary>
        Camera,

        /// <summary>Op 0x0F: fades the 3D scene toward <see cref="SceneCommand.Color"/> (the <c>fdo?</c> / <c>fdi?</c> fades).</summary>
        SceneFade,

        /// <summary>Op 0x51: fades the 2D interface toward <see cref="SceneCommand.Color"/> (the <c>fao?</c> / <c>fai?</c> fades).</summary>
        InterfaceFade,

        /// <summary>
        /// Op 0x72: moves the colour added over the 3D scene toward <see cref="SceneCommand.Color"/> (B, G, R full scale;
        /// the <c>who?</c> fades to white, <c>whi?</c> back to none, Port Jeuno 324's <c>fall</c> flash).
        /// </summary>
        ScreenFlash,

        /// <summary>
        /// Op 0x0E: moves the motion blur toward <see cref="SceneCommand.Color"/> (B, G, R: the trail's tint, 0x80 = as
        /// drawn; A: how much of the previous frame stays, 0x80 = all) and <see cref="SceneCommand.Factor"/> (the
        /// previous frame's zoom, 1 = none): <c>blon</c> / <c>blof</c>, the <c>?dkn</c> pulses.
        /// </summary>
        Blur,

        /// <summary>Op 0x10: dissolves from the frame before it into the scene over its duration (<c>ovl1</c> / <c>ovl2</c>).</summary>
        CrossDissolve,

        /// <summary>Op 0x02: starts the generator <see cref="SceneCommand.Reference"/> emitting for the command's duration.</summary>
        SpawnGenerator,

        /// <summary>Op 0x1E: kills the generator <see cref="SceneCommand.Reference"/> and its particles.</summary>
        KillGenerator,

        /// <summary>Op 0x3F: kills the generator <see cref="SceneCommand.Reference"/> and starts <see cref="SceneCommand.Reference2"/>.</summary>
        ReplaceGenerator,

        /// <summary>Op 0x03: starts the routine <see cref="SceneCommand.Reference"/> of the same file on the same actors.</summary>
        StartRoutine,

        /// <summary>Op 0x73: starts the routine <see cref="SceneCommand.Reference"/> repeating until it is stopped.</summary>
        LoopRoutine,

        /// <summary>Op 0x5F: stops the running routine <see cref="SceneCommand.Reference"/> (its particles live out their life).</summary>
        StopRoutine,

        /// <summary>
        /// Ops 0x0A (at the source actor), 0x0B (at the target), 0x4A / 0x53 / 0x60 (player-only / nearest / global
        /// variants): play the 0x3D sound section <see cref="SceneCommand.Reference"/> (xi-tools docs/fx/effect_system.md).
        /// Scene files use 0x60 (57129 <c>se00</c>, 30905 <c>who1</c>).
        /// </summary>
        Sound,

        /// <summary>
        /// Op 0x2D: the generator <see cref="SceneCommand.Reference"/> stops emitting; its live particles finish their lives
        /// (xi-tools docs/fx/spells.md: "0x1E 0x2D ParticleDampen / StopGenerator"). The shared release stops use it on the
        /// chant circles: <c>ROM/0/0</c> <c>stwh</c> runs 0x5F <c>ner2</c>, 0x1E <c>gn2s</c>, 0x2D <c>gn21</c> and <c>gn20</c>
        /// (read 2026-10-12, #132 round 2: without it the circle emitted for its whole 1800 frames after the cast).
        /// </summary>
        StopGenerator,

        /// <summary>
        /// Op 0x6F: moves the brightness multiplier of the point-light generator <see cref="SceneCommand.Reference"/> to
        /// <see cref="SceneCommand.Factor"/> (f32 at +16, 0 = out, 1 = as authored) over the command's duration.
        /// <para>
        /// Read from the retail zone DATs (#1476, 2026-12-22; 1,185 uses of 0x6F / 0x70 in zones 0-299): Promyvion's stream
        /// doors light <c>a005</c> with <c>ws08</c> (0x02, 0x70 to 1 over 5 frames, 0x6F to 1 over 40), start it lit with
        /// <c>st08</c> (over 0) and put it out with <c>wk08</c>, which is only this command (to 0 over 200). Of the 296 lights
        /// the two ops name, 288 start dark (init 0x58 multiplier arguments of -1), where all but 10 of the other 15,499
        /// start as authored. Of the 53 only 0x6F names, 51 start with the brightness at 0 and the range whole, which tells
        /// the two apart; xi-tools names 0x70 <c>LightDrive</c> and no more.
        /// </para>
        /// </summary>
        LightFade,

        /// <summary>Op 0x70: as <see cref="LightFade"/>, for the light's range multiplier.</summary>
        LightRange,

        /// <summary>
        /// Op 0x29: moves the colour the routine's actor is drawn with toward <see cref="SceneCommand.Color"/> over the
        /// command's duration (B, G, R, A half scale: 0x80 = as drawn, alpha 0 = invisible, FF = twice as bright).
        /// <para>
        /// Read from the retail DATs (#206, #311, 2026-10-18): the shared <c>ROM/0/0</c> <c>syst/acti/kesu</c>, which
        /// LandSandBoat sends with S2C 0x038 to fade a despawning entity out, is this one command, 80 80 80 00 over its 90
        /// frames; the battlefield warp <c>wp00</c> (file 5013) goes to FF FF FF 80 over 60 frames and to 80 80 80 00 over
        /// frames 90-150, <c>wp01</c> (5014) starts at 80 80 80 00 and goes to FF FF FF 80 over frames 20-60 and back to
        /// 80 80 80 80 over 60-120. The maintainer's retail capture of the Shooting Fish BCNM (Horlais Peak, 2026-10-17)
        /// shows the player turning white and translucent into the warp glow and later reappearing white from nothing.
        /// *Inference*, not in any reference: XiEvents, XiPackets, LandSandBoat and xi-tools leave the op unnamed.
        /// </para>
        /// </summary>
        ActorColor,

        /// <summary>
        /// Op 0x2E: keeps the actor's colour change (<see cref="ActorColor"/>) for the command's duration; when it ends, or
        /// when the routine's last fade does if that is later (#1481), the actor is drawn as is again. <c>wp00</c> holds 150 frames (its whole length), <c>wp01</c> 120 (to the end of its
        /// last fade). *Inference* from those two routines (#206); <c>kesu</c> has no 0x2E and its fade stays.
        /// </summary>
        ActorHold,

        /// <summary>
        /// Ops 0x57 and 0x3C: run the actor's own routine <see cref="SceneCommand.Reference"/> (0x3C waits for it), as in the
        /// motion routines (<see cref="Graphics.MotionRoutineDecoder"/>). The shared <c>ROM/0/0</c> <c>syst/acti/hitl</c>
        /// (fishing's sweat, S2C 0x038) is two of them: <c>eflg</c> and <c>selg</c>.
        /// </summary>
        LinkActorRoutine,

        /// <summary>
        /// Op 0x7B: the zone <see cref="SceneCommand.Number"/> the routine flies through (u32 at +8, then 12 zero bytes). Only
        /// the title fly-through's segments use it (<see cref="TitleSceneResource"/>).
        /// </summary>
        TitleZone,

        /// <summary>Op 0x7C: the weather <see cref="SceneCommand.Reference"/> (<c>fine</c>, <c>suny</c>, <c>clod</c>, <c>mist</c>, <c>rain</c>) from now on (title fly-through).</summary>
        TitleWeather,

        /// <summary>
        /// Op 0x7D: sets the Vana'diel clock to <see cref="SceneCommand.Number"/>, in 1/60 s of a game day's 86,400 seconds
        /// (<see cref="TitleSceneResource.HourOf"/>; title fly-through).
        /// </summary>
        TitleClock,

        /// <summary>Op 0x7E: lights the scene with the file's own 0x2F environment <see cref="SceneCommand.Reference"/> (title fly-through).</summary>
        TitleEnvironment,

        /// <summary>Op 0x3B: plays the routine <see cref="SceneCommand.Reference"/> of the same file and waits for it to end.</summary>
        LinkWait,

        /// <summary>Op 0x3D: opens a random choice: one of the commands up to the next 0x3E runs.</summary>
        RandomOpen,

        /// <summary>Op 0x3E: closes a random choice.</summary>
        RandomClose,

        /// <summary>
        /// Op 0xAF: opens a random choice like 0x3D, read as taken only with expansion <see cref="SceneCommand.Number"/>
        /// (1 Rise of the Zilart, 2 Chains of Promathia, 3 Treasures of Aht Urhgan) installed (title fly-through).
        /// </summary>
        ExpansionChoice,

        /// <summary>
        /// Op 0x8A: starts the 0x3D sound section <see cref="SceneCommand.Reference"/> of the same file and keeps it until a
        /// 0x8B names it (<see cref="StopHeldSound"/>). Read from the retail DATs (#206, 2026-11-18): every name resolves to a
        /// sound of its file (30982, Jade Sepulcher event 4's file: <c>04se</c> starts <c>0019</c>, sound 10019, and stops it
        /// 35 frames later; <c>0s05</c> starts <c>6112</c> and the next shot <c>0s06</c> stops it; <c>0s11</c> holds
        /// <c>4051</c> for 89 frames); 59 uses in 21 scene files, 48 stops. *Inference*: no reference names the ops.
        /// </summary>
        HeldSound,

        /// <summary>Op 0x8B: stops the sound a 0x8A of the same name started (<see cref="HeldSound"/>).</summary>
        StopHeldSound,
    }

    /// <summary>
    /// One command of a scene routine, starting <see cref="StartFrame"/> 60 Hz frames into it and lasting
    /// <see cref="Duration"/> frames. <see cref="Color"/> is B, G, R, A from the low byte, 0x80 = unchanged.
    /// <see cref="Reference2"/> is the second FourCC of op 0x3F, <see cref="Factor"/> the float of ops 0x0E, 0x6F and 0x70,
    /// <see cref="Number"/> the u32 operand of ops 0x7B, 0x7D and 0xAF. <see cref="TargetStepTicks"/>: for a command inside
    /// the routine's per-target block (ops 0x31 / 0x32, <see cref="Graphics.MotionRoutineDecoder.TargetSteps"/>), the frames
    /// between one target's pass of it and the next's; 0 outside one (#773). <see cref="Range"/>: a sound command's range in
    /// yalms (<see cref="Graphics.RoutineSoundCollector.ReadRange"/>, #1160), else 0.
    /// </summary>
    public readonly record struct SceneCommand(byte Opcode, SceneCommandKind Kind, int StartFrame, int Duration, string Reference, uint Color, string Reference2 = "", float Factor = 1f, uint Number = 0,
        int TargetStepTicks = 0, float Range = 0f)
    {
        /// <summary>Whether the command runs a particle generator or a routine, or moves a point light (<c>ZoneRoutinePlayer</c> only; <c>SceneEffectPlayer</c> plays the rest).</summary>
        public bool IsEffect => Kind is SceneCommandKind.SpawnGenerator or SceneCommandKind.KillGenerator or SceneCommandKind.ReplaceGenerator
            or SceneCommandKind.StartRoutine or SceneCommandKind.LoopRoutine or SceneCommandKind.StopRoutine or SceneCommandKind.StopGenerator
            or SceneCommandKind.LightFade or SceneCommandKind.LightRange;

        /// <summary>
        /// Whether the command is a link to the actor's routine that holds the rest of its routine back until that routine
        /// ends: op 0x3C (<see cref="SceneCommandKind.LinkActorRoutine"/>; 0x57 does not wait). A spell's <c>main</c> waits on
        /// the caster's release this way (#772).
        /// </summary>
        public bool Waits => Kind == SceneCommandKind.LinkActorRoutine && Opcode == Graphics.MotionRoutineDecoder.OpLinkActorWait;
    }

    /// <summary>
    /// A cutscene shot, fade or other timeline: Section 0x07 of a scene resource DAT, read with the same command walk as
    /// the effect routines (<see cref="Graphics.EffectRoutineDecoder"/>): payload +0x14 the command list (section
    /// relative), +0x1C the total length in frames; each command <c>{ u8 op, u16 size in dwords (low 5 bits), u8,
    /// u16 delay, u16 duration, ... }</c> runs at the sum of the delays before it.
    /// <para>
    /// The command meanings were read from the retail scene DATs (the Port Bastok and Windurst Woods intros' files
    /// 30840, 30843, 30845 and the shared fades of 30904): op 0x04 names a Route FourCC at +8 (every <c>sNNN</c> shot
    /// plays <c>cNNN</c>, and xi-tools' scene writer emits the same command, docs/events/scene_dat_writer.md); op 0x0F
    /// carries a colour at +8 that the fade routines move between (0x00 0x00 0x00 in <c>fdo?</c>, 0x80 0x80 0x80 in
    /// <c>fdi?</c>, 0x80 = the scene as drawn), and the opening shot <c>s00s</c> starts black and fades in with it; op 0x51
    /// has the same layout in the <c>fao?</c> / <c>fai?</c> routines, which the Windurst Woods intro alternates on a black
    /// screen as its narration lines come and go, so it is read as the interface fade.
    /// </para>
    /// <para>
    /// Post-process commands (#205, read from 30904, 30812 and 51328): op 0x0E carries B, G, R, A at +8 and a float at
    /// +12, moved to over its duration like the fades: <c>blon</c> goes to A0 A0 A0 30 / 0.98 in 15 frames and
    /// <c>blof</c> back to 80 80 80 00 / 1.0, the <c>?dkn</c> pulses jump to 80 80 80 2D / 0.92 and ease back, Port
    /// Jeuno 324's <c>fall</c> goes to 80 80 80 20 / 1.0 and back. It is read as the feedback motion blur: A how much of
    /// the previous frame is kept (0 = off), B G R its tint, the float its zoom. Op 0x10 (<c>ovl1</c> / <c>ovl2</c>,
    /// 60 / 120 frames; <c>olp1</c> / <c>olp2</c> in 30812) carries only its duration: a cross-dissolve from the frame
    /// before it.
    /// </para>
    /// <para>
    /// Effect commands (#192, read from Port Jeuno event 324's files 51402, 51327 and 51328): op 0x72 has 0x0F's layout
    /// with a colour added over the scene at full scale (the <c>who?</c> / <c>whi?</c> white fades of 30905); ops 0x02,
    /// 0x1E, 0x03, 0x73 and 0x5F name a generator or routine FourCC at +8, op 0x3F two (at +8 and +16). What each does is
    /// in <c>SceneEffectPlayer</c>.
    /// </para>
    /// </summary>
    public sealed class SceneRoutine
    {
        public string Name { get; init; } = string.Empty;

        /// <summary>The routine's length in 60 Hz frames (header +0x1C, else the sum of its delays).</summary>
        public int TotalFrames { get; init; }

        /// <summary>
        /// Routines at least this long (60 Hz frames) run until something stops them: the chant circles of <c>ROM/0/0</c>
        /// (<c>ner2</c>, <c>ner1</c>... 1800 frames), which the release's stop routine (<c>stwh</c>...) ends.
        /// </summary>
        public const int SustainedFrames = 600;

        /// <summary>Whether the routine runs until something stops it (<see cref="SustainedFrames"/>).</summary>
        public bool IsSustained => TotalFrames >= SustainedFrames;

        public IReadOnlyList<SceneCommand> Commands { get; init; } = Array.Empty<SceneCommand>();

        public static SceneRoutine? Decode(ReadOnlySpan<byte> payload, string name)
        {
            if (payload.Length < 0x20) return null;
            int commandsOffset = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(0x14)) - DatSectionHeader.HeaderSize;
            int total = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(0x1C));
            if (commandsOffset < 0 || commandsOffset >= payload.Length) return null;

            var commands = new List<SceneCommand>();
            int[]? targetSteps = Graphics.MotionRoutineDecoder.TargetSteps(payload, commandsOffset);
            // A command in an if / else branch that does not run is left out, its delay with it (#888).
            bool[]? skipped = Graphics.RoutineConditions.Skipped(payload, commandsOffset);
            int clock = 0;
            int p = commandsOffset;
            int index = -1;
            while (p + 8 <= payload.Length)
            {
                byte op = payload[p];
                if (op == 0x00) break;
                int size = Math.Max(1, BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(p + 1)) & 0x1F) * 4;
                index++;
                if (skipped != null && skipped[index])
                {
                    p += size;
                    continue;
                }
                int start = clock;
                clock += BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(p + 4));
                int duration = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(p + 6));
                var kind = SceneCommandKind.Other;
                string reference = string.Empty;
                string reference2 = string.Empty;
                uint color = 0;
                float factor = 1f;
                uint number = 0;
                float range = 0f;
                if (op is 0x7B or 0x7D or 0xAF && size >= 12 && p + 12 <= payload.Length)
                {
                    number = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(p + 8));
                    kind = op switch { 0x7B => SceneCommandKind.TitleZone, 0x7D => SceneCommandKind.TitleClock, _ => SceneCommandKind.ExpansionChoice };
                }
                else if (op is 0x7C or 0x7E or 0x3B && size >= 12 && p + 12 <= payload.Length)
                {
                    reference = ReadFourCc(payload.Slice(p + 8, 4));
                    if (reference.Length > 0) kind = op switch { 0x7C => SceneCommandKind.TitleWeather, 0x7E => SceneCommandKind.TitleEnvironment, _ => SceneCommandKind.LinkWait };
                }
                else if (op is 0x3D or 0x3E)
                {
                    kind = op == 0x3D ? SceneCommandKind.RandomOpen : SceneCommandKind.RandomClose;
                }
                else if (op == 0x04 && size >= 12 && p + 12 <= payload.Length)
                {
                    reference = ReadFourCc(payload.Slice(p + 8, 4));
                    if (reference.Length > 0) kind = SceneCommandKind.Camera;
                }
                else if ((op == 0x0F || op == 0x51 || op == 0x72) && size >= 12 && p + 12 <= payload.Length)
                {
                    color = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(p + 8));
                    kind = op switch { 0x0F => SceneCommandKind.SceneFade, 0x51 => SceneCommandKind.InterfaceFade, _ => SceneCommandKind.ScreenFlash };
                }
                else if (op == 0x0E && size >= 16 && p + 16 <= payload.Length)
                {
                    color = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(p + 8));
                    factor = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(p + 12));
                    kind = SceneCommandKind.Blur;
                }
                else if (op == 0x10)
                {
                    kind = SceneCommandKind.CrossDissolve;
                }
                else if (op is 0x8A or 0x8B && size >= 12 && p + 12 <= payload.Length)
                {
                    reference = ReadFourCc(payload.Slice(p + 8, 4));
                    if (reference.Length > 0) kind = op == 0x8A ? SceneCommandKind.HeldSound : SceneCommandKind.StopHeldSound;
                }
                else if (op is 0x0A or 0x0B or 0x4A or 0x53 or 0x60 && size >= 12 && p + 12 <= payload.Length)
                {
                    reference = ReadFourCc(payload.Slice(p + 8, 4));
                    if (reference.Length > 0) kind = SceneCommandKind.Sound;
                    range = Graphics.RoutineSoundCollector.ReadRange(payload.Slice(p, Math.Min(size, payload.Length - p)));
                }
                else if (op == 0x29 && size >= 12 && p + 12 <= payload.Length)
                {
                    color = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(p + 8));
                    kind = SceneCommandKind.ActorColor;
                }
                else if (op == 0x2E)
                {
                    kind = SceneCommandKind.ActorHold;
                }
                else if (op is 0x57 or 0x3C && size >= 12 && p + 12 <= payload.Length)
                {
                    reference = ReadFourCc(payload.Slice(p + 8, 4));
                    if (reference.Length > 0) kind = SceneCommandKind.LinkActorRoutine;
                }
                else if (op is 0x6F or 0x70 && size >= 20 && p + 20 <= payload.Length)
                {
                    reference = ReadFourCc(payload.Slice(p + 8, 4));
                    factor = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(p + 16));
                    if (reference.Length > 0) kind = op == 0x6F ? SceneCommandKind.LightFade : SceneCommandKind.LightRange;
                }
                else if (EffectKind(op) is { } effect && size >= 12 && p + 12 <= payload.Length)
                {
                    reference = ReadFourCc(payload.Slice(p + 8, 4));
                    if (op == 0x3F && size >= 20 && p + 20 <= payload.Length) reference2 = ReadFourCc(payload.Slice(p + 16, 4));
                    if (reference.Length > 0) kind = effect;
                }
                commands.Add(new SceneCommand(op, kind, start, duration, reference, color, reference2, factor, number, targetSteps?[index] ?? 0, range));
                p += size;
            }
            return new SceneRoutine { Name = name, TotalFrames = total > 0 ? total : clock, Commands = commands };
        }

        private static SceneCommandKind? EffectKind(byte op) => op switch
        {
            0x02 => SceneCommandKind.SpawnGenerator,
            0x1E => SceneCommandKind.KillGenerator,
            0x3F => SceneCommandKind.ReplaceGenerator,
            0x03 => SceneCommandKind.StartRoutine,
            0x73 => SceneCommandKind.LoopRoutine,
            0x5F => SceneCommandKind.StopRoutine,
            0x2D => SceneCommandKind.StopGenerator,
            _ => null,
        };

        /// <summary>Whether the routine runs generators or other routines, or moves a point light (see <see cref="SceneCommand.IsEffect"/>).</summary>
        public bool HasEffects
        {
            get
            {
                foreach (var command in Commands)
                {
                    if (command.IsEffect) return true;
                }
                return false;
            }
        }

        /// <summary>
        /// A resource's name without its padding, as <see cref="DatSectionHeader.DatId"/> holds it: Castle Oztroja's torch
        /// stands start their flames as <c>"kem "</c> and <c>"hs  "</c> (#1533).
        /// </summary>
        private static string ReadFourCc(ReadOnlySpan<byte> span)
        {
            int end = span.IndexOf((byte)0);
            if (end < 0) end = span.Length;
            foreach (byte b in span.Slice(0, end))
            {
                if (b < 0x20 || b > 0x7E) return string.Empty;
            }
            return Encoding.ASCII.GetString(span.Slice(0, end)).TrimEnd();
        }
    }

    /// <summary>
    /// A cutscene scene resource: the DAT an event's scheduler opcodes (0x45 / 0x52 / 0x55) load by a small number
    /// <c>p</c> from the actor block's immediate data: <c>evte</c>, the camera Routes (Section 0x06, <see cref="CameraRoute"/>),
    /// the routines (Section 0x07, <see cref="SceneRoutine"/>: the <c>sNNN</c> shots, <c>fdo?</c> / <c>fdi?</c> fades and
    /// others) and particle generators, then <c>end</c>.
    /// <para>
    /// File id mapping referenced from XiEvents (https://github.com/atom0s/XiEvents, OpCodes/0x0045.md,
    /// <c>FUNC_DatIdHelper</c>) and xi-tools (docs/events/camera_scene_ids.md): <c>30704 + p</c> for p below 300,
    /// <c>56641 + p</c> for 300-599, <c>70347 + p</c> from 600.
    /// </para>
    /// </summary>
    /// <summary>
    /// A sound generator of a scene file: its sound and its audible range (init op 0x4C <c>f32 far, f32 near</c>).
    /// Port Jeuno 324's lightning (57129 <c>6041</c>, <c>2088</c>, played on the sky-flash marker) is authored with
    /// far = 3000 yalms, so it is heard from anywhere; the <c>7124</c> rumble on the player 15. <see cref="Attach"/>: whom
    /// it rides in an action presentation (#875: Fire IV's <c>gs00</c> rides the target). <see cref="Life"/>: the generator's
    /// particle life in frames (setup op 0x01 <c>MaxLifeSpan</c>), over which its sound dies away when a routine kills it
    /// (#876).
    /// </summary>
    public readonly record struct SceneSoundGenerator(int SoundId, float Far, float Near,
        Graphics.ParticleAttachType Attach = Graphics.ParticleAttachType.None, int Life = 0)
    {
        /// <summary>Whether it rides the action's target (attach types 2, 4 and 6), as the effects with those types do.</summary>
        public bool RidesTarget => Graphics.ParticleAttachTypes.RidesTarget(Attach);
    }

    public sealed class EventSceneResource
    {
        private readonly Dictionary<string, CameraRoute> _routes;
        private readonly Dictionary<string, SceneRoutine> _routines;

        private readonly Dictionary<string, int> _sounds = new(StringComparer.Ordinal);
        private readonly Dictionary<string, SceneSoundGenerator> _generatorSounds = new(StringComparer.Ordinal);

        private EventSceneResource(Dictionary<string, CameraRoute> routes, Dictionary<string, SceneRoutine> routines)
        {
            _routes = routes;
            _routines = routines;
        }

        /// <summary>
        /// The sound effect id of the file's 0x3D section <paramref name="name"/> (what a routine's sound command names,
        /// e.g. 57129 <c>se00</c> → <c>1060</c> → 41060; the section name is not the id).
        /// </summary>
        public bool TryGetSound(string name, out int soundId) => _sounds.TryGetValue(name, out soundId);

        /// <summary>The sound of generator <paramref name="name"/> when it is a sound generator (its linked data is a 0x3D section).</summary>
        public bool TryGetGeneratorSound(string name, out SceneSoundGenerator generator) => _generatorSounds.TryGetValue(name, out generator);

        /// <summary>The first file id of the scheduler resources (<c>p</c> = 0).</summary>
        public const int BaseFileId = 30704;

        /// <summary>The DAT file id of scheduler resource <paramref name="p"/> (XiEvents <c>FUNC_DatIdHelper</c>).</summary>
        public static int GetFileId(int p) => BaseFileId + (p >= 600 ? p + 39643 : p >= 300 ? p + 25937 : p);

        /// <summary>
        /// The base of op 0x7D's rank-up banners (XiEvents OpCodes/0x007D). Southern San d'Oria's rank-up scenes pass p 32-38;
        /// the rank 8 scene (<c>!cs 1044</c>) passes 38, file 5150 (retail DATs, 2026-12-11).
        /// </summary>
        public const int RankUpBaseFileId = 5112;

        /// <summary>The first file of the second scene range (0x9F / 0xA2 / 0xA3; XiEvents OpCodes/0x009F).</summary>
        public const int SecondBaseFileId = 51183;

        /// <summary>The scene DAT of the second range for work value <paramref name="p"/>: 51183 + p, without the remapping of <see cref="GetFileId"/>.</summary>
        public static int GetSecondFileId(int p) => SecondBaseFileId + p;

        /// <summary>
        /// The first file of the scene range a scheduler opcode other than 0x45 / 0x52 / 0x55 loads from (start, wait,
        /// stop): 0x62 / 0xA0 5012, 0x9F / 0xA2 / 0xA3 51183, 0xBB-0xBD 56685, 0xC5-0xC7 67355, 0xCD-0xCF 70435,
        /// 0xD0-0xD2 70691, 0xD5-0xD7 102449, 0x7D (start only) <see cref="RankUpBaseFileId"/>; -1 for any other opcode (0xA1, in the 0x62 family's stop place, uses 0x52's
        /// base and <see cref="GetFileId"/>). Bases referenced from XiEvents (https://github.com/atom0s/XiEvents,
        /// OpCodes/0x0062, 0x007D, 0x009F, 0x00A1, 0x00BB, 0x00C5, 0x00CD, 0x00D0, 0x00D5 and their wait / stop partners).
        /// <para>
        /// Files 5013-5109 (the 0x62 band) are each one self-contained effect package: one folder named for the effect
        /// (<c>wp00</c> / <c>wp01</c> warp, <c>kira</c>, <c>kone</c>...) with its routines, generators, keyframes,
        /// meshes, textures and sounds (retail DATs, 2026-10-03).
        /// </para>
        /// </summary>
        public static int GetBandBase(byte opcode) => opcode switch
        {
            0x62 or 0xA0 => 5012,
            0x9F or 0xA2 or 0xA3 => SecondBaseFileId,
            0xBB or 0xBC or 0xBD => 56685,
            0xC5 or 0xC6 or 0xC7 => 67355,
            0xCD or 0xCE or 0xCF => 70435,
            0xD0 or 0xD1 or 0xD2 => 70691,
            0xD5 or 0xD6 or 0xD7 => 102449,
            0x7D => RankUpBaseFileId,
            _ => -1,
        };

        /// <summary>The scene DAT scheduler opcode <paramref name="opcode"/> loads for work value <paramref name="p"/>: <see cref="GetBandBase"/> + p, not remapped.</summary>
        public static int GetBandFileId(byte opcode, int p) => GetBandBase(opcode) is var b && b >= 0 ? b + p : -1;

        public IReadOnlyDictionary<string, CameraRoute> Routes => _routes;

        public IReadOnlyDictionary<string, SceneRoutine> Routines => _routines;

        public bool TryGetRoutine(string name, out SceneRoutine routine) => _routines.TryGetValue(name, out routine!);

        /// <summary>
        /// Adds (or replaces) a routine built by the client rather than read from the file: the synthesis effect's <c>main</c>,
        /// which chains the file's <c>frst</c>, the result's ending and <c>stcr</c> (#315).
        /// </summary>
        public void AddRoutine(SceneRoutine routine)
        {
            ArgumentNullException.ThrowIfNull(routine);
            _routines[routine.Name] = routine;
        }

        public bool TryGetRoute(string name, out CameraRoute route) => _routes.TryGetValue(name, out route!);

        /// <summary>Reads the routes and routines of a scene resource DAT (sections of other kinds are skipped).</summary>
        public static EventSceneResource Parse(ReadOnlySpan<byte> file)
        {
            var routes = new Dictionary<string, CameraRoute>(StringComparer.Ordinal);
            var routines = new Dictionary<string, SceneRoutine>(StringComparer.Ordinal);
            var sounds = new Dictionary<string, int>(StringComparer.Ordinal);
            var soundGenerators = new Dictionary<string, (string Pointer, float Far, float Near, Graphics.ParticleAttachType Attach, int Life)>(StringComparer.Ordinal);
            foreach (var header in DatSectionWalker.ReadHeaders(file))
            {
                if (header.DataOffset + header.DataSizeBytes > file.Length) continue;
                var payload = file.Slice(header.DataOffset, header.DataSizeBytes);
                if (header.RawTypeCode == 0x06)
                {
                    if (CameraRoute.Decode(payload, header.DatId) is { } route) routes[header.DatId] = route;
                }
                else if (header.RawTypeCode == 0x07)
                {
                    if (SceneRoutine.Decode(payload, header.DatId) is { } routine) routines[header.DatId] = routine;
                }
                else if (header.RawTypeCode == 0x3D)
                {
                    if (Gordian.Core.Resources.Containers.SoundEffectPointer.TryDecode(payload, out int soundId)) sounds.TryAdd(header.DatId, soundId);
                }
                else if (header.RawTypeCode == 0x05)
                {
                    try
                    {
                        var def = Graphics.ParticleGeneratorDecoder.DecodeGenerator(payload, header.DatId);
                        if (def is not null && Graphics.ParticleGeneratorDecoder.SoundPointerOf(def) is { } pointer)
                        {
                            float far = 0f, near = 0f;
                            foreach (var op in def.Initializers)
                            {
                                if (op.OpCode == 0x4C && op.Args.Length >= 2)
                                {
                                    far = BitConverter.UInt32BitsToSingle(op.Args[0]);
                                    near = BitConverter.UInt32BitsToSingle(op.Args[1]);
                                }
                            }

                            soundGenerators.TryAdd(header.DatId, (pointer, float.IsFinite(far) ? far : 0f, float.IsFinite(near) ? near : 0f, def.AttachType,
                                def.Setup?.MaxLifeSpan ?? 0));
                        }
                    }
                    catch (Exception)
                    {
                        // A generator that does not decode is not a sound.
                    }
                }
            }
            var resource = new EventSceneResource(routes, routines);
            foreach (var (name, id) in sounds) resource._sounds[name] = id;
            foreach (var (generator, link) in soundGenerators)
            {
                if (sounds.TryGetValue(link.Pointer, out int id)) resource._generatorSounds[generator] = new SceneSoundGenerator(id, link.Far, link.Near, link.Attach, link.Life);
            }
            return resource;
        }
    }
}
