// src/Gordian.App/Graphics/ImGuiOverlayLayer.cs
using System;
using System.Numerics;
using Hexa.NET.ImGui;
using NeoVeldrid;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// One viewport window's Tier 3 ImGui layer (#30): its own Dear ImGui context (Hexa.NET.ImGui, chosen in
    /// docs/reference/dependencies.md) and <see cref="ImGuiRenderer"/>, created the first time an overlay is shown. A
    /// frame runs NewFrame, the overlays' drawing, Render and the GPU draw in one go under the device's GPU lock, so the
    /// windows' render threads never share ImGui's current context. Input reaches interactive overlays through an
    /// <see cref="ImGuiInputBridge"/> (#380); the performance overlay's windows take none (<c>NoInputs</c>), so with only
    /// it shown nothing is captured from the game.
    /// </summary>
    public sealed unsafe class ImGuiOverlayLayer : IDisposable
    {
        private readonly ImGuiRenderer _renderer;
        private ImGuiContextPtr _context;
        private bool _disposed;

        // GordianXI's style at scale 1 (ApplyStyle), restored before each change of scale so the sizes never compound.
        private readonly ImGuiStyle _baseStyle;
        private float _appliedScale = 1.0f;

        /// <summary>
        /// The scale the overlays are drawn at (#696): their spacing, rounding and fonts grow with it, so on a Retina display
        /// (2) or at Windows' 150 % (1.5) they are the size they are at 100 %. Clamped to 0.5-4.
        /// </summary>
        public float UiScale { get; set; } = 1.0f;

        /// <summary>Indexed draws the last frame submitted.</summary>
        public int LastDrawCalls => _renderer.LastDrawCalls;

        /// <summary>Called right before the overlays' command list is submitted (the GPU pass timer's start mark, #381).</summary>
        public Action? BeforeSubmit
        {
            get => _renderer.BeforeSubmit;
            set => _renderer.BeforeSubmit = value;
        }

        public ImGuiOverlayLayer(GraphicsDevice gd, OutputDescription outputs)
        {
            _renderer = new ImGuiRenderer(gd, outputs);
            var previous = ImGui.GetCurrentContext();
            _context = ImGui.CreateContext();
            ImGui.SetCurrentContext(_context);
            var io = ImGui.GetIO();
            // No imgui.ini or log beside the executable: overlay windows are placed by code every frame.
            io.IniFilename = null;
            io.LogFilename = null;
            io.BackendFlags |= ImGuiBackendFlags.RendererHasVtxOffset | ImGuiBackendFlags.RendererHasTextures;
            // The cursor shape is the viewport window's to set (ImGuiInputBridge.MouseCursor). Keyboard navigation stays off so
            // a visible overlay takes keys only while one of its items is active, never as a standing focus.
            io.ConfigFlags |= ImGuiConfigFlags.NoMouseCursorChange;
            ApplyStyle(ImGui.GetStyle());
            _baseStyle = *ImGui.GetStyle().Handle;
            ImGui.SetCurrentContext(previous);
        }

        /// <summary>Applies <see cref="UiScale"/> to the current context's style when it changed (call with the context current).</summary>
        private void ApplyScale()
        {
            float scale = Math.Clamp(float.IsFinite(UiScale) ? UiScale : 1.0f, 0.5f, 4.0f);
            if (scale == _appliedScale) return;
            var style = ImGui.GetStyle();
            *style.Handle = _baseStyle;
            if (scale != 1.0f) style.ScaleAllSizes(scale);
            style.FontScaleDpi = scale;
            _appliedScale = scale;
        }

        /// <summary>
        /// GordianXI's overlay look (AGENTS.md): ImGui's dark theme, translucent backgrounds and 6 px rounded corners.
        /// </summary>
        public static void ApplyStyle(ImGuiStylePtr style)
        {
            ImGui.StyleColorsDark(style);
            style.WindowRounding = 6.0f;
            style.ChildRounding = 6.0f;
            style.FrameRounding = 4.0f;
            style.PopupRounding = 6.0f;
            style.WindowBorderSize = 1.0f;
            style.WindowPadding = new Vector2(10, 8);
            style.ItemSpacing = new Vector2(8, 3);
            style.Colors[(int)ImGuiCol.WindowBg] = new Vector4(0.06f, 0.07f, 0.09f, 0.72f);
            style.Colors[(int)ImGuiCol.Border] = new Vector4(0.45f, 0.55f, 0.75f, 0.30f);
            style.Colors[(int)ImGuiCol.Separator] = new Vector4(0.45f, 0.55f, 0.75f, 0.30f);
            style.Colors[(int)ImGuiCol.FrameBg] = new Vector4(0.10f, 0.12f, 0.16f, 0.60f);
            style.Colors[(int)ImGuiCol.PlotLines] = new Vector4(0.45f, 0.85f, 0.55f, 1.0f);
            style.Colors[(int)ImGuiCol.PlotHistogram] = new Vector4(0.45f, 0.85f, 0.55f, 1.0f);
        }

        /// <summary>
        /// Runs one ImGui frame at the framebuffer's size: <paramref name="draw"/> issues the overlays' ImGui calls, then the
        /// result is drawn over the framebuffer. Call under the GPU lock. The <paramref name="input"/> queued since the last
        /// frame is applied first and what ImGui wants afterwards is published back to it.
        /// </summary>
        public void Render<TState>(Framebuffer framebuffer, float deltaSeconds, TState state, Action<TState> draw, ImGuiInputBridge? input = null)
        {
            if (_disposed || framebuffer.Width == 0 || framebuffer.Height == 0) return;
            var previous = ImGui.GetCurrentContext();
            ImGui.SetCurrentContext(_context);
            try
            {
                ApplyScale();
                var io = ImGui.GetIO();
                io.DisplaySize = new Vector2(framebuffer.Width, framebuffer.Height);
                io.DisplayFramebufferScale = Vector2.One;
                io.DeltaTime = Math.Clamp(deltaSeconds, 1e-4f, 1.0f);
                if (input != null) ApplyInput(io, input);
                ImGui.NewFrame();
                draw(state);
                if (input != null) input.Publish(io.WantCaptureMouse, io.WantCaptureKeyboard, io.WantTextInput, ImGui.GetMouseCursor());
                ImGui.Render();
                _renderer.Render(ImGui.GetDrawData(), framebuffer);
            }
            finally
            {
                ImGui.SetCurrentContext(previous);
            }
        }

        private static void ApplyInput(ImGuiIOPtr io, ImGuiInputBridge input)
        {
            foreach (var e in input.Drain())
            {
                switch (e.Kind)
                {
                    case ImGuiInputKind.MousePos: io.AddMousePosEvent(e.X, e.Y); break;
                    case ImGuiInputKind.MouseButton: io.AddMouseButtonEvent(e.Code, e.Down); break;
                    case ImGuiInputKind.MouseWheel: io.AddMouseWheelEvent(e.X, e.Y); break;
                    case ImGuiInputKind.Key: io.AddKeyEvent((ImGuiKey)e.Code, e.Down); break;
                    case ImGuiInputKind.Text: io.AddInputCharactersUTF8(e.Text); break;
                    case ImGuiInputKind.Focus: io.AddFocusEvent(e.Down); break;
                }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            var previous = ImGui.GetCurrentContext();
            bool wasCurrent = previous.Handle == _context.Handle;
            ImGui.SetCurrentContext(_context);
            _renderer.DestroyTextures(ImGui.GetPlatformIO().Textures);
            ImGui.DestroyContext(_context);
            _context = ImGuiContextPtr.Null;
            ImGui.SetCurrentContext(wasCurrent ? ImGuiContextPtr.Null : previous);
            _renderer.Dispose();
        }
    }
}
