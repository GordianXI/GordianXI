// tests/Gordian.Engine.Tests/Macros/MacroSessionCombatTests.cs
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Gordian.Engine.Input;
using Gordian.Engine.Macros;
using Gordian.Core.Network;
using Gordian.Engine.Tests.Ui;
using Gordian.Engine.Sessions;
using Gordian.Engine.Ui;
using Gordian.Core.World;
using Xunit;

namespace Gordian.Engine.Tests.Macros
{
    /// <summary>Macros through a whole character session while engaged (#339 round 2, A22): key, tick, runner, chat and log.</summary>
    public class MacroSessionCombatTests
    {
        [Fact]
        public async Task EngagedSession_CtrlDigitRunsAndEchoes()
        {
            var net = new SessionNetworkManager("127.0.0.1", 54231) { CurrentState = SessionState.ActiveInWorld };
            var session = new CharacterSession("MacroCombatTester" + Guid.NewGuid().ToString("N")[..6], 77, "acct", net);
            // A library of its own, so the test never saves into the macros folder.
            var library = new MacroLibrary();
            library.ReplaceAll(new[] { new[] { new Macro("Echo", new[] { "/echo engaged ok" }) } }, null, 0, 0);
            session.Macros.Library = library;

            session.LocalPlayer.ServerId = 0x01020304;
            session.World.UpsertEntity(new WorldEntity(0x01020304, 10, EntityType.Player) { Name = "Tester", Position = Vector3.Zero });
            session.World.UpsertEntity(new WorldEntity(0x01000022, 34, EntityType.Monster) { Name = "Wild Rabbit", Position = new Vector3(3, 0, 0), Hpp = 100 });
            session.ActionService.Menus.Library = StockUiMenuControllerTests.SyntheticLibrary();
            Assert.True(session.ActionService.SetTargetByServerId(0x01000022));
            session.Combat.Engage(0x01000022, 34);
            Assert.True(session.ActionService.OpenTargetCommandMenu());

            var input = session.InputState;
            void Tick() => session.Locomotion.Update(TimeSpan.FromMilliseconds(16));
            Tick();
            input.SetModifiers(InputModifiers.Control);
            input.SetKeyDown(GordianKey.LeftCtrl);
            Tick();
            Assert.Null(MacroController.BlockReason(session.ActionService.Menus, session.Chat));
            Assert.Equal(MacroPalette.Ctrl, session.Macros.ShownPalette);
            input.SetKeyDown(GordianKey.D1);
            Tick();
            await session.Macros.Runner.Current;
            var lines = new List<ChatLogLine>();
            session.Chat.Log.CopyVisible(1, 20, lines);
            Assert.Contains(lines, l => l.Text == "engaged ok" && l.Channel == ChatLogChannel.Echo);
        }

        /// <summary>A session whose Ctrl1 echoes, waits ten minutes, then echoes again; the macro is started and left waiting.</summary>
        private static async Task<CharacterSession> SessionWaitingInAMacro()
        {
            var net = new SessionNetworkManager("127.0.0.1", 54231) { CurrentState = SessionState.ActiveInWorld };
            var session = new CharacterSession("MacroWaitTester" + Guid.NewGuid().ToString("N")[..6], 78, "acct", net);
            var library = new MacroLibrary();
            library.ReplaceAll(new[] { new[] { new Macro("Wait", new[] { "/echo before", "/wait 600", "/echo after" }) } }, null, 0, 0);
            session.Macros.Library = library;
            session.World.CurrentZoneId = 230;
            var waiting = new TaskCompletionSource();
            session.Macros.Runner.Delay = async (time, token) =>
            {
                waiting.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            };
            session.Macros.RunKey(MacroPalette.Ctrl, 0);
            await waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(session.Macros.Runner.IsRunning);
            return session;
        }

        private static List<string> Echoes(CharacterSession session)
        {
            var lines = new List<ChatLogLine>();
            session.Chat.Log.CopyVisible(1, 20, lines);
            return lines.Where(l => l.Channel == ChatLogChannel.Echo).Select(l => l.Text).ToList();
        }

        [Fact]
        public async Task ZoneChange_StopsAWaitingMacro()
        {
            var session = await SessionWaitingInAMacro();
            session.World.CurrentZoneId = 231;
            await session.Macros.Runner.Current.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(session.Macros.Runner.IsRunning);
            Assert.Equal(new[] { "before" }, Echoes(session));
            session.Dispose();
        }

        [Fact]
        public async Task Dispose_StopsAWaitingMacro()
        {
            var session = await SessionWaitingInAMacro();
            session.Dispose();
            await session.Macros.Runner.Current.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(session.Macros.Runner.IsRunning);
            Assert.Equal(new[] { "before" }, Echoes(session));
        }
    }
}
