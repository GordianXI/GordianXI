// tests/Gordian.Core.Tests/Shared/PresentationDatBuilder.cs
using System;
using System.Buffers.Binary;
using System.Linq;
using System.Text;
using Gordian.Core.Resources.Containers;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;

namespace Gordian.Tests.Shared
{
    /// <summary>
    /// Synthetic action presentation DATs (spells, job abilities) built from sections, and the caster they play on: the
    /// release <c>shwh</c> as retail authors it (#772). Compiled into both test projects.
    /// </summary>
    internal static class PresentationDatBuilder
    {
        /// <summary>One DAT section: a 16-byte header (FourCC, type in the low 7 bits, size in 16-byte units above) and its payload.</summary>
        internal static byte[] Section(string datId, DatSectionType type, byte[] payload)
        {
            int size = 16 + ((payload.Length + 15) & ~15);
            byte[] section = new byte[size];
            Encoding.ASCII.GetBytes(datId).CopyTo(section, 0);
            BinaryPrimitives.WriteUInt32LittleEndian(section.AsSpan(4), (uint)type | ((uint)(size / 16) << 7));
            payload.CopyTo(section, 16);
            return section;
        }

        /// <summary>A routine section (type 0x07) from <see cref="MotionRoutineBuilder"/> commands.</summary>
        internal static byte[] Routine(string name, int totalTicks, params byte[][] commands) =>
            Section(name, DatSectionType.EffectRoutine, MotionRoutineBuilder.Routine(totalTicks, commands));

        /// <summary>A sound pointer section (type 0x3D): the <c>SeSep</c> magic and the sound id at +8.</summary>
        internal static byte[] SoundPointer(string name, int soundId)
        {
            var payload = new byte[16];
            Encoding.ASCII.GetBytes("SeSep").CopyTo(payload, 0);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(8), (uint)soundId);
            return Section(name, DatSectionType.SoundEffectPointer, payload);
        }

        /// <summary>A sound command (op 0x0B, at the target) naming sound pointer <paramref name="pointer"/>.</summary>
        internal static byte[] TargetSound(string pointer, int delay) => MotionRoutineBuilder.Command(0x0B, 8, delay, 0, pointer);

        /// <summary>The sections joined into one file.</summary>
        internal static byte[] Dat(params byte[][] sections) => sections.SelectMany(s => s).ToArray();

        /// <summary>
        /// A spell <c>main</c> as retail authors one: it waits (0x3C) on the caster's release <c>shwh</c>, then 4 ticks later
        /// plays the target sound <c>0303</c> and starts the shared routine <c>eis9</c>, and the result shows at once.
        /// </summary>
        internal static byte[] SpellMain(params byte[][] more) => Routine("main", 200,
            new[]
            {
                MotionRoutineBuilder.Link(0x3C, "shwh", 4),
                TargetSound("0303", 0),
                MotionRoutineBuilder.Link(0x03, "eis9", 0),
            }.Concat(more).Append(MotionRoutineBuilder.Link(0x03, "mdam", 0)).ToArray());

        /// <summary>
        /// The commands of a spell <c>main</c> with a per-target block (ops 0x31 / 0x32, #773): it waits (0x3C) on the caster's
        /// release <c>shwh</c>, opens the block at tick 4, starts <c>tgt0</c> in it at tick 5 and closes it at 14 (a 10-tick
        /// step), then runs <paramref name="more"/>.
        /// </summary>
        internal static byte[][] TargetBlockMainCommands(params byte[][] more) => new[]
        {
            MotionRoutineBuilder.Link(0x3C, "shwh", 4),
            MotionRoutineBuilder.Command(0x31, 2, 1, 0),
            MotionRoutineBuilder.Link(0x03, "tgt0", 9),
            MotionRoutineBuilder.Command(0x32, 2, 0, 0),
        }.Concat(more).ToArray();

        /// <summary>The <c>main</c> section of <see cref="TargetBlockMainCommands"/>.</summary>
        internal static byte[] SpellMainWithTargetBlock(params byte[][] more) => Routine("main", 200, TargetBlockMainCommands(more));

        /// <summary>
        /// A caster whose release <c>shwh</c> says 1 tick, links the shared stop <c>stwh</c> and then waits (0x3B) on the
        /// shared <c>wash</c> (60 ticks), so a spell waiting on it waits 61.
        /// </summary>
        internal static EntityModel Caster()
        {
            var model = new EntityModel { Name = "Caster" };
            foreach (var name in new[] { "idl", "btl", "wlk", "run", "mw1" })
            {
                model.Animations[name] = new AnimationClip { Name = name, KeyFrameDuration = 1f / 30f, NumFrames = 31 };
            }
            model.RawMotionRoutines["shwh"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(1,
                MotionRoutineBuilder.Link(0x03, "stwh", 0),
                MotionRoutineBuilder.PlayClip("mw1?", 1, 60, 10, 20, 1),
                MotionRoutineBuilder.Link(0x3B, "wash", 0)), "shwh")!;
            model.RebuildMotionRoutines();
            return model;
        }
    }
}
