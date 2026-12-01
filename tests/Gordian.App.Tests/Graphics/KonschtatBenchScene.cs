// tests/Gordian.App.Tests/Graphics/KonschtatBenchScene.cs
using System;
using System.Numerics;
using Gordian.App.Graphics;
using Gordian.Core.World;
using NeoVeldrid;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// The frame the opt-in benchmarks draw (#618, #410): Konschtat Highlands' valley view at noon in fine weather (#606's
    /// spot) with 30 characters in front of the camera, on a device of the caller's. Null when the zone cannot be read.
    /// </summary>
    internal sealed class KonschtatBenchScene : IDisposable
    {
        public const string GameDirectory = @"G:\Program Files (x86)\PlayOnline\SquareEnix\FINAL FANTASY XI";

        public required GpuSharedResources Shared { get; init; }
        public required ZoneTerrainRenderer Renderer { get; init; }
        public required Gordian.Core.Resources.ResourceManager Resources { get; init; }
        public required Gordian.Engine.Graphics.ZoneEnvironmentSettings Environment { get; init; }
        public required Gordian.Engine.Graphics.ViewportCamera Camera { get; init; }
        public required WorldEntity[] Entities { get; init; }

        /// <summary>The scene with renderers built for <paramref name="outputs"/>, or null without the zone.</summary>
        public static KonschtatBenchScene? Create(GraphicsDevice gd, OutputDescription outputs, bool extended, float aspect)
        {
            var rm = new Gordian.Core.Resources.ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            if (!rm.TryLoadZone(108, out var zone, out var textures)) return null;
            var shared = new GpuSharedResources(gd);
            var renderer = new ZoneTerrainRenderer(shared, outputs) { World = new WorldState { CurrentZoneId = 108 } };
            renderer.LoadZone(zone, textures);
            var env = Gordian.Engine.Graphics.ZoneEnvironmentSettings.CreateDay();
            if (extended) Gordian.Engine.Graphics.ZoneDrawPolicy.Extended.ApplyTo(env);
            if (zone.EnvironmentData?.Interpolate(12.0f, "fine") is { } keyframe) env.ApplyKeyframe(keyframe);
            env.SetTimeOfDay(12.0f);
            env.WeatherId = "fine";
            var camera = new Gordian.Engine.Graphics.ViewportCamera();
            camera.Update(new Vector3(227.63f, -70.98f, 769.83f), 10f, 46f, 6f, aspect);
            camera.FarClip = Gordian.Engine.Graphics.ZoneVisibility.GlobalDrawDistance(env.DrawDistance, env.DrawDistanceMultiplier);

            // 30 characters in front of the camera, at the height of what it looks at (display space is (-x, -y, z)).
            var forward = Vector3.Normalize(camera.Forward with { Y = 0f });
            var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
            var entities = new WorldEntity[30];
            for (int i = 0; i < entities.Length; i++)
            {
                var player = new PlayerEntity(0x01000001u + (uint)i, (ushort)(i + 1)) { Hpp = 100, KeepsEventHeight = true };
                player.Appearance.GrapIdTable[0] = (ushort)(((1 + i % 8) << 8) | 1);
                var display = camera.Target + forward * (4f + (i / 6) * 2f) + right * ((i % 6) - 2.5f) * 1.5f;
                player.EventPose = new EventPose(new Vector3(-display.X, -display.Y, display.Z), 0f, 0f);
                player.Position = player.EventPose.Position;
                player.TargetPosition = player.Position;
                entities[i] = player;
                rm.TryLoadEntityModel(player, out _);
            }
            return new KonschtatBenchScene { Shared = shared, Renderer = renderer, Resources = rm, Environment = env, Camera = camera, Entities = entities };
        }

        /// <summary>Draws one frame of <paramref name="width"/> x <paramref name="height"/> (the window size) into <paramref name="target"/>.</summary>
        public void Render(Framebuffer target, uint width, uint height) =>
            Renderer.Render(Camera, Environment, 0f, width, height, entities: Entities, resourceManager: Resources, present: false, targetFramebuffer: target);

        public void Dispose()
        {
            Renderer.Dispose();
            Shared.Dispose();
        }
    }
}
