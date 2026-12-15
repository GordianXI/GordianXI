// tests/Gordian.Engine.Tests/Ui/MogHouseSessionTests.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Numerics;
using Gordian.Core.Network;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;
using Gordian.Core.Resources.Ui;
using Gordian.Core.World;
using Gordian.Core.World.Collision;
using Gordian.Engine.Input;
using Gordian.Engine.Sessions;
using Gordian.Engine.Tests.Input;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>
    /// The session in a Mog House room (#509): the furniture's collision (a piece placed in the Mog Safes stands in the
    /// room's mesh, Config's "Furniture Camera Collision" turns its camera blocking on and off, leaving drops it), the area
    /// line and a visit.
    /// </summary>
    public class MogHouseSessionTests
    {
        private const ushort SimpleBed = 2;

        private static ZoneLoginInfo Login(bool myRoom, ushort room) =>
            default(ZoneLoginInfo) with { LoginState = myRoom ? SaveLoginState.MyRoom : SaveLoginState.Game, MyroomMapNumber = room };

        private static ZoneCollisionMesh Floor() => new(new List<CollisionTriangle>
        {
            new(new Vector3(-10, 0, -10), new Vector3(10, 0, -10), new Vector3(10, 0, 10), -Vector3.UnitY, false, CollisionTerrain.Wood, false),
            new(new Vector3(-10, 0, -10), new Vector3(10, 0, 10), new Vector3(-10, 0, 10), -Vector3.UnitY, false, CollisionTerrain.Wood, false),
        });

        private static byte[] PlacedExt(byte x, byte z)
        {
            var ext = new byte[24];
            ext[1] = 0x40;
            ext[6] = x;
            ext[8] = z;
            return ext;
        }

        [Fact]
        public void PlacedPiece_StandsInTheRoomsCollision_AndFollowsTheCameraSetting()
        {
            string name = "MogHouseCollision_" + Guid.NewGuid().ToString("N");
            string path = CameraConfigSessionTests.SettingsPath(name);
            try
            {
                using var session = new CharacterSession(name, 1001, "fixture", new SessionNetworkManager("127.0.0.1", 54230), new InputProfileHub(new InputProfile()));
                var menus = session.ActionService.Menus;
                menus.ItemLookup = id => id == SimpleBed ? new ItemRecord { ItemId = SimpleBed, Name = "Simple Bed", ItemType = MogHouseFurniture.FurnishingItemType } : null;
                menus.MogHouseLayout.InfoOf = id => id == SimpleBed ? new FurnitureInfo(FurnitureFlags.Floor, 4, 6, 120) : null;
                var world = session.World;

                // Into the home nation's room (S2C 0x00A), its mesh, then the bed from the Mog Safe (S2C 0x020).
                world.UpdateZoneLoginInfo(Login(true, 0x121));
                world.CurrentZoneId = 230;
                world.RefreshMapZone();
                var room = Floor();
                world.Collision = room;
                Assert.Same(room, world.Collision);
                session.Inventory.SetItemAttributes(ContainerId.MogSafe, 1, SimpleBed, 1, 0, ItemLockFlag.Normal, PlacedExt(0, 18));
                Assert.Equal(room.TriangleCount + 10, world.Collision!.TriangleCount);
                Assert.Contains(world.Collision.Triangles.ToArray(), t => t.IsWall && !t.CameraTransparent);

                // Config's "Furniture Camera Collision" off: the camera passes through, the walls stay.
                session.ActionService.UiSettings.SetValue(StockUiSettingKey.FurnitureCameraCollision, 0);
                var walls = Array.FindAll(world.Collision!.Triangles.ToArray(), t => t.IsWall);
                Assert.Equal(8, walls.Length);
                Assert.All(walls, t => Assert.True(t.CameraTransparent));

                // Out to the city: no furniture in the city's collision.
                world.UpdateZoneLoginInfo(Login(false, 0x1FF));
                world.RefreshMapZone();
                var city = Floor();
                world.Collision = city;
                Assert.Same(city, world.Collision);
            }
            finally { CameraConfigSessionTests.DeleteSettings(path); }
        }

        /// <summary>
        /// A room's zone-in prints the Mog House line (#509, retail 2026-12-08), and the char sync's host id (S2C 0x067
        /// <c>UniqueNoMog</c>, which LandSandBoat sends only on a visit) makes it a visit: the host's furniture shows and Layout
        /// is not the visitor's.
        /// </summary>
        [Fact]
        public void RoomZoneIn_PrintsTheMogHouseLine_AndTheHostIdMakesItAVisit()
        {
            string name = "MogHouseVisit_" + Guid.NewGuid().ToString("N");
            string path = CameraConfigSessionTests.SettingsPath(name);
            try
            {
                using var session = new CharacterSession(name, 1001, "fixture", new SessionNetworkManager("127.0.0.1", 54230), new InputProfileHub(new InputProfile()));
                session.LocalPlayer.ServerId = 1001;
                session.ActionService.ZoneName = _ => "Southern San d'Oria";
                var lines = new List<string>();
                session.Chat.Log.LineAdded += line => lines.Add(line.Text);
                var world = session.World;

                world.UpdateZoneLoginInfo(Login(true, 0x121));
                world.CurrentZoneId = 230;
                world.RefreshMapZone();
                world.NotifyZoneEntered(230);
                Assert.Contains("=== Area: Mog House 1F ===", lines);

                var house = session.ActionService.Menus.MogHouse!;
                Assert.False(house.Visiting);
                Assert.True(house.ShowsOwnFurniture);

                // S2C 0x067 mode 2 for the player, naming host 6 in UniqueNoMog (+28).
                byte[] sync = new byte[40];
                BinaryPrimitives.WriteUInt16LittleEndian(sync, (ushort)((int)EntitySyncMode.Player | (10 << 6)));
                BinaryPrimitives.WriteUInt32LittleEndian(sync.AsSpan(4, 4), 1001);
                BinaryPrimitives.WriteUInt32LittleEndian(sync.AsSpan(28, 4), 6);
                session.LocalPlayer.ApplyCharSync(new EntitySyncPacket(sync));

                Assert.True(house.Visiting);
                Assert.True(house.ShowsFurniture);
                Assert.False(house.ShowsOwnFurniture);
            }
            finally { CameraConfigSessionTests.DeleteSettings(path); }
        }

        /// <summary>
        /// Confirm on the room's door: "Change floors." is offered on the first floor once S2C 0x067's <c>MogExpansionFlag</c>
        /// says the second is unlocked, and always on the second (S2C 0x00A <c>MyroomSubMapNumber</c> 2, #509 C1).
        /// </summary>
        [Theory]
        [InlineData(0x121, 0, false, true)]
        [InlineData(0x121, 0, true, false)]
        [InlineData(0x267, 2, false, false)]
        [InlineData(0x267, 2, true, false)]
        public async System.Threading.Tasks.Task Door_OffersChangeFloors_WhenTheSecondFloorIsUnlocked(int room, int subMap, bool unlocked, bool greyed)
        {
            string name = "MogHouseFloors_" + Guid.NewGuid().ToString("N");
            string path = CameraConfigSessionTests.SettingsPath(name);
            try
            {
                using var session = new CharacterSession(name, 1001, "fixture", new SessionNetworkManager("127.0.0.1", 54230), new InputProfileHub(new InputProfile()));
                session.LocalPlayer.ServerId = 1001;
                var menus = session.ActionService.Menus;
                menus.Library = UiResourceLibrary.FromDefinitions(new[] { StockUiQueryMenuTests.QueryTemplate() });
                session.World.UpdateZoneLoginInfo(Login(true, (ushort)room) with { MyroomSubMapNumber = (byte)subMap, MyRoomExitBit = (byte)MogHouseExitBit.SandOria });
                session.World.CurrentZoneId = 230;
                session.World.RefreshMapZone();

                // S2C 0x067 mode 2 for the player, with MogExpansionFlag at packet 0x27 (payload +35).
                byte[] sync = new byte[40];
                BinaryPrimitives.WriteUInt16LittleEndian(sync, (ushort)((int)EntitySyncMode.Player | (40 << 6)));
                BinaryPrimitives.WriteUInt32LittleEndian(sync.AsSpan(4, 4), 1001);
                sync[35] = unlocked ? (byte)1 : (byte)0;
                session.LocalPlayer.ApplyCharSync(new EntitySyncPacket(sync));
                Assert.Equal(unlocked, session.LocalPlayer.CharSync.MogExpansionUnlocked);

                session.ActionService.SetTarget(new WorldEntity(MogHouseRooms.ExitDoorServerId, 1, EntityType.Door) { Name = "Door", IsSpawned = true });
                await session.ActionService.TalkToTargetAsync();

                var menu = menus.Top;
                Assert.NotNull(menu);
                Assert.True(menu!.IsQuery);
                Assert.Equal(4, menu.QueryOptions.Count);
                Assert.Equal(greyed, menu.QueryOptions[MogHouseExitMenu.ChangeFloors - 1].Greyed);
            }
            finally { CameraConfigSessionTests.DeleteSettings(path); }
        }
    }
}
