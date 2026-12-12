// tests/Gordian.Engine.Tests/Actions/CameraPoseCommandTests.cs
using System;
using System.Numerics;
using System.Threading.Tasks;
using Gordian.Core.Config;
using Gordian.Core.Network;
using Gordian.Core.Network.Packets;
using Gordian.Core.World;
using Gordian.Engine.Actions;
using Gordian.Engine.Graphics;
using Xunit;

namespace Gordian.Engine.Tests.Actions
{
    /// <summary><c>/campose</c> (#766): routing, parsing and bad input.</summary>
    public sealed class CameraPoseCommandTests
    {
        private static PlayerActionService CreateService(CameraPoseOverride? camera)
        {
            var profile = new SessionProfile();
            var world = new WorldState();
            var localPlayer = new LocalPlayerState { ServerId = 0x01020304 };
            Task Send(ReadOnlyMemory<byte> chunk, bool urgent) => Task.CompletedTask;
            return new PlayerActionService(profile, world, localPlayer,
                new CombatPacketModule(new CombatState(), localPlayer, Send), new ChatPacketModule(Send),
                new PartyPacketModule(new PartyState(), Send), new EntityPacketModule(world, localPlayer, Send),
                new LifecyclePacketModule(profile, Send), Send)
            {
                CameraOverride = camera,
            };
        }

        [Theory]
        [InlineData("/campose look 1 2 3 4 5 6", "look 1 2 3 4 5 6")]
        [InlineData("/CAMPOSE get", "get")]
        [InlineData("/campose", "")]
        public void Router_PassesTheArguments(string input, string args)
        {
            var result = ChatCommandRouter.Parse(input);
            Assert.Equal(ChatCommandResultKind.CameraPose, result.Kind);
            Assert.Equal(args, result.Message);
        }

        [Fact]
        public async Task Look_HoldsTheCameraAtTheServerCoordinates()
        {
            var camera = new CameraPoseOverride();
            var service = CreateService(camera);

            var result = await service.ExecuteCommandAsync("/campose look -392 27.98 -462.5 -392 27.98 -452.5", ChatSendKind.Say);

            Assert.True(result.Success);
            Assert.Equal(ChatCommandResultKind.CameraPose, result.CommandKind);
            Assert.Equal(new CameraPose(new Vector3(-392f, 27.98f, -462.5f), new Vector3(-392f, 27.98f, -452.5f), 0f, 60f), camera.Pose);
            Assert.Contains("look -392.000 27.980 -462.500 -392.000 27.980 -452.500 0.000, fov 60.000", result.Message);
        }

        [Fact]
        public void Look_TakesARoll_AndFovChangesTheHeldPose()
        {
            var camera = new CameraPoseOverride();
            var service = CreateService(camera);
            Assert.True(service.ApplyCameraPoseCommand("LOOK 0 0 0 0 0 10 -20.5").Success);
            Assert.Equal(-20.5f, camera.Pose!.RollDegrees);

            var fov = service.ApplyCameraPoseCommand("fov 45");
            Assert.True(fov.Success);
            Assert.Equal(45f, camera.Pose.FieldOfViewDegrees);
            Assert.Equal(-20.5f, camera.Pose.RollDegrees);
        }

        [Fact]
        public void Fov_BeforeLook_IsKeptForIt()
        {
            var camera = new CameraPoseOverride();
            var service = CreateService(camera);
            Assert.Contains("next /campose look", service.ApplyCameraPoseCommand("fov 30").Message);
            Assert.False(camera.IsPosed);
            service.ApplyCameraPoseCommand("look 0 0 0 1 0 0");
            Assert.Equal(30f, camera.Pose!.FieldOfViewDegrees);
        }

        [Theory]
        [InlineData("1", 1f)]
        [InlineData("170", 170f)]
        [InlineData("12.5", 12.5f)]
        public void Fov_TakesItsWholeRange(string text, float degrees)
        {
            var camera = new CameraPoseOverride();
            Assert.True(CreateService(camera).ApplyCameraPoseCommand("fov " + text).Success);
            Assert.Equal(degrees, camera.FieldOfViewDegrees);
        }

        [Fact]
        public void Off_LetsTheCameraGo()
        {
            var camera = new CameraPoseOverride();
            var service = CreateService(camera);
            Assert.Equal("No camera pose is set.", service.ApplyCameraPoseCommand("off").Message);
            service.ApplyCameraPoseCommand("look 0 0 0 1 0 0");
            var off = service.ApplyCameraPoseCommand("off");
            Assert.True(off.Success);
            Assert.False(camera.IsPosed);
        }

        [Fact]
        public void Get_AsksForTheNextFramesView()
        {
            var camera = new CameraPoseOverride();
            string? reported = null;
            camera.Reported += line => reported = line;
            var service = CreateService(camera);

            var get = service.ApplyCameraPoseCommand("get");
            Assert.True(get.Success);
            Assert.Null(reported);
            camera.Drawn(new ViewportCamera(), "third person"); // a fresh camera: eye (0, 5, -10) in display space at the origin
            Assert.Equal("Camera pose (third person): look 0.000 -5.000 -10.000 0.000 0.000 0.000 0.000, fov 57.500", reported); // the viewport's own lens (#746)
        }

        [Theory]
        [InlineData("")]
        [InlineData("spin")]
        [InlineData("look 1 2 3 4 5")]
        [InlineData("look 1 2 3 4 5 6 7 8")]
        [InlineData("look 1 2 3 4 5 six")]
        [InlineData("look 1 2 3 4 5 NaN")]
        [InlineData("look 1 2 3 4 5 6 Infinity")]
        [InlineData("look 1,5 2 3 4 5 6")]
        [InlineData("fov")]
        [InlineData("fov 0.5")]
        [InlineData("fov 171")]
        [InlineData("fov wide")]
        [InlineData("fov 60 16:9")]
        [InlineData("off now")]
        [InlineData("get all")]
        public void BadInput_WarnsAndChangesNothing(string args)
        {
            var camera = new CameraPoseOverride();
            var service = CreateService(camera);
            var result = service.ApplyCameraPoseCommand(args);
            Assert.False(result.Success);
            Assert.Equal(PlayerActionResultKind.Warning, result.Kind);
            Assert.False(camera.IsPosed);
            Assert.Equal(CameraPoseOverride.DefaultFieldOfViewDegrees, camera.FieldOfViewDegrees);
        }

        [Fact]
        public void Look_RefusesAnEyeOnTheLookAtPoint()
        {
            var camera = new CameraPoseOverride();
            var result = CreateService(camera).ApplyCameraPoseCommand("look 1 2 3 1 2.00001 3"); // closer than a view can draw
            Assert.False(result.Success);
            Assert.Contains("must differ", result.Message);
            Assert.False(camera.IsPosed);
        }

        [Fact]
        public void WithoutACharacter_Warns()
        {
            var result = CreateService(null).ApplyCameraPoseCommand("look 0 0 0 1 0 0");
            Assert.False(result.Success);
            Assert.Contains("character in game", result.Message);
        }

        [Fact]
        public async Task Help_ListsTheCommand()
        {
            var service = CreateService(new CameraPoseOverride());
            var all = await service.ExecuteCommandAsync("/commands", ChatSendKind.Say);
            Assert.Contains("/campose look|fov|off|get", all.Message);
            var one = await service.ExecuteCommandAsync("/commands campose", ChatSendKind.Say);
            Assert.StartsWith("Usage: /campose look EX EY EZ TX TY TZ [ROLL]", one.Message);
        }
    }
}
