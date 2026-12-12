// tests/Gordian.Core.Tests/Resources/ModelSizeScaleTests.cs
using System;
using System.Buffers.Binary;
using System.IO;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;
using Gordian.Core.World;
using Xunit;

namespace Gordian.Core.Tests.Resources
{
    /// <summary>
    /// A model's render scale per size class: its <c>info</c> section bytes 10-13 over 100 (#82 round 5, Fenrir drawn too
    /// large against retail's <c>Fenrir_AvatarSize_Retail_2026-11-19.png</c>), a race model's from its race DAT (#717), and
    /// a mount's for its rider's mount size class (#768).
    /// </summary>
    public class ModelSizeScaleTests
    {
        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;

        private static byte[] InfoDat(params byte[] bytes10To13)
        {
            var dat = new byte[32];
            System.Text.Encoding.ASCII.GetBytes("info").CopyTo(dat, 0);
            BinaryPrimitives.WriteUInt32LittleEndian(dat.AsSpan(4), 0x45 | ((32u / 16) << 7));
            for (int i = 0; i < 16; i++) dat[16 + i] = 0xFF;
            bytes10To13.CopyTo(dat, 16 + 10);
            return dat;
        }

        [Fact]
        public void SizeScales_AreInfoBytes10To13_OverAHundred()
        {
            var scales = EntityModelLoader.ReadSizeScales(InfoDat(85, 100, 115, 140));
            Assert.Equal(new[] { 0.85f, 1.00f, 1.15f, 1.40f }, scales);
            var model = new EntityModel { SizeScales = scales };
            Assert.Equal(0.85f, model.SizeScaleFor(0));
            Assert.Equal(1.15f, model.SizeScaleFor(2));
            Assert.Equal(1.40f, model.SizeScaleFor(3));
        }

        [Fact]
        public void UnsetOrTinyBytes_ReadAsOne_AndNoInfoAsNoScale()
        {
            Assert.Equal(new[] { 1f, 1f, 0.92f, 1f }, EntityModelLoader.ReadSizeScales(InfoDat(0xFF, 0, 92, 1)));
            Assert.Null(EntityModelLoader.ReadSizeScales(new byte[8]));
            Assert.Equal(1f, new EntityModel().SizeScaleFor(1));
        }

        [Fact]
        public void Character_TakesItsRaceDatsSizes()
        {
            // A race model's sizes are its race DAT's info bytes (#717); the face and gear DATs carry none.
            string racePath = CharacterEquipmentResolver.GetBaseSkeletonPath(CharacterRace.TaruMale);
            byte[] raceDat = EntityModelTestData.RaceDat(0.3f, EntityModelTestData.TarutaruScales);
            byte[] partDat = EntityModelTestData.SkeletonSection(EntityModelTestData.BodySkeleton(-0.3f));
            var model = EntityModelLoader.AssembleCharacter(CharacterRace.TaruMale, 0, new ushort[9],
                path => path == racePath ? raceDat : partDat, _ => partDat)!;

            Assert.True(model.IsCharacter);
            Assert.Equal(new[] { 0.82f, 0.87f, 0.92f, 1f }, model.SizeScales);
        }

        [Theory]
        [InlineData(CharacterRace.Galka, 1)]
        [InlineData(CharacterRace.TaruMale, 0)]
        public void Character_TakesItsRaceDatsMountSizeClass(CharacterRace race, int sizeClass)
        {
            // The race DAT's info byte 13 reaches the assembled character (#768); the face and gear DATs carry none.
            string racePath = CharacterEquipmentResolver.GetBaseSkeletonPath(race);
            byte[] raceDat = EntityModelTestData.RaceDat(0.3f, new byte[] { 92, 96, 100, (byte)sizeClass });
            byte[] partDat = EntityModelTestData.SkeletonSection(EntityModelTestData.BodySkeleton(-0.3f));
            var model = EntityModelLoader.AssembleCharacter(race, 0, new ushort[9],
                path => path == racePath ? raceDat : partDat, _ => partDat)!;

            Assert.Equal(sizeClass, model.MountSizeClass);
            Assert.Equal(sizeClass, MountModels.BuildRider(model, Array.Empty<AnimationClip>(), Array.Empty<RawMotionRoutine>()).MountSizeClass);
        }

        [Theory]
        [InlineData(CharacterRace.HumeMale, 95, 100, 105)]
        [InlineData(CharacterRace.ElvaanFemale, 95, 100, 105)]
        [InlineData(CharacterRace.TaruMale, 82, 87, 92)]
        [InlineData(CharacterRace.Mithra, 89, 93, 97)]
        [InlineData(CharacterRace.Galka, 92, 96, 100)]
        public void RaceDats_CarryTheirRacesSizes(CharacterRace race, int small, int medium, int large)
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var scales = EntityModelLoader.ReadSizeScales(rm.LoadDatBytes(CharacterEquipmentResolver.GetBaseSkeletonPath(race))!)!;
            Assert.Equal(new[] { small / 100f, medium / 100f, large / 100f }, scales[..3]);
        }

        [Fact]
        public void MountSizeClass_IsInfoByte13_ZeroOrOne()
        {
            // A player race DAT's byte 13 is its mount size class (#768): 1 for the Elvaan and Galka, 0 for the others.
            Assert.Equal(1, EntityModelLoader.ReadMountSizeClass(InfoDat(92, 96, 100, 1)));
            Assert.Equal(0, EntityModelLoader.ReadMountSizeClass(InfoDat(82, 87, 92, 0)));
            // An NPC child race carries a size there, a fixed model its fourth size: neither is a class.
            Assert.Equal(0, EntityModelLoader.ReadMountSizeClass(InfoDat(77, 84, 90, 100)));
            Assert.Equal(0, EntityModelLoader.ReadMountSizeClass(new byte[8]));
        }

        [Fact]
        public void Mount_TakesItsInfoSizeForTheRidersClass()
        {
            // The chocobo race's 100 / 125: a class 1 rider (Elvaan, Galka) gets 1.25, any other 1 (#768).
            var chocobo = new EntityModel { SizeScales = new[] { 1f, 1.25f, 1f, 1f } };
            Assert.Equal(1.25f, MountModels.MountScale(chocobo, new EntityModel { IsCharacter = true, MountSizeClass = 1 }));
            Assert.Equal(1f, MountModels.MountScale(chocobo, new EntityModel { IsCharacter = true }));
            // No model yet: class 0.
            Assert.Equal(0.85f, MountModels.MountScale(new EntityModel { SizeScales = new[] { 0.85f, 1f, 1.15f, 1.4f } }, null));
        }

        [Fact]
        public void Fenrir_KeepsOneSizeUnderEveryRider()
        {
            // The maintainer's retail check (#768 review): every race's Fenrir looks the same size. Its scale within the rider's
            // draw scale undoes that draw scale; the raptor keeps the rule above.
            var fenrir = new EntityModel { SizeScales = new[] { 0.6f, 0.6f, 0.6f, 1f } };
            var raptor = new EntityModel { SizeScales = new[] { 0.85f, 1f, 1.15f, 1.4f } };
            var taru = new EntityModel { IsCharacter = true };
            var galka = new EntityModel { IsCharacter = true, MountSizeClass = 1 };
            var fenrirMount = new MountAppearance(MountKind.Mount, MountModels.FenrirMountId);
            var raptorMount = new MountAppearance(MountKind.Mount, 1);
            Assert.Equal(0.6f, 0.87f * MountModels.MountScale(fenrirMount, fenrir, taru, 0.87f), 5);
            Assert.Equal(0.6f, 0.96f * MountModels.MountScale(fenrirMount, fenrir, galka, 0.96f), 5);
            Assert.Equal(0.85f, MountModels.MountScale(raptorMount, raptor, taru, 0.87f));
            Assert.Equal(1f, MountModels.MountScale(raptorMount, raptor, galka, 0.96f));
        }

        [Theory]
        [InlineData(CharacterRace.HumeMale, 0)]
        [InlineData(CharacterRace.HumeFemale, 0)]
        [InlineData(CharacterRace.ElvaanMale, 1)]
        [InlineData(CharacterRace.ElvaanFemale, 1)]
        [InlineData(CharacterRace.TaruMale, 0)]
        [InlineData(CharacterRace.TaruFemale, 0)]
        [InlineData(CharacterRace.Mithra, 0)]
        [InlineData(CharacterRace.Galka, 1)]
        public void RaceDats_CarryTheirMountSizeClass(CharacterRace race, int expected)
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            Assert.Equal(expected, EntityModelLoader.ReadMountSizeClass(rm.LoadDatBytes(CharacterEquipmentResolver.GetBaseSkeletonPath(race))!));
            var character = EntityModelLoader.AssembleCharacter(race, 1, new ushort[9], rm.LoadDatBytes, rm.LoadDatBytesByFileId)!;
            Assert.Equal(expected, character.MountSizeClass);
        }

        [Theory]
        [InlineData(17u, 0.75f)] // Fenrir
        [InlineData(21u, 0.90f)] // Garuda
        public void Avatars_CarryTheirSizeInTheirInfo(uint modelId, float expected)
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var dat = rm.LoadDatBytesByFileId(CharacterEquipmentResolver.GetMonsterFileId(modelId))!;
            var scales = EntityModelLoader.ReadSizeScales(dat)!;
            Assert.Equal(expected, scales[0], 3);
        }
    }
}
