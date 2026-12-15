// tests/Gordian.Engine.Tests/Actions/ItemCommandTests.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Threading.Tasks;
using Gordian.Engine.Actions;
using Gordian.Core.Config;
using Gordian.Core.Network;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;
using Gordian.Core.World;
using Xunit;

namespace Gordian.Engine.Tests.Actions
{
    /// <summary><c>/item</c> and <c>/equip</c> (#351, #352) and the Items window's target choice, through <see cref="PlayerActionService"/>.</summary>
    public class ItemCommandTests
    {
        private const uint SelfId = 0x01020304, HareId = 0x02020202;
        private const ushort Potion = 4112, EchoDrops = 4151, BronzeCap = 12448, Grenade = 4199;

        private readonly WorldState _world = new();
        private readonly LocalPlayerState _localPlayer = new() { ServerId = SelfId };
        private readonly InventoryState _inventory = new();
        private readonly List<byte[]> _sent = new();
        private readonly PlayerActionService _actions;

        private static readonly Dictionary<ushort, ItemRecord> Records = new()
        {
            [Potion] = new ItemRecord { ItemId = Potion, Name = "Potion", StackSize = 12, ValidTargets = StockUiItems.TargetSelf | StockUiItems.TargetParty, Flags = StockUiItems.CanUseFlag },
            [EchoDrops] = new ItemRecord { ItemId = EchoDrops, Name = "Echo Drops", LogName = "flask of echo drops", StackSize = 12, ValidTargets = StockUiItems.TargetSelf, Flags = StockUiItems.CanUseFlag },
            [Grenade] = new ItemRecord { ItemId = Grenade, Name = "Grenade", StackSize = 12, ValidTargets = StockUiItems.TargetEnemy, Flags = StockUiItems.CanUseFlag },
            [BronzeCap] = new ItemRecord { ItemId = BronzeCap, Name = "Bronze Cap", Level = 7, JobsMask = 0x7FFFFE, EquipSlotsMask = 1 << (int)EquipSlotId.Head },
        };

        public ItemCommandTests()
        {
            Task Capture(ReadOnlyMemory<byte> mem, bool urgent)
            {
                _sent.Add(mem.ToArray());
                return Task.CompletedTask;
            }
            var profile = new SessionProfile();
            _actions = new PlayerActionService(profile, _world, _localPlayer,
                new CombatPacketModule(new CombatState(), _localPlayer, Capture), new ChatPacketModule(Capture),
                new PartyPacketModule(new PartyState(), Capture), new EntityPacketModule(_world, _localPlayer, Capture),
                new LifecyclePacketModule(profile, Capture), Capture);
            _actions.InventoryModule = new InventoryPacketModule(_inventory, _localPlayer, Capture);
            _actions.Menus.Inventory = _inventory;
            _actions.Menus.ItemLookup = id => Records.TryGetValue(id, out var r) ? r : null;
            _world.UpsertEntity(new WorldEntity(SelfId, 10, EntityType.Player) { Name = "TestPlayer" });
            _world.UpsertEntity(new WorldEntity(HareId, 25, EntityType.Monster) { Name = "Forest_Hare", Hpp = 100 });
            _inventory.SetItem(ContainerId.Inventory, 3, Potion, 5, ItemLockFlag.Normal);
            _inventory.SetItem(ContainerId.Inventory, 4, EchoDrops, 2, ItemLockFlag.Normal);
            _inventory.SetItem(ContainerId.Inventory, 6, Grenade, 2, ItemLockFlag.Normal);
            _inventory.SetItem(ContainerId.Wardrobe, 7, BronzeCap, 1, ItemLockFlag.Normal);
        }

        private byte[] SentPacket(ushort opcode)
        {
            byte[] packet = Assert.Single(_sent);
            Assert.True(PacketHeader.TryParse(packet, out var header));
            Assert.Equal(opcode, header.PacketId);
            return packet;
        }

        [Fact]
        public async Task Item_UsesTheNamedItemOnYourself_WithItemNumZero()
        {
            var result = await _actions.ExecuteCommandAsync("/item \"Echo Drops\" <me>");
            Assert.True(result.Success, result.Message);
            Assert.Equal(string.Empty, result.Message); // the server's "... uses a flask of echo drops." answers it (#1089)
            byte[] p = SentPacket(0x037);
            Assert.Equal(SelfId, BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4)));
            Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(8))); // LandSandBoat rejects a non-zero ItemNum
            Assert.Equal(10, BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(12)));
            Assert.Equal(4, p[14]);
            Assert.Equal((uint)ContainerId.Inventory, BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(16)));
        }

        /// <summary>
        /// #1089: retail sends 0x037 for an item on a target it cannot reach (Echo Drops on another player) and the server
        /// refuses it; the client prints nothing of its own.
        /// </summary>
        [Fact]
        public async Task Item_OnTheTarget_SentEvenWhenTheItemCannotReachIt()
        {
            _world.TryGetByServerId(HareId, out var hare); _actions.SetTarget(hare);
            var result = await _actions.ExecuteCommandAsync("/item Potion <t>");
            Assert.True(result.Success, result.Message);
            Assert.Equal(string.Empty, result.Message);
            Assert.Equal(HareId, BinaryPrimitives.ReadUInt32LittleEndian(SentPacket(0x037).AsSpan(4)));
        }

        /// <summary>#1089: an item that cannot be used goes out too ("Unable to use item." is the server's), unless it is worn.</summary>
        [Fact]
        public async Task Item_ThatCannotBeUsed_SentUnlessWorn()
        {
            var sent = await _actions.ExecuteCommandAsync("/item \"Bronze Cap\" <me>");
            Assert.Equal(string.Empty, sent.Message);
            Assert.Equal(SelfId, BinaryPrimitives.ReadUInt32LittleEndian(SentPacket(0x037).AsSpan(4)));

            _sent.Clear();
            _inventory.SetEquip(EquipSlotId.Head, ContainerId.Wardrobe, 7);
            var worn = await _actions.ExecuteCommandAsync("/item \"Bronze Cap\" <me>");
            Assert.Equal(PlayerActionResultKind.CommandError, worn.Kind);
            Assert.Empty(_sent);
        }

        /// <summary>
        /// Retail's command error and nothing sent: no such item (<c>/item "Fooxyz"</c>, #1064), no target given even with one
        /// selected, <c>&lt;t&gt;</c> with nothing targeted, a name no one near has (#1089).
        /// </summary>
        [Theory]
        [InlineData("/item \"Elixir\" <me>", false)]
        [InlineData("/item \"Echo Drops\"", true)]
        [InlineData("/item \"Echo Drops\" <t>", false)]
        [InlineData("/item \"Echo Drops\" Zaccc", true)]
        public async Task Item_ThatCannotBeSent_IsACommandError(string input, bool targeted)
        {
            if (targeted && _world.TryGetByServerId(HareId, out var hare)) _actions.SetTarget(hare);
            var result = await _actions.ExecuteCommandAsync(input);
            Assert.Equal(PlayerActionResultKind.CommandError, result.Kind);
            Assert.Empty(_sent);
        }

        [Fact]
        public void ItemsWindowTarget_SelfOnlyItemsGoToYou_OthersToAnAllowedTarget()
        {
            var resolve = _actions.Menus.ItemUseTarget!;
            Assert.Equal(SelfId, resolve(StockUiItems.TargetSelf, null).Target!.Value.ServerId);
            _world.TryGetByServerId(HareId, out var hare); _actions.SetTarget(hare);
            Assert.Equal(HareId, resolve(StockUiItems.TargetEnemy, null).Target!.Value.ServerId);
            // A potion cannot go to the hare: yourself instead.
            Assert.Equal(SelfId, resolve((ushort)(StockUiItems.TargetSelf | StockUiItems.TargetParty), null).Target!.Value.ServerId);
            // From the command menu, the menu's target or an error.
            var onHare = resolve(StockUiItems.TargetSelf, new StockUiTargetContext(StockUiTargetKind.Monster, HareId, "Forest_Hare"));
            Assert.Null(onHare.Target);
            Assert.Equal("You cannot use that item on Forest_Hare.", onHare.Error);
        }

        [Fact]
        public async Task Equip_FindsTheItemInTheWardrobe()
        {
            var result = await _actions.ExecuteCommandAsync("/equip head \"Bronze Cap\"");
            Assert.True(result.Success, result.Message);
            // Retail's own line, white (#1089); the table is not loaded here, so it is the typed fallback of row 67.
            Assert.Equal("Equipment changed.", result.Message);
            Assert.Equal(PlayerActionResultKind.System, result.Kind);
            byte[] p = SentPacket(0x050);
            Assert.Equal((7, (byte)EquipSlotId.Head, (byte)ContainerId.Wardrobe), (p[4], p[5], p[6]));
        }

        /// <summary>
        /// #1089: a name with no item that is not worn sends and prints nothing, as retail's: not held at all, or only the
        /// piece already on, asked for its own slot or another.
        /// </summary>
        [Theory]
        [InlineData("/equip head \"Bronze Cap\"", true)]
        [InlineData("/equip body \"Bronze Cap\"", true)]
        [InlineData("/equip head \"Fooxyz\"", false)]
        public async Task Equip_NoItemThatIsNotWorn_DoesNothing(string input, bool capWorn)
        {
            if (capWorn) _inventory.SetEquip(EquipSlotId.Head, ContainerId.Wardrobe, 7);
            var result = await _actions.ExecuteCommandAsync(input);
            Assert.True(result.Success);
            Assert.Equal(string.Empty, result.Message);
            Assert.Empty(_sent);
        }

        [Fact]
        public async Task Equip_WithoutANameRemovesTheSlotsItem()
        {
            _inventory.SetEquip(EquipSlotId.Head, ContainerId.Wardrobe, 7);
            var result = await _actions.ExecuteCommandAsync("/equip head");
            Assert.True(result.Success, result.Message);
            // Retail's own line, white (#1063); the table is not loaded here, so it is the typed fallback.
            Assert.Equal("Equipment removed.", result.Message);
            Assert.Equal(PlayerActionResultKind.System, result.Kind);
            byte[] p = SentPacket(0x050);
            Assert.Equal((0, (byte)EquipSlotId.Head, (byte)ContainerId.Inventory), (p[4], p[5], p[6]));
        }

        /// <summary>#1063: <c>/equip &lt;slot&gt;</c> on an empty slot sends and prints nothing, as retail's.</summary>
        [Fact]
        public async Task Equip_WithoutANameOnAnEmptySlot_PrintsNothing()
        {
            var result = await _actions.ExecuteCommandAsync("/equip body");
            Assert.True(result.Success);
            Assert.Equal(string.Empty, result.Message);
            Assert.DoesNotContain(_sent, p => (BinaryPrimitives.ReadUInt16LittleEndian(p) & 0x1FF) == 0x050);
        }

        /// <summary>
        /// #1089: with a window open past the main menu, retail refuses <c>/equip</c>, removing a piece too, and sends nothing;
        /// with the main menu alone it equips.
        /// </summary>
        [Fact]
        public async Task Equip_WithAWindowOpen_IsRefused()
        {
            const string StatusList = "statcom2";
            _actions.Menus.Library = UiResourceLibrary.FromDefinitions(new[] { Menu(StockUiMenuEntries.MainMenu), Menu(StatusList) });
            _inventory.SetEquip(EquipSlotId.Head, ContainerId.Wardrobe, 7);
            Assert.True(_actions.Menus.OpenMainMenu());
            Assert.True(_actions.Menus.Open(StatusList));
            foreach (string line in new[] { "/equip head \"Bronze Cap\"", "/equip head" })
            {
                var refused = await _actions.ExecuteCommandAsync(line);
                Assert.Equal(PlayerActionResultKind.Warning, refused.Kind);
                Assert.Equal(PlayerActionService.CloseWindowFirstMessage, refused.Message);
            }
            Assert.Empty(_sent);

            _actions.Menus.CloseMenu(_actions.Menus.Top!); // the main menu alone
            var removed = await _actions.ExecuteCommandAsync("/equip head");
            Assert.Equal("Equipment removed.", removed.Message);
            SentPacket(0x050);
        }

        /// <summary>#1089: an item the job or level cannot wear is retail's refusal too (a Bronze sword on a Monk).</summary>
        [Fact]
        public async Task Equip_AnItemTheJobCannotWear_IsRefused()
        {
            var job = new byte[92];
            job[4] = (byte)JobId.Monk;
            job[68 + (int)JobId.Monk] = 5; // the Bronze Cap is level 7
            _localPlayer.UpdateFromJobInfo(new S2C_0x01B_JobInfo(job));
            var result = await _actions.ExecuteCommandAsync("/equip head \"Bronze Cap\"");
            Assert.Equal(PlayerActionResultKind.Warning, result.Kind);
            Assert.Equal(PlayerActionService.EquipRefusedMessage, result.Message);
            Assert.Empty(_sent);
        }

        private static UiMenuDefinition Menu(string name) => new()
        {
            Name = name,
            Frame = new UiMenuFrame { X = 384, Y = 48, Width = 112, Height = 26 },
            Buttons = new List<UiMenuButton> { new() { ButtonId = 1, X = 16, Y = 6, Width = 88, Height = 16, NavUp = 1, NavDown = 1, NavLeft = 1, NavRight = 1 } },
        };

        /// <summary>
        /// A slot that is no slot is retail's command error (<c>/equip foo</c>, #1064); an item that does not fit the slot is
        /// retail's "You were unable to change your equipped items." in the error pink (#1089).
        /// </summary>
        [Theory]
        [InlineData("/equip hat \"Bronze Cap\"", PlayerActionResultKind.CommandError)]
        [InlineData("/equip", PlayerActionResultKind.CommandError)]
        [InlineData("/equip body \"Bronze Cap\"", PlayerActionResultKind.Warning)]
        [InlineData("/equip head \"Echo Drops\"", PlayerActionResultKind.Warning)]
        public async Task Equip_WrongSlotSendsNothing(string input, PlayerActionResultKind kind)
        {
            var result = await _actions.ExecuteCommandAsync(input);
            Assert.Equal(kind, result.Kind);
            if (kind == PlayerActionResultKind.Warning) Assert.Equal(PlayerActionService.EquipRefusedMessage, result.Message);
            Assert.Empty(_sent);
        }
    }
}
