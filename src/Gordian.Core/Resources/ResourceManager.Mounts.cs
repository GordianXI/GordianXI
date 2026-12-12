// src/Gordian.Core/Resources/ResourceManager.Mounts.cs
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;
using Gordian.Core.World;

namespace Gordian.Core.Resources
{
    public sealed partial class ResourceManager
    {
        private readonly ConcurrentDictionary<CharacterRace, (List<AnimationClip> Clips, List<RawMotionRoutine> Routines)?> _riderPacks = new();
        private readonly ConcurrentDictionary<CharacterRace, (List<AnimationClip> Clips, List<RawMotionRoutine> Routines)?> _mountPacks = new();
        private ConditionalWeakTable<EntityModel, EntityModel> _riders = new();
        private ConditionalWeakTable<EntityModel, ConcurrentDictionary<byte, EntityModel?>> _poseRiders = new();
        private readonly ConcurrentDictionary<string, MountSeating.RideData?> _rideData = new();
        private readonly ConcurrentDictionary<string, ActorEffectSet?> _mountEffects = new();

        /// <summary>
        /// The particle effects the mount's own DAT carries for its routines (#437), or null when it has none: the chocobo's
        /// dig (<c>ROM/169/11</c> <c>chor</c> starts <c>chov</c> / <c>cho0</c> / <c>cho1</c>, whose meshes and sprites are the
        /// shared <c>ROM/0/0</c> ones <c>hit4</c>, <c>hi11</c>, <c>hi16</c>). Every chocobo shares the race file; another mount
        /// its own model file. Cached per file, including mounts without effects.
        /// </summary>
        public ActorEffectSet? GetMountEffects(in MountAppearance mount)
        {
            if (!mount.IsMounted) return null;
            int fileId = mount.RidesChocobo ? -1 : MountModels.MountFileId(mount.MountId);
            string key = fileId < 0 ? MountModels.ChocoboSkeletonPath : fileId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return _mountEffects.GetOrAdd(key, k =>
            {
                byte[]? bytes = fileId < 0 ? LoadDatBytes(k) : LoadDatBytesByFileId(fileId);
                return bytes is { Length: > 0 } ? ActorEffectLoader.Load(bytes, GetSharedEffects(), fileId < 0 ? k : DecodedTexture.FileLabel(fileId)) : null;
            });
        }

        /// <summary>
        /// The model of the mount <paramref name="mount"/> rides (#87, <see cref="MountModels.LoadMount"/>), cached with the
        /// entity models; false when not mounted or the mount's files are missing. A missing model is cached too, so the
        /// renderer's every-frame call reads (and logs) its files once.
        /// </summary>
        public bool TryLoadMountModel(in MountAppearance mount, out EntityModel? model)
        {
            model = null;
            if (!mount.IsMounted) return false;
            string key = MountModels.CacheKey(mount);
            if (TryGetCachedModel(key, out model)) return model != null;
            model = MountModels.LoadMount(mount, LoadDatBytes, LoadDatBytesByFileId);
            CacheModel(key, model);
            return model != null;
        }

        /// <summary>
        /// The model of chair <paramref name="chair"/> (0-10) that <c>/sitchair</c> draws under the character (#379,
        /// <see cref="Gordian.Core.Animation.RestPosture.ChairFileId"/>), cached with the entity models; false when the file
        /// is missing.
        /// </summary>
        public bool TryLoadChairModel(int chair, out EntityModel? model)
        {
            model = null;
            if (chair < 0) return false;
            int fileId = Gordian.Core.Animation.RestPosture.ChairFileId(chair);
            string key = $"Chair_{fileId}";
            if (TryGetCachedModel(key, out model)) return true;
            if (LoadDatBytesByFileId(fileId) is not { Length: > 0 } dat) return false;
            model = EntityModelLoader.AssembleModel(dat, null, key, gearOcclusion: new GearOcclusion(), primarySource: DecodedTexture.FileLabel(fileId));
            CacheModel(key, model);
            return true;
        }

        /// <summary>
        /// <paramref name="character"/> seated on a chocobo: the same meshes playing its race's chocobo riding pack (#87,
        /// <see cref="MountModels.BuildRider"/>), built once per character model. False for a race without a pack.
        /// </summary>
        public bool TryGetRiderModel(EntityModel character, CharacterRace race, out EntityModel? rider)
        {
            var riders = _riders;
            if (riders.TryGetValue(character, out rider)) return true;
            var pack = _riderPacks.GetOrAdd(race, r => MountModels.LoadRiderPack(r, LoadDatBytes));
            if (pack is not { } loaded)
            {
                rider = null;
                return false;
            }
            rider = riders.GetValue(character, c => MountModels.BuildRider(c, loaded.Clips, loaded.Routines));
            return true;
        }

        /// <summary>
        /// <paramref name="character"/> holding mount rider pose <paramref name="pose"/> (#87, round 5,
        /// <see cref="MountSeating"/>): its race's mount rider pack's <c>{pose}hi</c> / <c>lk</c> / <c>un</c> / <c>vb</c> as its
        /// idle and locomotion, on its own meshes. Built once per character and pose; false without the pack or the pose.
        /// </summary>
        public bool TryGetPoseRiderModel(EntityModel character, CharacterRace race, byte pose, out EntityModel? rider)
        {
            var byPose = _poseRiders.GetValue(character, _ => new ConcurrentDictionary<byte, EntityModel?>());
            rider = byPose.GetOrAdd(pose, p =>
            {
                if (_mountPacks.GetOrAdd(race, r => MountSeating.LoadPack(r, LoadDatBytes)) is not { } pack) return null;
                var clips = MountSeating.PoseClips(pack.Clips, p);
                return clips.Count == 0 ? null : MountModels.BuildRider(character, clips, pack.Routines);
            });
            return rider != null;
        }

        /// <summary>A mount's ride data (pose and turn per race; #87 round 5, <see cref="MountSeating.Read"/>), read once per mount; null for the chocobo.</summary>
        public MountSeating.RideData? GetRideData(in MountAppearance mount)
        {
            if (!mount.IsMounted || mount.RidesChocobo) return null;
            var key = MountModels.CacheKey(mount);
            if (_rideData.TryGetValue(key, out var cached)) return cached;
            byte[]? dat = LoadDatBytesByFileId(MountModels.MountFileId(mount.MountId));
            var data = dat == null || dat.Length == 0 ? null : MountSeating.Read(dat);
            _rideData[key] = data;
            return data;
        }

        private ConditionalWeakTable<EntityModel, StrongBox<System.Numerics.Vector3>> _riderHips = new();

        /// <summary>Where <paramref name="rider"/>'s own seat is in its pose (#87 round 6, <see cref="MountModels.RiderSeat"/>), computed once per rider.</summary>
        public System.Numerics.Vector3 GetRiderSeat(EntityModel rider) =>
            _riderHips.GetValue(rider, r => new StrongBox<System.Numerics.Vector3>(MountModels.RiderSeat(r))).Value;

        private ConditionalWeakTable<EntityModel, StrongBox<float>> _riderHeadRise = new();

        /// <summary>How far <paramref name="rider"/>'s head is raised seated (#87 round 9, <see cref="MountModels.SeatedHeadRise"/>), computed once per rider.</summary>
        public float GetRiderHeadRise(EntityModel rider) =>
            _riderHeadRise.GetValue(rider, r => new StrongBox<float>(MountModels.SeatedHeadRise(r))).Value;

        /// <summary>Drops the riding packs and riders built from them (part of <see cref="ClearCache"/>).</summary>
        private void ClearMountCaches()
        {
            _riderPacks.Clear();
            _mountPacks.Clear();
            _rideData.Clear();
            _mountEffects.Clear();
            _riderHips = new ConditionalWeakTable<EntityModel, StrongBox<System.Numerics.Vector3>>();
            _riderHeadRise = new ConditionalWeakTable<EntityModel, StrongBox<float>>();
            _riders = new ConditionalWeakTable<EntityModel, EntityModel>();
            _poseRiders = new ConditionalWeakTable<EntityModel, ConcurrentDictionary<byte, EntityModel?>>();
        }
    }
}
