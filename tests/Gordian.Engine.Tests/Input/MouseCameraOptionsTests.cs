using System;
using System.Numerics;
using Gordian.Core.World;
using Gordian.Engine.Graphics;
using Gordian.Engine.Input;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Input;

/// <summary>#1285: Mouse Control, Screen Edge Panning and Camera View of the Mouse/Cam. page.</summary>
public class MouseCameraOptionsTests
{
    private readonly InputState _input = new();
    private readonly StockUiPointer _pointer = new();
    private readonly PlayerEntity _player = new(1001, 0) { IsSpawned = true };
    private readonly PlayerLocomotionController _controller;

    public MouseCameraOptionsTests()
    {
        var world = new WorldState();
        world.UpsertEntity(_player);
        _controller = new PlayerLocomotionController(_input, InputProfile.CreateCompact(), world, new LocalPlayerState { ServerId = 1001 })
        {
            CameraYaw = 0f,
            Pointer = _pointer,
        };
        _pointer.SetSurface(1000, 800);
        _pointer.SetCharacterPoint(new Vector2(0.5f, 0.5f));
        Tick(1);
    }

    /// <summary>Ticks of 16 ms past <see cref="MouseSticks.HoldSeconds"/>, after which the held left button moves the character (#1375).</summary>
    private const int HoldTicks = (int)(MouseSticks.HoldSeconds / 0.016f) + 2;

    private void Tick(int count)
    {
        for (int i = 0; i < count; i++) _controller.Update(TimeSpan.FromMilliseconds(16));
    }

    private static float Wrap(float degrees) => MathF.IEEERemainder(degrees, 360f);

    [Fact]
    public void FreshRows_AreType1_NoPanning_Normal()
    {
        Assert.Equal(default, MouseCameraOptions.FromSettings(new StockUiSettings()));
        var settings = new StockUiSettings();
        settings.SetValue(StockUiSettingKey.MouseControlType, 2);
        settings.SetValue(StockUiSettingKey.ScreenEdgePanning, 1);
        settings.SetValue(StockUiSettingKey.CameraView, 1);
        Assert.Equal(new MouseCameraOptions(true, true, true), MouseCameraOptions.FromSettings(settings));
    }

    /// <summary>The same press and pointer, right of where the button went down but left of the character, runs opposite ways.</summary>
    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, -1)]
    public void HeldLeftButton_RunsFromThePressOrFromTheCharacter(bool characterReference, int side)
    {
        _controller.MouseCamera = new MouseCameraOptions(characterReference, false, false);
        _pointer.MoveTo(100, 400);
        _input.SetMouseButtonDown(MouseButton.Left);
        Tick(1);
        _pointer.MoveTo(200, 400);
        Tick(HoldTicks + 10);
        var right = WorldEntity.RightOf(0f);
        Assert.Equal(side, Math.Sign(Vector2.Dot(new Vector2(_player.Position.X, _player.Position.Z), right)));

        _input.SetMouseButtonUp(MouseButton.Left);
        Tick(1);
        Assert.Equal(0, _player.Speed);
    }

    [Fact]
    public void HeldInPlace_DoesNotMove_AndADragKeepsGoingOffTheViewport()
    {
        _pointer.MoveTo(500, 400);
        _input.SetMouseButtonDown(MouseButton.Left);
        Tick(1);
        _pointer.MoveTo(505, 395);
        Tick(HoldTicks + 5);
        Assert.Equal(Vector3.Zero, _player.Position);

        _pointer.MoveTo(500, 300);
        Tick(1);
        Assert.NotEqual(0, _player.Speed);
        _pointer.Leave();
        Tick(1);
        Assert.NotEqual(0, _player.Speed);
    }

    [Fact]
    public void EdgePanning_IsOffByDefault_AndNeedsTheFocusAndNoCameraDrag()
    {
        _pointer.MoveTo(999, 400);
        Tick(5);
        Assert.Equal(0f, _controller.CameraYaw);

        _controller.MouseCamera = new MouseCameraOptions(false, true, false);
        _pointer.MoveTo(999, 400, focused: false);
        Tick(5);
        Assert.Equal(0f, _controller.CameraYaw);

        _pointer.MoveTo(999, 400);
        _input.SetMouseButtonDown(MouseButton.Right);
        Tick(5);
        Assert.Equal(0f, _controller.CameraYaw);

        _input.SetMouseButtonUp(MouseButton.Right);
        Tick(5);
        Assert.NotEqual(0f, _controller.CameraYaw);
    }

    /// <summary>First person turns toward the edge; third person follows the axis rows, so retail's Inverted default looks toward it.</summary>
    [Theory]
    [InlineData(CameraMode.FirstPerson, false, 1)]
    [InlineData(CameraMode.ThirdPersonOrbital, true, 1)]
    [InlineData(CameraMode.ThirdPersonOrbital, false, -1)]
    public void EdgePanning_AtTheRightEdge_TurnsTheView(CameraMode mode, bool inverted, int sign)
    {
        _controller.CameraMode = mode;
        _controller.CameraInversion = new CameraInversion(inverted, inverted, false, false);
        _controller.MouseCamera = new MouseCameraOptions(false, true, false);
        _pointer.MoveTo(999, 400);
        Tick(5);
        Assert.Equal(sign, Math.Sign(Wrap(_controller.CameraYaw)));
    }

    [Fact]
    public void EdgePanning_UpAndDown_IsThirdPersonOnly()
    {
        var surface = new Vector2(1000, 800);
        Assert.Equal(new Vector2(0, MouseSticks.EdgeTilt), MouseSticks.EdgePan(new Vector2(500, 0), surface, firstPerson: false));
        Assert.Equal(Vector2.Zero, MouseSticks.EdgePan(new Vector2(500, 0), surface, firstPerson: true));
        Assert.Equal(new Vector2(-MouseSticks.EdgeTilt, -MouseSticks.EdgeTilt), MouseSticks.EdgePan(new Vector2(0, 799), surface, firstPerson: false));
        Assert.Equal(Vector2.Zero, MouseSticks.EdgePan(new Vector2(500, 400), surface, firstPerson: false));
    }

    private void Hold(float seconds, params GordianKey[] keys)
    {
        foreach (var key in keys) _input.SetKeyDown(key);
        for (int i = 0; i < seconds * 60; i++) _controller.Update(TimeSpan.FromSeconds(1.0 / 60.0));
    }

    /// <summary>Retail on local LSB, 2026-12-15: the heading's steady rate with Chase Cam on, keys held 4 s.</summary>
    [Theory]
    [InlineData(67f, GordianKey.W, GordianKey.A)]
    [InlineData(143f, GordianKey.A)]
    [InlineData(205f, GordianKey.S, GordianKey.A)]
    public void ChaseCam_SwingsBehindARunAtRetailsRate(float degreesPerSecond, params GordianKey[] keys)
    {
        _controller.MouseCamera = new MouseCameraOptions(false, false, true);
        Hold(2f, keys);
        float turned = 0f, last = _controller.CameraYaw;
        for (int i = 0; i < 60; i++)
        {
            _controller.Update(TimeSpan.FromSeconds(1.0 / 60.0));
            turned += Wrap(_controller.CameraYaw - last);
            last = _controller.CameraYaw;
        }
        Assert.InRange(-turned, degreesPerSecond * 0.95f, degreesPerSecond * 1.05f);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ChaseCam_CoastsOnAfterTheRun_NormalStaysPut(bool chase)
    {
        _controller.MouseCamera = new MouseCameraOptions(false, false, chase);
        Hold(2f, GordianKey.A);
        _input.SetKeyUp(GordianKey.A);
        Tick(1);
        float stopped = _controller.CameraYaw;
        Tick(120);
        float coasted = -Wrap(_controller.CameraYaw - stopped);
        if (chase) Assert.InRange(coasted, 30f, 60f);
        else Assert.Equal(0f, coasted);

        // Standing, the view stays where it is put, with Chase Cam too (retail).
        float settled = _controller.CameraYaw;
        _input.SetKeyDown(GordianKey.J);
        Tick(30);
        _input.SetKeyUp(GordianKey.J);
        Tick(1);
        float turned = _controller.CameraYaw;
        Assert.NotEqual(settled, turned);
        Tick(60);
        Assert.Equal(turned, _controller.CameraYaw);
    }

    [Fact]
    public void ScreenFraction_OfTheLookAtPoint_IsTheMiddleOfThePicture()
    {
        var camera = new ViewportCamera();
        camera.Update(new Vector3(3, 1, -2), 20f, 70f, 8f, 16f / 9f);
        var middle = camera.ScreenFraction(camera.Target)!.Value;
        Assert.Equal(0.5f, middle.X, 3);
        Assert.Equal(0.5f, middle.Y, 3);
        Assert.True(camera.ScreenFraction(camera.Target - Vector3.UnitY)!.Value.Y > 0.5f); // below is further down the picture
        Assert.Null(camera.ScreenFraction(camera.Position - camera.Forward));
    }
}
