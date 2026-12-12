// tests/Gordian.Core.Tests/Resources/RoutineConditionsTests.cs
using System;
using System.Buffers.Binary;
using System.Linq;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Events;
using Gordian.Core.Resources.Graphics;
using Gordian.Tests.Shared;
using Xunit;

namespace Gordian.Core.Tests.Resources
{
    /// <summary>
    /// The if / else blocks of a Section 0x07 routine (ops 0x64, 0x67, 0x69, 0x6A, 0x6B, #888): a branch that does not run
    /// leaves its commands out of the effect and motion routines; a condition on an unknown variable keeps both.
    /// </summary>
    public class RoutineConditionsTests
    {
        private static byte[] Open(int delay = 0) => MotionRoutineBuilder.Command(0x69, 2, delay, 0);
        private static byte[] Close() => MotionRoutineBuilder.Command(0x6A, 2, 0, 0);
        private static byte[] If() => MotionRoutineBuilder.Command(0x64, 2, 0, 0);
        private static byte[] Else() => MotionRoutineBuilder.Command(0x67, 2, 0, 0);

        private static byte[] Push(ushort source, uint value)
        {
            var command = MotionRoutineBuilder.Command(0x6B, 4, 0, 0);
            BinaryPrimitives.WriteUInt16LittleEndian(command.AsSpan(8), 0x1C);
            BinaryPrimitives.WriteUInt16LittleEndian(command.AsSpan(10), source);
            BinaryPrimitives.WriteUInt32LittleEndian(command.AsSpan(12), value);
            return command;
        }

        /// <summary>A 12-byte push with no value word (<c>1c000300</c>), as <c>ROM/376/3</c>'s <c>pip0</c> has.</summary>
        private static byte[] PushWithoutValue(ushort source)
        {
            var command = MotionRoutineBuilder.Command(0x6B, 3, 0, 0);
            BinaryPrimitives.WriteUInt16LittleEndian(command.AsSpan(8), 0x1C);
            BinaryPrimitives.WriteUInt16LittleEndian(command.AsSpan(10), source);
            return command;
        }

        private static byte[] Equal()
        {
            var command = MotionRoutineBuilder.Command(0x6B, 3, 0, 0);
            BinaryPrimitives.WriteUInt16LittleEndian(command.AsSpan(8), 0x0C);
            return command;
        }

        private static byte[] Start(string routine) => MotionRoutineBuilder.Link(0x03, routine, 0);

        /// <summary><c>nrm0</c>'s shape: { if (v == 0) { nm00 } else { if (v == 1) { nm10 } else { nm00 } } }.</summary>
        private static byte[] ReadyRoutine(uint variable) => MotionRoutineBuilder.Routine(5,
            Open(),
            Push(3, variable), Push(1, 0), Equal(), If(),
            Open(1), Start("nm00"), Close(),
            Else(),
            Open(1),
            Push(3, variable), Push(1, 1), Equal(), If(),
            Open(1), Start("nm10"), Close(),
            Else(),
            Open(1), Start("nm00"), Close(),
            Close(),
            Close());

        private static string[] SceneStarts(byte[] payload) => SceneRoutine.Decode(payload, "nrm0")!.Commands
            .Where(c => c.Kind == SceneCommandKind.StartRoutine).Select(c => c.Reference).ToArray();

        [Fact]
        public void KnownVariable_RunsOnlyTheBranchItPicks()
        {
            var payload = ReadyRoutine(0x3D);
            Assert.Equal(new[] { "nm10" }, SceneStarts(payload));
            var motion = MotionRoutineDecoder.Decode(payload, "nrm0")!;
            Assert.Equal(new[] { "nm10" }, motion.Commands.Where(c => c.Op == 0x03).Select(c => c.Reference).ToArray());
            // The skipped branches' delays go with them: nm10 starts after the outer else's block and the inner if's.
            Assert.Equal(2, SceneRoutine.Decode(payload, "nrm0")!.Commands.Single(c => c.Reference == "nm10").StartFrame);
        }

        [Fact]
        public void UnknownVariable_KeepsEveryBranch()
        {
            Assert.Equal(new[] { "nm00", "nm10", "nm00" }, SceneStarts(ReadyRoutine(0x2B)));
        }

        /// <summary>A condition pushed in the 12-byte form carries no value, so both of its branches run.</summary>
        [Fact]
        public void PushWithoutValue_KeepsBothBranches()
        {
            var payload = MotionRoutineBuilder.Routine(5,
                Open(),
                PushWithoutValue(3), PushWithoutValue(1), Equal(), If(),
                Open(), Start("tar0"), Close(),
                Else(),
                Open(), Start("tar1"), Close(),
                Close());
            Assert.Equal(new[] { "tar0", "tar1" }, SceneStarts(payload));
        }

        [Fact]
        public void RoutineWithoutConditions_IsReadAsBefore()
        {
            var payload = MotionRoutineBuilder.Routine(10, Start("aaaa"), Start("bbbb"));
            Assert.Null(RoutineConditions.Skipped(payload, 0x20));
            Assert.Equal(new[] { "aaaa", "bbbb" }, SceneStarts(payload));
        }

        /// <summary>The retail monster ready routine starts only its empty <c>nm10</c>, not the streaks of <c>nm00</c>.</summary>
        [Fact]
        public void RetailReadyRoutine_StartsNoStreaks()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(RetailData.GameDirectory ?? string.Empty);
            rm.InitializeFileTable();
            var shared = rm.GetSharedRoutineEffects();
            Assert.NotNull(shared);
            Assert.True(shared!.Value.Routines.TryGetRoutine("nrm0", out var ready));
            Assert.Equal(new[] { "nm10" }, ready.Commands.Where(c => c.Kind == SceneCommandKind.StartRoutine).Select(c => c.Reference).ToArray());
        }
    }
}
