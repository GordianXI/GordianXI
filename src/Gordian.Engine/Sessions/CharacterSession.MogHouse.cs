// src/Gordian.Engine/Sessions/CharacterSession.MogHouse.cs
using System.Linq;
using System.Threading.Tasks;
using Gordian.Core.Network.Packets;
using Gordian.Core.World;
using Gordian.Engine.Ui;

namespace Gordian.Engine.Sessions
{
    public sealed partial class CharacterSession
    {
        /// <summary>
        /// The Mog House menus (#93): S2C 0x02E opens the moogle's menu; Layout, Open Mog House, Remodel and the mannequin
        /// send C2S 0x0FA / 0x0FB / 0x0CB / 0x03B through the progression and inventory modules; the furniture's places come
        /// back in the Mog Safes' S2C 0x020 extra data (and 0x0FA), so the room's pieces follow the inventory. A zone change
        /// ends the layout.
        /// </summary>
        private void AttachMogHouse()
        {
            var menus = ActionService.Menus;
            menus.MogHouse = new MogHouseActions(this);
            menus.MogSafe2Unlocked = () => MogSafe2Unlocked;
            _mannequins = new MogHouseMannequins(World, Inventory, menus.MogHouseLayout);
            _statues = new MogHouseStatues(World, menus.MogHouseLayout);
            menus.Changed += SyncMannequins;
            Inventory.MannequinLooksChanged += SyncMannequins;
            Progression.MogMenuOpened += () => menus.OpenMoogleMenu();
            Progression.MyRoomOperationReceived += _ => menus.OnMogHouseFurnitureChanged();
            Inventory.ItemChanged += (container, _, _) =>
            {
                if (container is ContainerId.MogSafe or ContainerId.MogSafe2) menus.OnMogHouseFurnitureChanged();
            };
            World.ZoneChanged += _ => menus.OnMogHouseZoneChanged();
            // Into or out of a room the zone id stays the city's: the room's own change reads the furniture for its floor.
            World.MapZoneChanged += _ =>
            {
                if (World.MogHouseRoom != 0) _statues?.NoteRoomEntered();
                menus.OnMogHouseFurnitureChanged();
            };
            // A visit is known from the char sync after the zone-in (#591): the furniture is read again when it comes.
            LocalPlayer.CharSyncUpdated += () => menus.OnMogHouseFurnitureChanged();
            // The pieces just read stand in the room's collision (#509).
            menus.MogHouseFurnitureRead += SyncFurnitureCollision;
            ActionService.UiSettings.Changed += (key, _) =>
            {
                if (key == StockUiSettingKey.FurnitureCameraCollision) SyncFurnitureCollision();
            };
        }

        /// <summary>
        /// Gives the room the collision of the furniture standing on the floor shown (#509): the layout's pieces, which are
        /// empty where the room shows none and outside a Mog House. The camera passes through it with Config's "Furniture
        /// Camera Collision" off.
        /// </summary>
        private void SyncFurnitureCollision()
        {
            // The network thread (furniture reads) and the UI thread (the Config toggle) both call this: one at a time, so the
            // last pieces read are the ones stored.
            lock (_furnitureCollisionSync)
            {
                var layout = ActionService.Menus.MogHouseLayout;
                var triangles = MogHouseFurniture.CollisionTriangles(layout.Pieces, id => layout.InfoOf?.Invoke(id), layout.SecondFloor,
                    ActionService.UiSettings.IsOn(StockUiSettingKey.FurnitureCameraCollision));
                World.SetMogHouseFurnitureCollision(triangles);
            }
        }

        private readonly object _furnitureCollisionSync = new();

        private MogHouseMannequins? _mannequins;

        private MogHouseStatues? _statues;

        /// <summary>The room's client-side figures, the mannequins and the statues (#93, #509), matched to the Mog Safes.</summary>
        private void SyncMannequins()
        {
            bool inRoom = World.MogHouseRoom != 0;
            _mannequins?.Sync(inRoom);
            _statues?.Sync(inRoom);
        }

        /// <summary>
        /// Whether Mog Safe 2 is open: it has a size in S2C 0x01C. The retail client lights it for a character with none of the
        /// unlock quests when the server gives it a size (2026-11-07, LandSandBoat sends 50 to everyone), so the size is its signal.
        /// </summary>
        private bool MogSafe2Unlocked => StockUiItems.IsAvailable(Inventory, ContainerId.MogSafe2);

        /// <summary>A frame of the Mog House view: the Layout's camera, and the mannequin spinning while its window is open.</summary>
        public void UpdateMogHouseView(float seconds)
        {
            var menus = ActionService.Menus;
            var open = menus.OpenMannequin;
            menus.MogHouseCamera.Update(menus.MogHouseLayout, seconds, open is { } piece ? menus.MogHouseLayout.CenterOf(piece) : null);
            _mannequins?.Spin(open, seconds);
        }

        private sealed class MogHouseActions : IStockUiMogHouse
        {
            private readonly CharacterSession _session;

            public MogHouseActions(CharacterSession session) => _session = session;

            /// <summary>Second-floor rooms are 0x267-0x26A (XiPackets world/server/0x000A).</summary>
            public bool OnSecondFloor => MogHouseRooms.IsSecondFloor(_session.World.MogHouseRoom);

            /// <summary>The home nation's room or its second floor (<see cref="MogHouseRooms.ShowsFurniture"/>), the host's on a visit.</summary>
            public bool ShowsFurniture => MogHouseRooms.ShowsFurniture(_session.World.MogHouseRoom);

            /// <summary>
            /// Whether the room is a host's: while visiting, S2C 0x067 names the host in <c>UniqueNoMog</c> (LandSandBoat
            /// <c>char_sync.cpp</c> writes it only then), and the Mog Safes hold the host's pieces.
            /// </summary>
            public bool Visiting
            {
                get
                {
                    if (_session.World.MogHouseRoom == 0) return false;
                    uint owner = _session.LocalPlayer.CharSync.MogHouseOwnerId;
                    return owner != 0 && owner != _session.LocalPlayer.ServerId;
                }
            }

            public Task PlaceAsync(FurniturePlacement piece, bool secondFloor, byte x, byte level, byte z, byte rotation) =>
                _session.ProgressionModule.SendMyRoomLayoutAsync(piece.ItemId, piece.Slot, (byte)piece.Container, secondFloor ? (byte)1 : (byte)0, x, level, z, rotation);

            public Task FinishLayoutAsync() => _session.ProgressionModule.SendMyRoomLayoutAsync(0, 0, 0, 0, 0, 0, 0, 0);

            public Task ClearAwayAsync(FurniturePlacement piece) =>
                _session.ProgressionModule.SendMyRoomBankInAsync(piece.ItemId, piece.Slot, piece.Container);

            public Task SetHouseOpenAsync(bool open) =>
                _session.ProgressionModule.SendMyRoomIsAsync(open ? MyRoomIsKind.Open : MyRoomIsKind.Close, 0, open ? (ushort)0 : (ushort)1);

            public Task RemodelAsync(ushort style) => _session.ProgressionModule.SendMyRoomIsAsync(MyRoomIsKind.Remodel, 0, style);

            public Task MannequinAsync(SubcontainerKind kind, FurniturePlacement mannequin, SubcontainerSlotIndex slot, byte storageSlot) =>
                _session.InventoryModule.UseSubcontainerAsync(kind, mannequin.Container, mannequin.Slot, slot, ContainerId.Storage, storageSlot);
        }
    }
}
