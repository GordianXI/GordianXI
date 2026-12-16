// src/Gordian.Core/Network/Packets/EntityPacketModule.cs
using System;
using System.Numerics;
using System.Threading.Tasks;
using Gordian.Core.Diagnostics;
using Gordian.Core.World;

namespace Gordian.Core.Network.Packets
{
    /// <summary>
    /// Coordinates entity, world state, and character statistics packets:
    /// Inbound decoders (0x00D, 0x00E, 0x037, 0x061, 0x062, 0x076, 0x077) and
    /// outbound builders (0x00F, 0x016, 0x017).
    /// </summary>
    public sealed class EntityPacketModule
    {
        private readonly WorldState _world;
        private readonly LocalPlayerState _localPlayer;
        private readonly PartyState? _party;
        private readonly Func<ReadOnlyMemory<byte>, bool, Task> _sendChunkCallback;
        private readonly Action<PacketDirection, ushort, ushort, ReadOnlySpan<byte>>? _logPacketCallback;
        private readonly Dictionary<ushort, DateTime> _pendingEntityRequests = new();

        /// <summary>
        /// 0x00E entities the server despawned in this zone, by ServerId, with their last known state. A later update for
        /// one that has send flags but no <c>Position</c> flag brings it back as it was and applies only what the update
        /// carries (#533 round 2): at a same-zone Home Point warp retail sends the destination Home Point a full update,
        /// a despawn, the 0x065 move and then a name-only update (send flags 0x08, everything else zero; Windurst Waters,
        /// 2026-11-12 19:58:57), and the next full update came about a minute later. Retail drew the Home Point at once, so
        /// its client keeps the entity's state through the despawn. *Inferred* from that sequence; XiPackets describes the
        /// Despawn flag only as "the entity is being despawned". **Beyond XiPackets.**
        /// </summary>
        private readonly Dictionary<uint, WorldEntity> _despawnedNpcs = new();

        /// <summary>
        /// Other players' pets, by the pet's target index: the owner's target index, from each player's S2C 0x00D pet index
        /// (#906). Kept apart from the entities so a pet that spawns after its owner's update still finds its owner.
        /// </summary>
        private readonly Dictionary<ushort, ushort> _petOwners = new();

        public bool LogOutboundOnRoute { get; set; } = true;

        public WorldState World => _world;
        public LocalPlayerState LocalPlayer => _localPlayer;

        /// <summary>The local player's pet, from S2C 0x068 (<see cref="EntitySyncPacket"/>). Replaceable so the session can share one instance.</summary>
        public LocalPetState Pet { get; set; } = new();

        public event Action<WorldEntity>? EntitySpawned;
        public event Action<WorldEntity>? EntityUpdated;
        public event Action<WorldEntity>? EntityDespawned;
        public event Action<S2C_0x076_GroupEffects>? PartyBuffsReceived;

        public EntityPacketModule(
            WorldState world,
            LocalPlayerState localPlayer,
            Func<ReadOnlyMemory<byte>, bool, Task> sendChunkCallback,
            Action<PacketDirection, ushort, ushort, ReadOnlySpan<byte>>? logPacketCallback = null,
            PartyState? party = null)
        {
            _party = party;
            _world = world ?? throw new ArgumentNullException(nameof(world));
            _localPlayer = localPlayer ?? throw new ArgumentNullException(nameof(localPlayer));
            _sendChunkCallback = sendChunkCallback ?? throw new ArgumentNullException(nameof(sendChunkCallback));
            _logPacketCallback = logPacketCallback;

            _world.EntitySpawned += (e) => EntitySpawned?.Invoke(e);
            _world.EntityUpdated += (e) => EntityUpdated?.Invoke(e);
            _world.EntityDespawned += (e) =>
            {
                // A player who leaves view, by S2C 0x00D or 0x05B, no longer names their pet (#906): their entry must not
                // type a monster that later takes the same index. A pet still in view keeps its CharmFlag, so it stays a
                // pet without an owner, and the owner's next 0x00D, as a new entity, names it again.
                if (e is PlayerEntity { PetActorIndex: not 0 } owner) LinkPlayerPet(owner.TargetIndex, owner.PetActorIndex, 0, ownerLeft: true);
                EntityDespawned?.Invoke(e);
            };
            _world.WorldCleared += () =>
            {
                _despawnedNpcs.Clear();
                _petOwners.Clear();
            };
        }

        public void Register(IPacketDispatcher dispatcher)
        {
            ArgumentNullException.ThrowIfNull(dispatcher);
            dispatcher.Register(S2C_0x00D_CharPc.PacketId, HandleCharPc);
            dispatcher.Register(S2C_0x00E_CharNpc.PacketId, HandleCharNpc);
            dispatcher.Register(S2C_0x01B_JobInfo.PacketId, HandleJobInfo);
            dispatcher.Register(S2C_0x037_CharStatus.PacketId, HandleCharStatus);
            dispatcher.Register(S2C_0x061_CliStatus.PacketId, HandleCliStatus);
            dispatcher.Register(S2C_0x062_CliStatus2.PacketId, HandleCliStatus2);
            dispatcher.Register(S2C_0x076_GroupEffects.PacketId, HandleGroupEffects);
            dispatcher.Register(S2C_0x077_EntityVis.PacketId, HandleEntityVis);
            dispatcher.Register(S2C_0x0DF_GroupAttr.PacketId, HandleGroupAttr);
            dispatcher.Register(S2C_0x039_MapSchedulor.PacketId, HandleMapSchedulor);
            dispatcher.Register(S2C_0x067_EntityUpdate1.PacketId, HandleEntityUpdate1);
            dispatcher.Register(S2C_0x068_EntityUpdate2.PacketId, HandleEntityUpdate2);
        }

        /// <summary>
        /// S2C 0x039: queues the zone routine for the viewport (<see cref="WorldState.PostMapScheduler"/>, #210).
        /// </summary>
        private void HandleMapSchedulor(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var scheduler = new S2C_0x039_MapSchedulor(payload);
            if (!scheduler.IsValid) return;
            GordianLog.Debug(LogCategories.Entity, $"Map scheduler '{scheduler.Routine}' (caster {scheduler.CasterServerId}, target {scheduler.TargetServerId}).");
            _world.PostMapScheduler(scheduler.Routine, scheduler.CasterServerId, scheduler.TargetServerId);
        }

        /// <summary>
        /// Monotonic clock (seconds) used to timestamp remote position samples; must match the clock the render thread
        /// plays them back with. Injectable for deterministic tests.
        /// </summary>
        public Func<double> Clock { get; set; } = () => WorldEntity.ClockSeconds;

        /// <summary>
        /// Adds a server position to a remote entity's motion timeline (see <see cref="WorldEntity.AddServerSample"/>).
        /// A stop clears <see cref="WorldEntity.Speed"/> once playback reaches the final position, so the locomotion
        /// animation plays until then.
        /// </summary>
        private void AddMotionSample(WorldEntity entity, Vector3 newPos, bool isMoving, ushort movTime, byte direction)
        {
            entity.AddServerSample(newPos, isMoving, movTime, direction, Clock());
            entity.StopOnArrival = !isMoving;
        }

        private void HandleCharPc(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var pc = new S2C_0x00D_CharPc(payload);
            if (!pc.IsValid) return;

            if (pc.IsDespawn)
            {
                GordianLog.Debug(LogCategories.Entity, $"PC despawn: ServerId=0x{pc.UniqueNo:X8}, Index={pc.ActorIndex}");
                _pendingEntityRequests.Remove(pc.ActorIndex);
                _world.RemoveEntity(pc.UniqueNo);
                return;
            }

            PlayerEntity player;
            bool isNew = false;
            if (!_world.TryGetByServerId(pc.UniqueNo, out var existing) || existing is not PlayerEntity existingPlayer)
            {
                player = new PlayerEntity(pc.UniqueNo, pc.ActorIndex);
                isNew = true;
            }
            else
            {
                player = existingPlayer;
            }

            bool wasInView = !isNew && player.IsSpawned;
            player.TargetIndex = pc.ActorIndex;
            player.IsSpawned = true;
            player.LastUpdatedUtc = DateTime.UtcNow;

            ushort movTime = pc.MovTime;
            bool movTimeChanged = player.LastMovTime != 0 && movTime != player.LastMovTime;
            bool isMovingByMovTime = S2C_0x00D_CharPc.IsMovingMovTime(movTime) && (!S2C_0x00D_CharPc.IsMovingMovTime(player.LastMovTime) || movTimeChanged);
            player.LastMovTime = movTime;

            if (pc.HasPosition)
            {
                if (pc.UniqueNo != _localPlayer.ServerId)
                {
                    var newPos = new Vector3(pc.X, pc.Y, pc.Z);

                    if (!isNew && player.IsSpawned)
                    {
                        float dist = Vector3.Distance(newPos, player.TargetPosition);
                        DateTime now = DateTime.UtcNow;
                        double dtMs = player.LastPositionChangeUtc != DateTime.MinValue
                            ? (now - player.LastPositionChangeUtc).TotalMilliseconds
                            : 0;

                        if (S2C_0x00D_CharPc.IsMovingMovTime(movTime) && (dist > 0.05f || isMovingByMovTime))
                        {
                            byte prevSpeed = player.Speed;
                            player.Speed = pc.Speed > 0 ? pc.Speed : (byte)50;
                            player.StopOnArrival = false;
                            if (pc.SpeedBase > 0)
                            {
                                player.SpeedBase = pc.SpeedBase;
                            }

                            player.LastPositionChangeUtc = now;
                            AddMotionSample(player, newPos, isMoving: true, movTime, pc.Direction);

                            string phase = prevSpeed == 0 ? "MOVE START" : "MOVE PACKET";
                            GordianLog.Info(LogCategories.Locomotion, $"[0x00D PC 0x{pc.UniqueNo:X8}:{player.Name}] {phase}: pos=({newPos.X:F2},{newPos.Y:F2},{newPos.Z:F2}), dist={dist:F2}, movTime={movTime}, speed={player.Speed}, packetDelta={dtMs:F0}ms, sampleAge={player.LastSampleAgeSeconds:F2}s, delay={player.PlaybackDelaySeconds:F2}s, interval={player.UpdateIntervalSeconds:F2}s, ground={player.GroundSpeedYalms:F2}, behind={Vector3.Distance(newPos, player.Position):F2}");
                        }
                        else if (S2C_0x00D_CharPc.IsMovingMovTime(movTime))
                        {
                            // Repeat of the last movement sample (e.g. a status refresh mid-run): nothing new to play back.
                        }
                        else
                        {
                            // Stopped (or a non-movement update): let the character finish walking to the final position
                            // rather than snapping, and drop to idle once it gets there.
                            if (player.Speed > 0)
                            {
                                GordianLog.Info(LogCategories.Locomotion, $"[0x00D PC 0x{pc.UniqueNo:X8}:{player.Name}] MOVE STOP PACKET: pos=({newPos.X:F2},{newPos.Y:F2},{newPos.Z:F2}), dist={dist:F2}, movTime={movTime}, remaining={Vector3.Distance(newPos, player.Position):F2}");
                            }
                            float horizontal = Vector2.Distance(new Vector2(newPos.X, newPos.Z),
                                                                new Vector2(player.TargetPosition.X, player.TargetPosition.Z));
                            if (horizontal < 0.05f && player.Speed == 0)
                            {
                                // Only the height changed while standing (e.g. riding a lift): no step to walk.
                                player.Warp(newPos, pc.Direction, WorldEntity.ClockSeconds);
                            }
                            else
                            {
                                if (dist > 0.05f)
                                {
                                    player.LastPositionChangeUtc = now;
                                }
                                AddMotionSample(player, newPos, isMoving: false, movTime, pc.Direction);
                            }
                        }
                    }
                    else
                    {
                        player.Position = newPos;
                        player.TargetPosition = newPos;
                        player.Speed = 0;
                    }

                    if (!player.HasMotionTimeline)
                    {
                        // Once the entity has a motion timeline, facing is played back from it in step with position.
                        player.Direction = pc.Direction;
                    }
                    if (isNew)
                    {
                        player.RenderHeadingRadians = player.HeadingRadians;
                    }
                }
                else if ((pc.UpdateFlags & EntityUpdateFlags.General) != 0 ? pc.IsCharmed : player.IsCharmed)
                {
                    // Charmed: the server moves the local player and ignores the client's reported position.
                    _localPlayer.RequestPositionCorrection(new Vector3(pc.X, pc.Y, pc.Z), pc.Direction);
                }
                player.SpeedBase = pc.SpeedBase;
            }

            if (isNew || (pc.UpdateFlags & EntityUpdateFlags.General) != 0)
            {
                if (pc.UniqueNo == _localPlayer.ServerId
                    && (LocalPlayerState.IsDeathStatus(pc.ServerStatus) != LocalPlayerState.IsDeathStatus(player.AnimationState) || (pc.Hpp == 0) != (player.Hpp == 0)))
                {
                    // LandSandBoat sends no 0x00D for the player's own character; if retail does, this is where its death shows.
                    GordianLog.Info(LogCategories.Entity, $"Own death signal (0x00D): status {player.AnimationState} -> {pc.ServerStatus}, HP {player.Hpp}% -> {pc.Hpp}%; " +
                        $"0x037 status {_localPlayer.ServerStatus}, dead {_localPlayer.IsDead}.");
                }
                player.Hpp = pc.Hpp;
                if (pc.UniqueNo != _localPlayer.ServerId || !_localPlayer.IsVanishing) player.AnimationState = pc.ServerStatus;
                // The mount (#87): the status says whether they ride, Flags6 which mount (kept after a dismount). Only a General
                // update that carries Flags6 says which (round 6: a short one, read as "mount 0", drew everyone as a chocobo);
                // without it the last known mount number stands.
                if (pc.UniqueNo != _localPlayer.ServerId && (pc.UpdateFlags & EntityUpdateFlags.General) != 0)
                {
                    byte wire = pc.HasFlags6 ? pc.MountIndex : player.MountWire;
                    var mount = MountAppearance.FromWire(pc.ServerStatus, wire, pc.ChocoboIndex, pc.CustomProperty);
                    if (pc.HasFlags6) player.MountWire = pc.MountIndex;
                    if (mount != player.Mount)
                    {
                        GordianLog.Debug(LogCategories.Entity, $"Mount 0x{pc.UniqueNo:X8}: status={pc.ServerStatus} wire={wire} chocoboIndex={pc.ChocoboIndex} -> {mount.Kind} {mount.MountId}");
                    }
                    player.Mount = mount;
                }
            }
            else if (pc.Hpp > 0)
            {
                player.Hpp = pc.Hpp;
            }
            if (isNew || (pc.UpdateFlags & EntityUpdateFlags.ClaimStatus) != 0)
            {
                player.ClaimServerId = pc.BtTargetId;
            }

            // The client reads the name plate flags and the linkshell colour only from updates with the General bit set;
            // position-only updates leave those fields empty (a running player's pearl vanished until they stopped).
            // Referenced from XiPackets (https://github.com/atom0s/XiPackets) world/server/0x000D, SendFlg handling.
            bool general = isNew || (pc.UpdateFlags & EntityUpdateFlags.General) != 0;
            if (general)
            {
                player.GmLevel = pc.GmLevel;
                if (pc.UniqueNo == _localPlayer.ServerId)
                {
                    _localPlayer.GmLevel = pc.GmLevel;
                }
                player.IsSeekingParty = pc.IsSeekingParty;
                player.IsAnonymous = pc.IsAnonymous;
                player.IsAway = pc.IsAway;
                player.HasBazaar = pc.HasBazaar;
                player.IsMentor = pc.IsMentor;
                player.IsNewPlayer = pc.IsNewPlayer;
                player.NamePlate = pc.NamePlate;
                player.LsColorR = pc.LsColorR;
                player.LsColorG = pc.LsColorG;
                player.LsColorB = pc.LsColorB;
                player.IsTargetOff = pc.IsTargetOff;
                player.EasesHeading = pc.EasesHeading;
                player.HidesShadow = pc.HidesShadow;
                player.IsMotionStopped = pc.IsMotionStopped;
                player.IsPriorityDrawn = pc.IsPriorityDrawn;
                // Flags1-3 carry these too: a position-only update leaves them zero (LandSandBoat char_update.cpp fills
                // Flags1-3 only under SendFlg.General), so reading them from every update drew Medium and Large players
                // at the Small size between General updates and flashed invisible players visible while they ran (#577).
                // Referenced from XiPackets (https://github.com/atom0s/XiPackets) world/server/0x000D, sendflags_t General.
                player.IsSleeping = pc.IsSleeping;
                // Turning invisible in view keeps the body until the action lands, then fades it (#777).
                player.ApplyInvisible(pc.IsInvisible, wasInView);
                player.IsSilent = pc.IsSilent; // Sneak: no footstep sounds, footprints kept (#595)
                player.GraphSize = pc.GraphSize;
                player.IsHidden = pc.IsHidden;
                player.IsNonBlocking = pc.IsNonBlocking;
                player.IsCharmed = pc.IsCharmed;
                // Flags5 sits in the General part too (#813); LandSandBoat sends no 0x00D of the player's own, whose aura is 0x037's.
                if (pc.HasFlags5 && pc.GeoIndiAura != player.GeoIndiAura)
                {
                    GordianLog.Debug(LogCategories.Entity, $"Indi aura 0x{pc.UniqueNo:X8}: up={pc.GeoIndiAura.IsUp} element={pc.GeoIndiAura.Element} size={pc.GeoIndiAura.Size} (0x00D)");
                    player.GeoIndiAura = pc.GeoIndiAura;
                }
            }
            // facetarget is written with the position (LandSandBoat char_update.cpp). The local player's own comes from its main
            // target, which the engine sets when the target changes (#1020), not from the server's echo of it.
            if (pc.HasPosition && pc.UniqueNo != _localPlayer.ServerId) player.FaceTargetIndex = pc.FaceTargetIndex;
            // The mode bits the client reflects back in C2S 0x015 come with the position too (#723).
            if (pc.HasPosition && pc.UniqueNo == _localPlayer.ServerId) _localPlayer.ApplyPositionModes(pc);
            if (pc.HasPosition) player.IgnoresWorldCollision = pc.IgnoresWorldCollision;

            if (player.PetActorIndex != pc.PetActorIndex) LinkPlayerPet(pc.ActorIndex, player.PetActorIndex, pc.PetActorIndex);
            player.PetActorIndex = pc.PetActorIndex;
            player.Appearance.CostumeId = pc.CostumeId;
            // A costume draws the player as the NPC / monster model with that id (setCostume / !costume; the id is
            // sent in every 0x00D update). Retail capture 2026-10-17 (#83): 3000 draws a model, 3193 draws nothing.
            // Clearing it returns the player to the race model.
            player.Appearance.ModelId = pc.CostumeId is 0 or 0xFFFF ? 0u : pc.CostumeId;

            if (pc.HasModel)
            {
                Span<ushort> grap = stackalloc ushort[9];
                if (pc.TryGetGrapIdTable(grap))
                {
                    player.Appearance.CopyFrom(grap);
                }
            }

            if (pc.HasName)
            {
                string name = pc.GetName();
                if (!string.IsNullOrEmpty(name))
                {
                    player.Name = name;
                    _pendingEntityRequests.Remove(pc.ActorIndex);
                }
            }

            if (string.IsNullOrEmpty(player.Name))
            {
                TryRequestEntityInfo(pc.ActorIndex);
            }

            _world.UpsertEntity(player);
        }

        private void HandleCharNpc(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var npcPacket = new S2C_0x00E_CharNpc(payload);
            if (!npcPacket.IsValid) return;

            if (npcPacket.IsDespawn)
            {
                GordianLog.Debug(LogCategories.Entity, $"NPC/Mob despawn: ServerId=0x{npcPacket.UniqueNo:X8}, Index={npcPacket.ActorIndex}");
                _pendingEntityRequests.Remove(npcPacket.ActorIndex);
                if (_world.TryGetByServerId(npcPacket.UniqueNo, out var leaving))
                {
                    _despawnedNpcs[npcPacket.UniqueNo] = leaving;
                }
                _world.RemoveEntity(npcPacket.UniqueNo);
                return;
            }

            // SubKind 6 (automaton) is a look, not a kind: Mamool Ja, Lamia and Troll monsters arrive with it too (#906).
            EntityType type = npcPacket.SubKind switch
            {
                EntitySubKind.Elevator => EntityType.Elevator,
                EntitySubKind.Ship => EntityType.Ship,
                EntitySubKind.Door => EntityType.Door,
                _ => (npcPacket.ActorIndex < 1024) ? EntityType.Npc : EntityType.Monster
            };

            WorldEntity entity;
            bool isNew = false;
            if (!_world.TryGetByServerId(npcPacket.UniqueNo, out var existing) || existing == null)
            {
                if (npcPacket.UpdateFlags == EntityUpdateFlags.None)
                {
                    // Retail's flag-0 refresh (#532) carries nothing: no entity is made from it.
                    return;
                }
                if (!npcPacket.HasPosition && _despawnedNpcs.Remove(npcPacket.UniqueNo, out var kept))
                {
                    // Back from a despawn with a partial update: keep its last state and apply only the flagged fields.
                    GordianLog.Debug(LogCategories.Entity, $"NPC back from despawn 0x{npcPacket.UniqueNo:X8} index={npcPacket.ActorIndex} flags=0x{(byte)npcPacket.UpdateFlags:X2}: " +
                        $"kept pos=({kept.Position.X:F1},{kept.Position.Y:F1},{kept.Position.Z:F1}) model={kept.Appearance.ModelId}");
                    entity = kept;
                }
                else
                {
                    entity = new WorldEntity(npcPacket.UniqueNo, npcPacket.ActorIndex, type);
                    isNew = true;
                }
            }
            else
            {
                entity = existing;
            }

            // Monsters and NPCs share indices below 1024: the monster flag tells them apart. Once known as a monster an
            // entity stays one (the flag clears when it dies).
            if (type == EntityType.Npc)
            {
                if (npcPacket.IsMonster) type = EntityType.Monster;
                else if (!isNew && entity.Type is EntityType.Monster or EntityType.Pet) type = EntityType.Monster;
            }
            // Trusts spawn in the 1792+ range, which would otherwise read as a monster.
            else if (type == EntityType.Monster && (npcPacket.IsTrust || (!isNew && entity.Type == EntityType.Trust)))
            {
                type = EntityType.Trust;
            }

            // A player's pet arrives as a monster (#906): it is a pet while its CharmFlag is set (General updates carry it) or
            // while a player names it as their pet, in either order of arrival.
            if (isNew || npcPacket.HasGeneral) entity.HasPlayerMaster = npcPacket.HasPlayerMaster;
            if (type == EntityType.Monster)
            {
                ushort owner = PetOwnerOf(npcPacket.ActorIndex, npcPacket.UniqueNo);
                if (owner != 0) entity.OwnerTargetIndex = owner;
                if (owner != 0 || entity.HasPlayerMaster) type = EntityType.Pet;
            }
            if (!isNew && entity.Type != type && (type == EntityType.Pet || entity.Type == EntityType.Pet))
            {
                GordianLog.Debug(LogCategories.Entity, $"Pet index={npcPacket.ActorIndex} '{entity.Name}': {entity.Type} -> {type} charm={entity.HasPlayerMaster} (0x00E).");
            }

            bool wasInView = !isNew && entity.IsSpawned;
            entity.TargetIndex = npcPacket.ActorIndex;
            entity.Type = type;
            entity.IsSpawned = true;
            entity.LastUpdatedUtc = DateTime.UtcNow;

            // For NPCs/Monsters, Flags0 bits 0..12 contain static database flags in LandSandBoat, not a movement timer.
            // NPCs/monsters determine motion strictly from position displacement.
            entity.LastMovTime = 0;

            if (npcPacket.HasPosition)
            {
                var newPos = new Vector3(npcPacket.X, npcPacket.Y, npcPacket.Z);

                if (!isNew && entity.IsSpawned)
                {
                    float dist = Vector3.Distance(newPos, entity.TargetPosition);
                    DateTime now = DateTime.UtcNow;
                    double dtMs = entity.LastPositionChangeUtc != DateTime.MinValue
                        ? (now - entity.LastPositionChangeUtc).TotalMilliseconds
                        : 0;

                    if (dist > 0.05f)
                    {
                        byte prevSpeed = entity.Speed;
                        entity.Speed = npcPacket.Speed > 0 ? npcPacket.Speed : (byte)40;
                        if (npcPacket.SpeedBase > 0)
                        {
                            entity.SpeedBase = npcPacket.SpeedBase;
                        }

                        entity.StopOnArrival = false;
                        entity.LastPositionChangeUtc = now;
                        AddMotionSample(entity, newPos, isMoving: true, movTime: 0, npcPacket.Direction);

                        string phase = prevSpeed == 0 ? "MOVE START" : "MOVE PACKET";
                        GordianLog.Info(LogCategories.Locomotion, $"[0x00E NPC 0x{npcPacket.UniqueNo:X8}:{entity.Name}] {phase}: pos=({newPos.X:F2},{newPos.Y:F2},{newPos.Z:F2}), dist={dist:F2}, speed={entity.Speed}, packetDelta={dtMs:F0}ms, delay={entity.PlaybackDelaySeconds:F2}s, interval={entity.UpdateIntervalSeconds:F2}s, ground={entity.GroundSpeedYalms:F2}, behind={Vector3.Distance(newPos, entity.Position):F2}");
                    }
                    else
                    {
                        if (entity.Speed > 0)
                        {
                            GordianLog.Info(LogCategories.Locomotion, $"[0x00E NPC 0x{npcPacket.UniqueNo:X8}:{entity.Name}] MOVE STOP PACKET: pos=({newPos.X:F2},{newPos.Y:F2},{newPos.Z:F2}), remaining={Vector3.Distance(newPos, entity.Position):F2}");
                        }
                        AddMotionSample(entity, newPos, isMoving: false, movTime: 0, npcPacket.Direction);
                    }
                }
                else
                {
                    entity.Position = newPos;
                    entity.TargetPosition = newPos;
                    entity.Speed = 0;
                }

                if (!entity.HasMotionTimeline)
                {
                    // Once the entity has a motion timeline, facing is played back from it in step with position.
                    entity.Direction = npcPacket.Direction;
                }
                if (isNew)
                {
                    entity.RenderHeadingRadians = entity.HeadingRadians;
                }
                entity.SpeedBase = npcPacket.SpeedBase;
            }

            if (isNew || (npcPacket.UpdateFlags & (EntityUpdateFlags.Position | EntityUpdateFlags.General)) != 0)
            {
                // HideFlag and SleepFlag sit in Flags1's low byte (packet 0x20), which LandSandBoat fills with the entity's
                // status in every update, and the client reads Flags1 with the Position flag too (XiPackets 0x000E
                // sendflags_t). The rest of Flags1 (packet 0x21-0x23: GraphSize, InvisFlag) is the database flag word,
                // written only with General (LandSandBoat entity_update.cpp, UPDATE_HP), so those are read below (#577).
                entity.IsHidden = npcPacket.IsHidden;
                entity.IsSleeping = npcPacket.IsSleeping;
                if (npcPacket.HasPosition)
                {
                    entity.IgnoresWorldCollision = npcPacket.IgnoresWorldCollision;
                    // facetarget is written with the position (LandSandBoat entity_update.cpp packet 0x1A).
                    entity.FaceTargetIndex = npcPacket.FaceTargetIndex;
                }
            }
            if (isNew || (npcPacket.UpdateFlags & EntityUpdateFlags.General) != 0)
            {
                // The rest of the flag words are valid with the General send flag (XiPackets 0x000E SendFlg).
                entity.GraphSize = npcPacket.GraphSize;
                entity.ApplyInvisible(npcPacket.IsInvisible, wasInView); // #777, as a player's
                entity.IsTargetOff = npcPacket.IsTargetOff;
                entity.EasesHeading = npcPacket.EasesHeading;
                entity.ModelHitboxRadius = npcPacket.ModelHitboxRadius;
                entity.HidesShadow = npcPacket.HidesShadow;
                entity.HasProperName = npcPacket.HasProperName;
                entity.IsPlural = npcPacket.IsPlural;
                entity.IsAutoTargetOnly = npcPacket.IsAutoTargetOnly;
                entity.IsPetSpawning = npcPacket.IsPetSpawning;
                entity.IsPetDeparting = npcPacket.IsPetKill;
                entity.IsMotionStopped = npcPacket.IsMotionStopped;
                entity.IsPriorityDrawn = npcPacket.IsPriorityDrawn;
                entity.IsOcclusionExempt = npcPacket.IsOcclusionExempt;
                entity.IsHalfTransparent = npcPacket.IsHalfTransparent;
                entity.IsNonBlocking = npcPacket.IsNonBlocking;
                entity.NamePlate = npcPacket.NamePlate;
                entity.Hpp = npcPacket.Hpp;
                entity.AnimationState = npcPacket.ServerStatus;
                if (!isNew && entity.AnimationSub != npcPacket.AnimationSub)
                {
                    // State-driven props (caskets, doors, furnaces) change state only through this byte (#582). Info, not
                    // Debug: ENTITY records only Info by default, and the round 2 retail log of a casket closing had none.
                    GordianLog.Info(LogCategories.Entity, $"NPC 0x{npcPacket.UniqueNo:X8} sub-animation {entity.AnimationSub} -> {npcPacket.AnimationSub} " +
                        $"flags=0x{npcPacket.UpdateFlags:X} status={npcPacket.ServerStatus}");
                }
                entity.AnimationSub = npcPacket.AnimationSub;
            }
            else if (npcPacket.Hpp > 0)
            {
                entity.Hpp = npcPacket.Hpp;
            }
            if (isNew || (npcPacket.UpdateFlags & EntityUpdateFlags.ClaimStatus) != 0)
            {
                entity.ClaimServerId = npcPacket.ClaimId;
            }

            if (npcPacket.TryGetTransport(out string transportId, out uint legStart, out uint travel))
            {
                double arrival = _world.Clock.GetEarthSecondsSinceEpoch(DateTime.UtcNow);
                if (!isNew && legStart != entity.TransportStartSeconds)
                {
                    // A new leg is sent as it starts: play it from here (see MovingPlatforms.LegStart).
                    entity.TransportObservedSeconds = arrival;
                    _world.TransportClockSkewSeconds = global::Gordian.Core.World.Collision.MovingPlatforms.RefineClockSkew(_world.TransportClockSkewSeconds, arrival, legStart);
                }
                GordianLog.Debug(LogCategories.Elevator, $"[0x00E 0x{npcPacket.UniqueNo:X8}] id={transportId} flags={npcPacket.UpdateFlags} anim={entity.AnimationState} " +
                    $"stamp={legStart} (was {entity.TransportStartSeconds}) travel={travel} arrival={arrival:F3} (arrival-stamp={arrival - legStart:F3}) " +
                    $"observed={entity.TransportObservedSeconds:F3} isNew={isNew} pos=({entity.Position.X:F2},{entity.Position.Y:F2},{entity.Position.Z:F2})");
                if (transportId.Length > 0) entity.TransportId = transportId;
                entity.TransportStartSeconds = legStart;
                entity.TransportTravelSeconds = travel;
            }

            if (npcPacket.TryGetDoorObjectId(out string doorId)) entity.TransportId = doorId;
            if (npcPacket.TryGetShipNumber(out uint shipNumber)) entity.ShipNumber = shipNumber;

            if (npcPacket.TryGetEquippedLook(out _, out _, out var grapTable))
            {
                entity.Appearance.GrapIdTable = grapTable;
                entity.Appearance.ModelId = 0;
            }
            else
            {
                uint modelId = npcPacket.GetModelId();
                if (modelId != 0)
                {
                    entity.Appearance.ModelId = modelId;
                }
            }

            if (isNew || string.IsNullOrEmpty(entity.Name))
            {
                // Retail names zone NPCs from the zone's entity list DAT ("Home Point #2" where LandSandBoat's database
                // says "HomePoint#2"); the server's name is for dynamic entities the list does not carry.
                string? listed = Resources.Tables.ZoneEntityNames.Resolve(_world.CurrentZoneId, npcPacket.UniqueNo);
                if (listed != null)
                {
                    entity.Name = listed;
                    entity.IsListedUnnamed = listed.Length == 0;
                    _pendingEntityRequests.Remove(npcPacket.ActorIndex);
                }
            }

            if ((npcPacket.HasName || npcPacket.HasName2) && (string.IsNullOrEmpty(entity.Name) || !isNew))
            {
                // LandSandBoat sends database names ("Island_Rarab"); the client shows them with spaces.
                string name = npcPacket.GetName().Replace('_', ' ');
                if (!string.IsNullOrEmpty(name) && string.IsNullOrEmpty(entity.Name) && !entity.IsListedUnnamed)
                {
                    entity.Name = name;
                    _pendingEntityRequests.Remove(npcPacket.ActorIndex);
                }
            }

            if (string.IsNullOrEmpty(entity.Name) && !entity.IsListedUnnamed && type != EntityType.Elevator && type != EntityType.Ship && type != EntityType.Door)
            {
                TryRequestEntityInfo(npcPacket.ActorIndex);
            }

            if (isNew)
            {
                GordianLog.Debug(LogCategories.Entity, $"NPC spawn 0x{npcPacket.UniqueNo:X8} index={npcPacket.ActorIndex} type={type} name='{entity.Name}' " +
                    $"look={npcPacket.LookSize} model={entity.Appearance.ModelId} face={entity.Appearance.FaceModel:X4} flags=0x{npcPacket.UpdateFlags:X} sub={npcPacket.AnimationSub} " +
                    $"pos=({entity.Position.X:F1},{entity.Position.Y:F1},{entity.Position.Z:F1})");
            }

            _world.UpsertEntity(entity);
        }

        /// <summary>
        /// The target index of the player whose pet is at <paramref name="petIndex"/>: yours from the pet sync (its 0x068 can
        /// arrive before the pet's 0x00E), another player's from their S2C 0x00D pet index; 0 when no player names it. Your
        /// pet must also have the entity's server id when the sync gave one: the pet sync outlives a zone change, and the
        /// next zone can hold another entity at the old pet's index.
        /// </summary>
        private ushort PetOwnerOf(ushort petIndex, uint serverId)
        {
            if (Pet.Current is { } pet && pet.TargetIndex == petIndex && (pet.ServerId == 0 || pet.ServerId == serverId)) return pet.OwnerIndex;
            return _petOwners.TryGetValue(petIndex, out ushort owner) ? owner : (ushort)0;
        }

        /// <summary>
        /// A player's S2C 0x00D named a new pet index (#906): the pet they had is no longer theirs and the new one is, whichever
        /// of the pet's 0x00E and this update came first. Retail shows another player's Carbuncle or luopan as theirs once it
        /// knows the owner (local LandSandBoat, West Ronfaure, 2026-12-07). <paramref name="ownerLeft"/>: the owner left view
        /// rather than letting the pet go, so the pet keeps its CharmFlag (<see cref="ReleasePet"/>).
        /// </summary>
        private void LinkPlayerPet(ushort ownerIndex, ushort oldPetIndex, ushort newPetIndex, bool ownerLeft = false)
        {
            if (oldPetIndex != 0 && _petOwners.TryGetValue(oldPetIndex, out ushort oldOwner) && oldOwner == ownerIndex)
            {
                _petOwners.Remove(oldPetIndex);
                if (_world.TryGetByTargetIndex(oldPetIndex, out var released) && released != null && released.Type == EntityType.Pet
                    && released.OwnerTargetIndex == ownerIndex)
                {
                    ReleasePet(released, ownerLeft);
                }
            }
            if (newPetIndex == 0) return;
            _petOwners[newPetIndex] = ownerIndex;
            if (_world.TryGetByTargetIndex(newPetIndex, out var pet) && pet != null && pet.Type is EntityType.Monster or EntityType.Pet)
            {
                GordianLog.Debug(LogCategories.Entity, $"Pet index={newPetIndex} '{pet.Name}' owner={ownerIndex}: {pet.Type} -> Pet (0x00D).");
                pet.OwnerTargetIndex = ownerIndex;
                pet.Type = EntityType.Pet;
                _world.UpsertEntity(pet);
            }
        }

        /// <summary>
        /// A pet its owner no longer names: it keeps no owner and turns back into a monster. An owner who lets a charmed
        /// monster go (Leave) changes only its status on LandSandBoat, so no General update clears its CharmFlag
        /// (<c>petutils.cpp</c> <c>DetachPet</c> sets <c>UPDATE_STATUS</c>; CharmFlag is written only with <c>UPDATE_HP</c>): the
        /// flag is cleared here, and a pet that is still a player's gets it back with its next General update. A pet whose
        /// owner only left view (<paramref name="ownerLeft"/>) keeps its flag, and so stays a pet without an owner.
        /// Referenced from LandSandBoat (https://github.com/LandSandBoat/server) src/map/utils/petutils.cpp,
        /// src/map/packets/entity_update.cpp.
        /// </summary>
        private void ReleasePet(WorldEntity pet, bool ownerLeft = false)
        {
            EntityType was = pet.Type;
            if (!ownerLeft) pet.HasPlayerMaster = false;
            pet.OwnerTargetIndex = 0;
            if (pet.Type == EntityType.Pet && !pet.HasPlayerMaster) pet.Type = EntityType.Monster;
            GordianLog.Debug(LogCategories.Entity, $"Pet index={pet.TargetIndex} '{pet.Name}' released: {was} -> {pet.Type} charm={pet.HasPlayerMaster}.");
            _world.UpsertEntity(pet);
        }

        private void HandleEntityUpdate1(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var update = new S2C_0x067_EntityUpdate1(payload);
            if (!update.IsValid)
            {
                GordianLog.Debug(LogCategories.Entity, $"0x067 ignored: unsupported mode or short payload ({payload.Length} bytes).");
                return;
            }
            ApplyEntitySync(update.Sync, S2C_0x067_EntityUpdate1.PacketId);
        }

        private void HandleEntityUpdate2(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var update = new S2C_0x068_EntityUpdate2(payload);
            if (!update.IsValid)
            {
                GordianLog.Debug(LogCategories.Entity, $"0x068 ignored: unsupported mode or short payload ({payload.Length} bytes).");
                return;
            }
            ApplyEntitySync(update.Sync, S2C_0x068_EntityUpdate2.PacketId);
        }

        /// <summary>
        /// Applies S2C 0x067 / 0x068 (<see cref="EntitySyncPacket"/>). Mode 2 is a player's name flags (<see cref="WorldEntity.SyncNameFlags"/>) and, for the local
        /// player, <see cref="LocalPlayerState.CharSync"/> (Level Sync, mount, Mog House). Mode 3 renames an NPC and links
        /// a Trust to its owner. Mode 4 is the local player's pet, kept in <see cref="Pet"/> and linked to its entity.
        /// </summary>
        private void ApplyEntitySync(in EntitySyncPacket sync, ushort packetId)
        {
            switch (sync.Mode)
            {
                case EntitySyncMode.Player:
                {
                    bool isLocal = _localPlayer.ServerId != 0 && sync.UniqueNo == _localPlayer.ServerId;
                    GordianLog.Debug(LogCategories.Entity, $"0x{packetId:X3} char sync: id=0x{sync.UniqueNo:X8} index={sync.ActIndex} local={isLocal} " +
                        $"nameFlags=0x{sync.NameFlags:X8} levelSync={sync.IsLevelSynced} levelCap={sync.LevelRestriction} mount={sync.MountWord} " +
                        $"mjobLv={sync.MainJobLevel} mogExpansion={sync.MogExpansionFlag}");
                    if (isLocal) _localPlayer.ApplyCharSync(sync);
                    if (_world.TryGetByServerId(sync.UniqueNo, out var player) && player != null)
                    {
                        player.SyncNameFlags = sync.NameFlags;
                        _world.UpsertEntity(player);
                    }
                    break;
                }

                case EntitySyncMode.Npc:
                {
                    if (!_world.TryGetByServerId(sync.UniqueNo, out var entity) || entity == null)
                    {
                        GordianLog.Debug(LogCategories.Entity, $"0x{packetId:X3} entity update for unknown entity 0x{sync.UniqueNo:X8} (index {sync.ActIndex}) ignored.");
                        break;
                    }

                    // A Trust's sync carries name flags too, with bit 2 set: they are not a player's Level Sync and
                    // retail draws no icon for them (#1253), so only a player's sync (mode 2) fills SyncNameFlags.
                    if (sync.SecondIndex != 0)
                    {
                        entity.OwnerTargetIndex = sync.SecondIndex;
                        // LandSandBoat sends this packet for a Trust "to make the client aware that this pet is a trust".
                        if (entity.Type is EntityType.Monster or EntityType.Npc) entity.Type = EntityType.Trust;
                    }
                    if (sync.Name.Length > 0) entity.Name = DisplayNameOf(sync.Name);
                    GordianLog.Debug(LogCategories.Entity, $"0x{packetId:X3} entity update: id=0x{sync.UniqueNo:X8} index={sync.ActIndex} owner={sync.SecondIndex} name='{entity.Name}' type={entity.Type}");
                    _world.UpsertEntity(entity);
                    break;
                }

                case EntitySyncMode.Pet:
                    ApplyPetSync(sync, packetId);
                    break;
            }
        }

        /// <summary>
        /// Mode 4: the local player's pet. LandSandBoat puts the owner (the local player) in the common fields and the
        /// pet's index in the second index; XiPackets documents the opposite, so the owner is whichever of the two ids is
        /// the local player. An index of 0 means the pet is gone.
        /// </summary>
        private void ApplyPetSync(in EntitySyncPacket sync, ushort packetId)
        {
            bool ownerFirst = _localPlayer.ServerId != 0 && sync.UniqueNo == _localPlayer.ServerId;
            ushort petIndex = ownerFirst ? sync.SecondIndex : sync.ActIndex;
            ushort ownerIndex = ownerFirst ? sync.ActIndex : sync.SecondIndex;

            if (_world.TryGetByServerId(_localPlayer.ServerId, out var self) && self is PlayerEntity selfPlayer)
            {
                selfPlayer.PetActorIndex = petIndex;
            }

            // Only the entity that was your pet: the old index may hold another entity by now (a reused index, or the next zone's).
            if (Pet.Current is { } previous && previous.TargetIndex != petIndex
                && _world.TryGetByTargetIndex(previous.TargetIndex, out var released) && released != null
                && released.Type == EntityType.Pet && released.OwnerTargetIndex == previous.OwnerIndex
                && (previous.ServerId == 0 || released.ServerId == previous.ServerId))
            {
                ReleasePet(released);
            }

            if (petIndex == 0)
            {
                GordianLog.Debug(LogCategories.Entity, $"0x{packetId:X3} pet sync: pet gone.");
                Pet.Clear();
                return;
            }

            uint petId = ownerFirst ? 0 : sync.UniqueNo;
            string name = DisplayNameOf(sync.Name);
            if (_world.TryGetByTargetIndex(petIndex, out var petEntity) && petEntity != null)
            {
                petId = petEntity.ServerId;
                petEntity.OwnerTargetIndex = ownerIndex;
                if (petEntity.Type == EntityType.Monster)
                {
                    GordianLog.Debug(LogCategories.Entity, $"Pet index={petIndex} '{petEntity.Name}': Monster -> Pet (own pet sync 0x{packetId:X3}).");
                    petEntity.Type = EntityType.Pet;
                }
                petEntity.Hpp = sync.Hpp;
                // The entity's own name is the one retail shows: the sync's is the database name (#1252).
                if (string.IsNullOrEmpty(petEntity.Name)) petEntity.Name = name;
                else name = petEntity.Name;
                _world.UpsertEntity(petEntity);
            }

            GordianLog.Debug(LogCategories.Entity, $"0x{packetId:X3} pet sync: pet index={petIndex} id=0x{petId:X8} owner index={ownerIndex} hp={sync.Hpp}% mp={sync.Mpp}% tp={sync.Tp} " +
                $"target=0x{sync.TargetId:X8} name='{name}'");
            Pet.Set(new LocalPet(petId, petIndex, ownerIndex, sync.Hpp, sync.Mpp, sync.Tp, sync.TargetId, name));
        }

        /// <summary>
        /// The name the client shows for a database name from an entity sync (a mode 3 rename, or a pet sync whose pet's
        /// S2C 0x00E name is not known yet, #1252): LandSandBoat sends database names ("Island_Rarab", "Savanna_Rarab"),
        /// and a dynamic entity's carries a "DE_" prefix ("DE_RigDummy") that its 0x00E name lacks. Retail shows
        /// "Savanna Rarab" and "RigDummy".
        /// Referenced from LandSandBoat (https://github.com/LandSandBoat/server) src/map/packets/entity_update.cpp (the
        /// mob's <c>packetName</c>).
        /// </summary>
        internal static string DisplayNameOf(string databaseName)
        {
            const string DynamicPrefix = "DE_";
            string name = databaseName.StartsWith(DynamicPrefix, StringComparison.Ordinal) ? databaseName[DynamicPrefix.Length..] : databaseName;
            return name.Replace('_', ' ');
        }

        private void HandleCharStatus(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var charStatus = new S2C_0x037_CharStatus(payload);
            if (!charStatus.IsValid) return;

            byte previousStatus = _localPlayer.ServerStatus;
            byte previousHpp = _localPlayer.Hpp;
            _localPlayer.UpdateFromCharStatus(charStatus);
            if (LocalPlayerState.IsDeathStatus(charStatus.ServerStatus) != LocalPlayerState.IsDeathStatus(previousStatus) || (charStatus.Hpp == 0) != (previousHpp == 0))
            {
                // Retail death (2026-11-22 round 2): the player lay dead but could move and no home point window opened, so
                // the client never saw status 3 with 0% HP. Each change of the death signals is logged to see which packet says it.
                GordianLog.Info(LogCategories.Entity, $"Own death signal (0x037): status {previousStatus} -> {charStatus.ServerStatus}, HP {previousHpp}% -> {charStatus.Hpp}%, " +
                    $"speed {charStatus.Speed}, freeze {charStatus.IsFrozen}, home point in {charStatus.HomepointSecondsRemaining} s; dead {_localPlayer.IsDead}, leaving the zone {_localPlayer.IsVanishing}.");
            }
            if (_world.TryGetByServerId(_localPlayer.ServerId, out var localEnt) && localEnt != null)
            {
                localEnt.NamePlate = charStatus.NamePlate;
                // The server sends the player's own costume (!costume, setCostume) in this packet, not in a 0x00D of their own.
                localEnt.Appearance.CostumeId = charStatus.CostumeId;
                localEnt.Appearance.ModelId = charStatus.CostumeId is 0 or 0xFFFF ? 0u : charStatus.CostumeId;
                // The server does not send the player's own 0x00D, so the entity's status comes from here: the renderer
                // reads it for the resting and sitting postures (/heal 33, /sit 47, #343) and death (3).
                if (!_localPlayer.IsVanishing) localEnt.AnimationState = charStatus.ServerStatus;
                // Its HP percent too (#579): before, only 0x0DF set it, so a fresh zone-in entity stayed at 0% (dead) until then.
                localEnt.Hpp = charStatus.Hpp;
                // And its InvisFlag (0x037 Flags1 bit 15; LandSandBoat char_status.cpp sets it for any effect with the
                // Invisible flag, or a GM hiding): the renderer draws the player see-through and the name plate hides.
                localEnt.IsInvisible = charStatus.IsInvisible;
                // And its SilenceFlag (0x037 Flags3 bit 2, Sneak or a GM hiding): the player's own footsteps go silent (#595).
                localEnt.IsSilent = charStatus.IsSilent;
                localEnt.Mount = _localPlayer.Mount;
                // And its own Indi- aura (0x037 Flags4 bits 0-6, #813).
                if (charStatus.GeoIndiAura != localEnt.GeoIndiAura)
                {
                    GordianLog.Debug(LogCategories.Entity, $"Indi aura 0x{localEnt.ServerId:X8}: up={charStatus.GeoIndiAura.IsUp} element={charStatus.GeoIndiAura.Element} size={charStatus.GeoIndiAura.Size} (0x037)");
                    localEnt.GeoIndiAura = charStatus.GeoIndiAura;
                }
                // The movement speed stat lives on LocalPlayerState (read by the locomotion controller). The entity's
                // Speed is its current speed, which the locomotion controller owns: writing the stat there made a
                // standing player play a step on every status update.
                if (charStatus.SpeedBase > 0)
                {
                    localEnt.SpeedBase = charStatus.SpeedBase;
                }
            }
            GordianLog.Debug(LogCategories.Entity, $"Updated active character status: HPP={charStatus.Hpp}%, Speed={charStatus.Speed}");
        }

        private void HandleCliStatus(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var cliStatus = new S2C_0x061_CliStatus(payload);
            if (!cliStatus.IsValid) return;

            _localPlayer.UpdateFromCliStatus(cliStatus);
            GordianLog.Debug(LogCategories.Entity, $"Updated character stats: {cliStatus.MainJob} Lv{cliStatus.MainJobLevel}/{cliStatus.SubJob} Lv{cliStatus.SubJobLevel}, HP={cliStatus.HpMax}, MP={cliStatus.MpMax}, Atk={cliStatus.Attack}, Def={cliStatus.Defense}");
        }

        private void HandleCliStatus2(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var cliStatus2 = new S2C_0x062_CliStatus2(payload);
            if (!cliStatus2.IsValid) return;

            _localPlayer.UpdateFromCliStatus2(cliStatus2);
            GordianLog.Debug(LogCategories.Entity, "Updated character skills and ability recasts.");
        }

        private void HandleGroupEffects(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var effects = new S2C_0x076_GroupEffects(payload);
            if (!effects.IsValid) return;

            if (_party != null)
            {
                for (int i = 0; i < effects.MemberCount; i++)
                {
                    uint id = effects.GetMemberUniqueNo(i);
                    if (id != 0) _party.UpdateStatusEffects(id, S2C_0x076_GroupEffects.DecodeStatusIds(effects.GetMemberBuffs(i), effects.GetMemberStatusBits(i)));
                }
            }
            PartyBuffsReceived?.Invoke(effects);
            GordianLog.Debug(LogCategories.Entity, $"Received party group effects for {effects.MemberCount} members.");
        }

        private void HandleEntityVis(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var vis = new S2C_0x077_EntityVis(payload);
            if (!vis.IsValid) return;
            if (!vis.IsUniqueNoList)
            {
                GordianLog.Debug(LogCategories.Entity, $"Ignored visibility update with unhandled Flags {vis.Flags}.");
                return;
            }

            Span<uint> shown = stackalloc uint[S2C_0x077_EntityVis.MaxCount];
            int count = 0;
            for (int i = 0; i < vis.Count; i++)
            {
                uint id = vis.GetUniqueNo(i);
                if (id != 0) shown[count++] = id;
            }
            // Only a changed list is logged: LandSandBoat repeats Full Speed Ahead!'s every 3 s.
            if (_world.SetShownEntities(shown[..count]) && GordianLog.IsEnabled(LogLevel.Info, LogCategories.Entity))
            {
                var names = new List<string>(count);
                foreach (uint id in shown[..count])
                {
                    names.Add(_world.TryGetByServerId(id, out var entity) ? $"0x{id:X8} ({entity.Name}{(entity.IsDrawn ? "" : ", not drawn")})" : $"0x{id:X8} (not received yet)");
                }
                GordianLog.Info(LogCategories.Entity, $"The server shows this client {count} otherwise hidden entities (0x077): {(count == 0 ? "none" : string.Join(", ", names))}.");
            }
        }

        private void HandleJobInfo(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var jobInfo = new S2C_0x01B_JobInfo(payload);
            if (!jobInfo.IsValid) return;

            _localPlayer.UpdateFromJobInfo(jobInfo);
            GordianLog.Debug(LogCategories.Entity, $"Updated job info: {jobInfo.MainJob} Lv{jobInfo.MainJobLevel}/{jobInfo.SubJob} Lv{jobInfo.SubJobLevel}, MaxHP={jobInfo.HpMax}, MaxMP={jobInfo.MpMax}");
        }

        private void HandleGroupAttr(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var groupAttr = new S2C_0x0DF_GroupAttr(payload);
            if (!groupAttr.IsValid) return;

            if (_localPlayer.ServerId == 0 || groupAttr.UniqueNo == _localPlayer.ServerId)
            {
                if (_localPlayer.ServerId == 0)
                {
                    _localPlayer.ServerId = groupAttr.UniqueNo;
                }
                byte previousHpp = _localPlayer.Hpp;
                _localPlayer.UpdateFromGroupAttr(groupAttr);
                if ((groupAttr.Hpp == 0) != (previousHpp == 0))
                {
                    GordianLog.Info(LogCategories.Entity, $"Own death signal (0x0DF): HP {previousHpp}% -> {groupAttr.Hpp}% ({groupAttr.Hp} HP), status {_localPlayer.ServerStatus}; dead {_localPlayer.IsDead}.");
                }
                GordianLog.Debug(LogCategories.Entity, $"Updated local player vitals from GroupAttr: HP={groupAttr.Hp}, MP={groupAttr.Mp}, TP={groupAttr.Tp}, HPP={groupAttr.Hpp}%, Job={groupAttr.MainJob} Lv{groupAttr.MainJobLevel}");
            }

            // 0x0DF also carries every party member's vitals as they change (0x0DD only on roster changes).
            _party?.UpdateVitals(groupAttr.UniqueNo, groupAttr.Hp, groupAttr.Mp, groupAttr.Tp, groupAttr.Hpp, groupAttr.Mpp);

            if (_world.TryGetByServerId(groupAttr.UniqueNo, out var entity) && entity != null)
            {
                entity.Hpp = groupAttr.Hpp;
                entity.LastUpdatedUtc = DateTime.UtcNow;
            }
        }

        /// <summary>
        /// Asks the server for the entity at a target index (C2S 0x016). Sent at once by default (at PacketFlow's send cycle; at
        /// retail's everything rides the next cycle datagram, #991); with
        /// <paramref name="sendNow"/> unset it goes in the next regular outgoing datagram, as retail sends an event's
        /// requests for its missing NPCs (one per datagram, #986).
        /// </summary>
        public async Task RequestEntityInfoAsync(ushort actIndex, bool sendNow = true)
        {
            byte[] packet = EntityOutboundPackets.BuildCharReq(actIndex);
            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x016, 0, packet);
            }
            await _sendChunkCallback(packet, sendNow).ConfigureAwait(false);
        }

        public async Task RequestEntityUnexpectedAsync(
            ushort actIndex,
            uint uniqueNo2 = 0,
            uint uniqueNo3 = 0,
            ushort flg = 0,
            ushort flg2 = 0)
        {
            byte[] packet = EntityOutboundPackets.BuildCharReq2(actIndex, uniqueNo2, uniqueNo3, flg, flg2);
            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x017, 0, packet);
            }
            await _sendChunkCallback(packet, true).ConfigureAwait(false);
        }

        public async Task RequestClientStatusAsync()
        {
            byte[] packet = EntityOutboundPackets.BuildCliStatus();
            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x061, 0, packet);
            }
            await _sendChunkCallback(packet, true).ConfigureAwait(false);
        }

        public Task SendClientStatusAsync(ReadOnlySpan<uint> stats = default)
        {
            byte[] packet = EntityOutboundPackets.BuildClStat(stats);
            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x00F, 0, packet);
            }
            return _sendChunkCallback(packet, true);
        }

        private void TryRequestEntityInfo(ushort actorIndex)
        {
            DateTime now = DateTime.UtcNow;
            if (!_pendingEntityRequests.TryGetValue(actorIndex, out var lastReq) || (now - lastReq).TotalSeconds >= 2.0)
            {
                _pendingEntityRequests[actorIndex] = now;
                _ = RequestEntityInfoAsync(actorIndex);
            }
        }
    }
}
