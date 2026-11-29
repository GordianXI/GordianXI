// tests/Gordian.App.Tests/Graphics/AvaloniaWaylandHandlesTests.cs
using System;
using Avalonia;
using Gordian.App.Graphics;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// Pins the Avalonia.Wayland internals the Wayland viewport and window icon reach through reflection (#687). A bump of
    /// Avalonia that renames or retypes one fails here instead of leaving the viewport blank, or the icon generic, on Wayland.
    /// </summary>
    public class AvaloniaWaylandHandlesTests
    {
        private static readonly System.Reflection.Assembly Wayland = typeof(AvaloniaWaylandPlatformExtensions).Assembly;

        [Fact]
        public void CheckMembers_FindsEveryReflectedMemberInTheReferencedAvaloniaWayland() =>
            Assert.Null(AvaloniaWaylandHandles.CheckMembers(Wayland));

        [Fact]
        public void ReferencedAvaloniaWayland_IsTheVersionTheReflectionWasCheckedOn()
        {
            // The members can stay while their meaning changes (when the surface is created, which thread owns it). On a
            // bump, run the viewport with GORDIAN_WAYLAND=1 on a Wayland desktop and check the window icon, then move this
            // version on.
            Version? version = Wayland.GetName().Version;
            Assert.NotNull(version);
            Assert.Equal("12.2", $"{version!.Major}.{version.Minor}");
        }

        [Fact]
        public void CheckMembers_ReportsTheFirstMissingMember() =>
            Assert.Equal($"type {AvaloniaWaylandHandles.WindowBaseImplType}", AvaloniaWaylandHandles.CheckMembers(typeof(object).Assembly));
    }
}
