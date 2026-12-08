// src/Gordian.Engine/Graphics/ActorEffectScale.cs
using System;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;

namespace Gordian.Engine.Graphics
{
    /// <summary>
    /// How much a generator that names an actor (<see cref="ParticleGeneratorDefinition.ScaleSizeActor"/>,
    /// <see cref="ParticleGeneratorDefinition.ScalePositionActor"/>) scales its particles' sizes or positions: the actor's
    /// draw scale times 1 plus how far the first box of its skeleton (<see cref="Skeleton.Boxes"/>) exceeds or falls short
    /// of a 1.7 x 1.9 body (the larger of the width and height steps), at most <see cref="Limit"/>; 1 for an axis (position
    /// or size) that names none. A Hume's box (1.4 x 1.9) leaves its draw scale as it is.
    /// <list type="bullet">
    /// <item>The geomancy models' generators all scale their size by the source actor and their position by none, and their
    /// skeleton's box is 8 wide, so a luopan drawn at 0.75 (LandSandBoat's size class 1) draws its bubble 3 times the DAT
    /// size: retail's burst swirl and lasting dome (the 1.7-radius <c>sen8</c> caps, about 5 yalms) match it (<c>ffxi rig</c>
    /// on local LandSandBoat, West Sarutabaruta, 2026-12-05, #813).</item>
    /// <item>A Tarutaru summoner's Astral Flow rings (file 4507, <c>g000</c>-<c>g005</c>, size and position by the source)
    /// are 0.55 of their size on a Hume in retail: 85 px across against 150 for GordianXI unscaled, the ring stack 35 px tall
    /// against 62, from the same posed camera (LandSandBoat, West Sarutabaruta, 2026-12-06, #889). Her box (0.8 x 1.04)
    /// gives 1 - 0.453 = 0.547.</item>
    /// <item>Ifrit's summon pillar and glyph (file 3402, size by the source) are about twice GordianXI's unscaled ones in
    /// retail; its 4 x 4 box gives 2.35 (#889).</item>
    /// </list>
    /// Formula referenced from xim (https://github.com/Heyrio/FFXI-BROWSER-GAME, src/jsMain/kotlin/xim/resource/Particle.kt).
    /// **Differs from xim**, which grows each step by (amount + 13/16) / 2, the amount the generator's f32 at +0x10 / +0x14
    /// (<see cref="ParticleGeneratorDefinition.ScaleSizeAmount"/>): the rings carry amount 0, for which that gives 0.82, not
    /// the 0.55 retail draws. Fitted to these three (PROVISIONAL: no Galka or large monster was measured).
    /// **Beyond xi-model-viewer**, which reads the flags and amounts but does not apply them.
    /// </summary>
    public static class ActorEffectScale
    {
        /// <summary>The largest scale an actor gives its particles (xim: every actor but a static NPC).</summary>
        public const float Limit = 3f;

        /// <summary>
        /// The scale <paramref name="actor"/> gives a generator, the actor drawn at <paramref name="actorScale"/> on
        /// <paramref name="skeleton"/>. PROVISIONAL: a skeleton without boxes counts as a 1.7 x 1.9 body (*inference*; xim
        /// leaves such an actor at 1).
        /// </summary>
        public static float Of(ParticleActorScale actor, float actorScale, Skeleton? skeleton)
        {
            if (actor == ParticleActorScale.None) return 1f;
            float step = 0f;
            if (skeleton is { Boxes.Count: > 0 })
            {
                var body = skeleton.Boxes[0];
                step = MathF.Max(body.Width / 1.7f - 1f, body.Height / 1.9f - 1f);
            }
            return MathF.Min(Limit, actorScale * (1f + step));
        }

        /// <summary>Whether <paramref name="definition"/> names an actor to scale its sizes or positions by.</summary>
        public static bool NamesAnActor(ParticleGeneratorDefinition definition) =>
            definition.ScaleSizeActor != ParticleActorScale.None || definition.ScalePositionActor != ParticleActorScale.None;
    }
}
