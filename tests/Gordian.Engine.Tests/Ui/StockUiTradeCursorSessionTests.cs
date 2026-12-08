// tests/Gordian.Engine.Tests/Ui/StockUiTradeCursorSessionTests.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using Gordian.Core.Network;
using Gordian.Core.Resources.Ui;
using Gordian.Core.World;
using Gordian.Engine.Actions;
using Gordian.Engine.Graphics;
using Gordian.Engine.Sessions;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>The session's wiring of Trade's sub-target cursor (#756): where it starts, what it may land on, its help line.</summary>
    public class StockUiTradeCursorSessionTests
    {
        private const uint SelfId = 0x0102_0304, RabbitId = 0x0100_0022, NpcId = 0x0100_0042, PlayerId = 0x0103_0000,
            TrustId = 0x0100_0700, PetId = 0x0100_0701, DoorId = 0x0100_0050;

        private static CharacterSession NewSession()
        {
            var net = new SessionNetworkManager("127.0.0.1", 54231) { CurrentState = SessionState.ActiveInWorld };
            var session = new CharacterSession("TradeCursorTester" + Guid.NewGuid().ToString("N")[..6], 77, "acct", net);
            session.LocalPlayer.ServerId = SelfId;
            session.World.UpsertEntity(new WorldEntity(SelfId, 10, EntityType.Player) { Name = "Tester", Position = Vector3.Zero });
            session.World.UpsertEntity(new WorldEntity(RabbitId, 34, EntityType.Monster) { Name = "Wild Rabbit", Position = new Vector3(2, 0, 0), Hpp = 100 });
            // A trust, a pet and a door nearer than any NPC: the cursor's flags take them, Trade does not.
            session.World.UpsertEntity(new WorldEntity(TrustId, 0x700, EntityType.Trust) { Name = "Shantotto", Position = new Vector3(1, 0, 0) });
            session.World.UpsertEntity(new WorldEntity(PetId, 0x701, EntityType.Pet) { Name = "Carbuncle", Position = new Vector3(1.5f, 0, 0) });
            session.World.UpsertEntity(new WorldEntity(DoorId, 0x50, EntityType.Door) { Name = "Door", Position = new Vector3(2.5f, 0, 0) });
            session.World.UpsertEntity(new WorldEntity(NpcId, 66, EntityType.Npc) { Name = "Ceraule", Position = new Vector3(4, 0, 0) });
            session.World.UpsertEntity(new WorldEntity(PlayerId, 1025, EntityType.Player) { Name = "Caliper", Position = new Vector3(5, 0, 0) });
            return session;
        }

        /// <summary>A main menu of twelve rows (Trade is the eighth, button 7 in the controller's map).</summary>
        private static UiResourceLibrary MainMenuLibrary()
        {
            var buttons = new List<UiMenuButton>();
            for (int i = 1; i <= 12; i++)
            {
                buttons.Add(new UiMenuButton
                {
                    ButtonId = (short)i, X = 16, Y = (short)(6 + 16 * (i - 1)), Width = 88, Height = 16,
                    NavUp = (sbyte)(i == 1 ? 12 : i - 1), NavDown = (sbyte)(i == 12 ? 1 : i + 1), NavLeft = (sbyte)i, NavRight = (sbyte)i,
                });
            }
            return UiResourceLibrary.FromDefinitions(new[]
            {
                new UiMenuDefinition
                {
                    Name = StockUiMenuEntries.MainMenu,
                    Frame = new UiMenuFrame { X = 384, Y = 48, Width = 112, Height = 202, Anchor = UiAnchor.TopRight },
                    Buttons = buttons,
                },
            });
        }

        /// <summary>Starts Trade's cursor on yourself, as Trade from your own command menu does.</summary>
        private static SubTargetSelection StartOnYourself(CharacterSession session, Action<uint>? onConfirm = null)
        {
            Assert.True(session.ActionService.Menus.TradeSubTarget!(SelfId, StockUiTrade.SelectTargetHelp, onConfirm ?? (_ => { })));
            return session.ActionService.SubTargeting!;
        }

        [Fact]
        public void OnYourself_TheCursorStartsOnYou_WithTradesNameAndHelpLine()
        {
            using var session = NewSession();
            var cursor = StartOnYourself(session);
            Assert.Equal(SelfId, cursor.Current.ServerId); // retail starts on yourself, though Confirm refuses you
            Assert.Equal(StockUiTrade.Title, cursor.Name);
            Assert.Equal(StockUiTrade.SelectTargetHelp, cursor.Help);
            Assert.Equal(ActionTargetFlags.Party | ActionTargetFlags.Alliance | ActionTargetFlags.Outsider | ActionTargetFlags.Npc, cursor.Allowed);
        }

        [Theory]
        [InlineData(RabbitId)]
        [InlineData(TrustId)]
        [InlineData(PetId)]
        [InlineData(DoorId)]
        [InlineData(SelfId)] // once left, yourself is not in the ring (retail)
        public void TheCursorCannotMoveOntoWhatCannotTrade(uint serverId)
        {
            using var session = NewSession();
            StartOnYourself(session);
            Assert.True(session.ActionService.MoveSubTarget(PlayerId));
            Assert.False(session.ActionService.MoveSubTarget(serverId));
        }

        [Fact]
        public void TheTargetKeysRing_HoldsPlayersAndNpcsOnly()
        {
            // The entities stand in a line east of you; a camera behind you looking east sees them all.
            using var session = NewSession();
            StartOnYourself(session);
            var camera = new ViewportCamera();
            camera.SetPose(new CameraPose(new Vector3(-10f, 3f, 0f), new Vector3(5f, 0f, 0f), 0f, 60f), 16f / 9f);
            var ring = session.ActionService.SubTargetCandidates(camera).ConvertAll(c => c.ServerId);
            Assert.Contains(NpcId, ring);
            Assert.Contains(PlayerId, ring);
            Assert.DoesNotContain(RabbitId, ring);
            Assert.DoesNotContain(TrustId, ring);
            Assert.DoesNotContain(PetId, ring);
            Assert.DoesNotContain(DoorId, ring);
        }

        [Fact]
        public async Task Confirm_HandsThePickBack_AndEndsTheCursor()
        {
            using var session = NewSession();
            var picked = new List<uint>();
            StartOnYourself(session, picked.Add);
            Assert.True(session.ActionService.MoveSubTarget(NpcId));
            await session.ActionService.ConfirmSubTargetAsync();
            Assert.Equal(new[] { NpcId }, picked);
            Assert.Null(session.ActionService.SubTargeting);
        }

        [Fact]
        public void TheSession_ForgetsAWaitingRequest_WhenWeZone_AndKnowsWhoIsStillHere()
        {
            using var session = NewSession();
            var menus = session.ActionService.Menus;
            Assert.True(menus.TradeEntityPresent!(PlayerId));
            Assert.False(menus.TradeEntityPresent!(0x0109_9999)); // never seen, or despawned
            session.Inventory.ReceiveTradeRequest(PlayerId, 1025);
            session.World.CurrentZoneId = 230;
            session.World.CurrentZoneId = 231; // zoning
            Assert.Equal(0u, session.Inventory.TradeRequesterServerId);
        }

        [Fact]
        public void AZoneChange_EndsYourPendingRequest()
        {
            // The session wires the world's zone change to the menus; without it the first Trade after zoning would only
            // withdraw a request the server has already dropped. The senders complete at once, so Trade sends before it returns.
            using var session = NewSession();
            var menus = session.ActionService.Menus;
            var sent = new List<string>();
            menus.TradeRequest = (id, _) =>
            {
                sent.Add($"0x032 {id:X8}");
                return Task.CompletedTask;
            };
            menus.TradeRespond = (kind, _) =>
            {
                sent.Add($"0x033 {kind}");
                return Task.CompletedTask;
            };
            menus.Library = MainMenuLibrary();
            Assert.True(session.ActionService.SetTargetByServerId(PlayerId));
            void MainMenuTrade()
            {
                menus.CloseAll();
                Assert.True(menus.OpenMainMenu());
                menus.Top!.SelectedButtonId = 7; // Trade
                menus.Activate();
            }
            MainMenuTrade();
            session.World.CurrentZoneId = 230;
            session.World.CurrentZoneId = 231; // zoning
            MainMenuTrade();
            Assert.Equal(new[] { "0x032 01030000", "0x032 01030000" }, sent);
        }

        [Fact]
        public void WithNothingTargeted_TheCursorStartsOnTheNearestPlayerOrNpc()
        {
            using var session = NewSession();
            Assert.True(session.ActionService.Menus.TradeSubTarget!(0, StockUiTrade.SelectTargetHelp, _ => { }));
            // The trust, pet, rabbit and door are all nearer, but none of them can trade.
            Assert.Equal(NpcId, session.ActionService.SubTargeting!.Current.ServerId);
        }
    }
}
