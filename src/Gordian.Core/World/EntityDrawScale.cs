// src/Gordian.Core/World/EntityDrawScale.cs
using Gordian.Core.Resources.Models;

namespace Gordian.Core.World
{
    /// <summary>
    /// The scale a character is drawn at, which its bump radius scales with too (#470): the model size a running event
    /// set (<see cref="WorldEntity.EventModelScale"/>, #704) when it set one, else its model's <c>info</c> scale
    /// (<see cref="EntityModel.SizeScaleFor"/>): a fixed model's for its GraphSize (#82 round 5), a player's race model's for
    /// its build (GraphSize 0 small, 1 medium, 2 large; #717), and a race-model NPC's at its race's medium size whatever its
    /// GraphSize (<see cref="MediumBuild"/>). 1 for a model not known yet or with no <c>info</c>. The renderer and
    /// <see cref="Collision.EntityBumpCollision"/> both read it here, so the body, its name plate, the first-person eye, a
    /// mount and the bump change together.
    /// </summary>
    public static class EntityDrawScale
    {
        /// <summary>
        /// The size class a race-model NPC is drawn at: medium, whatever GraphSize the server sends (#717). LandSandBoat sends
        /// race-model NPCs as GraphSize 1, and the one sent as 2 that was measured (Rabao's Angry Goat, a Galka) stopped a large
        /// Hume at 0.949 / 0.961 yalms in retail (#470), which the medium Galka byte 0.96 predicts (0.949) and the large one,
        /// 1.00, does not (0.975).
        /// PROVISIONAL: one NPC. A player's GraphSize past large (3, which the two-bit field allows) takes it too: a player
        /// race DAT's byte 13 is 0 or 1, its mount size class (#768), not a size.
        /// </summary>
        public const byte MediumBuild = 1;

        /// <summary>The scale <paramref name="entity"/> is drawn at before its model is known: an event's size, else 1.</summary>
        public static float Of(WorldEntity entity) => Of(entity, (ModelBody?)null);

        /// <summary>The scale <paramref name="entity"/> is drawn at with <paramref name="model"/>, or without one when null.</summary>
        public static float Of(WorldEntity entity, EntityModel? model) => Of(entity, model != null ? ModelBody.Of(model) : null);

        /// <summary>
        /// The scale <paramref name="entity"/> is drawn at with a model of body <paramref name="body"/> (the bump reads the body
        /// without building the model, #713), or without a model when null. The event size is read once: the engine tick
        /// clears it when the event ends while the renderer and the bump read it, and a clear between two reads would give a
        /// scale of 0.
        /// </summary>
        public static float Of(WorldEntity entity, ModelBody? body)
        {
            float eventScale = entity.EventModelScale;
            if (eventScale > 0) return eventScale;
            if (body is not { } model) return 1f;
            byte size = model.IsCharacter && (entity.Type != EntityType.Player || entity.GraphSize > 2) ? MediumBuild : entity.GraphSize;
            return model.SizeScaleFor(size);
        }
    }
}
