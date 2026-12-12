// src/Gordian.App/Graphics/EntityRenderer.Mounts.cs
// Mounted players (#87): the rider plays its race's riding pack on its own meshes, and the mount is drawn as a second
// model at the same origin and heading. See Gordian.Core.Resources.MountModels for the data.
using System;
using System.Numerics;
using Gordian.Core.Animation;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;
using Gordian.Core.World;
using Gordian.Engine.Animation;
using NeoVeldrid;

namespace Gordian.App.Graphics
{
    public sealed partial class EntityRenderer
    {
        /// <summary>The mount's joint palette key: the rider's server id with the top bit set (no entity id uses it).</summary>
        private static uint MountPaletteKey(uint serverId) => MountModels.ActorKey(serverId);

        private static CharacterRace RaceOf(WorldEntity entity) => (CharacterRace)((entity.DrawnAppearance.FaceModel >> 8) & 0xFF);

        /// <summary>
        /// The model a mounted character is animated with (same meshes and GPU copy): on a chocobo its race's chocobo riding
        /// pack; on another mount the pose that mount gives its race (<see cref="MountSeating"/>, round 5: the Magic Pot's
        /// riders stand, the Spectral Chair's sit) from its race's mount rider pack. Else <paramref name="character"/> itself
        /// (on foot, a costume, a race without the packs).
        /// </summary>
        private static EntityModel RiderOrSelf(WorldEntity entity, in MountFrame frame, EntityModel character, ResourceManager? resources)
        {
            if (!frame.RiderSeated || resources == null || !character.IsCharacter || entity.DrawnAppearance.ModelId != 0) return character;
            var race = RaceOf(entity);
            if (!frame.Mount.RidesChocobo)
            {
                byte pose = resources.GetRideData(frame.Mount)?.PoseFor(race) ?? MountSeating.StraddlePose;
                if (resources.TryGetPoseRiderModel(character, race, pose, out var posed) && posed != null) return posed;
            }
            return resources.TryGetRiderModel(character, race, out var rider) && rider != null ? rider : character;
        }

        /// <summary>
        /// A mount prepared for this frame: its model and GPU copy, posed palette, scale, where the rider goes and how far the
        /// rider's name plate is raised.
        /// </summary>
        private readonly record struct MountRide(EntityModel Mount, GpuEntityModel Gpu, JointPaletteEntry Palette, uint Key, float Scale,
            Matrix4x4 RiderShift, float PlateLift, float ForwardYalms = 0f, float Alpha = 1f)
        {
            /// <summary>The mount's pose this frame (its anchor's, for the effects its routines start, #437).</summary>
            public SkeletonPoseEvaluator.EvaluatedPose Pose { get; init; }
        }

        /// <summary>
        /// How much higher a straddling rider's name plate sits over its head than on foot (#87 round 9, yalms). The plate rises
        /// with the seated head (<see cref="MountModels.SeatedHeadRise"/>) plus this. Rounds 2-8 raised it by a share of the
        /// seat's height, which can't suit every build: the Tarutaru's head rises most when seated, its standing head being
        /// lowest. Half the seat was a little low for the tall races (round 3); 0.8 of it was about 25% too high for them and
        /// still low for the Tarutaru (round 8 H44). With this margin, a Hume's plate rises 0.86, 25% under round 8's 1.15.
        /// </summary>
        private const float StraddlePlateMargin = 0.13f;

        /// <summary>
        /// Advances and poses the mount of a mounted entity (its own state, the rider's movement category) and works out the
        /// rider's place (#87, round 5, all from the mount's data, <see cref="MountSeating"/>):
        /// <list type="bullet">
        /// <item>Every mount is drawn at its own <c>info</c> size for the rider's mount size class (<see cref="MountModels.MountScale"/>,
        /// #768), within the rider's draw scale <paramref name="drawScale"/>; Fenrir at one size under every rider.</item>
        /// <item>On a chocobo the chocobo riding pack fits it as authored.</item>
        /// <item>On any other mount the rider holds the pose the mount gives its race, its seat on the race's seat reference
        /// (r48 + race) in the mount's current pose, so it bobs with the mount.</item>
        /// </list>
        /// Frees the mount's palette and returns null when the entity does not ride. <paramref name="frameSeconds"/> is the rider's
        /// own claim of the frame's time (<see cref="EntityAnimationState.ClaimFrameTime"/>): the mount advances by exactly what the
        /// rider does (#499). Each claiming its own share of the frame, at a different moment, gave them different times whenever
        /// the frame ran long, so the chocobo's gait and the rider's (the same lengths: <c>run</c> 0.8 s, <c>wlk</c> 1.07 s)
        /// drifted in and out of phase.
        /// </summary>
        private MountRide? PrepareMount(CommandList cl, WorldEntity entity, in MountFrame frame, EntityModel? character, ResourceManager? resources,
            bool engaged, bool isLocalPlayer, float frameSeconds, float drawScale)
        {
            uint key = MountPaletteKey(entity.ServerId);
            if (!frame.Mount.IsMounted || resources == null || !resources.TryLoadMountModel(frame.Mount, out var mount)
                || mount?.Skeleton is not { Count: > 0 })
            {
                _jointPaletteByEntity.TryRemove(key, out _);
                return null;
            }
            var gpuModel = GetOrUploadGpuModel(mount);
            if (gpuModel.Submeshes.Count == 0) return null;

            // A leaving mount plays its coff whatever its former rider does (#437).
            var category = frame.Departing ? AnimationCategory.Idle : AnimationStateClassifier.Classify(entity, engaged, isLocalPlayer);
            if (!entity.IsMotionStopped || entity.MountAnimation.CurrentClip == null)
            {
                entity.MountAnimation.Advance(frameSeconds, category, 0, mount);
            }
            var palette = _jointPaletteByEntity.GetOrAdd(key, NewJointPalette);
            palette.Set = UpdateJointPalette(mount, gpuModel.JointLimit, entity.MountAnimation, null, Vector2.Zero, null, palette.Poses, out var pose);
            var ride = PrepareRide(cl, entity, frame, character, resources, mount, gpuModel, palette, key, pose, drawScale);
            return ride is { } prepared ? prepared with { Pose = pose } : null;
        }

        private MountRide? PrepareRide(CommandList cl, WorldEntity entity, in MountFrame frame, EntityModel? character, ResourceManager resources,
            EntityModel mount, GpuEntityModel gpuModel, JointPaletteEntry palette, uint key, SkeletonPoseEvaluator.EvaluatedPose pose,
            float drawScale)
        {
            var rider = character != null ? RiderOrSelf(entity, frame, character, resources) : null;
            bool riding = rider != null && !ReferenceEquals(rider, character);
            var race = RaceOf(entity);
            // Every mount, the chocobo too, at its own info size for the rider's mount size class, within the rider's draw
            // scale (#768): the straddling pack sits on the chocobo at that size as authored. Fenrir keeps one size.
            float scale = MountModels.MountScale(frame.Mount, mount, character, drawScale);
            if (frame.Departing)
            {
                // Leaving after a dismount: at the rider's origin, run forward and faded by its coff; the rider is not moved.
                return new MountRide(mount, gpuModel, palette, key, scale, Matrix4x4.Identity, 0f, frame.ForwardYalms, frame.Alpha);
            }
            if (frame.Mount.RidesChocobo)
            {
                // The name plate: the rider's own overhead point raised with its seated head (round 9).
                float plate = riding ? resources.GetRiderHeadRise(rider!) + StraddlePlateMargin : 0f;
                return new MountRide(mount, gpuModel, palette, key, scale, Matrix4x4.Identity, plate);
            }

            var data = resources.GetRideData(frame.Mount);
            byte riderPose = data?.PoseFor(race) ?? MountSeating.StraddlePose;
            int seatReference = MountSeating.SeatReference(race);
            var seat = scale * (MountModels.HasReference(mount, seatReference)
                ? MountModels.ReferencePoint(mount, pose, seatReference)
                : MountModels.ReferencePoint(mount, pose, MountModels.ChocoboSeatReference));
            if (!riding) return new MountRide(mount, gpuModel, palette, key, scale, Matrix4x4.Identity, 0f);
            // Whatever the pose (a straddle, standing on the Magic Pot, a chair), the rider's own seat (its reference 107, just
            // under the hips) goes on the race's seat: the references sit just over the raptor's back at one height for every
            // race, and on the Magic Pot by each race's standing hip height over the lid. Model space is Y-down: heights are -Y.
            var riderSeat = resources.GetRiderSeat(rider!);
            var offset = seat - riderSeat;
            // The rider turns about its seat by the race's moun yaw (round 8: the tiger's sidesaddle, the Morbol's slight turn).
            // Model space is EntityRotMatrix's (X flipped about), so +Y here is clockwise from above in the world, like the heading.
            float yaw = data?.YawFor(race) ?? 0f;
            var shift = yaw == 0f ? Matrix4x4.CreateTranslation(offset)
                : Matrix4x4.CreateTranslation(-riderSeat) * Matrix4x4.CreateRotationY(yaw) * Matrix4x4.CreateTranslation(seat);
            // The name plate rides with the rider: raised by how far its origin moved, plus, for a straddle (whose origin is the
            // ground under a chocobo), by how far its head rises seated (round 9).
            float lift = -offset.Y + (riderPose == MountSeating.StraddlePose ? resources.GetRiderHeadRise(rider!) + StraddlePlateMargin : 0f);
            return new MountRide(mount, gpuModel, palette, key, scale, shift, lift);
        }

        /// <summary>
        /// The chair <c>/sitchair</c> draws under a seated player (#379, <see cref="ChairTransitions"/>), posed with its own idle
        /// and drawn as a mount is (<see cref="DrawMount"/>): at the entity's origin and heading, at the character's size, faded
        /// in and out by its routines. The character keeps its own origin; its race's chair pack seats it on the chair
        /// (<c>RestPosture</c>, <c>chi0</c>-<c>chi2</c>). Uses the mount's palette slot, as a mounted player sits in no chair.
        /// Null (freeing the palette) when no chair is shown.
        /// </summary>
        private MountRide? PrepareChair(CommandList cl, WorldEntity entity, in ChairFrame frame, ResourceManager? resources, float frameSeconds)
        {
            uint key = MountPaletteKey(entity.ServerId);
            if (!frame.IsShown || resources == null || !resources.TryLoadChairModel(frame.Chair, out var chair)
                || chair?.Skeleton is not { Count: > 0 })
            {
                _jointPaletteByEntity.TryRemove(key, out _);
                return null;
            }
            var gpuModel = GetOrUploadGpuModel(chair);
            if (gpuModel.Submeshes.Count == 0) return null;
            entity.MountAnimation.Advance(frameSeconds, AnimationCategory.Idle, 0, chair);
            var palette = _jointPaletteByEntity.GetOrAdd(key, NewJointPalette);
            palette.Set = UpdateJointPalette(chair, gpuModel.JointLimit, entity.MountAnimation, null, Vector2.Zero, null, palette.Poses, out var pose);
            return new MountRide(chair, gpuModel, palette, key, 1f, Matrix4x4.Identity, 0f, 0f, frame.Alpha) { Pose = pose };
        }

        /// <summary>
        /// Where a mount is drawn: at <paramref name="scale"/> through the entity's <paramref name="headingRot"/> (its size scale
        /// and heading) at <paramref name="pos"/>, and a mount leaving after a dismount <paramref name="forwardYalms"/> ahead
        /// along the heading (the model faces +X before its heading turn). Returns its model-to-display transform and origin.
        /// </summary>
        internal static (Matrix4x4 World, Vector3 Position) MountPlacement(float scale, float forwardYalms, in Matrix4x4 headingRot, Vector3 pos)
        {
            if (forwardYalms > 0f)
            {
                var forward = Vector3.TransformNormal(Vector3.UnitX, headingRot);
                if (forward.LengthSquared() > 1e-6f) pos += Vector3.Normalize(forward) * forwardYalms;
            }
            return (Matrix4x4.CreateScale(scale) * EntityRotMatrix * headingRot * Matrix4x4.CreateTranslation(pos), pos);
        }

        /// <summary>
        /// Draws a prepared mount at the entity's origin and heading, scaled for its rider, with event fades, its shadow and
        /// its blur aura (only Fenrir has one). Returns the draw calls made.
        /// </summary>
        private int DrawMount(CommandList cl, WorldEntity entity, in MountRide ride, in ZoneSceneUniform riderUniform,
            Matrix4x4 headingRot, Vector3 pos, bool faded, bool isLocalPlayer, float deltaSeconds)
        {
            var uniform = riderUniform;
            if (ride.Alpha <= 0f) return 0;
            (var world, pos) = MountPlacement(ride.Scale, ride.ForwardYalms, headingRot, pos);
            if (ride.Alpha < 1f)
            {
                // Its coff fades it out (op 0x29): drawn through the event fade path, as a fading rider is.
                float riderOpacity = faded ? 1f - riderUniform.SkyLayerParams.W : 1f;
                uniform.SkyLayerParams.W = 1f - (riderOpacity * ride.Alpha);
                faded = true;
            }
            uniform.World = world;
            var mountSet = SceneSet(uniform);
            cl.SetPipeline(faded ? _skinnedDepthPipeline : _skinnedPipeline);
            cl.SetGraphicsResourceSet(0, mountSet);
            cl.SetGraphicsResourceSet(2, ride.Palette.Set);
            int draws = DrawSubmeshes(cl, ride.Gpu, 0, uniform);
            // The mount's own anchor: the effects its routines start ride its joints (the chocobo's dig, #437).
            _actorAnchors[ride.Key] = new ActorAnchor(uniform.World, ride.Mount.Skeleton, ride.Pose);
            // The Fenrir mount carries an avatar's blur aura (Section 0x5E), drawn as on the avatar (#82).
            if (!faded && ride.Mount.BlurAura is { } aura) QueueBlurAura(uniform, ride.Palette.Set, ride.Gpu, 0, aura, ride.Key, ride.Pose);
            if (faded)
            {
                cl.SetPipeline(_skinnedFadePipeline);
                cl.SetGraphicsResourceSet(0, mountSet);
                cl.SetGraphicsResourceSet(2, ride.Palette.Set);
                draws += DrawSubmeshes(cl, ride.Gpu, 0, uniform);
            }
            else if (!entity.HidesShadow)
            {
                QueueShadow(uniform, ride.Palette.Set, ride.Gpu, 0, pos, isLocalPlayer, CursorHeight(ride.Mount) * ride.Scale, ride.Key, deltaSeconds);
            }
            return draws;
        }
    }
}
