// tests/Gordian.Engine.Tests/World/MountTests.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Gordian.Engine.Actions;
using Gordian.Core.Config;
using Gordian.Engine.Input;
using Gordian.Core.Network;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Tables;
using Gordian.Engine.Tests.Ui;
using Gordian.Engine.Ui;
using Gordian.Core.World;
using Xunit;

namespace Gordian.Engine.Tests.World
{
    /// <summary>Mounts and chocobos (#87): the wire state, the models, the mount list, the mounted menu and Dismount.</summary>
    public class MountTests
    {
        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;

        // ---- Decoding ----

        [Theory]
        [InlineData(0, 0, MountKind.None, 0)]          // on foot, whatever the kept mount number
        [InlineData(0, 2, MountKind.None, 0)]
        [InlineData(5, 0, MountKind.Chocobo, 0)]       // a chocobo (LandSandBoat xi.animation.CHOCOBO)
        [InlineData(5, 34, MountKind.Chocobo, 33)]     // the Noble Chocobo rides as a chocobo
        [InlineData(85, 2, MountKind.Mount, 1)]        // wire 2 = the raptor (LandSandBoat adds 1 to the client's id)
        [InlineData(85, 31, MountKind.Mount, 30)]      // the red raptor
        [InlineData(85, 1, MountKind.Chocobo, 0)]      // QUEST_RAPTOR: "now appears as a plain chocobo"
        [InlineData(85, 34, MountKind.Chocobo, 33)]
        public void FromWire_DecodesStatusAndMountNumber(byte status, byte wire, MountKind kind, byte id)
        {
            var mount = MountAppearance.FromWire(status, wire, 1);
            Assert.Equal((kind, kind == MountKind.None ? (byte)0 : id), (mount.Kind, mount.MountId));
            Assert.Equal(kind != MountKind.None, mount.IsMounted);
        }

        [Fact]
        public void Dig_OnlyOnAChocobo_PersonalByItsIndex()
        {
            Assert.True(MountAppearance.FromWire(5, 0, 1).CanDig);   // rental
            Assert.True(MountAppearance.FromWire(5, 0, 2).CanDig);   // personal
            Assert.True(MountAppearance.FromWire(5, 0, 2).IsPersonalChocobo);
            Assert.False(MountAppearance.FromWire(5, 0, 1).IsPersonalChocobo);
            Assert.False(MountAppearance.FromWire(85, 2, 2).CanDig); // raptor
            Assert.False(MountAppearance.FromWire(5, 34, 4).CanDig); // Noble Chocobo
        }

        private static byte[] CharStatus(byte status, byte mountId, byte chocoboIndex, ushort speed = 40)
        {
            var p = new byte[0x5C];
            BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(36), (uint)(chocoboIndex << 13) | (100u << 16)); // flags0: Chocobo_Index, hpp
            BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(40), speed | (50u << 17));                       // flags1: Speed, SpeedBase
            p[44] = status;
            p[0x57] = mountId;
            return p;
        }

        [Fact]
        public void CharStatus_ReadsChocoboIndex_AndTheLocalPlayerRides()
        {
            var status = new S2C_0x037_CharStatus(CharStatus(5, 0, 2));
            Assert.Equal((byte)2, status.ChocoboIndex);
            var local = new LocalPlayerState();
            local.UpdateFromCharStatus(status);
            Assert.True(local.IsMounted);
            Assert.True(local.Mount.IsPersonalChocobo);
            local.UpdateFromCharStatus(new S2C_0x037_CharStatus(CharStatus(0, 2, 0, 50)));
            Assert.False(local.IsMounted);
        }

        [Fact]
        public void CharStatus_PutsTheMountOnTheLocalEntity()
        {
            var world = new WorldState();
            var local = new LocalPlayerState { ServerId = 0x01000001 };
            world.UpsertEntity(new PlayerEntity(0x01000001, 1));
            var dispatcher = new PacketDispatcher();
            var module = new EntityPacketModule(world, local, (_, _) => Task.CompletedTask);
            module.Register(dispatcher);
            dispatcher.Dispatch(new PacketHeader(S2C_0x037_CharStatus.PacketId, 0x5C / 4, 0), CharStatus(85, 2, 2));
            Assert.True(world.TryGetByServerId(0x01000001, out var entity));
            Assert.Equal((MountKind.Mount, (byte)1), (entity!.Mount.Kind, entity.Mount.MountId));
        }

        private static byte[] CharPc(byte status, byte wireMount, byte chocoboIndex)
        {
            var p = new byte[0x70];
            BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(0), 0x01000002);
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(4), 0x402);
            p[6] = (byte)EntityUpdateFlags.General;
            p[26] = 100;    // Hpp
            p[27] = status; // server_status
            BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(28), (uint)chocoboIndex << 5); // Flags1.ChocoboIndex
            BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(0x40), (uint)wireMount << 4);   // Flags6.MountIndex
            return p;
        }

        [Fact]
        public void CharPc_PutsTheMountOnAnotherPlayer_AndTheStatusTakesItOff()
        {
            var world = new WorldState();
            var local = new LocalPlayerState { ServerId = 0x01000001 };
            var dispatcher = new PacketDispatcher();
            new EntityPacketModule(world, local, (_, _) => Task.CompletedTask).Register(dispatcher);
            void Send(byte[] p) => dispatcher.Dispatch(new PacketHeader(0x00D, (ushort)(p.Length + 4), 1), p);

            Send(CharPc(85, 2, 2));
            Assert.True(world.TryGetByServerId(0x01000002, out var other));
            Assert.Equal((MountKind.Mount, (byte)1, (byte)2), (other!.Mount.Kind, other.Mount.MountId, other.Mount.ChocoboIndex));
            Send(CharPc(0, 2, 0)); // LandSandBoat keeps sending the mount number after a dismount
            Assert.False(other.Mount.IsMounted);
            Send(CharPc(5, 0, 1));
            Assert.Equal(MountKind.Chocobo, other.Mount.Kind);
        }

        /// <summary>
        /// Round 6: another player on a Beetle (mount 10, wire 11) draws the Beetle, and a short update (LandSandBoat's
        /// position-only 0x00D, its other fields left from the last full one) or a General one without Flags6 keeps it, not
        /// "status 85, mount 0" (a chocobo).
        /// </summary>
        [Fact]
        public void CharPc_KeepsAnotherPlayersMountAcrossShortUpdates()
        {
            var world = new WorldState();
            var local = new LocalPlayerState { ServerId = 0x01000001 };
            var dispatcher = new PacketDispatcher();
            new EntityPacketModule(world, local, (_, _) => Task.CompletedTask).Register(dispatcher);
            void Send(byte[] p) => dispatcher.Dispatch(new PacketHeader(0x00D, (ushort)(p.Length + 4), 1), p);

            Send(CharPc(85, 11, 3));
            Assert.True(world.TryGetByServerId(0x01000002, out var rider));
            Assert.Equal((MountKind.Mount, (byte)10), (rider!.Mount.Kind, rider.Mount.MountId));

            // A position-only update, 62 bytes, its status byte left at 85 and no Flags6.
            var shortUpdate = CharPc(85, 0, 3).AsSpan(0, 0x3A).ToArray();
            shortUpdate[6] = (byte)EntityUpdateFlags.Position;
            Send(shortUpdate);
            Assert.Equal((MountKind.Mount, (byte)10), (rider.Mount.Kind, rider.Mount.MountId));

            // First seen from a short update (no spawn packet seen first): no mount yet, not a chocobo; the next full update has it.
            var world2 = new WorldState();
            var dispatcher2 = new PacketDispatcher();
            new EntityPacketModule(world2, local, (_, _) => Task.CompletedTask).Register(dispatcher2);
            dispatcher2.Dispatch(new PacketHeader(0x00D, (ushort)(shortUpdate.Length + 4), 1), shortUpdate);
            Assert.True(world2.TryGetByServerId(0x01000002, out var seen));
            Assert.False(seen!.Mount.IsMounted);
            var full = CharPc(85, 11, 3);
            dispatcher2.Dispatch(new PacketHeader(0x00D, (ushort)(full.Length + 4), 2), full);
            Assert.Equal((MountKind.Mount, (byte)10), (seen.Mount.Kind, seen.Mount.MountId));

            // A General update cut before Flags6: the status is read, the mount number kept.
            var noFlags6 = CharPc(85, 0, 3).AsSpan(0, 0x40).ToArray();
            Send(noFlags6);
            Assert.Equal((MountKind.Mount, (byte)10), (rider.Mount.Kind, rider.Mount.MountId));
        }

        [Fact]
        public void LocomotionController_RunsMountedAtTwiceTheServerSpeed()
        {
            var world = new WorldState();
            var local = new LocalPlayerState { ServerId = 0x01000001 };
            var entity = new PlayerEntity(0x01000001, 1) { SpeedBase = 50 };
            world.UpsertEntity(entity);
            var controller = new PlayerLocomotionController(new InputState(), InputProfile.CreateCompact(), world, local);
            local.UpdateFromCharStatus(new S2C_0x037_CharStatus(CharStatus(0, 0, 0, 50)));
            Assert.Equal(50, controller.GetEffectiveRunSpeed(entity));
            // LandSandBoat sends MOUNT_SPEED (80) halved while mounted; retail moves 8 yalms/s (Mounts.mp4).
            local.UpdateFromCharStatus(new S2C_0x037_CharStatus(CharStatus(5, 0, 1, 40)));
            Assert.Equal(80, controller.GetEffectiveRunSpeed(entity));
            Assert.Equal(8f / 3f, controller.GetEffectiveWalkSpeedYalms(entity), 3);
        }

        /// <summary>#1084: mounted, retail strafed at about 7.5 yalms/s, twice the on-foot strafe, as the run is doubled.</summary>
        [Fact]
        public void LocomotionController_StrafesMountedAtTwiceTheOnFootStrafe()
        {
            var world = new WorldState();
            var local = new LocalPlayerState { ServerId = 0x01000001 };
            var entity = new PlayerEntity(0x01000001, 1) { SpeedBase = 50 };
            world.UpsertEntity(entity);
            var input = new InputState();
            var profile = InputProfile.CreateCompact();
            profile.Bind(InputAction.StrafeRight, new InputChord(GordianKey.X));
            var controller = new PlayerLocomotionController(input, profile, world, local);
            local.UpdateFromCharStatus(new S2C_0x037_CharStatus(CharStatus(5, 0, 1, 40)));

            input.SetKeyDown(GordianKey.X);
            controller.Update(TimeSpan.FromSeconds(1.0));

            Assert.Equal(PlayerLocomotionController.StrafeSpeedYalms * 2f, new Vector2(entity.Position.X, entity.Position.Z).Length(), 2);
        }

        [Fact]
        public void Classifier_AMountedWalkIsAWalk()
        {
            var entity = new PlayerEntity(0x01000001, 1) { Hpp = 100, SpeedBase = 50, Speed = 40, Mount = MountAppearance.FromWire(5, 0, 1) };
            Assert.Equal(Gordian.Core.Animation.AnimationCategory.Walk, Gordian.Engine.Animation.AnimationStateClassifier.Classify(entity, false, isLocalPlayer: true));
            entity.Speed = 80;
            Assert.Equal(Gordian.Core.Animation.AnimationCategory.Run, Gordian.Engine.Animation.AnimationStateClassifier.Classify(entity, false, isLocalPlayer: true));
        }

        // ---- Models ----

        [Fact]
        public void MountFiles_FollowTheMountIdExceptTheChocobo()
        {
            Assert.Equal(-1, MountModels.MountFileId(0));
            Assert.Equal(-1, MountModels.MountFileId(MountAppearance.NobleChocoboId));
            Assert.Equal(102706, MountModels.MountFileId(1));
            Assert.Equal(102743, MountModels.MountFileId(38));
            Assert.Equal((Path.Combine("ROM", "90", "14.DAT"), Path.Combine("ROM", "90", "16.DAT")), MountModels.RiderPackPaths(CharacterRace.HumeMale));
            Assert.Equal(MountModels.RiderPackPaths(CharacterRace.TaruMale), MountModels.RiderPackPaths(CharacterRace.TaruFemale));
            Assert.Equal(Path.Combine("ROM", "90", "50.DAT"), MountModels.RiderPackPaths(CharacterRace.Galka).Motions);
            Assert.Equal(string.Empty, MountModels.RiderPackPaths(CharacterRace.GirlChild).Motions);
        }

        [Fact]
        public void ChocoboParts_TheSaddledBodyAndAPersonalChocobosColourAndTraits()
        {
            // File ids: body, feet, head, tail, armour (55297 = ROM/169/12 ... 55325 = ROM/188/68, the empty armour file).
            var rental = MountAppearance.FromWire(5, 0, 1, 0xFFFFFFFF); // a rental ignores the properties
            Assert.Equal(new[] { 55297, 55305, 55313, 55321, 55325 }, PartFileIds(MountModels.ChocoboLook.Of(rental)));
            // Personal, blue (colour 2 in bits 9-11), large beak (bit 0) and full tail (bit 6).
            var blue = MountAppearance.FromWire(5, 0, 2, (2u << 9) | 1u | (1u << 6));
            Assert.Equal(MountModels.ChocoboColor.Blue, MountModels.ChocoboColorOf(blue));
            Assert.Equal(new[] { 55365, 55373, 55382, 55390, 55393 }, PartFileIds(MountModels.ChocoboLook.Of(blue)));
            var green = MountAppearance.FromWire(5, 0, 2, 4u << 9);
            Assert.Equal(new[] { 55433, 55441, 55449, 55457, 55461 }, PartFileIds(MountModels.ChocoboLook.Of(green)));
            Assert.NotEqual(MountModels.CacheKey(rental), MountModels.CacheKey(blue));
            Assert.Equal(MountModels.CacheKey(rental), MountModels.CacheKey(MountAppearance.FromWire(5, 34, 4)));
        }

        /// <summary>
        /// An NPC chocobo's look (#716): race 32 + colour, hands the tail and legs the armour. Bastok Markets [S] 0x010571DC
        /// (blue, legs 1) wears the barding (ROM/188/69); a value past its part's block reads as 0.
        /// </summary>
        [Fact]
        public void ChocoboLook_FromALook_RaceIsTheColour_HandsTheTail_LegsTheArmour()
        {
            Assert.False(MountModels.ChocoboLook.TryOf(Key(31, 0, 0, 0, 0, 0), out _));
            Assert.False(MountModels.ChocoboLook.TryOf(Key(37, 0, 0, 0, 0, 0), out _));
            Assert.True(MountModels.ChocoboLook.TryOf(Key(34, 0, 0, 0, 1, 0), out var armoured));
            Assert.Equal(new MountModels.ChocoboLook(MountModels.ChocoboColor.Blue, 0, 0, 0, 0, 1), armoured);
            Assert.Equal(new[] { 55365, 55373, 55381, 55389, 55394 }, PartFileIds(armoured));

            Assert.True(MountModels.ChocoboLook.TryOf(Key(32, head: 1, body: 1, hands: 1, legs: 0, feet: 1), out var raised));
            Assert.Equal(new[] { 55298, 55306, 55314, 55322, 55325 }, PartFileIds(raised));

            Assert.True(MountModels.ChocoboLook.TryOf(Key(36, 0, 9, 0, 4, 0), out var outOfRange));
            Assert.Equal(new[] { 55433, 55441, 55449, 55457, 55461 }, PartFileIds(outOfRange));
        }

        /// <summary>
        /// <see cref="MountModels.LoadChocobo"/> reads the chocobo skeleton by path and each part by its file id (#716); without
        /// the skeleton it reads no part and gives no model, and with one it asks for exactly the look's five parts.
        /// </summary>
        [Fact]
        public void LoadChocobo_ReadsTheSkeletonThenTheLooksFiveParts()
        {
            Assert.True(MountModels.ChocoboLook.TryOf(Key(34, head: 1, body: 0, hands: 0, legs: 1, feet: 0), out var look));
            var asked = new List<int>();
            Assert.Null(MountModels.LoadChocobo(look, "test", _ => null, id => { asked.Add(id); return null; }));
            Assert.Empty(asked);

            var paths = new List<string>();
            MountModels.LoadChocobo(look, "test", path => { paths.Add(path); return new byte[64]; }, id => { asked.Add(id); return null; });
            Assert.Equal(new[] { MountModels.ChocoboSkeletonPath }, paths);
            Assert.Equal(new[] { 55365, 55373, 55382, 55389, 55394 }, asked);
        }

        /// <summary>A look key of race <paramref name="race"/> with those gear slots, face and weapons 0.</summary>
        private static ResourceManager.CharacterLookKey Key(int race, int head, int body, int hands, int legs, int feet) =>
            new((CharacterRace)race, 0, (ushort)head, (ushort)body, (ushort)hands, (ushort)legs, (ushort)feet, 0, 0, 0);

        /// <summary>The part file ids <see cref="MountModels.LoadChocobo"/> asks for, in order, given a skeleton.</summary>
        private static int[] PartFileIds(MountModels.ChocoboLook look)
        {
            var asked = new List<int>();
            MountModels.LoadChocobo(look, "test", _ => new byte[64], id => { asked.Add(id); return null; });
            return asked.ToArray();
        }

        private static ResourceManager? Retail()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            return rm;
        }

        /// <summary>The retail chocobo (race model and parts) and raptor (file 102706) load with an idle under <c>idl</c>.</summary>
        [Fact]
        public void RetailMounts_LoadWithTheirMotions()
        {
            var rm = Retail();
            if (rm == null) return;
            Assert.True(rm.TryLoadMountModel(MountAppearance.FromWire(5, 0, 1), out var chocobo));
            Assert.Equal(58, chocobo!.Skeleton!.Count);
            Assert.Contains(chocobo.Textures.Keys, t => t.Contains("kura", StringComparison.OrdinalIgnoreCase)); // the saddle
            Assert.Same(chocobo.Animations["chi"], chocobo.Animations["idl"]);
            Assert.Contains("run", chocobo.Animations.Keys);

            Assert.True(rm.TryLoadMountModel(MountAppearance.FromWire(85, 2, 2), out var raptor));
            Assert.Equal(76, raptor!.Skeleton!.Count);
            Assert.Contains(raptor.Textures.Keys, t => t.Contains("wy", StringComparison.OrdinalIgnoreCase));
            Assert.Same(raptor.Animations["chi"], raptor.Animations["idl"]);
            Assert.True(rm.TryLoadMountModel(MountAppearance.FromWire(85, 2, 2), out var again));
            Assert.Same(raptor, again);
        }

        /// <summary>
        /// An NPC chocobo (#716): Bastok Markets [S]'s blue chocobo in barding (look 34, legs 1) is the chocobo race with the
        /// armour's texture, not a character, so it is drawn at its info scale (GraphSize 1: 1.25).
        /// </summary>
        [Fact]
        public void RetailNpcChocobo_IsTheChocoboModelWithItsParts()
        {
            var rm = Retail();
            if (rm == null) return;
            var npc = new WorldEntity(0x010571DC, 476, EntityType.Npc);
            npc.Appearance.CopyFrom(new ushort[] { 34 << 8, 0, 0, 0, 1, 0, 0, 0, 0 });
            Assert.True(rm.TryLoadEntityModel(npc, out var model));
            Assert.Equal(58, model!.Skeleton!.Count);
            Assert.False(model.IsCharacter);
            Assert.Contains(model.Textures.Keys, t => t.Contains("choa", StringComparison.OrdinalIgnoreCase)); // the barding
            Assert.Same(model.Animations["chi"], model.Animations["idl"]);
            Assert.Equal(1.25f, model.SizeScaleFor(1), 3);
        }

        /// <summary>
        /// Every race's rider plays its riding pack: <c>idl</c> is the seated <c>chi</c>, which lifts the hips at least 0.4 yalms
        /// over the standing idle (Hume male 1.05 to 1.78), on the character's own meshes.
        /// </summary>
        [Theory]
        [InlineData(CharacterRace.HumeMale)]
        [InlineData(CharacterRace.HumeFemale)]
        [InlineData(CharacterRace.ElvaanMale)]
        [InlineData(CharacterRace.ElvaanFemale)]
        [InlineData(CharacterRace.TaruMale)]
        [InlineData(CharacterRace.Mithra)]
        [InlineData(CharacterRace.Galka)]
        public void RetailRiders_SitOnTheirRidingPack(CharacterRace race)
        {
            var rm = Retail();
            if (rm == null) return;
            var character = EntityModelLoader.AssembleCharacter(race, 1, new ushort[9], rm.LoadDatBytes, rm.LoadDatBytesByFileId)!;
            Assert.True(rm.TryGetRiderModel(character, race, out var rider));
            Assert.Same(rider!.Animations["chi"], rider.Animations["idl"]);
            Assert.Same(character.AnimatedMeshGroups[0], rider.AnimatedMeshGroups[0]);
            Assert.Contains("coff", rider.MotionRoutines.Keys);
            Assert.True(rm.TryGetRiderModel(character, race, out var again));
            Assert.Same(rider, again);
            var skeleton = character.Skeleton!;
            float Hips(Gordian.Core.Resources.Models.AnimationClip clip) =>
                -Gordian.Core.Resources.Graphics.SkeletonPoseEvaluator.EvaluatePose(skeleton, clip, 0f, true).Translations[2].Y;
            Assert.True(Hips(rider.Animations["idl"]) - Hips(character.Animations["idl"]) > 0.4f,
                $"{race}: seated hips {Hips(rider.Animations["idl"]):F2} vs standing {Hips(character.Animations["idl"]):F2}");
        }

        public static TheoryData<CharacterRace, float> RaceScales => new()
        {
            { CharacterRace.HumeMale, 1f }, { CharacterRace.HumeFemale, 1f }, { CharacterRace.ElvaanMale, 1.25f },
            { CharacterRace.ElvaanFemale, 1.25f }, { CharacterRace.TaruMale, 1f }, { CharacterRace.TaruFemale, 1f },
            { CharacterRace.Mithra, 1f }, { CharacterRace.Galka, 1.25f },
        };

        /// <summary>
        /// #768: the chocobo is drawn at its <c>info</c> size for the rider's mount size class (100, or 125 for the Elvaan and
        /// Galka; retail on local LSB, 2026-12-02), and each race's riding pack sits on it as authored: through <c>chi</c>,
        /// <c>run</c> and <c>wlk</c> the rider's seat (reference 107) stays 0.12-0.27 over the chocobo's seat (reference 1) and
        /// 0.21-0.46 ahead of it, in the chocobo's units. So the pack carries the chocobo's bob, which another mount's seat replaces.
        /// </summary>
        [Theory]
        [MemberData(nameof(RaceScales))]
        public void RetailRidingPacks_SitOnTheChocoboAtItsSizeForTheRace(CharacterRace race, float expectedScale)
        {
            var rm = Retail();
            if (rm == null) return;
            Assert.True(rm.TryLoadMountModel(MountAppearance.FromWire(5, 0, 1), out var chocobo));
            var character = EntityModelLoader.AssembleCharacter(race, 1, new ushort[9], rm.LoadDatBytes, rm.LoadDatBytesByFileId)!;
            Assert.True(rm.TryGetRiderModel(character, race, out var rider));
            Assert.Equal(character.MountSizeClass, rider!.MountSizeClass);
            float scale = MountModels.MountScale(chocobo!, character);
            Assert.Equal(expectedScale, scale, 3);
            foreach (var name in new[] { "chi", "run", "wlk" })
            {
                var clip = rider.Animations[name];
                for (int i = 0; i < 6; i++)
                {
                    float t = i * clip.DurationSeconds / 6;
                    var pose = Gordian.Core.Resources.Graphics.SkeletonPoseEvaluator.EvaluatePose(character.Skeleton!, clip, t, true);
                    var riderSeat = MountModels.ReferencePoint(rider, pose, MountModels.RiderSeatReference);
                    var own = chocobo!.Animations.TryGetValue(clip.Name, out var c) ? c : chocobo.Animations["idl"];
                    var chocoboPose = Gordian.Core.Resources.Graphics.SkeletonPoseEvaluator.EvaluatePose(chocobo.Skeleton!, own, t, true);
                    var seat = MountModels.ReferencePoint(chocobo, chocoboPose, MountModels.ChocoboSeatReference) * scale;
                    Assert.InRange(-(riderSeat.Y - seat.Y) / scale, 0.10f, 0.30f);
                    Assert.InRange((riderSeat.X - seat.X) / scale, 0.18f, 0.48f);
                }
            }
        }

        private static MountSeating.RideData Ride(ResourceManager rm, byte mountId) =>
            rm.GetRideData(MountAppearance.FromWire(85, (byte)(mountId + 1), 1))!;

        /// <summary>
        /// #768: every mount is drawn at its own <c>info</c> size for the rider's mount size class: byte 10 under a Hume,
        /// Tarutaru or Mithra, byte 11 under an Elvaan or Galka, times the rider's draw scale. The raptor 85 / 100, the Magic
        /// Pot 50 / 50, the Beetle 130 / 130, the chocobo 100 / 125; Fenrir keeps its 60 under every rider (the maintainer's
        /// retail check, #768 review). Sizes here are as drawn, under a medium Hume (draw scale 1) and a medium Galka (0.96).
        /// The chocobo has no ride data (its riding pack seats the rider).
        /// </summary>
        [Fact]
        public void RetailMounts_TakeTheirInfoSizeForTheRidersClass()
        {
            var rm = Retail();
            if (rm == null) return;
            Assert.Null(rm.GetRideData(MountAppearance.FromWire(5, 0, 1)));
            var hume = EntityModelLoader.AssembleCharacter(CharacterRace.HumeMale, 1, new ushort[9], rm.LoadDatBytes, rm.LoadDatBytesByFileId)!;
            var galka = EntityModelLoader.AssembleCharacter(CharacterRace.Galka, 1, new ushort[9], rm.LoadDatBytes, rm.LoadDatBytesByFileId)!;
            const float HumeDraw = 1f, GalkaDraw = 0.96f;
            void Drawn(MountAppearance mount, float underHume, float underGalka)
            {
                Assert.True(rm.TryLoadMountModel(mount, out var model));
                Assert.Equal(underHume, HumeDraw * MountModels.MountScale(mount, model!, hume, HumeDraw), 3);
                Assert.Equal(underGalka, GalkaDraw * MountModels.MountScale(mount, model!, galka, GalkaDraw), 3);
            }
            MountAppearance Mount(byte mountId) => MountAppearance.FromWire(85, (byte)(mountId + 1), 1);
            Drawn(MountAppearance.FromWire(5, 0, 1), 1f, 1.2f); // chocobo
            Drawn(Mount(1), 0.85f, 0.96f); // raptor
            Drawn(Mount(9), 0.6f, 0.6f); // Fenrir, one size
            Drawn(Mount(12), 0.5f, 0.48f); // Magic Pot
            Drawn(Mount(10), 1.3f, 1.248f); // Beetle
        }

        /// <summary>
        /// Round 5: the <c>moun</c> section's bytes 8-15 are each race's pose: the raptor and Fenrir straddle (6), the Magic Pot's
        /// riders stand (5, image-26.png), the Spectral Chair's sit (3); the tiger differs by race.
        /// </summary>
        [Fact]
        public void RetailRideData_PosePerRace()
        {
            var rm = Retail();
            if (rm == null) return;
            Assert.All(Enum.GetValues<CharacterRace>().Where(r => r is >= CharacterRace.HumeMale and <= CharacterRace.Galka),
                race =>
                {
                    Assert.Equal(6, Ride(rm, 1).PoseFor(race));
                    Assert.Equal(6, Ride(rm, 9).PoseFor(race));
                    Assert.Equal(5, Ride(rm, 12).PoseFor(race));
                    Assert.Equal(3, Ride(rm, 17).PoseFor(race));
                });
            var tiger = Ride(rm, 2);
            Assert.Equal(new byte[] { 6, 3, 6, 3, 3, 3, 3, 6 }, new[] { CharacterRace.HumeMale, CharacterRace.HumeFemale, CharacterRace.ElvaanMale,
                CharacterRace.ElvaanFemale, CharacterRace.TaruMale, CharacterRace.TaruFemale, CharacterRace.Mithra, CharacterRace.Galka }
                .Select(tiger.PoseFor).ToArray());
        }

        [Fact]
        public void RideData_ReadsThePosesAndTurns()
        {
            // An "info" section (16-byte header + body) with scales 85 / 100 / 115 / 140 at bytes 10-13, then a "moun" one with
            // poses 6 3 6 3 3 3 3 6 at bytes 8-15. The ride data is the moun section; the size is the model's own info.
            var dat = new byte[64];
            void Section(int at, string id)
            {
                System.Text.Encoding.ASCII.GetBytes(id).CopyTo(dat, at);
                BinaryPrimitives.WriteUInt32LittleEndian(dat.AsSpan(at + 4), 0x45 | ((32u / 16) << 7));
            }
            Section(0, "info");
            new byte[] { 85, 100, 115, 140 }.CopyTo(dat, 16 + 10);
            Section(32, "moun");
            new byte[] { 6, 3, 6, 3, 3, 3, 3, 6 }.CopyTo(dat, 48 + 8);
            dat[48 + 1] = 0xEC; // Hume female -20
            var data = MountSeating.Read(dat)!;
            Assert.Equal(0f, data.YawFor(CharacterRace.HumeMale));
            Assert.Equal(-20 * MathF.PI * 2f / 256f, data.YawFor(CharacterRace.HumeFemale), 5);
            Assert.Equal(3, data.PoseFor(CharacterRace.Mithra));
            Assert.Null(MountSeating.Read(new byte[8]));
            Assert.Null(MountSeating.Read(dat.AsSpan(0, 32))); // the info section alone: no ride data
            Assert.Equal(48, MountSeating.SeatReference(CharacterRace.HumeMale));
            Assert.Equal(55, MountSeating.SeatReference(CharacterRace.Galka));
        }

        /// <summary>
        /// Round 5: every mount carries one seat reference per race (r48 Hume male ... r55 Galka) where the rider's hips go: on
        /// the raptor's back at one height for every race, on Fenrir's mid-back behind its hip joint (where round 3 had to move
        /// the seat by hand), over the Magic Pot's lid by each race's standing hip height (the Tarutaru's lowest).
        /// </summary>
        [Fact]
        public void RetailMounts_CarryAPerRaceSeat()
        {
            var rm = Retail();
            if (rm == null) return;
            System.Numerics.Vector3 Seat(byte mountId, CharacterRace race)
            {
                Assert.True(rm.TryLoadMountModel(MountAppearance.FromWire(85, (byte)(mountId + 1), 1), out var model));
                Assert.True(MountModels.HasReference(model!, MountSeating.SeatReference(race)));
                var pose = Gordian.Core.Resources.Graphics.SkeletonPoseEvaluator.EvaluatePose(model!.Skeleton!, model.Animations["idl"], 0f, true);
                return MountModels.ReferencePoint(model, pose, MountSeating.SeatReference(race));
            }
            Assert.InRange(-Seat(1, CharacterRace.HumeMale).Y, 1.40f, 1.55f);
            Assert.InRange(-Seat(1, CharacterRace.Galka).Y, 1.40f, 1.55f);
            Assert.InRange(Seat(9, CharacterRace.Galka).X, -0.9f, -0.4f);
            Assert.True(-Seat(12, CharacterRace.TaruMale).Y < -Seat(12, CharacterRace.HumeMale).Y - 1f);
        }

        /// <summary>
        /// Round 9: a straddling rider's name plate rises with its seated head. The Tarutaru's head rises most (its standing head
        /// is lowest), so a share of the seat height could not suit it and the tall races at once.
        /// </summary>
        [Fact]
        public void RetailRiders_HeadRiseMostForTheTarutaru()
        {
            var rm = Retail();
            if (rm == null) return;
            float Rise(CharacterRace race)
            {
                var ch = EntityModelLoader.AssembleCharacter(race, 1, new ushort[9], rm.LoadDatBytes, rm.LoadDatBytesByFileId)!;
                Assert.True(rm.TryGetRiderModel(ch, race, out var rider));
                return rm.GetRiderHeadRise(rider!);
            }
            float hume = Rise(CharacterRace.HumeMale), taru = Rise(CharacterRace.TaruMale), galka = Rise(CharacterRace.Galka);
            Assert.InRange(hume, 0.65f, 0.8f);
            Assert.InRange(galka, 1.05f, 1.25f);
            Assert.InRange(taru, 1.3f, 1.5f);
        }

        /// <summary>
        /// Round 8: <c>moun</c> bytes 0-7 turn the rider, in 256ths of a turn. The tiger seats its chair-pose women sidesaddle
        /// (64, a quarter turn); the Morbol turns the Hume female slightly left (-20); the raptor turns no one.
        /// </summary>
        [Fact]
        public void RetailRideData_TurnsTheRiderPerRace()
        {
            var rm = Retail();
            if (rm == null) return;
            Assert.Equal(MathF.PI / 2f, Ride(rm, 2).YawFor(CharacterRace.HumeFemale), 3);
            Assert.Equal(0f, Ride(rm, 2).YawFor(CharacterRace.HumeMale));
            Assert.Equal(-20 * MathF.PI * 2f / 256f, Ride(rm, 7).YawFor(CharacterRace.HumeFemale), 3);
            Assert.All(Enum.GetValues<CharacterRace>().Where(r => r is >= CharacterRace.HumeMale and <= CharacterRace.Galka),
                race => Assert.Equal(0f, Ride(rm, 1).YawFor(race)));
        }

        /// <summary>
        /// The mount rider packs (<c>ROM/351/61</c> + 3 per race) carry the poses: standing (5) puts a Mithra's hips at its
        /// standing height; its own seat (reference 107) is just under them (round 6).
        /// </summary>
        [Fact]
        public void RetailPoseRiders_HoldTheMountsPose()
        {
            var rm = Retail();
            if (rm == null) return;
            var mithra = EntityModelLoader.AssembleCharacter(CharacterRace.Mithra, 1, new ushort[9], rm.LoadDatBytes, rm.LoadDatBytesByFileId)!;
            Assert.True(rm.TryGetPoseRiderModel(mithra, CharacterRace.Mithra, 5, out var standing));
            Assert.InRange(-rm.GetRiderSeat(standing!).Y, 0.8f, 0.95f); // its reference 107, 0.11 under the hips at 0.99
            Assert.True(rm.TryGetPoseRiderModel(mithra, CharacterRace.Mithra, 6, out var straddling));
            Assert.InRange(-rm.GetRiderSeat(straddling!).Y, 1.6f, 1.7f); // the chocobo pack's straddle: hips at 1.75
            Assert.Same(standing, rm.TryGetPoseRiderModel(mithra, CharacterRace.Mithra, 5, out var again) ? again : null);
            Assert.Equal((System.IO.Path.Combine("ROM", "351", "79.DAT"), System.IO.Path.Combine("ROM", "351", "80.DAT")), MountSeating.PackPaths(CharacterRace.Galka));
        }

        /// <summary>Of the retail mounts only Fenrir (id 9) carries a blur aura (Section 0x5E), drawn as on the avatar.</summary>
        [Fact]
        public void RetailFenrirMount_HasItsBlurAura()
        {
            var rm = Retail();
            if (rm == null) return;
            Assert.True(rm.TryLoadMountModel(MountAppearance.FromWire(85, 10, 3), out var fenrir));
            Assert.NotNull(fenrir!.BlurAura);
            Assert.True(rm.TryLoadMountModel(MountAppearance.FromWire(85, 2, 2), out var raptor));
            Assert.Null(raptor!.BlurAura);
        }

        // ---- Mount list ----

        [Fact]
        public void MountRows_NamedOwnedMountsInIdOrder_WithTheSharedRecast()
        {
            var names = new Dictionary<int, string> { [0] = "Chocobo", [1] = "Raptor", [30] = "Red Raptor" };
            var rows = StockUiActionMenu.MountRows(new[] { 0, 1, 30, 63 }, id => names.GetValueOrDefault(id), id => $"help {id}",
                TimeSpan.FromSeconds(30), 1000);
            Assert.Equal(new[] { "Chocobo", "Raptor", "Red Raptor" }, rows.Select(r => r.Name)); // 63 has no name
            Assert.All(rows, r => Assert.Equal(StockUiActionType.Mount, r.Type));
            Assert.All(rows, r => Assert.Null(r.GreyedReason));
            Assert.Equal("help 30", rows[2].Help);
            // The paws of magico2w (#361): the chocobo's yellow one, the beige one for the others.
            Assert.Equal(new[] { 1086, 1087, 1087 }, rows.Select(r => r.Icon));
            Assert.True(rows[0].RecastEndsAt > 1000);
            Assert.Equal(0, StockUiActionMenu.MountRows(new[] { 1 }, id => names.GetValueOrDefault(id), _ => null, TimeSpan.Zero, 5)[0].RecastEndsAt);
        }

        // ---- Mounted command menu and Dismount ----

        private static StockUiTargetContext Self(bool mounted, bool canDig = false, bool treasure = false) =>
            new(StockUiTargetKind.Self, 0x01000001, "Me", HasTreasure: treasure, Mounted: mounted, CanDig: canDig);

        [Fact]
        public void MountedCommandMenu_ChatDigDismount()
        {
            Assert.Equal(new[] { "Chat", "Dig", "Dismount" }, StockUiCommandMenu.Compose(Self(true, canDig: true)).Select(r => r.Label.Text));
            Assert.Equal(new[] { "Chat", "Dismount" }, StockUiCommandMenu.Compose(Self(true)).Select(r => r.Label.Text));
            Assert.Equal(new[] { "Chat", "Dig", "Treasure", "Dismount" },
                StockUiCommandMenu.Compose(Self(true, canDig: true, treasure: true)).Select(r => r.Label.Text));
            Assert.Equal(("choconor", 4), (StockUiCommandMenu.Dismount.Menu, StockUiCommandMenu.Dismount.Button));
            Assert.Equal(("choconor", 2), (StockUiCommandMenu.Dig.Menu, StockUiCommandMenu.Dig.Button));
            Assert.Equal(StockUiMenuCommand.Dismount, StockUiCommandMenu.Compose(Self(true))[1].Entry.Command);
            // Any target, while mounted (PROVISIONAL for monsters).
            Assert.Equal(new[] { "Chat", "Dismount" },
                StockUiCommandMenu.Compose(new StockUiTargetContext(StockUiTargetKind.Monster, 2, "Hare", Mounted: true)).Select(r => r.Label.Text));
        }

        [Fact]
        public async Task Dismount_AsksThenGetsOff_AndTheMenuShowsTheListOnFoot()
        {
            var menus = new StockUiMenuController { Library = StockUiMenuControllerTests.SyntheticLibrary() };
            var commands = new List<StockUiMenuCommand>();
            menus.TargetCommand = (command, _) =>
            {
                lock (commands) commands.Add(command);
                return Task.FromResult(PlayerActionResult.Ok("Dismounted."));
            };
            Assert.True(menus.OpenCommandMenu(Self(true, canDig: true)));
            menus.Move(InputAction.MenuUp); // the ring: Dismount, the third row
            Assert.Equal(3, menus.Top!.SelectedButtonId);
            menus.Activate();
            var prompt = menus.Top!;
            Assert.True(prompt.IsPrompt);
            Assert.Equal((StockUiMenuEntries.MessageYesNoMenu, StockUiMenuController.DismountQuestion, 1), (prompt.Name, prompt.Message, prompt.SelectedButtonId));
            menus.Activate(); // Yes
            for (int i = 0; i < 200 && (menus.Top is not { IsCommandMenu: true } m || m.Target?.Mounted != false); i++)
            {
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }
            lock (commands) Assert.Equal(new[] { StockUiMenuCommand.Dismount }, commands);
            var onFoot = menus.Top!;
            Assert.True(onFoot.IsCommandMenu);
            Assert.Equal(new[] { "Chat", "Magic", "Abilities", "Trust", "Items", "Trade", "Check" }, onFoot.CommandRows.Select(r => r.Label.Text));
            Assert.Equal(3, onFoot.SelectedButtonId); // Abilities, where Dismount was (retail capture)
        }

        [Fact]
        public async Task Dismount_No_LeavesTheMountedMenu()
        {
            var menus = new StockUiMenuController { Library = StockUiMenuControllerTests.SyntheticLibrary() };
            int sent = 0;
            menus.TargetCommand = (_, _) =>
            {
                sent++;
                return Task.FromResult(PlayerActionResult.Ok("Dismounted."));
            };
            Assert.True(menus.OpenCommandMenu(Self(true)));
            menus.Move(InputAction.MenuDown);
            menus.Activate();
            menus.Move(InputAction.MenuDown); // No (the synthetic comyn lists its buttons in a column)
            menus.Activate();
            await Task.Delay(50, TestContext.Current.CancellationToken);
            Assert.Equal(0, sent);
            Assert.Equal(new[] { "Chat", "Dismount" }, menus.Top!.CommandRows.Select(r => r.Label.Text));
        }

        // ---- Commands ----

        private sealed class Service
        {
            public readonly WorldState World = new();
            public readonly LocalPlayerState Local = new() { ServerId = 0x01000001 };
            public readonly List<byte[]> Sent = new();
            public readonly PlayerActionService Actions;
            public readonly ProgressionState Progression = new();

            public Service()
            {
                Task Capture(ReadOnlyMemory<byte> mem, bool urgent)
                {
                    lock (Sent) Sent.Add(mem.ToArray());
                    return Task.CompletedTask;
                }
                var profile = new SessionProfile();
                Actions = new PlayerActionService(profile, World, Local,
                    new CombatPacketModule(new CombatState(), Local, Capture), new ChatPacketModule(Capture),
                    new PartyPacketModule(new PartyState(), Capture), new EntityPacketModule(World, Local, Capture),
                    new LifecyclePacketModule(profile, Capture), Capture)
                {
                    ProgressionModule = new ProgressionPacketModule(Progression, Local, Capture, null),
                    MountName = id => id switch { 0 => "Chocobo", 1 => "Raptor", 2 => "Tiger", _ => null },
                };
                World.UpsertEntity(new PlayerEntity(0x01000001, 10) { Name = "Me" });
                var table = new byte[12];
                table[0] = 0b011; // Chocobo, Raptor
                Progression.UpdateMounts(new S2C_0x0AE_MountData(table));
            }

            public (CliActionId Action, uint Param) LastAction()
            {
                byte[] packet;
                lock (Sent) packet = Sent.Last(p => (BinaryPrimitives.ReadUInt16LittleEndian(p) & 0x1FF) == 0x01A);
                return ((CliActionId)BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(10)), BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(12)));
            }
        }

        [Fact]
        public async Task MountCommand_ByName_SendsTheClientMountId()
        {
            var s = new Service();
            var mount = await s.Actions.ExecuteCommandAsync("/mount raptor");
            Assert.True(mount.Success);
            Assert.Equal(string.Empty, mount.Message); // retail prints nothing (#1249)
            Assert.Equal((CliActionId.Mount, 1u), s.LastAction());
            Assert.False((await s.Actions.ExecuteCommandAsync("/mount Tiger")).Success); // not owned
            Assert.Equal(new[] { 0, 1 }, s.Actions.UnlockedMounts);
        }

        [Fact]
        public async Task DismountCommand_OnlyWhileMounted()
        {
            var s = new Service();
            Assert.False((await s.Actions.ExecuteCommandAsync("/dismount")).Success);
            s.Local.UpdateFromCharStatus(new S2C_0x037_CharStatus(CharStatus(85, 2, 2)));
            var dismount = await s.Actions.ExecuteCommandAsync("/dismount");
            Assert.True(dismount.Success);
            Assert.Equal(string.Empty, dismount.Message); // retail prints nothing (#1249)
            Assert.Equal((CliActionId.Dismount, 0u), s.LastAction());
            var mounted = await s.Actions.ExecuteCommandAsync("/mount raptor");
            Assert.Equal((false, PlayerActionService.MountedRefusalMessage), (mounted.Success, mounted.Message)); // retail's own line (#1249)
            // A name you don't own and /refa, with or without a Trust named, get the same line while mounted (the maintainer's review).
            foreach (string line in new[] { "/mount Foo", "/refa", "/refa all", "/refa foo" })
            {
                var refused = await s.Actions.ExecuteCommandAsync(line);
                Assert.Equal((PlayerActionResultKind.Warning, PlayerActionService.MountedRefusalMessage), (refused.Kind, refused.Message));
            }
        }

        [Fact]
        public void MountList_ListsTheOwnedMounts()
        {
            var s = new Service();
            static Gordian.Core.Resources.Ui.UiMenuDefinition Window(string name, int rows) => new()
            {
                Name = name,
                Frame = new Gordian.Core.Resources.Ui.UiMenuFrame { X = 16, Y = 96, Width = 182, Height = 200 },
                Buttons = Enumerable.Range(1, rows).Select(i => new Gordian.Core.Resources.Ui.UiMenuButton
                {
                    ButtonId = (short)i, X = 16, Y = (short)(4 + 16 * (i - 1)), Width = 132, Height = 16,
                    NavUp = (sbyte)Math.Max(1, i - 1), NavDown = (sbyte)Math.Min(rows, i + 1), NavLeft = (sbyte)i, NavRight = (sbyte)i,
                }).ToList(),
            };
            s.Actions.Menus.Library = Gordian.Core.Resources.Ui.UiResourceLibrary.FromDefinitions(new[]
            {
                Window(StockUiActionMenu.AbilityMenu, 6),
                Window(StockUiActionMenu.MountListMenu, 12),
            });
            var list = s.Actions.Menus.OpenActionList(StockUiActionList.Mounts, 0, null)!;
            Assert.Equal(StockUiActionMenu.MountListMenu, list.Name);
            Assert.Equal(new[] { "Chocobo", "Raptor" }, list.ActionRows.Select(r => r.Name));

            // Confirm on a mount calls it and closes the list, as retail does (#1249).
            s.Actions.Menus.Activate();
            Assert.Null(s.Actions.Menus.Top);
            Assert.Equal((CliActionId.Mount, 0u), s.LastAction());

            // Opened from Abilities, it goes back there with Mount still selected.
            var menus = s.Actions.Menus;
            Assert.True(menus.Open(StockUiActionMenu.AbilityMenu));
            for (int i = 0; i < 5; i++) menus.Move(InputAction.MenuDown); // Mount, button 6
            menus.Activate();
            Assert.Equal(StockUiActionList.Mounts, menus.Top!.ActionList);
            menus.Activate();
            Assert.Equal((StockUiActionMenu.AbilityMenu, 6), (menus.Top!.Name, menus.Top.SelectedButtonId));
            Assert.Equal((CliActionId.Mount, 0u), s.LastAction());
            menus.CloseAll();

            // Already mounted, with the mount recast still running: retail's mounted refusal in the error pink, not the recast
            // line, as typed /mount gives it, nothing sent, the list left open (the maintainer's review of #1249).
            var errors = new List<string>();
            var notices = new List<string>();
            s.Actions.Menus.ErrorPosted += errors.Add;
            s.Actions.Menus.NoticePosted += notices.Add;
            s.Local.UpdateFromCharStatus(new S2C_0x037_CharStatus(CharStatus(85, 2, 2)));
            var recast = new byte[256];
            BinaryPrimitives.WriteUInt32LittleEndian(recast.AsSpan(248, 4), 60);
            s.Actions.Combat!.UpdateRecasts(new S2C_0x119_AbilRecast(recast));
            int sent = s.Sent.Count;
            var again = s.Actions.Menus.OpenActionList(StockUiActionList.Mounts, 0, null);
            s.Actions.Menus.Activate();
            Assert.Same(again, s.Actions.Menus.Top); // the list stays open, as in retail
            Assert.Equal(new[] { PlayerActionService.MountedRefusalMessage }, errors);
            Assert.Empty(notices);
            Assert.Equal(sent, s.Sent.Count);
        }
    }
}
