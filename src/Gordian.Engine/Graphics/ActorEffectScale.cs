// src/Gordian.Engine/Graphics/ActorEffectScale.cs
using System;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;

namespace Gordian.Engine.Graphics
{
    /// <summary>
    /// How much a generator that names an actor (<see cref="ParticleGeneratorDefinition.ScaleSizeActor"/>,
    /// <see cref="ParticleGeneratorDefinition.ScalePositionActor"/>) scales its particles' sizes or positions: the actor's
    /// draw scale times 1 plus the generator's amount (<see cref="ParticleGeneratorDefinition.ScaleSizeAmount"/>,
    /// <see cref="ParticleGeneratorDefinition.ScalePositionAmount"/>; 0 counts as 1) times how far the first box of its
    /// skeleton (<see cref="Skeleton.Boxes"/>) exceeds or falls short of a 1.7 x 1.9 body (the larger of the width and
    /// height steps); 1 for an axis (position or size) that names none. A Hume's box (1.4 x 1.9) leaves its draw scale as it
    /// is. Retail draws, from the same posed cameras (<c>ffxi rig</c> on local LandSandBoat, West Sarutabaruta):
    /// <list type="bullet">
    /// <item>A Tarutaru casting Indi-Regen or Geo-Regen (file 3661, every generator by the target at amount 0.3): its
    /// crossing arcs about 1.9 yalms across, GordianXI 1.22 at the full step (0.547); amount 0.3 gives 0.86, and the arcs
    /// match (2026-12-08, #827).</item>
    /// <item>A Tarutaru casting Protect on herself (file 2843, by the target at amount 0.5): the ground ring and pillar about
    /// 1.5 times GordianXI's at the full step, 0.78-0.84 of their DAT size; amount 0.5 gives 0.77 (2026-12-08, #827).</item>
    /// <item>A luopan drawn at 0.75 (LandSandBoat's size class 1; the geomancy models' generators scale their size by the
    /// source at amount 1 and their position by none; the skeleton's box is 8 wide): 0.75 x 4.71 = 3.53 times the DAT size.
    /// The orb ring <c>mh04</c> is about 210 px (1.35 yalms) across from 6 yalms, as in retail, where a cap of 3 drew it at 180
    /// (#901); the burst is 7.5 yalms wide at its widest, retail 7.6 (2026-12-08). The cap of 3 xim gives every actor but a
    /// static NPC is not applied.</item>
    /// <item>A Tarutaru summoner's Astral Flow rings (file 4507, <c>g000</c>-<c>g005</c>, size and position by the source at
    /// amount 0) are 0.55 of their size on a Hume: 85 px across against 150 for GordianXI unscaled, the ring stack 35 px tall
    /// against 62 (2026-12-06, #889). Her box (0.8 x 1.04) gives 1 - 0.453 = 0.547.</item>
    /// <item>Ifrit's summon pillar and glyph (file 3402, size by the source at amount 1) are about twice GordianXI's unscaled
    /// ones; its 4 x 4 box gives 2.35 (#889).</item>
    /// </list>
    /// Formula referenced from xim (https://github.com/Heyrio/FFXI-BROWSER-GAME, src/jsMain/kotlin/xim/resource/Particle.kt).
    /// **Differs from xim**, which grows each step by (amount + 13/16) / 2 and caps the scale at 3: that gives 0.82 for the
    /// Astral Flow rings and 0.75 for the Indi- arcs, and holds the luopan's ring at 3. Fitted to these five (PROVISIONAL: no
    /// Galka or large monster was measured, and amount 0 as the full step rests on Astral Flow alone).
    /// **Beyond xi-model-viewer**, which reads the flags and amounts but does not apply them.
    /// </summary>
    public static class ActorEffectScale
    {
        /// <summary>
        /// The scale <paramref name="actor"/> gives a generator whose amount for that axis is <paramref name="amount"/>, the
        /// actor drawn at <paramref name="actorScale"/> on <paramref name="skeleton"/>. PROVISIONAL: a skeleton without boxes
        /// counts as a 1.7 x 1.9 body (*inference*; xim leaves such an actor at 1).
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
            return actorScale * (1f + step * (amount > 0f ? amount : 1f));
        }

        /// <summary>Whether <paramref name="definition"/> names an actor to scale its sizes or positions by.</summary>
        public static bool NamesAnActor(ParticleGeneratorDefinition definition) =>
            definition.ScaleSizeActor != ParticleActorScale.None || definition.ScalePositionActor != ParticleActorScale.None;
    }
}
