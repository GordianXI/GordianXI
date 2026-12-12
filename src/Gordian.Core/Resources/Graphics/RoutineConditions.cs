// src/Gordian.Core/Resources/Graphics/RoutineConditions.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace Gordian.Core.Resources.Graphics
{
    /// <summary>
    /// The if / else blocks of a Section 0x07 routine's command list (op names from xi-tools docs/reference/ps2_beta_2001.md:
    /// 0x64 <c>IdleIf</c>, 0x67 <c>IdleElse</c>, 0x69 <c>IdleNestIn</c>, 0x6A <c>IdleNestOut</c>, 0x6B
    /// <c>IdleInstruction</c>; layout read from the retail files, 2026-10-18, #328, <b>Beyond xi-tools</b>): 0x6B of 16 bytes
    /// <c>u16 0x1C, u16 kind, u32 value</c> pushes a register (kind 3) or a constant (kind 1), of 12 bytes <c>u32 operator</c>
    /// pops two and pushes the result (<see cref="Apply"/>), and of 12 bytes starting <c>u16 0x1C</c> pushes a value it does
    /// not carry (<see cref="Read"/>); 0x64 pops a condition and runs the 0x69 ... 0x6A block after it,
    /// else the block after a following 0x67. One walker (<see cref="Runs"/>) serves the shared hit routines
    /// (<see cref="SharedHitRoutines"/>, which know every register from the hit's result) and the effect and motion
    /// routine decoders (#888), which know only <see cref="KnownRegisters"/>: most registers are the S2C 0x028 result's
    /// fields, known only when a result plays. The monster ready routine
    /// <c>nrm0</c> of <c>ROM/0/0</c> (which a model's <c>cate</c> starts through <c>nerm</c>) reads
    /// <c>{ if (r[0x3D] == 0) { nm00 } else { if (r[0x3D] == 1) { nm10 } else { nm00 } } }</c>: <c>nm00</c> starts the
    /// red streaks, orange sparks and low rumble (<c>gnm0</c>, <c>gnm1</c>, <c>sgnm</c>), <c>nm10</c> nothing. About 1,500
    /// routines of the presentation files carry them, nearly all <c>pip0</c> testing register 0x2B (the result's <c>info</c>)
    /// against 0-7 (scan of the retail DATs, 2026-12-11).
    /// <para>
    /// Only the registers in <see cref="KnownRegisters"/> are evaluated. A condition on any other one keeps both of its
    /// branches, as GordianXI played them before.
    /// </para>
    /// </summary>
    internal static class RoutineConditions
    {
        internal const byte OpIf = 0x64;
        internal const byte OpElse = 0x67;
        internal const byte OpNestIn = 0x69;
        internal const byte OpNestOut = 0x6A;
        internal const byte OpInstruction = 0x6B;
        private const int OperandRegister = 3;

        /// <summary>
        /// The registers whose value does not depend on the result. 0x3D, which picks the monster ready effect of
        /// <c>nrm0</c>, reads 1 (its empty <c>nm10</c>): filmed on LandSandBoat (West Sarutabaruta, 2026-12-11, the camera
        /// rig), retail draws no streaks round a goblin readying Goblin Rush or Garuda and Carbuncle readying a blood pact,
        /// where GordianXI drew <c>nm00</c> for all three. PROVISIONAL: what the register holds was not found, and no case with
        /// it 0 was seen.
        /// </summary>
        internal static readonly IReadOnlyDictionary<uint, int> KnownRegisters = new Dictionary<uint, int> { [0x3D] = 1 };

        /// <summary>
        /// One command as the walker reads it: its op, and for 0x6B whether it pushes (<see cref="Push"/>, with its kind and
        /// value) or applies the operator <see cref="Value"/>.
        /// </summary>
        internal readonly record struct Step(byte Op, bool Push, int Kind, uint Value);

        /// <summary>The kind of a push whose value the walker can't read (a 12-byte push, below).</summary>
        private const int UnreadablePush = -1;

        /// <summary>
        /// Reads command <paramref name="command"/> (its bytes from the op on) for the walker. A 12-byte 0x6B whose first u16
        /// is 0x1C is a push with no value word (<c>1c000300</c>, <c>1c000100</c>, then the operator <c>0c000000</c>: the
        /// <c>pip0</c> of <c>ROM/376/3</c>, <c>dae0</c> of <c>ROM9/0/39</c>, eleven routines in all, scan of 2026-12-11):
        /// its value is not known.
        /// </summary>
        internal static Step Read(ReadOnlySpan<byte> command)
        {
            byte op = command[0];
            if (op == OpInstruction && command.Length >= 16)
            {
                return new Step(op, true, BinaryPrimitives.ReadUInt16LittleEndian(command.Slice(10)), BinaryPrimitives.ReadUInt32LittleEndian(command.Slice(12)));
            }
            if (op == OpInstruction && command.Length >= 12)
            {
                uint word = BinaryPrimitives.ReadUInt32LittleEndian(command.Slice(8));
                return (word & 0xFFFF) == 0x1C ? new Step(op, true, UnreadablePush, 0) : new Step(op, false, 0, word);
            }
            return new Step(op, false, 0, 0);
        }

        /// <summary>
        /// An op 0x6B operator on two values: 0x0C equal, 0x11 bit test, 0x0F less or equal (used once, <c>atpr</c>'s
        /// "register 0x2F against 0"); null for any other.
        /// </summary>
        internal static int? Apply(uint op, int left, int right) => op switch
        {
            0x0C => left == right ? 1 : 0,
            0x0F => left <= right ? 1 : 0,
            0x11 => (left & right) != 0 ? 1 : 0,
            _ => null,
        };

        /// <summary>
        /// Which of <paramref name="count"/> commands (<paramref name="step"/> by position) run, with
        /// <paramref name="registers"/> giving each register's value or null when it is not known. A condition that is not
        /// known (an unknown register or operator) runs both of its branches. A block's 0x69 and 0x6A run as the block does,
        /// the other ops as the block they stand in.
        /// </summary>
        internal static bool[] Runs(int count, Func<int, Step> step, Func<int, int?> registers)
        {
            var runs = new bool[count];
            var stack = new Stack<int?>();
            int i = 0;
            Walk(count, step, registers, runs, stack, ref i, execute: true, topLevel: true);
            return runs;
        }

        private static void Walk(int count, Func<int, Step> step, Func<int, int?> registers, bool[] runs, Stack<int?> stack, ref int i,
            bool execute, bool topLevel)
        {
            while (i < count)
            {
                var c = step(i);
                runs[i++] = execute;
                switch (c.Op)
                {
                    case OpNestOut:
                        if (!topLevel) return;
                        break;

                    case OpNestIn:
                        Walk(count, step, registers, runs, stack, ref i, execute, topLevel: false);
                        break;

                    case OpInstruction when execute:
                        if (c.Push)
                        {
                            stack.Push(c.Kind switch
                            {
                                UnreadablePush => null,
                                OperandRegister => registers((int)c.Value),
                                _ => (int)c.Value,
                            });
                        }
                        else if (stack.Count >= 2)
                        {
                            int? right = stack.Pop(), left = stack.Pop();
                            stack.Push(left.HasValue && right.HasValue ? Apply(c.Value, left.Value, right.Value) : null);
                        }
                        break;

                    case OpIf:
                    {
                        // An empty stack reads as false; an unknown value (null) runs both branches.
                        bool? condition = !execute ? false : stack.Count == 0 ? false : stack.Pop() is int value ? value != 0 : null;
                        if (i < count && step(i).Op == OpNestIn)
                        {
                            bool then = execute && condition != false;
                            runs[i++] = then;
                            Walk(count, step, registers, runs, stack, ref i, then, topLevel: false);
                        }
                        if (i < count && step(i).Op == OpElse)
                        {
                            runs[i++] = execute;
                            if (i < count && step(i).Op == OpNestIn)
                            {
                                bool otherwise = execute && condition != true;
                                runs[i++] = otherwise;
                                Walk(count, step, registers, runs, stack, ref i, otherwise, topLevel: false);
                            }
                        }
                        break;
                    }
                }
            }
        }

        /// <summary>
        /// Which commands of the list from <paramref name="commandsOffset"/> (by position) lie in a branch that does not run
        /// on <see cref="KnownRegisters"/>, or null when every one runs (the effect and motion routine decoders, #888).
        /// </summary>
        internal static bool[]? Skipped(ReadOnlySpan<byte> payload, int commandsOffset)
        {
            var steps = new List<Step>();
            bool any = false;
            for (int p = commandsOffset; p >= 0 && p + 8 <= payload.Length;)
            {
                byte op = payload[p];
                if (op == 0x00) break;
                int size = Math.Max(1, BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(p + 1)) & 0x1F) * 4;
                steps.Add(Read(payload.Slice(p, Math.Min(size, payload.Length - p))));
                any |= op is OpIf;
                p += size;
            }
            if (!any) return null;

            var runs = Runs(steps.Count, i => steps[i], r => KnownRegisters.TryGetValue((uint)r, out int known) ? known : null);
            var skipped = new bool[runs.Length];
            bool skippedAny = false;
            for (int i = 0; i < runs.Length; i++) skippedAny |= skipped[i] = !runs[i];
            return skippedAny ? skipped : null;
        }
    }
}
