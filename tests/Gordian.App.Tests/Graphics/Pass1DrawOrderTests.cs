// tests/Gordian.App.Tests/Graphics/Pass1DrawOrderTests.cs
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Gordian.App.Graphics;
using Xunit;
using State = Gordian.App.Graphics.ZoneTerrainRenderer.Pass1State;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// Pass 1's draw order (#735, <see cref="ZoneTerrainRenderer.BuildPass1Order"/>): depth-writing submeshes sorted by
    /// state between decals, decals in place, and submeshes whose bounds touch in authored order.
    /// </summary>
    public class Pass1DrawOrderTests
    {
        // A unit box at (x, 0, 0): boxes two apart never touch.
        private static State Writer(int group, float x, int texture = 0) =>
            new(false, group, 0, texture, 0, 0, new Vector3(x, 0, 0), new Vector3(x + 1, 1, 1));

        private static State Decal(float x) => new(true, 0, 0, 0, 0, 0, new Vector3(x, 0, 0), new Vector3(x + 1, 1, 1));

        private static int Switches(IReadOnlyList<State> states, int[] order)
        {
            int switches = 0, last = int.MinValue;
            foreach (int i in order)
            {
                int pipeline = states[i].Decal ? -1 : states[i].Group;
                if (pipeline != last) switches++;
                last = pipeline;
            }
            return switches;
        }

        [Fact]
        public void WritersBetweenDecals_AreGroupedByPipeline()
        {
            var states = new[] { Writer(0, 0), Writer(1, 2), Writer(0, 4), Writer(1, 6), Writer(0, 8) };
            var order = ZoneTerrainRenderer.BuildPass1Order(states);
            Assert.Equal(new[] { 0, 2, 4, 1, 3 }, order);
            Assert.Equal(2, Switches(states, order));
        }

        [Fact]
        public void Decals_KeepTheirPlace_AndRunsDoNotMixAcrossThem()
        {
            var states = new[] { Writer(1, 0), Writer(0, 2), Decal(4), Writer(1, 6), Writer(0, 8), Decal(10), Decal(12), Writer(1, 14) };
            var order = ZoneTerrainRenderer.BuildPass1Order(states);
            Assert.Equal(2, order[2]);
            Assert.Equal(5, order[5]);
            Assert.Equal(6, order[6]);
            Assert.Equal(new[] { 0, 1 }, order[..2].OrderBy(i => i));
            Assert.Equal(new[] { 3, 4 }, order[3..5].OrderBy(i => i));
            Assert.Equal(7, order[7]);
        }

        [Fact]
        public void TouchingBounds_KeepAuthoredOrder()
        {
            // 0 and 2 overlap (a coplanar pair could tie at a pixel), so 2 never goes before 0 even though it sorts first.
            var states = new[] { Writer(1, 0), Writer(0, 5), Writer(0, 0.5f) };
            var order = ZoneTerrainRenderer.BuildPass1Order(states);
            Assert.True(Array.IndexOf(order, 0) < Array.IndexOf(order, 2), string.Join(",", order));
        }

        [Fact]
        public void LowerStateComesFirstWithinAGroup()
        {
            var states = new[] { Writer(0, 0, texture: 3), Writer(0, 2, texture: 1), Writer(0, 4, texture: 3), Writer(0, 6, texture: 1) };
            Assert.Equal(new[] { 1, 3, 0, 2 }, ZoneTerrainRenderer.BuildPass1Order(states));
        }

        [Fact]
        public void EveryOrder_IsAPermutationThatRespectsDecalsAndTouches()
        {
            var random = new Random(735);
            for (int trial = 0; trial < 200; trial++)
            {
                int n = random.Next(1, 60);
                var states = new State[n];
                for (int i = 0; i < n; i++)
                {
                    float x = random.Next(0, 40);
                    states[i] = random.Next(6) == 0
                        ? Decal(x)
                        : new State(false, random.Next(4), random.Next(2), random.Next(5), random.Next(3), random.Next(2), new Vector3(x, 0, 0), new Vector3(x + random.Next(1, 4), 1, 1));
                }
                var order = ZoneTerrainRenderer.BuildPass1Order(states);
                Assert.Equal(Enumerable.Range(0, n), order.OrderBy(i => i));
                var at = new int[n];
                for (int p = 0; p < n; p++) at[order[p]] = p;
                for (int i = 0; i < n; i++)
                {
                    if (states[i].Decal) Assert.Equal(i, at[i]);
                    for (int j = i + 1; j < n; j++)
                    {
                        bool touch = states[j].Min.X <= states[i].Max.X + ZoneTerrainRenderer.Pass1TouchMargin &&
                                     states[i].Min.X <= states[j].Max.X + ZoneTerrainRenderer.Pass1TouchMargin;
                        if (touch) Assert.True(at[i] < at[j], $"trial {trial}: {i} and {j} touch but swapped");
                    }
                }
                Assert.True(Switches(states, order) <= Switches(states, Enumerable.Range(0, n).ToArray()), $"trial {trial}: more switches than authored");
            }
        }
    }
}
