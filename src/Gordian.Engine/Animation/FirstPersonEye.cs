// src/Gordian.Engine/Animation/FirstPersonEye.cs
using System.Runtime.CompilerServices;
using Gordian.Core.Animation;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;

namespace Gordian.Engine.Animation
{
    /// <summary>
    /// The height of a character's eyes above its feet, where the first-person camera sits (#305), in yalms before the size
    /// scale. A player race model takes its race's height (<see cref="RaceHeightOf"/>), measured on retail (#933). Any other
    /// model reads it from its own skeleton in the first frame of its idle: the eyelid joints the blink clip
    /// (<see cref="FaceMotion.BlinkClip"/>) moves, averaged, else the head joint (<see cref="HeadLook.HeadJoint"/>). The
    /// fixed 1.3 used before suited no race: it sat at an Elvaan's chest and above a Tarutaru's head.
    /// </summary>
    public static class FirstPersonEye
    {
        private static readonly ConditionalWeakTable<EntityModel, StrongBox<float>> Cache = new();

        /// <summary>
        /// A player race's eye height (yalms above the feet, before the size scale), or null for any other race. Retail's
        /// first-person camera read back on local LSB (#933, 2026-12-11, West Sarutabaruta, flat ground, a medium-build
        /// tester of each race, three identical reads a second apart) and divided by the race's medium size (Hume and
        /// Elvaan 1.00, Tarutaru 0.87, Mithra 0.93, Galka 0.96): a small and a large Tarutaru read 0.749 and 0.840, the
        /// same height times 0.82 and 0.92. The skeleton's eyelids come within 0.05 of these for every race but Tarutaru, whose
        /// eye sits 0.2 above its eyelids (0.71), at no joint or reference of its skeleton.
        /// </summary>
        public static float? RaceHeightOf(CharacterRace race) => race switch
        {
            CharacterRace.HumeMale => 1.649f,
            CharacterRace.HumeFemale => 1.531f,
            CharacterRace.ElvaanMale => 1.904f,
            CharacterRace.ElvaanFemale => 1.795f,
            CharacterRace.TaruMale or CharacterRace.TaruFemale => 0.913f,
            CharacterRace.Mithra => 1.532f,
            CharacterRace.Galka => 2.095f,
            _ => null,
        };

        /// <summary>The eye height (yalms above the feet, before the size scale), or null for a model without a skeleton.</summary>
        public static float? HeightOf(EntityModel model)
        {
            if (RaceHeightOf(model.Race) is { } raceHeight) return raceHeight;
            if (Cache.TryGetValue(model, out var cached)) return cached.Value;
            if (model.Skeleton is not { Count: > 0 } skeleton) return null;

            var idle = NpcStanceResolver.ResolveTargetClip(model, AnimationCategory.Idle);
            var pose = idle != null
                ? SkeletonPoseEvaluator.EvaluatePose(skeleton, idle, 0f, loop: true)
                : SkeletonPoseEvaluator.ComputeBindPose(skeleton);

            float? height = null;
            if (model.Animations.TryGetValue(FaceMotion.BlinkClip, out var blink) && blink.Tracks.Count > 0)
            {
                float sum = 0f;
                int count = 0;
                foreach (int joint in blink.Tracks.Keys)
                {
                    if (joint < 0 || joint >= pose.Translations.Length) continue;
                    sum += -pose.Translations[joint].Y; // model space is Y-down
                    count++;
                }
                if (count > 0) height = sum / count;
            }
            if (height == null)
            {
                int head = HeadLook.HeadJoint(skeleton);
                if (head >= 0 && head < pose.Translations.Length) height = -pose.Translations[head].Y;
            }
            if (height is not > 0f) return null;

            Cache.AddOrUpdate(model, new StrongBox<float>(height.Value));
            return height;
        }
    }
}
