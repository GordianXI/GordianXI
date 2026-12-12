// src/Gordian.Core/Resources/MountSeating.cs
using System;
using System.Collections.Generic;
using System.IO;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;

namespace Gordian.Core.Resources
{
    /// <summary>
    /// How big a mount is drawn under each race, how the rider sits on it and where (#87, round 5). All of it is in the
    /// mount's own model DAT, read from every retail mount (2026-10-23), except the rider's mount size class, which comes
    /// from its race DAT. **Beyond xi-tools / xi-model-viewer / XiPackets** except where noted.
    /// <list type="bullet">
    /// <item><b>Size per race</b>: Info section (0x45 <c>info</c>) bytes 10-13, as for any model; the rider's mount size class
    /// (race DAT byte 13: 0 for the Hume, Tarutaru and Mithra, 1 for the Elvaan and Galka) picks byte 10 or 11, and the
    /// rider's draw scale applies on top (#768, <see cref="MountModels.MountScale"/>); Fenrir keeps its 60 under every rider
    /// (<see cref="MountModels.FenrirMountId"/>). xi-model-viewer
    /// (https://github.com/vekien/xi-model-viewer) <c>ui/js/dat/inspect.js</c> names byte 10 "Scale" (after xim). The raptor
    /// carries 85 / 100 / 115 / 140, Fenrir 60 / 60 / 60 / 100, the chocobo race 100 / 125 / 100 / 100.</item>
    /// <item><b>Pose per race</b>: the second Info section (<c>moun</c>) bytes 8-15, one per race in the retail race order
    /// (Hume male, Hume female, Elvaan male, Elvaan female, Tarutaru male, Tarutaru female, Mithra, Galka): which of the mount
    /// rider pack's poses the rider holds. 6 straddles (the chocobo seat; the raptor, Fenrir and most others), 5 stands
    /// (the Magic Pot and Levitus, image-26.png), 3 sits as on a chair (the Spectral Chair, Moogle), 2 sits on the floor, 1
    /// kneels, 4 lies prone, 7 crouches. xi-model-viewer reads byte 10 of this section as a "pose type"; that it is one
    /// pose per race is Beyond xi-model-viewer. Bytes 0-7 are small signed per-race values (the tiger 0x40 for both female
    /// Elvaan, Hume female and Mithra; the morbol -20 for most) that are not decoded.</item>
    /// <item><b>Seat per race</b>: skeleton reference 48 + the race's index (r48 Hume male ... r55 Galka): where the rider
    /// sits, on the mount's body (the raptor's back, Fenrir's mid-back 0.5 behind its hip joint, the Magic Pot's lid).</item>
    /// <item><b>Rider poses</b>: the mount rider packs <c>ROM/351/61</c> + 3 per race (Hume male, Hume female, Elvaan male,
    /// Elvaan female, Tarutaru, Mithra, Galka; the next two files are waist parts), clips <c>{pose}hi</c> (idle),
    /// <c>{pose}lk</c>, <c>{pose}un</c>, <c>{pose}vb</c> for poses 1-7 plus the chocobo's <c>chi</c> set; each pose's four clips
    /// are as long as each other (the rider holds the pose; the mount's seat carries it). Pose 6 is the chocobo pack's
    /// straddle, authored with its origin on the ground under the chocobo at its size for the race (<see cref="MountModels.MountScale"/>);
    /// the other poses have it at the rider's feet or seat, on the support.</item>
    /// </list>
    /// </summary>
    public static class MountSeating
    {
        /// <summary>The first per-race seat reference (r48 Hume male ... r55 Galka).</summary>
        public const int FirstSeatReference = 48;

        /// <summary>The straddle pose (the chocobo pack's): its origin is on the ground under the chocobo.</summary>
        public const byte StraddlePose = 6;

        /// <summary>
        /// A mount's ride data: its rider pose per race (<c>moun</c> bytes 8-15) and the rider's turn per race (<c>moun</c>
        /// bytes 0-7, <see cref="YawFor"/>). Its size is the model's own <c>info</c> scales (<see cref="MountModels.MountScale"/>).
        /// </summary>
        public sealed record RideData(byte[] Poses, sbyte[] Yaws)
        {
            /// <summary>
            /// How far <paramref name="race"/>'s rider is turned on the mount about its seat, in radians clockwise seen from above
            /// (#87 round 8). <c>moun</c> bytes 0-7 are signed, in 256ths of a turn like the wire heading. Most mounts carry zeros.
            /// The tiger has 64 (a quarter turn, sidesaddle) only for the Hume female, Elvaan female and Mithra, which sit in its
            /// chair pose. The Bomb and Golden Bomb have 127, the nearest a signed byte gets to half a turn. The Morbol has -20
            /// for most races, so the Hume female turns slightly left, as in retail. *Inference* from the values; the sign is
            /// taken from the wire heading's clockwise convention.
            /// </summary>
            public float YawFor(CharacterRace race)
            {
                int index = CharacterEquipmentResolver.GetRetailRaceIndex(race);
                return index >= 0 && index < Yaws.Length ? Yaws[index] * (MathF.PI * 2f / 256f) : 0f;
            }

            /// <summary>The pose <paramref name="race"/> holds; the straddle when the mount does not say.</summary>
            public byte PoseFor(CharacterRace race)
            {
                int index = CharacterEquipmentResolver.GetRetailRaceIndex(race);
                return index >= 0 && index < Poses.Length && Poses[index] != 0 ? Poses[index] : StraddlePose;
            }
        }

        /// <summary>The seat reference of <paramref name="race"/> (48 + its retail race index); -1 for a race without one.</summary>
        public static int SeatReference(CharacterRace race)
        {
            int index = CharacterEquipmentResolver.GetRetailRaceIndex(race);
            return index < 0 ? -1 : FirstSeatReference + index;
        }

        /// <summary>Reads a mount model's ride data; null when it has no <c>moun</c> section (the chocobo race has none).</summary>
        public static RideData? Read(ReadOnlySpan<byte> dat)
        {
            int offset = EntityModelLoader.InfoOffset(dat, "moun", 16);
            if (offset < 0) return null;
            var body = dat.Slice(offset, 16);
            var yaws = new sbyte[8];
            for (int i = 0; i < 8; i++) yaws[i] = (sbyte)body[i];
            return new RideData(body.Slice(8, 8).ToArray(), yaws);
        }

        /// <summary>The race's mount rider pack: its motions and first waist part (<c>ROM/351/61</c> and <c>62</c> for Hume male).</summary>
        public static (string Motions, string Waist) PackPaths(CharacterRace race)
        {
            int pack = race switch
            {
                CharacterRace.HumeMale => 0,
                CharacterRace.HumeFemale => 1,
                CharacterRace.ElvaanMale => 2,
                CharacterRace.ElvaanFemale => 3,
                CharacterRace.TaruMale or CharacterRace.TaruFemale => 4,
                CharacterRace.Mithra => 5,
                CharacterRace.Galka => 6,
                _ => -1,
            };
            if (pack < 0) return (string.Empty, string.Empty);
            int file = 61 + pack * 3;
            return (Path.Combine("ROM", "351", $"{file}.DAT"), Path.Combine("ROM", "351", $"{file + 1}.DAT"));
        }

        /// <summary>The race's mount rider pack (body-region parts joined) and routines; null without it.</summary>
        public static (List<AnimationClip> Clips, List<RawMotionRoutine> Routines)? LoadPack(CharacterRace race, Func<string, byte[]?> datByPath)
        {
            var (motionsPath, waistPath) = PackPaths(race);
            if (motionsPath.Length == 0) return null;
            byte[]? motions = datByPath(motionsPath);
            if (motions == null || motions.Length == 0) return null;
            var parsed = EntityModelLoader.ParseDatContainer(motions, motionsPath);
            var clips = new List<AnimationClip>(parsed.Animations);
            byte[]? waist = datByPath(waistPath);
            if (waist != null && waist.Length > 0) clips.AddRange(EntityModelLoader.ParseDatContainer(waist, waistPath).Animations);
            return (EntityModelLoader.JoinBodyRegionParts(clips), parsed.Routines);
        }

        /// <summary>
        /// A pose's clips under the names the rider plays: <c>{pose}hi</c> as <c>chi</c> (its idle), <c>{pose}lk</c> as
        /// <c>wlk</c>, <c>{pose}un</c> as <c>run</c>, <c>{pose}vb</c> as <c>mvb</c>. Empty when the pack lacks the pose.
        /// </summary>
        public static List<AnimationClip> PoseClips(IReadOnlyList<AnimationClip> pack, byte pose)
        {
            var byName = new Dictionary<string, AnimationClip>(StringComparer.OrdinalIgnoreCase);
            foreach (var clip in pack) byName[clip.Name] = clip;
            var result = new List<AnimationClip>(4);
            foreach (var (suffix, name) in new[] { ("hi", "chi"), ("lk", "wlk"), ("un", "run"), ("vb", "mvb") })
            {
                if (!byName.TryGetValue($"{pose}{suffix}", out var clip)) continue;
                result.Add(new AnimationClip { Name = name, NumFrames = clip.NumFrames, KeyFrameDuration = clip.KeyFrameDuration, Tracks = clip.Tracks });
            }
            return result;
        }
    }
}
