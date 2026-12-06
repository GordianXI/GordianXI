// src/Gordian.Engine/Graphics/ActorEffectScale.cs
using System;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;

namespace Gordian.Engine.Graphics
{
    /// <summary>
    /// How much a generator that names an actor (<see cref="ParticleGeneratorDefinition.ScaleSizeActor"/>,
    /// <see cref="ParticleGeneratorDefinition.ScalePositionActor"/>) scales its particles' sizes or positions: the actor's
    /// draw scale, grown by how far the first box of its skeleton (<see cref="Skeleton.Boxes"/>) exceeds a 1.7 x 1.9 body,
    /// at most <see cref="Limit"/>; 1 for an axis (position or size) that names none. The geomancy models' generators all
    /// scale their size by the source actor at amount 1 and their position by none, and their skeleton's box is 8 wide, so a
    /// luopan drawn at 0.75 (LandSandBoat's size class 1) draws its bubble 3 times the DAT size where its own draw scale gave
    /// 0.75: retail's burst swirl and lasting dome (the 1.7-radius <c>sen8</c> caps, about 5 yalms) match it (<c>ffxi rig</c>
    /// on local LandSandBoat, West Sarutabaruta, 2026-12-05, #813). A Hume's box (1.4 x 1.9) leaves its draw scale as it is.
    /// Formula referenced from xim (https://github.com/Heyrio/FFXI-BROWSER-GAME, src/jsMain/kotlin/xim/resource/Particle.kt).
    /// **Beyond xi-model-viewer**, which reads the flags and amounts but does not apply them.
    /// </summary>
    public static class ActorEffectScale
    {
        /// <summary>The largest scale an actor gives its particles (xim: every actor but a static NPC).</summary>
        public const float Limit = 3f;

        /// <summary>
        /// The scale <paramref name="actor"/> gives a generator at <paramref name="amount"/>, the actor drawn at
        /// <paramref name="actorScale"/> on <paramref name="skeleton"/>. PROVISIONAL: a skeleton without boxes counts as a
        /// 1.7 x 1.9 body (*inference*; xim leaves such an actor at 1).
        /// </summary>
        public static float Of(ParticleActorScale actor, float amount, float actorScale, Skeleton? skeleton)
        {
            if (actor == ParticleActorScale.None) return 1f;
            float step = 0f;
            if (skeleton is { Boxes.Count: > 0 })
            {
                var body = skeleton.Boxes[0];
                step = MathF.Max(body.Width / 1.7f - 1f, body.Height / 1.9f - 1f);
            }
            return MathF.Min(Limit, actorScale * (1f + (amount + 13f / 16f) * 0.5f * step));
        }

        /// <summary>Whether <paramref name="definition"/> names an actor to scale its sizes or positions by.</summary>
        public static bool NamesAnActor(ParticleGeneratorDefinition definition) =>
            definition.ScaleSizeActor != ParticleActorScale.None || definition.ScalePositionActor != ParticleActorScale.None;
    }
}
