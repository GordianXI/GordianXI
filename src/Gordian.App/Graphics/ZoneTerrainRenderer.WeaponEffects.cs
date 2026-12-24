// src/Gordian.App/Graphics/ZoneTerrainRenderer.WeaponEffects.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Tables;
using Gordian.Core.World;
using Gordian.Engine.Graphics;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Effects a character's worn weapons carry in their model DATs (#8): the Afterglow of the REMA and Prime weapons, one
    /// instance per drawn character and weapon slot, running its DAT's equip routines (<see cref="ActorEffectSet.EquippedRoutines"/>)
    /// while the slot holds that model, drawn at the wearer's joint references like a model's own effects. A weapon taken
    /// off or changed stops emitting, and its particles finish their lives (its <c>!kl?</c> stops the generators with op
    /// 0x2D); a character that leaves or is no longer drawn (invisible, hidden) drops its instances at once.
    /// </summary>
    public sealed partial class ZoneTerrainRenderer
    {
        private static readonly CharacterSlot[] WeaponEffectSlots = { CharacterSlot.Main, CharacterSlot.Sub, CharacterSlot.Ranged };

        private readonly KeyedActorEffects<(uint ServerId, CharacterSlot Slot)> _weaponEffects = new();

        private void UpdateWeaponEffects(ViewportCamera camera, ZoneEnvironmentSettings environment, IEnumerable<WorldEntity>? entities, ResourceManager? resourceManager, float deltaSeconds)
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
                    // A character drawn from its grap table (a costume draws a fixed model and no gear).
                    var appearance = entity.DrawnAppearance;
                    var grap = appearance.GrapIdTable;
                    if (!entity.IsSpawned || !_entityRenderer.Draws(entity) || appearance.ModelId != 0 || grap == null || grap.Length <= (int)CharacterSlot.Ranged ||
                        !_entityRenderer.ActorAnchors.TryGetValue(entity.ServerId, out var anchor)) continue;
                    var race = (CharacterRace)(appearance.FaceModel >> 8);
                    if (race == CharacterRace.Unknown) continue;

                    ZoneParticleFrame? frame = null;
                    foreach (var slot in WeaponEffectSlots)
                    {
                        var effects = resourceManager.GetGearEffects(race, slot, (ushort)(grap[(int)slot] & 0x0FFF));
                        if (effects == null) continue;
                        var key = (entity.ServerId, slot);
                        var attached = _weaponEffects.Show(key, effects);
                        if (attached == null)
                        {
                            attached = _weaponEffects.Attach(key, entity.ServerId, new ActorEffectInstance(effects, unchecked((int)entity.ServerId + (int)slot)));
                            UploadActorEffectMeshes(effects);
                        }

                        if (frame == null)
                        {
                            if (!Matrix4x4.Invert(anchor.ModelToWorld, out var worldToModel)) break;
                            frame = new ZoneParticleFrame(Vector3.Transform(camera.Position, worldToModel), dayFraction, daylight,
                                Vector3.Normalize(Vector3.TransformNormal(camera.Forward, worldToModel)), dayOfWeek, moonPhase);
                        }
                        attached.Instance.Update(frames, frame.Value);
                    }
                }
            }

            // A weapon that came off (or a look that changed) fades out on its wearer; a character that is gone takes it along.
            _weaponEffects.EndFrame(ActorDrawn);
            for (int i = 0; i < _weaponEffects.Stopping.Count; i++)
            {
                var stopping = _weaponEffects.Stopping[i];
                if (_entityRenderer == null || !_entityRenderer.ActorAnchors.TryGetValue(stopping.ServerId, out var anchor) ||
                    !Matrix4x4.Invert(anchor.ModelToWorld, out var worldToModel)) continue;
                stopping.Instance.Update(frames, new ZoneParticleFrame(Vector3.Transform(camera.Position, worldToModel), dayFraction, daylight,
                    Vector3.Normalize(Vector3.TransformNormal(camera.Forward, worldToModel)), dayOfWeek, moonPhase));
            }
        }

        /// <summary>
        /// Whether actor <paramref name="serverId"/> is drawn: it has an anchor and the viewport draws it
        /// (<see cref="EntityRenderer.Draws"/>). An anchor outlives the frames an entity is drawn in (it goes only at
        /// despawn), so the anchor alone would keep an undrawn character's Afterglow or Indi aura finishing its particles
        /// where no body is drawn (#777).
        /// </summary>
        private Func<uint, bool> ActorDrawn => _actorDrawn ??= serverId => _entityRenderer is { } renderer &&
            IsActorDrawn(serverId, renderer.ActorAnchors, World, _draws ??= renderer.Draws);

        /// <summary>
        /// Whether actor <paramref name="serverId"/> has an anchor and is drawn by <paramref name="draws"/> (see
        /// <see cref="ActorDrawn"/>).
        /// </summary>
        internal static bool IsActorDrawn(uint serverId, IReadOnlyDictionary<uint, ActorAnchor> anchors, WorldState? world, Func<WorldEntity, bool> draws) =>
            anchors.ContainsKey(serverId) && world != null && world.TryGetByServerId(serverId, out var actor) && draws(actor);

        private Func<uint, bool>? _actorDrawn;

        // The entity renderer's Draws, made a delegate once.
        private Func<WorldEntity, bool>? _draws;

        private int WeaponEffectCount => _weaponEffects.Count;

        private void ClearWeaponEffects() => _weaponEffects.Clear();

        /// <summary>Queues the live weapon-effect particles for the effect pass, placed as <see cref="AddActorEffectDraws"/> places a model's.</summary>
        private void AddWeaponEffectDraws(ViewportCamera camera)
        {
            if (_entityRenderer == null) return;
            // A body its routine colour hides takes its weapons' glow with it, as AddActorEffectDraws does its model's (#1481).
            foreach (var attached in _weaponEffects.Live)
            {
                if (!_entityRenderer.IsHiddenByRoutine(attached.ServerId)) AddActorInstanceDraws(camera, attached.ServerId, attached.Instance);
            }
            for (int i = 0; i < _weaponEffects.Stopping.Count; i++)
            {
                var stopping = _weaponEffects.Stopping[i];
                if (!_entityRenderer.IsHiddenByRoutine(stopping.ServerId)) AddActorInstanceDraws(camera, stopping.ServerId, stopping.Instance);
            }
        }
    }
}
