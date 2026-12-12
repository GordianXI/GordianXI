// tests/Gordian.Core.Tests/Resources/MenuNoticeTableTests.cs
using System;
using System.IO;
using Gordian.Core.Resources.Tables;
using Xunit;

namespace Gordian.Core.Tests.Resources
{
    /// <summary>The menus' notices (ROM/165/73, <c>XISTRING</c>; #756): where the table is read from, and what a missing or bad file gives.</summary>
    public class MenuNoticeTableTests
    {
        [Fact]
        public void Load_ReadsRom165_73_AndTheOfferRow()
        {
            string? asked = null;
            var table = MenuNoticeTable.Load(path =>
            {
                asked = path;
                var rows = new string[30];
                for (int i = 0; i < rows.Length; i++) rows[i] = $"Row {i}.";
                rows[MenuNoticeTable.OfferToTrade] = "You offer to trade with %s.";
                return XiStringFileBuilder.Build(rows);
            });
            Assert.Equal(Path.Combine("ROM", "165", "73.DAT"), asked);
            Assert.NotNull(table);
            Assert.Equal("You offer to trade with %s.", table![MenuNoticeTable.OfferToTrade]);
        }

        [Fact]
        public void Parse_WritesParameterCodesAsMarkers()
        {
            // ROM/165/73 #31's bytes (2026-12-10): "Place " FA 40 8C 03 80 80 "\nup on auction for " FA 40 8C 03 81 80 " gil?".
            byte[] Code(byte n) => new byte[] { 0xFA, 0x40, 0x8C, 0x03, n, 0x80 };
            byte[] row = Concat("Place "u8.ToArray(), Code(0x80), "\nup on auction for "u8.ToArray(), Code(0x81), " gil?"u8.ToArray());
            byte[] cut = Concat("Cut "u8.ToArray(), new byte[] { 0xFA, 0x40, 0x8C, 0x03, 0x80 });
            var table = XiStringTable.Parse(XiStringFileBuilder.BuildRaw(row, cut));

            Assert.Equal("Place {param0}\nup on auction for {param1} gil?", table![0]);
            Assert.StartsWith("Cut ", table[1]); // a cut code stays as read
            Assert.DoesNotContain("{param", table[1]);
        }

        private static byte[] Concat(params byte[][] parts)
        {
            var all = new System.Collections.Generic.List<byte>();
            foreach (var part in parts) all.AddRange(part);
            return all.ToArray();
        }

        [Fact]
        public void Load_MissingUnreadableOrNotXiString_IsNull()
        {
            Assert.Null(MenuNoticeTable.Load(_ => null));
            Assert.Null(MenuNoticeTable.Load(_ => "d_msg\0\0\0"u8.ToArray()));
            Assert.Null(MenuNoticeTable.Load(_ => throw new IOException("locked")));
        }
    }
}
