using System;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Gordian.Core.Config;
using Gordian.Core.Network.Packets;
using Gordian.Core.World;
using Gordian.Engine.Actions;
using Gordian.Engine.Input;
using Gordian.Engine.Tests.Ui;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Input;

/// <summary>
/// #1375, the maintainer on retail, 2026-12-17: the held left button moves the character in Keyboard Size Full and Compact 1 and
/// turns the camera in Compact 2; a click never moves and opens the command menu with nothing targeted.
/// </summary>
public class LeftMouseButtonTests
{
    private const uint Me = 100, Hare = 103;
    private const int HoldTicks = (int)(MouseSticks.HoldSeconds / 0.016f) + 2;

    private readonly WorldState _world = new();
    private readonly LocalPlayerState _local = new() { ServerId = Me };
    private readonly PlayerEntity _player = new(Me, 1) { Name = "Self", IsSpawned = true, Hpp = 100 };
    private readonly InputState _input = new();
    private readonly MouseCameraDrag _drag = new();
    private readonly PlayerActionService _service;
    private readonly PlayerLocomotionController _controller;

    public LeftMouseButtonTests()
    {
        _world.UpsertEntity(_player);
        Task Send(ReadOnlyMemory<byte> bytes, bool _) => Task.CompletedTask;
        _service = new PlayerActionService(new SessionProfile(), _world, _local, new CombatPacketModule(new CombatState(), _local, Send),
            new ChatPacketModule(Send), new PartyPacketModule(new PartyState(), Send), new EntityPacketModule(_world, _local, Send),
            new LifecyclePacketModule(new SessionProfile(), Send), Send);
        _service.Menus.Library = StockUiMenuControllerTests.SyntheticLibrary();
        _controller = new PlayerLocomotionController(_input, Profile(KeyboardMode.Full), _world, _local, _service) { CameraYaw = 0f };
        _service.UiPointer.SetSurface(1000, 800);
        _service.UiPointer.SetCharacterPoint(new Vector2(0.5f, 0.5f));
        Tick(1);
    }

    private static InputProfile Profile(KeyboardMode mode)
    {
        var profile = InputProfile.CreateDefault();
        profile.KeyboardLayout!.Mode = mode;
        return KeyboardLayout.Resolve(profile, mode);
    }

    private void Tick(int count)
    {
        for (int i = 0; i < count; i++) _controller.Update(TimeSpan.FromMilliseconds(16));
    }

    // The viewport window's part: the pointer, the buttons and the camera drag.
    private void Move(float x, float y)
    {
        _service.UiPointer.MoveTo(x, y);
        var travel = _drag.Move(new Vector2(x, y), _controller.LeftButtonTurnsCamera);
        if (travel != Vector2.Zero) _input.AddMouseDelta(travel.X, travel.Y);
    }

    private void Press(MouseButton button, bool click = true)
    {
        _input.SetMouseButtonDown(button, click);
        _drag.Press(button);
    }

    private void Release(MouseButton button)
    {
        _input.SetMouseButtonUp(button);
        _drag.Release(button);
    }

    private void Click(float x, float y, int ticks = 3)
    {
        Move(x, y);
        Press(MouseButton.Left);
        Tick(ticks);
        Release(MouseButton.Left);
        Tick(2);
    }

    private string[] MenuRows => _service.Menus.Top?.CommandRows.Select(r => r.Label.Text).ToArray() ?? Array.Empty<string>();

    private static readonly string[] Untargeted = { "Chat", "Magic", "Abilities", "Trust", "Items" };

    [Theory]
    [InlineData(KeyboardMode.Full, false, true)]
    [InlineData(KeyboardMode.Full, true, true)]
    [InlineData(KeyboardMode.Compact1, false, true)]
    [InlineData(KeyboardMode.Compact1, true, true)]
    [InlineData(KeyboardMode.Compact2, false, false)]
    [InlineData(KeyboardMode.Compact2, true, false)]
    public void Held_MovesTheCharacter_ExceptInCompact2(KeyboardMode mode, bool type2, bool moves)
    {
        _controller.Profile = Profile(mode);
        _controller.MouseCamera = new MouseCameraOptions(type2, false, false);
        Move(500, 600);
        Press(MouseButton.Left);
        Tick(1);
        Move(500, 700);
        Tick(HoldTicks - 5);
        Assert.Equal(Vector3.Zero, _player.Position); // not before the button has been held

        Tick(10);
        Assert.Equal(moves, _player.Position != Vector3.Zero);
        Release(MouseButton.Left);
        Tick(2);
        Assert.Equal(0, _player.Speed);
        Assert.False(_service.Menus.IsOpen);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Compact2_TurnsTheCameraExactlyAsTheRightButton(bool inverted)
    {
        (float Yaw, float Pitch) Drag(MouseButton button)
        {
            _controller.CameraYaw = 90f;
            _controller.CameraPitch = 20f;
            Move(300, 300);
            Press(button);
            Move(300, 300);
            Tick(1);
            Move(340, 310);
            Tick(1);
            Release(button);
            Tick(1);
            return (_controller.CameraYaw, _controller.CameraPitch);
        }

        _controller.CameraInversion = new CameraInversion(inverted, inverted, inverted, inverted);
        _controller.Profile = Profile(KeyboardMode.Compact2);
        var right = Drag(MouseButton.Right);
        Assert.NotEqual(90f, right.Yaw);
        Assert.NotEqual(20f, right.Pitch);
        Assert.Equal(right, Drag(MouseButton.Left));

        _controller.Profile = Profile(KeyboardMode.Full);
        Assert.Equal((90f, 20f), Drag(MouseButton.Left));
        Assert.Equal(right, Drag(MouseButton.Right));
    }

    [Fact]
    public void KeyboardSize_CountsAtOnce_UnderAHeldButton()
    {
        Move(500, 600);
        Press(MouseButton.Left);
        Move(500, 600);
        Tick(1);
        Move(500, 700);
        Tick(HoldTicks + 2);
        Assert.NotEqual(0, _player.Speed);
        float yaw = _controller.CameraYaw;

        _controller.Profile = Profile(KeyboardMode.Compact2);
        Tick(2);
        Assert.Equal(0, _player.Speed);
        Assert.Equal(yaw, _controller.CameraYaw); // no jump by the travel so far
        Move(540, 700);
        Tick(1);
        Assert.NotEqual(yaw, _controller.CameraYaw);
    }

    [Fact]
    public void Compact2_HeldLeftButton_StopsEdgePanning()
    {
        _controller.Profile = Profile(KeyboardMode.Compact2);
        _controller.MouseCamera = new MouseCameraOptions(false, true, false);
        Move(999, 400);
        Press(MouseButton.Left);
        Tick(5);
        Assert.Equal(0f, _controller.CameraYaw);
        Release(MouseButton.Left);
        Tick(5);
        Assert.NotEqual(0f, _controller.CameraYaw);
    }

    [Theory]
    [InlineData(KeyboardMode.Full, false)]
    [InlineData(KeyboardMode.Full, true)]
    [InlineData(KeyboardMode.Compact1, false)]
    [InlineData(KeyboardMode.Compact1, true)]
    [InlineData(KeyboardMode.Compact2, false)]
    [InlineData(KeyboardMode.Compact2, true)]
    public void Click_OpensTheCommandMenu_AndNeverMoves(KeyboardMode mode, bool type2)
    {
        _controller.Profile = Profile(mode);
        _controller.MouseCamera = new MouseCameraOptions(type2, false, false);
        Click(900, 100); // far from the character
        Assert.Equal(Vector3.Zero, _player.Position);
        Assert.Equal(Untargeted, MenuRows);
        Assert.Null(_service.CurrentTarget);
    }

    [Fact]
    public void Click_BetweenTwoTicks_IsNotLost()
    {
        Move(900, 100);
        Press(MouseButton.Left);
        Release(MouseButton.Left);
        Tick(1);
        Assert.Equal(Untargeted, MenuRows);
    }

    [Fact]
    public void ALongPress_ADrag_AndTheActivatingPress_AreNotClicks()
    {
        Click(900, 100, HoldTicks);
        Assert.False(_service.Menus.IsOpen);

        Move(100, 100);
        Press(MouseButton.Left);
        Tick(1);
        Move(150, 100);
        Tick(1);
        Release(MouseButton.Left);
        Tick(1);
        Assert.False(_service.Menus.IsOpen);

        Press(MouseButton.Left, click: false);
        Tick(2);
        Release(MouseButton.Left);
        Tick(1);
        Assert.False(_service.Menus.IsOpen);

        Click(150, 100);
        Assert.True(_service.Menus.IsOpen);
    }

    [Fact]
    public void Click_WithATarget_AMenu_TheChatLineOrABinding_OpensNothing()
    {
        var hare = new WorldEntity(Hare, 4, EntityType.Monster) { Name = "Hare", IsSpawned = true, Hpp = 100, Position = new Vector3(0, 0, 3) };
        _world.UpsertEntity(hare);
        _service.SetTarget(hare);
        Click(900, 100);
        Assert.False(_service.Menus.IsOpen);
        Assert.Same(hare, _service.CurrentTarget);
        _service.SetTarget(null);

        Assert.True(_service.Menus.OpenMainMenu());
        var main = _service.Menus.Top;
        Click(900, 100);
        Assert.Same(main, _service.Menus.Top);
        _service.Menus.CloseAll();

        _controller.Chat = new StockUiChat();
        _controller.Chat.Input.Open();
        Click(900, 100);
        Assert.False(_service.Menus.IsOpen);
        _controller.Chat.Input.Cancel();

        var bound = Profile(KeyboardMode.Compact2);
        bound.Bind(InputAction.ToggleWalkRun, new InputChord(MouseButton.Left));
        _controller.Profile = bound;
        Assert.False(_controller.LeftButtonTurnsCamera);
        Click(900, 100);
        Assert.False(_service.Menus.IsOpen);
    }

    /// <summary>A press made while a menu had the input does not open another once that menu is gone.</summary>
    [Fact]
    public void APressMadeWhileAMenuWasOpen_IsNotAClick()
    {
        Assert.True(_service.Menus.OpenMainMenu());
        Move(900, 100);
        Press(MouseButton.Left);
        Tick(1);
        _service.Menus.CloseAll();
        Release(MouseButton.Left);
        Tick(1);
        Assert.False(_service.Menus.IsOpen);
    }

    [Fact]
    public void UntargetedMenu_ClosesWithATarget_AndShowsTheMountedList()
    {
        Click(900, 100);
        _service.SetTarget(_player);
        Assert.False(_service.Menus.IsOpen);

        Assert.Equal(new[] { "Chat", "Dismount" },
            StockUiCommandMenu.Compose(new StockUiTargetContext(StockUiTargetKind.None, 0, "", Mounted: true)).Select(r => r.Label.Text));
        Assert.Contains("Treasure", StockUiCommandMenu.Compose(new StockUiTargetContext(StockUiTargetKind.None, 0, "", HasTreasure: true)).Select(r => r.Label.Text));
    }

    /// <summary>A spell picked from it starts the target cursor as one from the main menu does, not "is no longer here".</summary>
    [Fact]
    public async Task UntargetedMenu_ActionsStartTheTargetCursor()
    {
        Assert.True(_service.OpenUntargetedCommandMenu());
        var request = new StockUiActionRequest(StockUiActionType.Spell, 1, "Cure", ActionTargetFlags.Self, _service.Menus.CommandMenuTarget);
        var result = await _service.Menus.ActionRequested!(request);
        Assert.NotEqual(PlayerActionResultKind.Warning, result.Kind);
        Assert.Same(_player, _service.SubTargeting?.Current);
    }
}
