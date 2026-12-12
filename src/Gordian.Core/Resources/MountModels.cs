// src/Gordian.Core/Resources/MountModels.cs
using System;
using System.Collections.Generic;
using System.IO;
using Gordian.Core.Diagnostics;
using Gordian.Core.Resources.Containers;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;
using Gordian.Core.World;

namespace Gordian.Core.Resources
{
    /// <summary>
    /// The models a mounted player is drawn with (#87): the mount itself and the rider's riding motions. NPCs drawn as a
    /// chocobo (#716) use the same chocobo model (<see cref="ChocoboLook"/>).
    /// <list type="bullet">
    /// <item>A mount other than the chocobo is one model DAT at file id <see cref="MountFileBase"/> + its client mount id
    /// (xi-tools <c>docs/mounts/mechanism.md</c>, after xim <c>ActorMountEvent</c>). Checked on the retail files
    /// (2026-10-20): 102706 (id 1) is the blue-and-white raptor of the retail capture (texture <c>wy</c>, 76 joints), 102707
    /// (id 2) <c>tiger</c>, 102708 / 102709 (ids 3 / 4) <c>kani</c> (crabs), 102735 (id 30) <c>rap02</c> (the red raptor).
    /// 102705 (id 0) is byte-identical to 102706: the chocobo (id 0) is drawn from the chocobo race instead, and so is the
    /// Noble Chocobo (id 33, no file).</item>
    /// <item>The chocobo is the chocobo race: skeleton and motions <c>ROM/169/11</c> (58 joints, clips <c>chi</c> idle, <c>wlk</c>,
    /// <c>run</c>, <c>mvb</c>, <c>chh</c>, <c>ch1</c>; routines <c>chor</c>, <c>coff</c>, <c>cdam</c>) with a body, feet, head, tail
    /// and armour DAT per colour (xi-model-viewer / xi-tools <c>mv/lists/characters.json</c>, race "Mount: Chocobo";
    /// <see cref="LoadChocobo"/>). Each of the first four is a pair of files; the body's first one carries the saddle
    /// (textures <c>bdy_kura</c>, <c>kura</c>: <i>kura</i> = saddle), the second is bare. The second head / feet / tail (more
    /// vertices, textures <c>2head</c>, <c>2fot</c>, <c>2o</c>) are the large beak, large talons and full tail of a raised
    /// chocobo (seen on retail NPCs, #716). Inference: a personal chocobo has them by LandSandBoat
    /// <c>ChocoboCustomProperties</c> bits 0, 3, 6; the colour is bits 9-11 (yellow, black, blue, red, green: LandSandBoat
    /// <c>xi.chocoboRaising.color</c>).</item>
    /// <item>The rider plays its race's chocobo riding pack in folder 90 (xi-tools <c>characters.json</c> "Chocobo General":
    /// Hume male <c>ROM/90/14</c>, then every 6 files per race, the waist part 2 files on): clips <c>chi</c> (idle), <c>wlk</c>,
    /// <c>run</c>, <c>mvb</c>, <c>chh</c>, <c>ch1</c> / <c>ch2</c> and routines <c>chor</c> (plays <c>chh</c>, 168 ticks, with the
    /// chocobo's own <c>chor</c>), <c>coff</c> (dismount: <c>ch1</c> 104 ticks then <c>ch2</c>), <c>cdam</c>. Its clips are as long
    /// as the chocobo race's (<c>chi</c> 31 frames, <c>run</c> 13, <c>wlk</c> 17, <c>chh</c> 77) and lift the rider from its own
    /// origin (Hume male <c>chi</c>: hips at 1.78 yalms, which fits the chocobo's saddle), each race onto the chocobo at its
    /// own size for the race's mount size class (<see cref="MountScale"/>, #768; **Beyond xi-tools**, which does not say how
    /// the rider is seated). Other mounts use the mount rider packs and their own ride data instead
    /// (<see cref="MountSeating"/>).</item>
    /// </list>
    /// </summary>
    public static class MountModels
    {
        /// <summary>
        /// The id a player's mount goes by as an actor of its own (#437): its joint palette and anchor in the renderer, its
        /// effects and its sounds. The player's server id with the top bit flipped, which no server id uses.
        /// </summary>
        public static uint ActorKey(uint serverId) => serverId ^ 0x8000_0000u;

        /// <summary>File id of mount 0's model; mount n is this + n (xi-tools <c>docs/mounts/mechanism.md</c>).</summary>
        public const int MountFileBase = 0x019131;

        /// <summary>The chocobo race's skeleton and motions.</summary>
        public static readonly string ChocoboSkeletonPath = Path.Combine("ROM", "169", "11.DAT");

        /// <summary>The colours of <see cref="ChocoboColorOf"/>, in LandSandBoat's <c>xi.chocoboRaising.color</c> order.</summary>
        public enum ChocoboColor : byte { Yellow = 0, Black, Blue, Red, Green }

        /// <summary>
        /// The first chocobo race (#716): an NPC drawn as a chocobo carries race 32 + its <see cref="ChocoboColor"/> (S2C 0x00E
        /// SubKind 7's <c>GrapIDTbl[0]</c>, and the race 0xB6 sub 0x0D / 0x0E gives, XiEvents OpCodes/0x00B6). The retail client
        /// on LandSandBoat draws 32 yellow (Southern San d'Oria), 33 black, 34 blue (Bastok Markets [S]).
        /// </summary>
        public const int ChocoboRaceFirst = 32;

        /// <summary>
        /// A chocobo's look (#716): its colour and the value of each part. A part's value picks a file of that part's block
        /// in the colour's file ids (<see cref="LoadChocobo"/>): body 0 saddled, 1 bare; head, feet and tail 0 small,
        /// 1 the large beak, large talons, full tail; armour 0 none, 1 the barding. The look fields of an entity's look go to
        /// the parts as body, head, feet, hands = tail, legs = armour. Retail on LandSandBoat, 2026-11-30: Bastok Markets [S]
        /// 0x010571DC (blue, legs 1 alone) wears the barding on head, neck and saddle; Southern San d'Oria [S] 0x010501F9 (yellow,
        /// head, body, hands and feet 1) is bare with the large beak, full tail and large talons. **Differs from xi-tools**,
        /// which lists the armour under hands and the tail under legs. The parts are in the order of their file blocks.
        /// </summary>
        public readonly record struct ChocoboLook(ChocoboColor Color, int Body, int Feet, int Head, int Tail, int Armour)
        {
            /// <summary>
            /// A rental or personal chocobo: the saddled body, and the large beak, large talons and full tail where a personal
            /// chocobo has them (PROVISIONAL, see <see cref="MountModels"/>' remarks). No armour (#602).
            /// </summary>
            public static ChocoboLook Of(in MountAppearance mount)
            {
                uint traits = mount.IsPersonalChocobo ? mount.CustomProperty : 0;
                return new ChocoboLook(ChocoboColorOf(mount), 0, Bit(traits, LargeTalonsBit), Bit(traits, LargeBeakBit), Bit(traits, FullTailBit), 0);
            }

            /// <summary>
            /// The chocobo look of <paramref name="key"/> when its race is a chocobo race (<see cref="ChocoboRaceFirst"/> +
            /// colour): body, head and feet from those fields, the tail from hands and the armour from legs; false for any
            /// other race.
            /// </summary>
            internal static bool TryOf(in ResourceManager.CharacterLookKey key, out ChocoboLook look)
            {
                int color = (int)key.Race - ChocoboRaceFirst;
                bool chocobo = color is >= 0 and <= (int)ChocoboColor.Green;
                look = chocobo ? new ChocoboLook((ChocoboColor)color, key.Body, key.Feet, key.Head, key.Hands, key.Legs) : default;
                return chocobo;
            }

            /// <summary>The model's name: its colour and part values, body to armour.</summary>
            public override string ToString() => $"Chocobo_{Color}_{Body}{Feet}{Head}{Tail}{Armour}";

            private static int Bit(uint traits, uint bit) => (traits & bit) != 0 ? 1 : 0;
        }

        // Each colour's file ids are a block of 34 from 55295 (yellow), 55329 (black) ... 55431 (green): two skeleton slots
        // (ROM/169/11; yellow's second is ROM/372/29), then each part's values in turn. A value past its part's block is read
        // as 0. PROVISIONAL past 0 / 1, which are all any retail look sends: values 2-7 mostly repeat 0 and 1, but yellow's 3
        // is a second set (ROM/372/30-34) and armour 2 is the colour's small tail file. Read from the retail file table, 2026-11-30; the part bases are
        // xi-tools' fileIds (body yellow 55297, feet 55305, head 55313, tail 55321, armour 55326 = value 1).
        private const int ChocoboFileBase = 55295;
        private const int ChocoboColorStride = 34;
        private static readonly (string Name, int Offset, int Count, Func<ChocoboLook, int> Value)[] ChocoboPartBlocks =
        {
            ("body", 2, 8, l => l.Body),     // 0 saddled (169/12), 1 bare (169/13)
            ("feet", 10, 8, l => l.Feet),    // 0 / 1 (169/14, 15)
            ("head", 18, 8, l => l.Head),    // 0 / 1 (169/16, 17)
            ("tail", 26, 4, l => l.Tail),    // 0 / 1 (169/18, 19)
            ("armour", 30, 4, l => l.Armour), // 0 an empty file (188/68), 1 the barding (188/69, mesh hh_a, texture choarm)
        };

        private const uint LargeBeakBit = 1u << 0, LargeTalonsBit = 1u << 3, FullTailBit = 1u << 6;

        /// <summary>The model file of a mount other than the chocobo; -1 for the chocobo and the Noble Chocobo (the chocobo race).</summary>
        public static int MountFileId(byte mountId) =>
            mountId is 0 or MountAppearance.NobleChocoboId ? -1 : MountFileBase + mountId;

        /// <summary>A personal chocobo's colour (LandSandBoat <c>ChocoboCustomProperties.color</c>, bits 9-11); yellow otherwise.</summary>
        public static ChocoboColor ChocoboColorOf(in MountAppearance mount)
        {
            if (!mount.IsPersonalChocobo) return ChocoboColor.Yellow;
            uint color = (mount.CustomProperty >> 9) & 0x7;
            return color <= (uint)ChocoboColor.Green ? (ChocoboColor)color : ChocoboColor.Yellow;
        }

        /// <summary>The cache key of a mount's model: one per mount id, one per chocobo look.</summary>
        public static string CacheKey(in MountAppearance mount)
        {
            if (!mount.RidesChocobo) return $"Mount_{mount.MountId}";
            var look = ChocoboLook.Of(mount);
            return $"Mount_Chocobo_{look.Color}_{look.Head}{look.Feet}{look.Tail}";
        }

        /// <summary>
        /// Assembles the ridden model: the chocobo race with its parts (<see cref="LoadChocobo"/>), or the mount's own DAT.
        /// Null when not mounted or the files are missing.
        /// </summary>
        public static EntityModel? LoadMount(in MountAppearance mount, Func<string, byte[]?> datByPath, Func<int, byte[]?> datByFileId)
        {
            if (!mount.IsMounted) return null;
            if (mount.RidesChocobo) return LoadChocobo(ChocoboLook.Of(mount), CacheKey(mount), datByPath, datByFileId);
            int fileId = MountFileId(mount.MountId);
            byte[]? dat = datByFileId(fileId);
            if (dat == null || dat.Length == 0) return null;
            var model = EntityModelLoader.AssembleModel(dat, null, CacheKey(mount), gearOcclusion: new GearOcclusion(),
                primarySource: DecodedTexture.FileLabel(fileId));
            return WithIdle(model);
        }

        /// <summary>
        /// The chocobo race (<see cref="ChocoboSkeletonPath"/>) with <paramref name="look"/>'s parts, for a ridden chocobo and
        /// for an NPC drawn as one (#716). Not a character model, so it is drawn at its <c>info</c> scale for the entity's
        /// size class (100 / 125 / 100 / 100: retail draws Southern San d'Oria [S]'s GraphSize 1 chocobo larger than its two
        /// GraphSize 0 ones of the same look, 2026-11-30). Its idle (<c>chi</c>) is also filed as <c>idl</c>, which the stance
        /// resolver plays at rest. Null when the files are missing.
        /// </summary>
        public static EntityModel? LoadChocobo(in ChocoboLook look, string name, Func<string, byte[]?> datByPath, Func<int, byte[]?> datByFileId)
        {
            byte[]? skeleton = datByPath(ChocoboSkeletonPath);
            if (skeleton == null || skeleton.Length == 0)
            {
                GordianLog.Warn(LogCategories.Res, $"Could not load the chocobo skeleton DAT at '{ChocoboSkeletonPath}' for {name}.");
                return null;
            }
            var parts = new List<ReadOnlyMemory<byte>>();
            var sources = new List<string?>();
            int colorBase = ChocoboFileBase + ChocoboColorStride * (int)look.Color;
            foreach (var block in ChocoboPartBlocks)
            {
                int value = block.Value(look);
                if (value < 0 || value >= block.Count)
                {
                    GordianLog.Debug(LogCategories.Res, $"{name}: chocobo {block.Name} {value} is past its {block.Count} files, read as 0.");
                    value = 0;
                }
                int fileId = colorBase + block.Offset + value;
                byte[]? part = datByFileId(fileId);
                if (part == null || part.Length == 0)
                {
                    GordianLog.Debug(LogCategories.Res, $"{name}: chocobo {block.Name} file {fileId} is missing.");
                    continue;
                }
                parts.Add(part);
                sources.Add(DecodedTexture.FileLabel(fileId));
            }
            var model = EntityModelLoader.AssembleModel(skeleton, parts, name, gearOcclusion: new GearOcclusion(),
                primarySource: ChocoboSkeletonPath, extraSources: sources);
            return WithIdle(model);
        }

        private static EntityModel? WithIdle(EntityModel model)
        {
            if (model.AnimatedMeshGroups.Count == 0) return null;
            if (model.Animations.TryGetValue("chi", out var idle)) model.Animations["idl"] = idle;
            return model;
        }

        /// <summary>
        /// The race's chocobo riding pack: the motions DAT and its waist part (<c>ROM/90/14</c> and <c>ROM/90/16</c> for Hume
        /// male); empty paths for a race without one (the NPC child races).
        /// </summary>
        public static (string Motions, string Waist) RiderPackPaths(CharacterRace race)
        {
            int file = race switch
            {
                CharacterRace.HumeMale => 14,
                CharacterRace.HumeFemale => 20,
                CharacterRace.ElvaanMale => 26,
                CharacterRace.ElvaanFemale => 32,
                CharacterRace.TaruMale or CharacterRace.TaruFemale => 38,
                CharacterRace.Mithra => 44,
                CharacterRace.Galka => 50,
                _ => -1,
            };
            if (file < 0) return (string.Empty, string.Empty);
            return (Path.Combine("ROM", "90", $"{file}.DAT"), Path.Combine("ROM", "90", $"{file + 2}.DAT"));
        }

        /// <summary>The riding pack's clips (body-region parts joined) and routines; null without the pack.</summary>
        public static (List<AnimationClip> Clips, List<RawMotionRoutine> Routines)? LoadRiderPack(CharacterRace race, Func<string, byte[]?> datByPath)
        {
            var (motionsPath, waistPath) = RiderPackPaths(race);
            if (motionsPath.Length == 0) return null;
            byte[]? motions = datByPath(motionsPath);
            if (motions == null || motions.Length == 0) return null;
            var parsed = EntityModelLoader.ParseDatContainer(motions, motionsPath);
            var clips = new List<AnimationClip>(parsed.Animations);
            byte[]? waist = datByPath(waistPath);
            if (waist != null && waist.Length > 0) clips.AddRange(EntityModelLoader.ParseDatContainer(waist, waistPath).Animations);
            return (EntityModelLoader.JoinBodyRegionParts(clips), parsed.Routines);
        }

        // The on-foot motions a rider must not play: its locomotion and battle stances, which the riding clips replace.
        private static readonly string[] FootMotions =
        {
            "idl", "wlk", "run", "mvb", "mvl", "mvr", "std", "btl", "cwlk", "crun", "cmvb", "cmvl", "cmvr",
        };

        /// <summary>
        /// The rider: <paramref name="character"/>'s skeleton, meshes and textures (shared, so the GPU copy is the same)
        /// with the riding clips in place of its locomotion: <c>chi</c> at rest, <c>wlk</c>, <c>run</c>, <c>mvb</c>, and the
        /// riding routines (<c>chor</c>, <c>coff</c>, <c>cdam</c>) over its own.
        /// </summary>
        public static EntityModel BuildRider(EntityModel character, IReadOnlyList<AnimationClip> clips, IReadOnlyList<RawMotionRoutine> routines)
        {
            var rider = new EntityModel
            {
                Name = character.Name + "_Rider",
                Skeleton = character.Skeleton,
                ParentOverrides = character.ParentOverrides,
                RangedType = character.RangedType,
                DefaultHiddenWeaponSlots = character.DefaultHiddenWeaponSlots,
                IsDualWielding = character.IsDualWielding,
                IsCharacter = character.IsCharacter,
                SizeScales = character.SizeScales,
                MountSizeClass = character.MountSizeClass,
                BlurAura = character.BlurAura,
            };
            rider.AnimatedMeshGroups.AddRange(character.AnimatedMeshGroups);
            foreach (var (name, texture) in character.Textures) rider.Textures[name] = texture;
            foreach (var (name, clip) in character.Animations)
            {
                if (!IsFootMotion(name)) rider.Animations[name] = clip;
            }
            foreach (var clip in clips) rider.Animations[clip.Name] = clip;
            if (rider.Animations.TryGetValue("chi", out var idle)) rider.Animations["idl"] = idle;
            foreach (var (name, routine) in character.RawMotionRoutines) rider.RawMotionRoutines[name] = routine;
            foreach (var routine in routines) rider.RawMotionRoutines[routine.Name] = routine;
            rider.UpdateBounds();
            rider.RebuildMotionRoutines();
            return rider;
        }

        /// <summary>The chocobo the riding packs are authored on (a rental chocobo).</summary>
        public static readonly MountAppearance RidingChocobo = MountAppearance.FromWire(MountAppearance.StatusChocobo, 0, 1);

        /// <summary>
        /// The scale <paramref name="mount"/> is drawn at under <paramref name="character"/>, within the rider's own draw scale
        /// (#768): the mount's <c>info</c> size for the rider's mount size class (<see cref="EntityModel.MountSizeClass"/>,
        /// race DAT byte 13: 1 for the Elvaan and the Galka, else 0). The chocobo race carries 100 / 125, the raptor 85 / 100,
        /// the Magic Pot 50 / 50, the Beetle 130 / 130. Class 0 without a character model. Fenrir keeps one size instead
        /// (<see cref="MountScale(in MountAppearance, EntityModel, EntityModel?, float)"/>).
        /// <para>Retail, on local LSB (Windurst Waters, 2026-12-02; chocobo crest-to-talon heights at one depth, against a
        /// medium Hume male's): Tarutaru 0.807 / 0.868 / 0.919 small / medium / large, its own sizes 0.82 / 0.87 / 0.92 times
        /// 0.98-1.00; Galka 1.151 / 1.203 / 1.242, its 0.92 / 0.96 / 1.00 times 1.24-1.25; medium Mithra 0.930, Hume female
        /// 0.985, Elvaan male 1.261. Each race's chocobo riding pack then sits its seat (reference 107) 0.12-0.27 over the
        /// chocobo's reference 1, in the chocobo's units. Fenrir, side-on in the rider's own view, is 0.643 / 0.655 of its
        /// chocobo's height under a medium Elvaan / Galka and 0.885 under a medium Hume (GordianXI draws 0.65 and 0.82);
        /// see docs/world/entities-and-animation.md for the open class 0 reading.</para>
        /// *Inference* that the class is byte 13: it splits the races as the retail sizes do. **Beyond xi-tools /
        /// xi-model-viewer.**
        /// </summary>
        public static float MountScale(EntityModel mount, EntityModel? character) =>
            mount.SizeScaleFor(character?.MountSizeClass ?? 0);

        /// <summary>
        /// Fenrir's client mount id (file 102714): the mount drawn at one size under every rider
        /// (<see cref="MountScale(in MountAppearance, EntityModel, EntityModel?, float)"/>).
        /// </summary>
        public const byte FenrirMountId = 9;

        /// <summary>
        /// The scale <paramref name="mount"/> (worn as <paramref name="appearance"/>) is drawn at within a rider drawn at
        /// <paramref name="riderDrawScale"/>: <see cref="MountScale(EntityModel, EntityModel?)"/>, except Fenrir, which keeps
        /// its own <c>info</c> size (60) whatever the rider's race or build, so its scale here is that over the rider's draw
        /// scale. The maintainer's retail check (#768 review, 2026-12-10): every race's Fenrir looks the same size, or very
        /// close, while the raptor, Magic Pot and Beetle take the rider's draw scale. Fenrir's bytes 10-13 (60 / 60 / 60 /
        /// 100) give no clue to it: the Magic Pot's and Beetle's are as flat. PROVISIONAL: a by-eye check; a Large Elvaan's
        /// Fenrir looked about 1.13 times a Small one's in an older retail shot (#87 round 7), with the Large one nearer the
        /// camera.
        /// </summary>
        public static float MountScale(in MountAppearance appearance, EntityModel mount, EntityModel? character, float riderDrawScale) =>
            appearance.MountId == FenrirMountId && appearance.Kind == MountKind.Mount && riderDrawScale > 0f
                ? mount.SizeScaleFor(0) / riderDrawScale
                : MountScale(mount, character);

        /// <summary>The chocobo's body joint reference (r1), under the straddling rider's seat.</summary>
        public const int ChocoboSeatReference = 1;

        /// <summary>The position of skeleton reference <paramref name="reference"/> of <paramref name="model"/> in model space (Y down, unscaled) for <paramref name="pose"/>.</summary>
        public static System.Numerics.Vector3 ReferencePoint(EntityModel model, in SkeletonPoseEvaluator.EvaluatedPose pose, int reference) =>
            Skeleton.ResolveJointReference(model.Skeleton, pose.Translations, pose.Rotations, pose.Scales, reference);

        /// <summary>Whether <paramref name="model"/> carries skeleton reference <paramref name="reference"/> on a joint (a mount's seat references r48-r55).</summary>
        public static bool HasReference(EntityModel model, int reference) =>
            model.Skeleton is { } skeleton && reference >= 0 && reference < skeleton.References.Count
            && (skeleton.References[reference].Index != 0 || skeleton.References[reference].Offset != System.Numerics.Vector3.Zero);

        /// <summary>
        /// The rider's own seat: skeleton reference 107, on the hip joint, below the hips by each race's own amount (Tarutaru
        /// 0.08, Hume male 0.15, Elvaan male 0.19, Galka 0.29 + its pose; about 0.05-0.1 above the bottom of the seated body
        /// in every pose). It is what goes on the mount's seat reference (#87, round 6: with the hips there, every rider sank
        /// slightly, backsides into the raptor and feet into the Magic Pot's lid). *Inference* from the data: no reference
        /// names r107.
        /// </summary>
        public const int RiderSeatReference = 107;

        /// <summary>
        /// Where the rider's seat (<see cref="RiderSeatReference"/>, else the hips, joint 2) is in its idle's first frame
        /// (model space, Y down): what sits on the mount's seat reference (<see cref="MountSeating.SeatReference"/>). Zero
        /// without a skeleton or an idle.
        /// </summary>
        public static System.Numerics.Vector3 RiderSeat(EntityModel rider)
        {
            if (rider.Skeleton is not { Count: > 2 } skeleton || !rider.Animations.TryGetValue("chi", out var seated)) return System.Numerics.Vector3.Zero;
            var pose = SkeletonPoseEvaluator.EvaluatePose(skeleton, seated, 0f, true);
            return HasReference(rider, RiderSeatReference) ? ReferencePoint(rider, pose, RiderSeatReference) : pose.Translations[2];
        }

        /// <summary>
        /// How far the rider's highest joint (its head) is raised in its seated idle's first frame over where it stands in the
        /// bind pose (#87 round 9). A straddling rider's name plate goes up by this much, so it keeps the gap over the head it has
        /// on foot. From the retail packs: Hume 0.73, Mithra 0.76, Elvaan male 0.96, Galka 1.14, Tarutaru 1.40 (the
        /// Tarutaru's head rises most, its standing head being lowest). Zero without a skeleton or an idle.
        /// </summary>
        public static float SeatedHeadRise(EntityModel rider)
        {
            if (rider.Skeleton is not { Count: > 2 } skeleton || !rider.Animations.TryGetValue("chi", out var seated)) return 0f;
            static float Top(SkeletonPoseEvaluator.EvaluatedPose pose)
            {
                float top = float.MinValue;
                foreach (var t in pose.Translations) top = MathF.Max(top, -t.Y);
                return top;
            }
            return Top(SkeletonPoseEvaluator.EvaluatePose(skeleton, seated, 0f, true)) - Top(SkeletonPoseEvaluator.ComputeBindPose(skeleton));
        }

        private static bool IsFootMotion(string name)
        {
            foreach (var stem in FootMotions)
            {
                if (name.Length >= stem.Length && name.StartsWith(stem, StringComparison.OrdinalIgnoreCase)
                    && (name.Length == stem.Length || char.IsDigit(name[stem.Length]))) return true;
            }
            return false;
        }
    }
}
