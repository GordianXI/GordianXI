// src/Gordian.App/Graphics/ZoneTerrainRenderer.GeomancyEffects.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using Gordian.Core.Resources;
using Gordian.Core.World;
using Gordian.Engine.Graphics;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// A geomancer's bubbles (#813). A luopan draws its Geo- bubble from its own model: its instance plays the model's
    /// bubble routine (<see cref="GeomancyModels.BubbleRoutine"/>) when it is made (<see cref="StartLuopanBubble"/>). An
    /// Indi- aura has no entity: each drawn player with one (<see cref="WorldEntity.GeoIndiAura"/>) runs the bubble of its
    /// element's model (<see cref="GeomancyModels.IndiAuraModelId"/>) at the player's feet, as if that model stood there
    /// unseen with the aura's size as its size class: its joint references resolve on its own skeleton, at the model's scale
    /// for that size (<see cref="Gordian.Core.Resources.Graphics.ActorEffectSet.SizeScaleFor"/>), and its generators, which
    /// scale their size by their actor, take it from that skeleton's box (<see cref="ActorEffectScale"/>: 3 times). When the
    /// aura goes or its element changes, the old bubble stops (<see cref="ActorEffectInstance.Stop"/>, as its model's
    /// <c>stop</c> stops its lasting generators) and the rest of its particles finish their lives on the player; a player
    /// who leaves or is no longer drawn (invisible, hidden; #777) takes the aura along at once (<see cref="KeyedActorEffects{TKey}"/>).
    /// </summary>
    public sealed partial class ZoneTerrainRenderer
    {
        private readonly KeyedActorEffects<uint> _indiAuras = new();

        /// <summary>Starts a luopan's bubble on its new effect instance; nothing for another model.</summary>
        private static void StartLuopanBubble(uint modelId, ActorEffectInstance instance)
        {
            if (GeomancyModels.IsBubbleModel(modelId)) instance.PlayChain(GeomancyModels.BubbleRoutine);
        }

        private void UpdateIndiAuras(ViewportCamera camera, ZoneEnvironmentSettings environment, IEnumerable<WorldEntity>? entities, ResourceManager? resourceManager, float deltaSeconds)
        {
            float frames = Math.Clamp(deltaSeconds, 0.0f, 0.25f) * 60.0f;
            float dayFraction = environment.TimeOfDayHours / 24.0f;
            Vector3 daylight = StrongestLight(environment);
            int dayOfWeek = CurrentDayOfWeek();
            int moonPhase = CurrentMoonPhaseIndex();
            if (EnableZoneEffects && entities != null && resourceManager != null && _entityRenderer != null)
            {
                foreach (var entity in entities)
                {
                    var aura = entity.GeoIndiAura;
                    if (!aura.IsUp || !entity.IsSpawned || !_entityRenderer.Draws(entity) ||
                        !_entityRenderer.ActorAnchors.TryGetValue(entity.ServerId, out var anchor)) continue;
                    var effects = resourceManager.GetActorEffects(GeomancyModels.IndiAuraModelId(aura.Element));
                    if (effects == null) continue;

                    // Each element has its own model, so another element finds other effects and the old aura stops.
                    var attached = _indiAuras.Show(entity.ServerId, effects);
                    if (attached == null)
                    {
                        var instance = new ActorEffectInstance(effects, unchecked((int)entity.ServerId + aura.Element));
                        // Retail starts the bubble about 0.33 s (the watchers' mean) after another player's aura appears, 0.8 s after its own (#939).
                        bool own = entity.ServerId == _entityRenderer.LocalPlayerServerId;
                        instance.PlayChain(GeomancyModels.BubbleRoutine, own ? GeomancyModels.OwnIndiAuraStartDelayFrames : GeomancyModels.IndiAuraStartDelayFrames);
                        attached = _indiAuras.Attach(entity.ServerId, entity.ServerId, instance);
                        UploadActorEffectMeshes(effects);
                    }
                    // LandSandBoat widens it at once under Widened Compass (char_update.cpp), so the size is read every frame.
                    // PROVISIONAL: the size class read from the aura's size is not checked against a Widened Compass aura in retail.
                    attached.Scale = effects.SizeScaleFor(aura.Size);
                    UpdateIndiAura(attached, anchor.Ground, camera, frames, dayFraction, daylight, dayOfWeek, moonPhase);
                }
            }

            // An aura that ended finishes on its player; a player who is gone takes it along.
            _indiAuras.EndFrame(ActorDrawn);
            for (int i = 0; i < _indiAuras.Stopping.Count; i++)
            {
                var stopping = _indiAuras.Stopping[i];
                if (_entityRenderer != null && _entityRenderer.ActorAnchors.TryGetValue(stopping.ServerId, out var anchor))
                {
                    UpdateIndiAura(stopping, anchor.Ground, camera, frames, dayFraction, daylight, dayOfWeek, moonPhase);
                }
            }
        }

        /// <summary>Advances an aura in its own frame: the player's place on the ground and heading at the aura's scale.</summary>
        private static void UpdateIndiAura(KeyedActorEffects<uint>.Attached aura, in Matrix4x4 playerToWorld, ViewportCamera camera, float frames, float dayFraction,
            Vector3 daylight, int dayOfWeek, int moonPhase)
        {
            if (!Matrix4x4.Invert(RescaledAnchor(playerToWorld, aura.Scale), out var worldToModel)) return;
            aura.Instance.Update(frames, new ZoneParticleFrame(Vector3.Transform(camera.Position, worldToModel), dayFraction, daylight,
                Vector3.Normalize(Vector3.TransformNormal(camera.Forward, worldToModel)), dayOfWeek, moonPhase));
        }

        private int IndiAuraCount => _indiAuras.Count;

        private void ClearIndiAuras() => _indiAuras.Clear();

        /// <summary>Queues the live Indi- aura particles for the effect pass, placed as <see cref="AddActorEffectDraws"/> places a model's.</summary>
        private void AddIndiAuraDraws(ViewportCamera camera)
        {
            if (_entityRenderer == null) return;
            foreach (var attached in _indiAuras.Live) AddActorInstanceDraws(camera, attached.ServerId, attached.Instance, attached.Scale);
            for (int i = 0; i < _indiAuras.Stopping.Count; i++)
            {
                var stopping = _indiAuras.Stopping[i];
                AddActorInstanceDraws(camera, stopping.ServerId, stopping.Instance, stopping.Scale);
            }
        }
    }
}
