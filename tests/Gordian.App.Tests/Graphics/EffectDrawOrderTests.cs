// tests/Gordian.App.Tests/Graphics/EffectDrawOrderTests.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using Gordian.App.Graphics;
using Gordian.Core.Resources.Graphics;
using Gordian.Engine.Graphics;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// The zone effect pass's order (#458): depth writers, then static surfaces, then particles, each back to front; a
    /// depth-writing sea with a small offset sorts with the particles by its nearest point (#938).
    /// </summary>
    public class EffectDrawOrderTests
    {
        private static ZoneTerrainRenderer.EffectDraw Draw(string name, float distance, bool surface = false, bool depthWrite = false) =>
            new(new ZoneTerrainRenderer.GpuWeatherSkySubmesh { Name = name, Layer = new WeatherSkyLayer { Name = name, DepthWrite = depthWrite } },
                distance, null, null, Surface: surface);

        [Fact]
        public void SurfacesDrawBeforeParticles_WhateverTheirDistance()
        {
            // Phanauet Channel: the river's base is the barge's centre, nearer the camera than a spirit hovering past it.
            var draws = new List<ZoneTerrainRenderer.EffectDraw>
            {
                Draw("spirit far", 9f),
                Draw("river", 3f, surface: true),
                Draw("spirit near", 2f),
                Draw("sea", 1f, depthWrite: true),
                Draw("cave fog", 40f, surface: true),
            };
            draws.Sort(ZoneTerrainRenderer.EffectDrawOrder);
            Assert.Equal(new[] { "sea", "cave fog", "river", "spirit far", "spirit near" }, draws.ConvertAll(d => d.Mesh.Name));
        }

        /// <summary>
        /// #938: West Sarutabaruta's sea <c>umi4</c> writes depth with a +0.5 offset and lies 3.5 yalms above an eye on the
        /// plain below it. Its base is over a hundred yalms off, but it sorts by its nearest point, so it draws after a
        /// geomancer's bubble 6 yalms away and hides what of it lies over the sea's underside. Seen from above it keeps the
        /// old order, and Bibiki Bay's sea keeps its painter weight (+20,001) and draws first, under the spell.
        /// </summary>
        [Fact]
        public void ADepthWritingSeaWithASmallOffset_SeenFromBelow_SortsByItsNearestPoint()
        {
            var umi4 = new WeatherSkyLayer { Name = "umi4", IsWorldEffect = true, FollowCamera = false, DepthWrite = true, DepthOffset = 0.5f };
            var bibiki = new WeatherSkyLayer { Name = "umi1", IsWorldEffect = true, FollowCamera = false, DepthWrite = true, DepthOffset = 20001f };
            // The sea: a plane 400 yalms across at y 27.4, the eye under it at y 23.9.
            Vector3 seaMin = new(-65f, 27.4f, -300f), seaMax = new(330f, 27.4f, 170f);
            var below = new Vector3(0f, 23.9f, 0f);
            Assert.True(ZoneTerrainRenderer.SortsWithParticles(umi4, below, seaMin));
            Assert.False(ZoneTerrainRenderer.SortsWithParticles(umi4, new Vector3(0f, 29.4f, 0f), seaMin)); // from above: the old order
            Assert.False(ZoneTerrainRenderer.SortsWithParticles(bibiki, below, seaMin));
            Assert.False(ZoneTerrainRenderer.SortsWithParticles(new WeatherSkyLayer { IsWorldEffect = true, FollowCamera = false, DepthOffset = 0.5f }, below, seaMin));
            Assert.False(ZoneTerrainRenderer.SortsWithParticles(new WeatherSkyLayer { IsWorldEffect = true, FollowCamera = false, DepthWrite = true }, below, seaMin));

            float seaDistance = ZoneTerrainRenderer.SurfaceSortDistance(below, seaMin, seaMax, umi4);
            Assert.Equal(4.0f, seaDistance, 3);

            static ZoneTerrainRenderer.EffectDraw Surface(WeatherSkyLayer layer, float distance, bool withParticles) =>
                new(new ZoneTerrainRenderer.GpuWeatherSkySubmesh { Name = layer.Name, Layer = layer }, distance, null, null, Surface: true, WithParticles: withParticles);
            var draws = new List<ZoneTerrainRenderer.EffectDraw>
            {
                Draw("bubble", 6f),
                Surface(umi4, seaDistance, withParticles: true),
                Draw("cast arc", 3f),
                Draw("river", 2f, surface: true),
                Surface(bibiki, 20100f, withParticles: false),
            };
            draws.Sort(ZoneTerrainRenderer.EffectDrawOrder);
            Assert.Equal(new[] { "umi1", "river", "bubble", "umi4", "cast arc" }, draws.ConvertAll(d => d.Mesh.Name));
        }

        /// <summary>
        /// #731: an action's generators on one target sort by where their particles are, not by the target's placement.
        /// Spirits Within's crescent, 0.9 toward the attacker of the hit point in the frame along the action, is nearer a
        /// camera on the attacker's side than the black orb at the hit point, so it draws after the orb and stays visible.
        /// </summary>
        [Fact]
        public void AnActionsGenerators_SortByTheirParticles()
        {
            // Target at (10, 0, 0) facing -X toward the attacker at the origin; the camera stands beside the attacker.
            Matrix4x4 placement = Matrix4x4.CreateRotationY(MathF.PI) * Matrix4x4.CreateTranslation(10f, 0f, 0f);
            Matrix4x4 alongTheAction = ActionEffectPlayer.AlongTheActionBasis(new Vector3(10f, 0f, 0f));
            Matrix4x4 frame = Matrix4x4.CreateScale(-1f, -1f, 1f) * alongTheAction * placement; // the renderer's display flip
            var camera = new Vector3(2f, 1.5f, 3f);

            Vector3 orb = ZoneTerrainRenderer.ParticleCentre(Vector3.Zero, frame, 1f);
            Vector3 crescent = ZoneTerrainRenderer.ParticleCentre(new Vector3(-0.9f, 0f, 0f), frame, 1f);
            Assert.Equal(10f - 0.9f, crescent.X, 3);

            var draws = new List<ZoneTerrainRenderer.EffectDraw>
            {
                Draw("crescent", Vector3.Distance(camera, crescent)),
                Draw("orb", Vector3.Distance(camera, orb)),
            };
            draws.Sort(ZoneTerrainRenderer.EffectDrawOrder);
            Assert.Equal(new[] { "orb", "crescent" }, draws.ConvertAll(d => d.Mesh.Name));
        }

        /// <summary>
        /// #826: a model's own generators all sit at its anchor, so their z offsets order them. A geomancy bubble's dark glow
        /// <c>gl05</c> (-0.2) draws before the additive burst (<c>gl02</c> -1, <c>fla1</c> -1.3), which then covers it.
        /// </summary>
        [Fact]
        public void AModelsGenerators_SortByTheirZOffset()
        {
            static ZoneTerrainRenderer.EffectDraw OnModel(string name, float bias) =>
                Draw(name, ZoneTerrainRenderer.ModelEffectSortDistance(6f, new ParticleGeneratorDefinition { ProjectionBias = bias }));
            var draws = new List<ZoneTerrainRenderer.EffectDraw> { OnModel("fla1", -1.3f), OnModel("gl05", -0.2f), OnModel("gl02", -1f) };

            draws.Sort(ZoneTerrainRenderer.EffectDrawOrder);

            Assert.Equal(new[] { "gl05", "gl02", "fla1" }, draws.ConvertAll(d => d.Mesh.Name));
        }

        /// <summary>
        /// The opaque snap (#731): a zone's alpha-blended particle mesh at half alpha or more draws opaque, an action
        /// effect's keeps its alpha (Spirits Within's ground swirl drew as a solid dark ring), and so does a scene file's
        /// shifted copy (#882).
        /// </summary>
        [Theory]
        [InlineData(false, 0.5f, true)]
        [InlineData(true, 0.5f, false)]
        [InlineData(false, 0.4f, false)]
        public void OnlyAZonesBlendedMesh_SnapsOpaque(bool action, float alpha, bool expected)
        {
            var mesh = new WeatherSkyLayer { IsParticleMesh = true, BlendFunc = ParticleBlendFunc.SrcInvSrcAdd };
            Assert.Equal(expected, ZoneTerrainRenderer.SnapsOpaque(mesh, alpha, action));
            Assert.False(ZoneTerrainRenderer.SnapsOpaque(new WeatherSkyLayer { IsParticleMesh = true }, 0.5f, action: false));
            var copy = new WeatherSkyLayer { IsParticleMesh = true, BlendFunc = ParticleBlendFunc.SrcInvSrcAdd, IsShiftedCopy = true };
            Assert.False(ZoneTerrainRenderer.SnapsOpaque(copy, alpha, action));
        }

        /// <summary>
        /// #941: a parent's following children are laid out at its size over its position scale (the frame applies the
        /// rest), the same whether the parent turns with the frame or faces the camera.
        /// </summary>
        [Fact]
        public void ChildLayout_IsTheSizeBeyondTheFramesPositionScale_ForAnyBillboard()
        {
            var turning = new ParticleGeneratorDefinition { Setup = new StandardParticleSetup { BillBoardType = ParticleBillBoardType.None } };
            var facing = new ParticleGeneratorDefinition { Setup = new StandardParticleSetup { BillBoardType = ParticleBillBoardType.XYZ } };
            // A luopan-sized generator: size 3.53 by its actor, positions at the 0.75 draw scale.
            Assert.Equal(3.53f / 0.75f, ZoneTerrainRenderer.ChildLayoutScale(3.53f, 0.75f), 4);
            Assert.Equal(ZoneTerrainRenderer.ActorScaledSize(turning, 3.53f, 0.75f), ZoneTerrainRenderer.ChildLayoutScale(3.53f, 0.75f), 4);
            Assert.NotEqual(ZoneTerrainRenderer.ActorScaledSize(facing, 3.53f, 0.75f), ZoneTerrainRenderer.ChildLayoutScale(3.53f, 0.75f), 4);
            Assert.Equal(3.53f, ZoneTerrainRenderer.ChildLayoutScale(3.53f, 0f), 4);
        }

        [Fact]
        public void ASpansParticles_StretchAlongItBeforeTheyArePlaced() =>
            Assert.Equal(-2.5f, ZoneTerrainRenderer.ParticleCentre(new Vector3(0.5f, 0f, 0f), Matrix4x4.Identity, 5f).X, 3);

        [Fact]
        public void StaticOverlayWithNegativeZOffset_IsPulledAFixedDistance_NotDecalBiased()
        {
            // #592: East Ronfaure's gin1 copies the gatehouse walls, writes depth and carries z offset -1.5. It is depth-tested
            // 0.05 yalms nearer the eye; the decal bias grew with distance and showed it through the ceiling beams.
            var overlay = new WeatherSkyLayer { IsWorldEffect = true, DepthWrite = true, DepthOffset = -1.5f };
            Assert.Equal(-ZoneTerrainRenderer.StaticOverlayPullDistance, ZoneTerrainRenderer.StaticOverlayPull(overlay, staticSurface: true));
            Assert.False(ZoneTerrainRenderer.TakesDecalBias(overlay));
            Assert.Equal(0.0f, ZoneTerrainRenderer.StaticOverlayPull(overlay, staticSurface: false));
            Assert.Equal(0.0f, ZoneTerrainRenderer.StaticOverlayPull(new WeatherSkyLayer { IsWorldEffect = true, DepthWrite = true }, staticSurface: true));
            Assert.True(ZoneTerrainRenderer.TakesDecalBias(new WeatherSkyLayer { IsWorldEffect = true }));
            Assert.False(ZoneTerrainRenderer.TakesDecalBias(new WeatherSkyLayer { DepthOffset = -1.5f }));
        }

        [Fact]
        public void LightOverlayWithoutDepthWrites_IsPulledAFixedDistance_NotDecalBiased()
        {
            // #636: West Ronfaure's gin1 / gin2 copy the gate interiors like East Ronfaure's gin1 but write no depth (-1).
            // The decal bias showed their copies of the beams' far sides through the beams; they take the fixed pull too.
            var gate = new WeatherSkyLayer { IsWorldEffect = true, IsLightOverlay = true, DepthOffset = -1.0f };
            Assert.Equal(-ZoneTerrainRenderer.StaticOverlayPullDistance, ZoneTerrainRenderer.StaticOverlayPull(gate, staticSurface: true));
            // #636 round 2: with no offset the decal bias pulled Bastok Mines' Auction House plane grid about 3.7 yalms
            // forward at 50 yalms, over the pillars between the arches, and West Ronfaure's gate glows over the lintel.
            var grid = new WeatherSkyLayer { IsWorldEffect = true, IsLightOverlay = true };
            Assert.Equal(-ZoneTerrainRenderer.StaticOverlayPullDistance, ZoneTerrainRenderer.StaticOverlayPull(grid, staticSurface: true));
            // A light overlay that writes depth with no offset (Bastok Mines' stable lights chol) takes neither.
            var stable = new WeatherSkyLayer { IsWorldEffect = true, IsLightOverlay = true, DepthWrite = true };
            Assert.Equal(0.0f, ZoneTerrainRenderer.StaticOverlayPull(stable, staticSurface: true));
            Assert.False(ZoneTerrainRenderer.TakesDecalBias(stable));
            // Entrance overlays, seas and water that write no depth keep the decal bias.
            var entrance = new WeatherSkyLayer { IsWorldEffect = true, IsEntranceOverlay = true, DepthOffset = -2.0f };
            Assert.Equal(0.0f, ZoneTerrainRenderer.StaticOverlayPull(entrance, staticSurface: true));
            Assert.True(ZoneTerrainRenderer.TakesDecalBias(entrance));
        }

        [Fact]
        public void VesselLayers_PushOnlyTheAlphaBlendedOverlayUnderTheSea()
        {
            // The Selbina ship (zone 220): col1's tint goes under the sea, sea1's additive waves stay on it (#430, #758).
            var col1 = new WeatherSkyLayer { IsWorldEffect = true, OnVessel = true, BlendFunc = ParticleBlendFunc.SrcInvSrcAdd, DepthOffset = 5f };
            var sea1 = new WeatherSkyLayer { IsWorldEffect = true, OnVessel = true, BlendFunc = ParticleBlendFunc.SrcOneAdd, DepthOffset = 10f };
            Assert.True(ZoneTerrainRenderer.PushesDepth(col1, pushDepth: false));
            Assert.False(ZoneTerrainRenderer.PushesDepth(sea1, pushDepth: false));
            // A model's effect is pushed whatever its blend; sky-scale offsets are painter weights, never pushes.
            Assert.True(ZoneTerrainRenderer.PushesDepth(new WeatherSkyLayer { BlendFunc = ParticleBlendFunc.SrcOneAdd, DepthOffset = 10f }, pushDepth: true));
            Assert.False(ZoneTerrainRenderer.PushesDepth(new WeatherSkyLayer { OnVessel = true, BlendFunc = ParticleBlendFunc.SrcInvSrcAdd, DepthOffset = 10000f }, pushDepth: false));
            Assert.False(ZoneTerrainRenderer.PushesDepth(new WeatherSkyLayer { OnVessel = true, BlendFunc = ParticleBlendFunc.SrcInvSrcAdd, DepthOffset = -1f }, pushDepth: false));
        }

        private static WeatherSkyLayer Particles(ParticleBillBoardType billboard) => new()
        {
            IsWorldEffect = true,
            IsParticleMesh = true,
            Emitter = new ZoneEmitterTemplate(
                new ParticleGeneratorDefinition { Setup = new StandardParticleSetup { BillBoardType = billboard } },
                new Dictionary<ushort, KeyFrameCurve>())
        };

        [Theory]
        [InlineData(ParticleBillBoardType.XYZ)]
        [InlineData(ParticleBillBoardType.XZ)]
        [InlineData(ParticleBillBoardType.Camera)]
        public void CameraFacingParticles_TakeNoDecalBias(ParticleBillBoardType billboard)
        {
            // #851: the outposts' lig2 glows and West Ronfaure's kg* glows are XYZ billboards that write no depth. The decal
            // bias pulled them about 0.0015 d² yalms forward, over the arch ribs and the lanterns; retail draws them unbiased.
            Assert.False(ZoneTerrainRenderer.TakesDecalBias(Particles(billboard)));
        }

        [Theory]
        [InlineData(ParticleBillBoardType.None)]
        [InlineData(ParticleBillBoardType.Movement)]
        [InlineData(ParticleBillBoardType.MovementHorizontal)]
        public void FlatParticles_KeepTheDecalBias(ParticleBillBoardType billboard) =>
            // Ripples, wave crests and ramp planes can lie on the surface beneath them.
            Assert.True(ZoneTerrainRenderer.TakesDecalBias(Particles(billboard)));
    }
}
