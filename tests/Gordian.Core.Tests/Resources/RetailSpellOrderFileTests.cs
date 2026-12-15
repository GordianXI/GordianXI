// tests/Gordian.Core.Tests/Resources/RetailSpellOrderFileTests.cs
using System;
using System.IO;
using Gordian.Core.Resources;
using Gordian.Tests.Shared;
using Xunit;

namespace Gordian.Core.Tests.Resources
{
    /// <summary>
    /// The retail spell order file <c>mix.dat</c> (#24), from built bytes laid out as retail writes it (docs/ui/retail-user-files.md):
    /// version, per-character u32, MD5 of bytes 24 on, the 1024-bit set, the u16 order, the count.
    /// </summary>
    public class RetailSpellOrderFileTests
    {
        private static byte[] Build(ushort[] order, int version = RetailSpellOrderFile.Version) => RetailSpellOrderBytes.Build(order, version);

        [Fact]
        public void Parse_ReadsTheOrderTheSetAndTheCount()
        {
            // Retail's order after Cure was moved onto Cure III's row (2, 3, 1), then Cure IV and Cura.
            var file = RetailSpellOrderFile.Parse(Build(new ushort[] { 2, 3, 1, 4, 93 }));
            Assert.NotNull(file);
            Assert.Equal(new ushort[] { 2, 3, 1, 4, 93 }, file!.Order);
            Assert.Equal(5, file.Count);
            Assert.Equal(0x0510ADA8u, file.CharacterValue);
            Assert.True(file.Covers(93));
            Assert.False(file.Covers(5));
            Assert.False(file.Covers(2000));
        }

        [Fact]
        public void Parse_AFileOfZeros_HasNoOrder()
        {
            var file = RetailSpellOrderFile.Parse(Build(Array.Empty<ushort>()));
            Assert.NotNull(file);
            Assert.Empty(file!.Order);
        }

        [Fact]
        public void Parse_RejectsABadHashAnotherVersionAndAShortFile()
        {
            var bad = Build(new ushort[] { 1, 2 });
            bad[RetailSpellOrderFile.OrderOffset] = 9; // changed after the hash
            Assert.Null(RetailSpellOrderFile.Parse(bad));
            Assert.Null(RetailSpellOrderFile.Parse(Build(new ushort[] { 1 }, version: 3)));
            Assert.Null(RetailSpellOrderFile.Parse(Build(new ushort[] { 1 }).AsSpan(0, 100)));
        }

        [Fact]
        public void TryRead_ReadsTheFoldersFile_AndIgnoresAMissingOrBadOne()
        {
            string folder = Path.Combine(Path.GetTempPath(), "gordian-mix-" + Guid.NewGuid().ToString("N"));
            try
            {
                Assert.Null(RetailSpellOrderFile.TryRead(folder)); // no such folder
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, RetailSpellOrderFile.FileName);
                File.WriteAllBytes(path, Build(new ushort[] { 12, 13 }));
                Assert.Equal(new ushort[] { 12, 13 }, RetailSpellOrderFile.TryRead(folder)!.Order);

                File.WriteAllBytes(path, new byte[10]);
                Assert.Null(RetailSpellOrderFile.TryRead(folder));
            }
            finally
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            }
        }
    }
}
