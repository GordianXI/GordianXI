// src/Gordian.Engine/Ui/StockUiWindowEffect.cs
using System;
using System.Collections.Generic;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// One frame of a window's opening or closing effect (#698): the panels drawn in the window's place instead of the window.
    /// Each scale is a share of the window's own size, the panel centred on the window's rectangle; 0 draws nothing.
    /// </summary>
    /// <param name="GhostScale">The larger see-through panel that grows ahead of the filled one.</param>
    /// <param name="GhostOpacity">Its opacity, 0-1.</param>
    /// <param name="PanelScale">The filled panel (small and growing, then the oversized one).</param>
    /// <param name="PanelOpacity">Its opacity, 0-1.</param>
    /// <param name="ShowsContents">Whether the window itself is drawn (the effect is over).</param>
    public readonly record struct StockUiWindowEffectFrame(float GhostScale, float GhostOpacity, float PanelScale, float PanelOpacity, bool ShowsContents)
    {
        /// <summary>The window as it is, no effect.</summary>
        public static readonly StockUiWindowEffectFrame Done = new(0, 0, 0, 0, true);

        /// <summary>Nothing drawn (a window waiting for the one it replaces to collapse, or a collapse that has ended).</summary>
        public static readonly StockUiWindowEffectFrame Nothing = new(0, 0, 0, 0, false);
    }

    /// <summary>
    /// Retail's window opening and closing effect (#698), the Config &gt; Window Settings (Shared) "Window Effect" row
    /// (<see cref="StockUiSettingKey.WindowEffect"/>, help text 710 "Display opening/closing visual effects for windows.").
    /// Not in the menu DAT: no Section 0x30 field holds a flag or a timing for it (see docs/ui/stock-ui.md), so the client
    /// plays the same effect on every window, scaled to and centred on the window's own rectangle.
    /// <para>
    /// Measured by AkadenTK on retail under Ashita on local LandSandBoat (West Ronfaure, 2026-12-12, ~29.4 fps, so good to a
    /// frame; the main menu frame by frame, 116 x 196 px). Opening, 12 frames (0.40 s) for every window tried (main menu,
    /// Items list with its description and Options, item action menu, Yes/No, Magic categories, a spell list): frames 0-2 a
    /// solid panel at the centre (0.12, 0.24, 0.34 of the width); frames 3-7 it turns see-through and keeps growing to about
    /// the window's size while it fades (0.49 to 0.93), and a second solid panel grows inside it from 0.12, speeding up, to
    /// 0.50 at frame 8, when the ghost is gone; frames 9-11 the solid panel past the window's size (1.24, 1.30, 1.37); frame
    /// 12 the window with its contents. Closing, about 10 frames (0.31 s): the contents go at once, the oversized panel shrinks
    /// (1.34, 1.28, 1.17) inside a see-through ghost, then drops to a small solid panel (0.45 down to 0.07 over frames 3-8)
    /// while the ghost fades; nothing at frame 10. A window that another replaces collapses for only about 3 frames, and the
    /// new one shows its first panel after that, its contents 12 frames after the key (0.44 s with the frame of latency).
    /// </para>
    /// <para>
    /// PROVISIONAL: how see-through the ghost is (solid for frames 0-2, then 0.5 fading to 0.1; not read off the captures),
    /// the closing ghost's size (1.5 shrinking 0.1 a frame, fading; seen only "around" the oversized panel), and the oversized
    /// panel kept to the width's share on both axes (its height read 1.28-1.54 of the window's).
    /// </para>
    /// </summary>
    public static class StockUiWindowEffect
    {
        /// <summary>Retail's effects run at 30 frames a second; the steps below are in those frames.</summary>
        public const double FrameSeconds = 1.0 / 30;

        /// <summary>From the first panel to the window's contents: 12 frames, every window measured.</summary>
        public const int OpenFrames = 12;

        /// <summary>A closing window's effect: about 10 frames (the main menu on Escape; Items 11).</summary>
        public const int CloseFrames = 10;

        /// <summary>A window that another replaces collapses for about 3 frames (the main menu under Magic, Options under Use / Drop).</summary>
        public const int CollapseFrames = 3;

        /// <summary>The opening's length in seconds.</summary>
        public const double OpenSeconds = OpenFrames * FrameSeconds;

        /// <summary>The closing's length in seconds.</summary>
        public const double CloseSeconds = CloseFrames * FrameSeconds;

        /// <summary>The replaced window's collapse in seconds.</summary>
        public const double CollapseSeconds = CollapseFrames * FrameSeconds;

        /// <summary>
        /// Confirm and the arrows pressed during an opening wait until this many frames into it, where the oversized panel
        /// starts, and then act: retail played se2 for a Confirm pressed 0.1 s into the main menu's opening about 0.30 s in and
        /// then acted on it (AkadenTK, 2026-12-12). The arrows follow the maintainer's call for #698 (round 2, 2026-12-12).
        /// </summary>
        public const int InputHoldFrames = 9;

        /// <summary>The input hold in seconds.</summary>
        public const double InputHoldSeconds = InputHoldFrames * FrameSeconds;

        /// <summary>Opening: the first panel's share of the window's width on frames 0-7 (solid on 0-2, a fading ghost on 3-7).</summary>
        internal static readonly float[] OpenGhost = { 0.12f, 0.24f, 0.34f, 0.49f, 0.62f, 0.74f, 0.86f, 0.93f };

        /// <summary>Opening: the second solid panel on frames 3-8.</summary>
        internal static readonly float[] OpenPanel = { 0.12f, 0.16f, 0.22f, 0.31f, 0.40f, 0.50f };

        /// <summary>Opening: the oversized solid panel on frames 9-11.</summary>
        internal static readonly float[] OpenOversize = { 1.24f, 1.30f, 1.37f };

        /// <summary>Closing: the oversized panel on frames 0-2, then the small solid panel on frames 3-8.</summary>
        internal static readonly float[] CloseOversize = { 1.34f, 1.28f, 1.17f };
        internal static readonly float[] ClosePanel = { 0.45f, 0.34f, 0.24f, 0.19f, 0.14f, 0.07f };

        /// <summary>The ghost's opacity once it turns see-through, falling to <see cref="GhostLastOpacity"/>.</summary>
        internal const float GhostOpacity = 0.5f, GhostLastOpacity = 0.1f;

        /// <summary>Closing ghost: from this share, shrinking <see cref="CloseGhostShrink"/> a frame.</summary>
        internal const float CloseGhostStart = 1.5f, CloseGhostShrink = 0.1f;

        /// <summary>The opening <paramref name="seconds"/> after its first frame; negative draws nothing.</summary>
        public static StockUiWindowEffectFrame Opening(double seconds)
        {
            if (seconds < 0) return StockUiWindowEffectFrame.Nothing;
            if (seconds >= OpenSeconds) return StockUiWindowEffectFrame.Done;
            float f = (float)(seconds / FrameSeconds);
            float ghost = 0, ghostOpacity = 0, panel = 0, panelOpacity = 0;
            if (f < 3)
            {
                // The first panel, solid.
                panel = Sample(OpenGhost, f, 0);
                panelOpacity = 1;
            }
            else
            {
                if (f < 8)
                {
                    ghost = Sample(OpenGhost, f, 0);
                    ghostOpacity = GhostOpacity + (GhostLastOpacity - GhostOpacity) * (f - 3) / 4;
                }
                panel = f < 9 ? Sample(OpenPanel, f, 3) : Sample(OpenOversize, f, 9);
                panelOpacity = 1;
            }
            return new StockUiWindowEffectFrame(ghost, Math.Max(0, ghostOpacity), panel, panelOpacity, false);
        }

        /// <summary>
        /// The closing <paramref name="seconds"/> after the window closed; <paramref name="replaced"/> (another window opened as it
        /// closed) cuts it to the <see cref="CollapseFrames"/>-frame collapse.
        /// </summary>
        public static StockUiWindowEffectFrame Closing(double seconds, bool replaced = false)
        {
            if (seconds < 0 || seconds >= (replaced ? CollapseSeconds : CloseSeconds)) return StockUiWindowEffectFrame.Nothing;
            float f = (float)(seconds / FrameSeconds);
            float panel = f < 3 ? Sample(CloseOversize, f, 0) : f < 9 ? Sample(ClosePanel, f, 3) : 0;
            float ghost = Math.Max(0, CloseGhostStart - CloseGhostShrink * f);
            float ghostOpacity = GhostOpacity * (1 - f / CloseFrames);
            return new StockUiWindowEffectFrame(ghost, ghostOpacity, panel, panel > 0 ? 1 : 0, false);
        }

        /// <summary>A table of per-frame values from frame <paramref name="first"/>, interpolated between frames and held at its end.</summary>
        private static float Sample(float[] table, float frame, int first)
        {
            float x = Math.Clamp(frame - first, 0, table.Length - 1);
            int i = (int)x;
            if (i >= table.Length - 1) return table[^1];
            return table[i] + (table[i + 1] - table[i]) * (x - i);
        }
    }

    /// <summary>A window that has closed (or that a window opened over it hides) and is collapsing where it was last drawn.</summary>
    /// <param name="Replaced">Another window opened as it closed: it collapses for <see cref="StockUiWindowEffect.CollapseFrames"/> frames only.</param>
    public readonly record struct StockUiClosingWindow(StockUiOpenMenu Menu, StockUiPlacement Placement, double ClosedAt, bool Replaced = false)
    {
        /// <summary>This closing's frame at <paramref name="now"/>.</summary>
        public StockUiWindowEffectFrame At(double now) => StockUiWindowEffect.Closing(now - ClosedAt, Replaced);
    }

    /// <summary>
    /// The top window's input hold during its opening (#698), published by the HUD to the menus each frame
    /// (<see cref="StockUiMenuController.SetInputHold"/>): Confirm and the arrows pressed on <paramref name="Top"/> before
    /// <paramref name="HeldUntil"/> (Stopwatch seconds) wait until then and act, as retail's do.
    /// </summary>
    public sealed record StockUiInputHold(StockUiOpenMenu Top, double HeldUntil);

    /// <summary>
    /// Keeps the opening and closing effects of the open stock menus (#698), fed by the HUD once a frame: <see cref="Update"/>
    /// with the stack, <see cref="Placed"/> for each window drawn, then <see cref="EndFrame"/>. The menus hold Confirm and the
    /// arrows pressed during the first <see cref="StockUiWindowEffect.InputHoldFrames"/> frames of an opening and act on them
    /// then (<see cref="InputHeldUntil"/>), as retail does.
    /// <para>
    /// A window seen for the first time opens. A window drawn last frame and not this one (closed, or hidden by the window
    /// opened over it) collapses where it was. A window that opens as another collapses keeps the same 12-frame clock but
    /// shows nothing during the collapse: retail's item action menu showed its first panel 9 frames before its contents,
    /// after the 3-frame collapse of the window it replaced. A window that takes the place of another with the same frame at
    /// the same depth of the stack (the main menu's pages, a list rebuilt) is the same window to the eye and does not open
    /// again. A window shown again when the one over it closes opens again (retail's Options under Use / Drop). A window that
    /// closes with nothing opening plays the whole close (Escape). A window its parent already showed beside itself
    /// (<see cref="StockUiOpenMenu.IsShownCompanion"/>: the options + / Y moves the cursor to) neither opens when pushed nor
    /// collapses when it goes back to its parent: it never left the screen (round 2 of the 2026-12-09 test).
    /// </para>
    /// </summary>
    public sealed class StockUiWindowEffects
    {
        private readonly Dictionary<StockUiOpenMenu, (double Start, bool Replaces)> _started = new(ReferenceEqualityComparer.Instance);
        private Dictionary<StockUiOpenMenu, StockUiPlacement> _placedBefore = new(ReferenceEqualityComparer.Instance);
        private Dictionary<StockUiOpenMenu, StockUiPlacement> _placed = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<StockUiOpenMenu> _rebuilt = new(ReferenceEqualityComparer.Instance);
        private readonly List<StockUiOpenMenu> _opened = new();
        private readonly List<StockUiClosingWindow> _closing = new();
        private StockUiOpenMenu[] _previous = Array.Empty<StockUiOpenMenu>();
        private bool _active, _wasActive;

        /// <summary>When the stack went from no window to some (the help bar fades in over the opening), or null.</summary>
        public double? MenusOpenedAt { get; private set; }

        /// <summary>The windows collapsing this frame.</summary>
        public IReadOnlyList<StockUiClosingWindow> Closing => _closing;

        /// <summary>
        /// Starts a frame with its open windows. <paramref name="enabled"/> false (Window Effect OFF) drops every effect;
        /// <paramref name="visible"/> false (the menus stepped aside or hidden) keeps up with the stack without starting any, so
        /// windows that come back are not opened again.
        /// </summary>
        public void Update(IReadOnlyList<StockUiOpenMenu> open, double now, bool enabled, bool visible = true)
        {
            _closing.RemoveAll(c => now - c.ClosedAt >= (c.Replaced ? StockUiWindowEffect.CollapseSeconds : StockUiWindowEffect.CloseSeconds));
            (_placedBefore, _placed) = (_placed, _placedBefore);
            _placed.Clear();
            _rebuilt.Clear();
            _opened.Clear();
            _wasActive = _active;
            _active = enabled && visible;
            if (!_active)
            {
                _started.Clear();
                _closing.Clear();
                _placedBefore.Clear();
                MenusOpenedAt = null;
                foreach (var menu in open) _started[menu] = (double.NegativeInfinity, false);
                _previous = Copy(open);
                return;
            }
            if (Unchanged(open)) return;

            var current = new HashSet<StockUiOpenMenu>(open, ReferenceEqualityComparer.Instance);
            for (int i = 0; i < _previous.Length; i++)
            {
                var old = _previous[i];
                if (current.Contains(old)) continue;
                // The same window rebuilt (a page turn, a refreshed list) keeps its clock and does not collapse.
                if (i < open.Count && !_started.ContainsKey(open[i]) && SameFrame(old, open[i]))
                {
                    _started[open[i]] = _started.TryGetValue(old, out var kept) ? kept : (double.NegativeInfinity, false);
                    if (_placedBefore.Remove(old, out var at)) _placedBefore[open[i]] = at;
                    _rebuilt.Add(old);
                }
                _started.Remove(old);
            }
            foreach (var menu in open)
            {
                // A window still open that was not drawn last frame (covered by the one that just closed) opens again: retail's
                // Options window reopens when Escape closes the item action menu over it.
                bool shownAgain = _started.ContainsKey(menu) && _wasActive && !_placedBefore.ContainsKey(menu);
                if (_started.ContainsKey(menu) && !shownAgain) continue;
                if (!shownAgain && menu.IsShownCompanion && menu.Parent is { } parent && _placedBefore.ContainsKey(parent))
                {
                    // + / Y on a list: the options it showed beside itself take the cursor, already on screen.
                    _started[menu] = (double.NegativeInfinity, false);
                    continue;
                }
                // Taken as replacing another until the frame shows that nothing collapsed with it (EndFrame).
                _started[menu] = (now, true);
                _opened.Add(menu);
            }
            if (_previous.Length == 0 && open.Count > 0) MenusOpenedAt = now;
            else if (open.Count == 0) MenusOpenedAt = null;
            _previous = Copy(open);
        }

        /// <summary>Where a window was drawn this frame: it collapses there when it stops being drawn.</summary>
        public void Placed(StockUiOpenMenu menu, StockUiPlacement placement) => _placed[menu] = placement;

        /// <summary>Ends the frame: the windows drawn last frame and not this one start collapsing.</summary>
        public void EndFrame(double now)
        {
            if (!_active) return;
            bool collapsed = false;
            // A window that closes as another opens collapses briefly; one that closes on its own plays the whole close.
            bool replaced = _opened.Exists(m => _placed.ContainsKey(m));
            foreach (var (menu, at) in _placedBefore)
            {
                if (_placed.ContainsKey(menu) || _rebuilt.Contains(menu)) continue;
                // The options going back to the list that shows them beside itself stay on screen.
                if (menu.IsShownCompanion && menu.Parent is { } parent && _placed.ContainsKey(parent)) continue;
                _closing.Add(new StockUiClosingWindow(menu, at, now, replaced));
                collapsed = true;
            }
            if (collapsed) return;
            foreach (var menu in _opened)
            {
                if (_started.TryGetValue(menu, out var start)) _started[menu] = (start.Start, false);
            }
        }

        /// <summary>The opening effect of an open window at <paramref name="now"/>; <see cref="StockUiWindowEffectFrame.Done"/> for one not tracked.</summary>
        public StockUiWindowEffectFrame Opening(StockUiOpenMenu menu, double now)
        {
            if (!_started.TryGetValue(menu, out var start)) return StockUiWindowEffectFrame.Done;
            double age = now - start.Start;
            if (start.Replaces && age < StockUiWindowEffect.CollapseSeconds) return StockUiWindowEffectFrame.Nothing;
            return StockUiWindowEffect.Opening(age);
        }

        /// <summary>
        /// Until when (Stopwatch seconds) Confirm and the arrows on <paramref name="menu"/> wait: <see cref="StockUiWindowEffect.InputHoldFrames"/>
        /// frames into its opening (its clock, from the key for a window replacing another), or negative infinity when it is not
        /// opening or the effect is off.
        /// </summary>
        public double InputHeldUntil(StockUiOpenMenu menu) => _active && _started.TryGetValue(menu, out var start)
            ? start.Start + StockUiWindowEffect.InputHoldSeconds
            : double.NegativeInfinity;

        /// <summary>The help bar's opacity over a stack opened from nothing: 0 to 1 over the opening, 1 otherwise.</summary>
        public float HelpBarOpacity(double now) => MenusOpenedAt is double at
            ? (float)Math.Clamp((now - at) / StockUiWindowEffect.OpenSeconds, 0, 1)
            : 1f;

        private static bool SameFrame(StockUiOpenMenu a, StockUiOpenMenu b)
        {
            var fa = a.Menu.Frame;
            var fb = b.Menu.Frame;
            return fa.X == fb.X && fa.Y == fb.Y && fa.Width == fb.Width && fa.Height == fb.Height && fa.Anchor == fb.Anchor;
        }

        private bool Unchanged(IReadOnlyList<StockUiOpenMenu> open)
        {
            if (open.Count != _previous.Length) return false;
            for (int i = 0; i < _previous.Length; i++)
            {
                if (!ReferenceEquals(open[i], _previous[i])) return false;
            }
            return true;
        }

        private static StockUiOpenMenu[] Copy(IReadOnlyList<StockUiOpenMenu> open)
        {
            var copy = new StockUiOpenMenu[open.Count];
            for (int i = 0; i < copy.Length; i++) copy[i] = open[i];
            return copy;
        }
    }

    /// <summary>
    /// The window effect (#698) of a window outside the menu stack that comes and goes by itself: the synthesis result's item
    /// info, which retail opens and closes with the same effect as its menus (local LSB, 2026-12-17, #1337: the panel grows
    /// from the box's centre as it comes, and 5 s later its contents go at once and the panel collapses). Fed by the HUD once
    /// a frame with the window shown then, or null when none is.
    /// </summary>
    public sealed class StockUiTransientWindowEffect
    {
        private object? _shown;
        private double _openedAt, _closedAt = double.NegativeInfinity;
        private bool _resumed;

        /// <summary>
        /// This frame's effect: the opening of <paramref name="window"/> (a window not shown last frame opens from
        /// <paramref name="now"/>), or with none shown the closing of the last one, from the frame it went. With
        /// <paramref name="enabled"/> false (Window Effect OFF) a window shows at once and goes at once.
        /// </summary>
        public StockUiWindowEffectFrame Update(object? window, double now, bool enabled)
        {
            bool resumed = _resumed;
            _resumed = false;
            if (window != null)
            {
                if (!ReferenceEquals(window, _shown)) _openedAt = enabled && !resumed ? now : double.NegativeInfinity;
                _shown = window;
                return StockUiWindowEffect.Opening(now - _openedAt);
            }
            if (_shown != null) _closedAt = enabled ? now : double.NegativeInfinity;
            _shown = null;
            return StockUiWindowEffect.Closing(now - _closedAt);
        }

        /// <summary>
        /// Forgets the window without its closing, for frames the HUD draws no windows (zoning, menus hidden): one shown then
        /// and gone after doesn't collapse (PR #1388 review), and one still shown comes back without opening again, as the
        /// menus do (<see cref="StockUiWindowEffects.Update"/> with <c>visible</c> false).
        /// </summary>
        public void Reset()
        {
            _shown = null;
            _closedAt = double.NegativeInfinity;
            _resumed = true;
        }
    }
}
