// tests/Gordian.Engine.Tests/Ui/RetailUserSettingsTests.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    public class RetailUserSettingsTests
    {
        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;

        /// <summary>A fresh cnf.dat with the Log page's masks as a never-configured character has them.</summary>
        private static byte[] FreshCnf()
        {
            var cnf = StockUiFontColorsTests.FreshCnf();
            BinaryPrimitives.WriteUInt32LittleEndian(cnf.AsSpan(0x290), 0x00000000);
            BinaryPrimitives.WriteUInt32LittleEndian(cnf.AsSpan(0x294), 0xFFFFFFFF);
            BinaryPrimitives.WriteUInt32LittleEndian(cnf.AsSpan(0x298), 0xFFFFFFFF);
            BinaryPrimitives.WriteUInt32LittleEndian(cnf.AsSpan(0x29C), 0x00000000);
            return cnf;
        }

        /// <summary>
        /// A fresh file is a fresh character's lists (chat in Window 2, the rest in Window 1), and the bit order is the one
        /// read off the retail client (#1146): the maintainer's configured characters show chat in Window 1 and the battle
        /// types in Window 2, the system rows in Window 1.
        /// </summary>
        [Fact]
        public void FreshLists_AreTheDefault_AndAConfiguredFileReadsByTheRetailBitOrder()
        {
            var fresh = RetailCnf.Parse(FreshCnf());
            Assert.Equal(StockUiChatLog.DefaultWindow1Types, fresh.LogWindow1Types);
            Assert.Equal(StockUiChatLog.DefaultWindow2Types, fresh.LogWindow2Types);

            var cnf = FreshCnf();
            BinaryPrimitives.WriteUInt32LittleEndian(cnf.AsSpan(0x290), 0x00003FDF);
            BinaryPrimitives.WriteUInt32LittleEndian(cnf.AsSpan(0x294), 0xFFFFE001);
            BinaryPrimitives.WriteUInt32LittleEndian(cnf.AsSpan(0x298), 0xFFFFC020);
            BinaryPrimitives.WriteUInt32LittleEndian(cnf.AsSpan(0x29C), 0x00001FFE);
            var parsed = RetailCnf.Parse(cnf);
            uint battle = 0;
            for (var type = ChatLogType.SelfRecover; type <= ChatLogType.OthersEvade; type++) battle |= StockUiChatLog.Bit(type);
            Assert.Equal(StockUiChatLog.DefaultWindow2Types | StockUiChatLog.Bit(ChatLogType.StandardBattle) | StockUiChatLog.Bit(ChatLogType.CallsForHelp)
                | StockUiChatLog.Bit(ChatLogType.BasicSystem), parsed.LogWindow1Types);
            Assert.Equal(battle, parsed.LogWindow2Types);

            Assert.Null(RetailCnf.Parse(cnf.AsSpan(0, 0x100)).LogWindow1Types);
            Assert.Null(RetailCnf.Parse(cnf.AsSpan(0, 0x100)).LogWindow2Types);
        }

        /// <summary>
        /// One bit at a time, as the retail client wrote them (2026-12-12, #1146): in the chat word (0x290) Say 0, Party 2,
        /// Emotes 7, Shout 10, Yell 11 and bit 5 on no row; in the other word (0x294) bit 0 on no row, HP/MP you recover 1,
        /// Actions you evade 6, HP/MP others recover 7, calls for help 14, basic system 15.
        /// </summary>
        [Theory]
        [InlineData(0x290, 0, ChatLogType.Say)]
        [InlineData(0x290, 2, ChatLogType.Party)]
        [InlineData(0x290, 5, null)]
        [InlineData(0x290, 7, ChatLogType.Emote)]
        [InlineData(0x290, 10, ChatLogType.Shout)]
        [InlineData(0x290, 11, ChatLogType.Yell)]
        [InlineData(0x294, 0, null)]
        [InlineData(0x294, 1, ChatLogType.SelfRecover)]
        [InlineData(0x294, 6, ChatLogType.SelfEvade)]
        [InlineData(0x294, 7, ChatLogType.OthersRecover)]
        [InlineData(0x294, 14, ChatLogType.CallsForHelp)]
        [InlineData(0x294, 15, ChatLogType.BasicSystem)]
        public void Window1Words_ReadOneBitAsItsRetailRow(int offset, int bit, ChatLogType? type)
        {
            var cnf = FreshCnf();
            BinaryPrimitives.WriteUInt32LittleEndian(cnf.AsSpan(0x290), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(cnf.AsSpan(0x294), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(cnf.AsSpan(offset), 1u << bit);
            Assert.Equal(type is { } t ? StockUiChatLog.Bit(t) : 0u, RetailCnf.Parse(cnf).LogWindow1Types);
        }

        [Fact]
        public void Apply_OverwritesTheColoursAndTheRouting()
        {
            var cnf = FreshCnf();
            cnf[0x50] = 0x00; cnf[0x51] = 0x00; cnf[0x52] = 0xFF;   // say: B 0, G 0, R 0xFF
            var settings = new StockUiSettings();
            settings.SetValue(StockUiSettingKey.LogWindow1Types, 0);
            settings.SetValue(StockUiSettingKey.LogWindow2Types, 0);
            var applied = RetailUserSettings.Apply(RetailCnf.Parse(cnf), settings);
            Assert.Equal(new[] { "28 font colors", "log window routing" }, applied);
            Assert.Equal(new StockUiRgb(0xFF, 0, 0), settings.GetFontColor(StockUiFontColorId.Say));
            Assert.True(settings.HasFontColor(StockUiFontColorId.Tell));
            Assert.Equal((int)StockUiChatLog.DefaultWindow1Types, settings.GetValue(StockUiSettingKey.LogWindow1Types));
            Assert.Equal((int)StockUiChatLog.DefaultWindow2Types, settings.GetValue(StockUiSettingKey.LogWindow2Types));
        }

        [Fact]
        public void ImportCommand_ListsTheFolders_ThenImportsOne_ReadingOnly()
        {
            string game = Path.Combine(Path.GetTempPath(), "gordian_retail_" + Guid.NewGuid().ToString("N"));
            try
            {
                string mine = Path.Combine(game, RetailUserSettings.UserFolderName, "2a");
                string other = Path.Combine(game, RetailUserSettings.UserFolderName, "167dc34");
                Directory.CreateDirectory(mine);
                Directory.CreateDirectory(other);
                var cnf = FreshCnf();
                cnf[0x58] = 0x10;                                      // tell: B 0x10
                string cnfPath = Path.Combine(mine, RetailUserSettings.ConfigFileName);
                File.WriteAllBytes(cnfPath, cnf);
                var before = File.GetLastWriteTimeUtc(cnfPath);

                var settings = new StockUiSettings();
                var chat = new StockUiChat { GameDirectory = () => game, CharacterId = () => 0x2A, Settings = () => settings };
                Assert.False(chat.TryImportRetailCommand("/say hi"));
                Assert.True(chat.TryImportRetailCommand("/importretail"));
                var lines = new List<ChatLogLine>();
                chat.Log.CopyVisible(1, 10, lines);
                Assert.Contains(lines, l => l.Text.Contains("2a") && l.Text.Contains("this character"));
                Assert.Contains(lines, l => l.Text.Contains("167dc34") && l.Text.Contains("no cnf.dat"));

                Assert.True(chat.TryImportRetailCommand("/importretail nope"));
                chat.Log.CopyVisible(1, 1, lines);
                Assert.Equal(ChatLogChannel.Error, lines[0].Channel);

                Assert.True(chat.TryImportRetailCommand("/importretail 2a"));
                chat.Log.CopyVisible(1, 1, lines);
                Assert.Equal("Imported 28 font colors and log window routing from USER/2a.", lines[0].Text);
                chat.Log.CopyVisible(1, 10, lines);
                Assert.Contains(lines, l => l.Text == "Spell order not imported: USER/2a has no mix.dat.");
                Assert.Equal(0x10, settings.GetFontColor(StockUiFontColorId.Tell).B);
                Assert.Equal(before, File.GetLastWriteTimeUtc(cnfPath));  // never written

                Assert.Equal("2a", RetailUserSettings.FolderNameFor(42));
            }
            finally
            {
                if (Directory.Exists(game)) Directory.Delete(game, recursive: true);
            }
        }

        /// <summary>The spell order (mix.dat, #24): marked in the list, imported alone or with the settings, refused plainly.</summary>
        [Fact]
        public void ImportCommand_BringsTheSpellOrder_OrSaysWhyNot()
        {
            string game = Path.Combine(Path.GetTempPath(), "gordian_retail_" + Guid.NewGuid().ToString("N"));
            try
            {
                string folder = Path.Combine(game, RetailUserSettings.UserFolderName, "2a");
                Directory.CreateDirectory(folder);
                File.WriteAllBytes(Path.Combine(folder, RetailUserSettings.ConfigFileName), FreshCnf());
                string mix = Path.Combine(folder, "mix.dat");
                File.WriteAllBytes(mix, RetailSpellOrderBytes.Build(new ushort[] { 2, 3, 1 }));
                IReadOnlyList<ushort>? imported = null;
                var settings = new StockUiSettings();
                var chat = new StockUiChat
                {
                    GameDirectory = () => game,
                    Settings = () => settings,
                    ImportSpellOrder = retail => { imported = retail.Order; return retail.Order.Count; },
                };
                var lines = new List<ChatLogLine>();
                string Last(string command)
                {
                    imported = null;
                    Assert.True(chat.TryImportRetailCommand(command));
                    chat.Log.CopyVisible(1, 1, lines);
                    return lines[0].Text;
                }

                Last("/importretail");
                chat.Log.CopyVisible(1, 10, lines);
                Assert.Contains(lines, l => l.Text.Contains("2a") && l.Text.Contains("(spell order)"));

                Assert.Equal("Imported the spell order (3 spells) from USER/2a.", Last("/importretail 2a spells"));
                Assert.Equal(new ushort[] { 2, 3, 1 }, imported);
                Assert.EndsWith("the spell order (3 spells) from USER/2a.", Last("/importretail 2a"));
                Assert.NotNull(imported);

                File.WriteAllBytes(mix, RetailSpellOrderBytes.Build(Array.Empty<ushort>()));
                Assert.Equal("Spell order not imported: USER/2a's mix.dat holds no spell order.", Last("/importretail 2a spells"));
                File.WriteAllBytes(mix, new byte[10]);
                Assert.Equal("Spell order not imported: USER/2a's mix.dat could not be read.", Last("/importretail 2a spells"));
                File.Delete(mix);
                Assert.Equal("Spell order not imported: USER/2a has no mix.dat.", Last("/importretail 2a spells"));
                Assert.Null(imported);
            }
            finally
            {
                if (Directory.Exists(game)) Directory.Delete(game, recursive: true);
            }
        }

        /// <summary>Against the maintainer's install: every cnf.dat parses, and the fresh characters' routing is the default.</summary>
        [Fact]
        public void RetailUserFolders_Parse()
        {
            RetailData.SkipIfMissing();
            Assert.SkipUnless(Directory.Exists(RetailUserSettings.UserDirectory(GameDirectory)), "The retail install has no USER folder.");
            var folders = RetailUserSettings.ListFolders(GameDirectory);
            foreach (var folder in folders.Where(f => f.HasConfig))
            {
                var cnf = RetailUserSettings.ReadConfig(folder.Path);
                Assert.NotNull(cnf);
                Assert.Equal(StockUiFontColors.Entries.Count, cnf!.FontColors.Count);
                Assert.NotNull(cnf.LogWindow2Types);
                if (folder.Name is "3" or "4" or "5" or "6")
                {
                    Assert.Equal(StockUiChatLog.DefaultWindow1Types, cnf.LogWindow1Types);
                    Assert.Equal(StockUiChatLog.DefaultWindow2Types, cnf.LogWindow2Types);
                }
            }
        }
    }
}
