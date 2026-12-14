// src/Gordian.Engine/Ui/MogHouseStatues.cs
using System.Collections.Generic;
using System.Numerics;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Tables;
using Gordian.Core.World;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// The statues standing in the Mog House (#509): a furnishing whose file is an actor's (<see cref="FurnitureActor"/>: the
    /// statues 264-287, the campfire and bonfire) is a client-side entity, as a mannequin is (<see cref="MogHouseMannequins"/>),
    /// whose model is that file (<see cref="FurnitureActor.ModelId"/>): its skeleton and meshes, idling on its one clip
    /// <c>idl0</c>, its generators drawn as any actor's are. No name, never a target (<see cref="IsStatue"/>).
    /// <para>
    /// It faces as a mannequin does, wire direction 64 x rotation, east at v0: a 2 x 1 statue's plinth (<c>hf_d</c>, the
    /// Adamantoise's and Behemoth's) runs 1.18 yalms along the model's x and 0.58 across, so its long side lies east-west at v0,
    /// as its footprint does. Retail placed an Atomos Statue at v0 (local LSB, 2026-12-13, <c>509-atomos-statue-ground.png</c>).
    /// </para>
    /// <para>
    /// A statue with <c>efon</c> (<see cref="FurnitureActor.HasEffectsRoutine"/>) plays it as it is shown, its effects with it.
    /// </para>
    /// <para>
    /// A statue already standing in the room as the room is entered plays its <c>pop0</c> (<see cref="FurnitureActor.Appear"/>):
    /// drawn from nothing to its colour over 86 ticks. One that comes into the room later, taken from a Mog Safe or moved,
    /// appears at once: retail took an Atomos Statue into hand and set it down with no fade in 6 fps frames from above
    /// (<c>509-atomos-statue-layout-place.mp4</c>). <b>PROVISIONAL</b>: that retail plays <c>pop0</c> on entering the room is
    /// not seen; it is the routine's name and its only use the data suggests.
    /// </para>
    /// </summary>
    public sealed class MogHouseStatues
    {
        /// <summary>The entity ids: after the mannequins' (0x7FFF0800-0x7FFF09FF), never a server's.</summary>
        private const uint FirstServerId = 0x7FFF0A00;
        private const ushort FirstTargetIndex = 0x7C00;

        /// <summary>The ids after <see cref="FirstServerId"/> the statues take: a slot of either safe.</summary>
        private const uint IdSpan = 0x200;

        private readonly WorldState _world;
        private readonly MogHouseLayoutState _layout;
        private readonly Dictionary<uint, WorldEntity> _shown = new();
        private readonly object _sync = new();
        private double _roomEnteredAt = double.NegativeInfinity;

        /// <summary>
        /// How long after entering the room a statue first shown still plays its <c>pop0</c>: the Mog Safes come in the zone-in's
        /// item packets, a few seconds at most, and a statue set down later must not fade in.
        /// </summary>
        public const double EntryWindowSeconds = 10.0;

        public MogHouseStatues(WorldState world, MogHouseLayoutState layout)
        {
            _world = world;
            _layout = layout;
        }

        /// <summary>Whether an entity is one of these client-side statues; targeting skips them, as it skips the mannequins.</summary>
        public static bool IsStatue(WorldEntity entity) => entity.ServerId - FirstServerId < IdSpan;

        private static uint IdOf(FurniturePlacement piece) => FirstServerId + (piece.Container == ContainerId.MogSafe2 ? 0x100u : 0u) + piece.Slot;

        /// <summary>The room was entered: the statues shown next appear with their <c>pop0</c>.</summary>
        public void NoteRoomEntered()
        {
            lock (_sync) _roomEnteredAt = ActorColorTrack.Now;
        }

        /// <summary>Makes the room's statue entities match the Mog Safes; none outside a Mog House.</summary>
        public void Sync(bool inRoom)
        {
            lock (_sync)
            {
                var wanted = new HashSet<uint>();
                bool entering = ActorColorTrack.Now - _roomEnteredAt < EntryWindowSeconds;
                if (inRoom && _layout.ActorOf is { } actorOf)
                {
                    foreach (var piece in _layout.Pieces)
                    {
                        if (!_layout.IsShown(piece) || actorOf(piece.ItemId) is not { } actor) continue;
                        var world = _layout.IsHeld(piece) ? _layout.HeldTransform() : _layout.TransformOf(piece);
                        if (world is not { } transform) continue;
                        uint id = IdOf(piece);
                        wanted.Add(id);
                        Place(id, actor, transform.Translation, _layout.IsHeld(piece) ? _layout.Rotation : piece.Rotation, entering && !_layout.IsHeld(piece));
                    }
                    if (_layout.Held is { Installed: false } held && actorOf(held.ItemId) is { } heldActor && _layout.HeldTransform() is { } hand)
                    {
                        wanted.Add(IdOf(held));
                        Place(IdOf(held), heldActor, hand.Translation, _layout.Rotation, appear: false);
                    }
                }
                foreach (uint id in new List<uint>(_shown.Keys))
                {
                    if (wanted.Contains(id)) continue;
                    _shown.Remove(id);
                    _world.RemoveEntity(id);
                }
            }
        }

        /// <summary>Shows or moves a statue; true when it was created and plays its appearing routine.</summary>
        private bool Place(uint id, FurnitureActor actor, Vector3 display, int rotation, bool appear)
        {
            bool created = false;
            if (!_shown.TryGetValue(id, out var entity) || !_world.TryGetByServerId(id, out _))
            {
                entity = new WorldEntity(id, (ushort)(FirstTargetIndex + (id - FirstServerId)), EntityType.Npc) { Hpp = 100, IsSpawned = true };
                _shown[id] = entity;
                _world.UpsertEntity(entity);
                created = true;
            }
            // Position and target together, so it does not walk back to its first place (the mannequins' round 3).
            var position = new Vector3(-display.X, -display.Y, display.Z);
            entity.TargetPosition = position;
            entity.Position = position;
            entity.Direction = MogHouseMannequins.FacingOf(rotation);
            entity.Appearance.ModelId = actor.ModelId;
            if (!created) return false;
            // Its own effects (the Atomos Statue's wisps) come with efon played on the body, as a routine's generators do.
            if (actor.HasEffectsRoutine)
            {
                entity.Animation.EnqueueAction(new Gordian.Core.Animation.ActionRequest
                {
                    ActorId = id,
                    Motion = Gordian.Core.Animation.ActionMotion.EventMotion,
                    Routine = FurnitureActor.EffectsRoutine,
                    ReceivedTimestamp = System.Diagnostics.Stopwatch.GetTimestamp(),
                });
            }
            if (!appear || actor.Appear is not { } routine) return false;
            entity.ActorColor.Schedule(routine, ActorColorTrack.Now);
            return true;
        }
    }
}
