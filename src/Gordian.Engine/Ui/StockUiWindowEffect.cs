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
    /// plays the same effect on every window.
    /// <para>
    /// Measured by AkadenTK on retail under Ashita on local LandSandBoat (Bastok Mines, West Ronfaure, 2026-12-06, ~30 fps, so
    /// good to a frame): the main menu's first panel to its contents is 12 frames (0.40 s); the Items list 12, a Yes/No prompt
    /// 11 and the item action menu 9. Frame by frame on the main menu (the issue's strip, frames 12-24 measured against the
    /// final window): a panel 0.13 of the window's size at its centre grows about an eighth of the size a frame, both axes
    /// alike, filled at first and fading as it grows, to the window's size at frame 7 and gone at 8; a filled panel
    /// appears inside it at frame 3 (0.05) and grows a tenth a frame to 0.55 at frame 8; at frame 9 a see-through panel
    /// 1.30 times the window's size takes its place and grows to 1.48 at frame 11; at frame 12 the window is drawn with
    /// its rows, pointer and title. A window that replaces another opens as the old one collapses (the oversized panel shrinking
    /// over about 3 frames), its first panel showing after the collapse.
    /// </para>
    /// <para>
    /// PROVISIONAL: the ghost's fade (filled for the first frames, faint from frame 2; taken as a square fall-off), the
    /// oversized panel's opacity (the HUD shows through it faintly; 0.75), the collapse's shape (1.30 to nothing, linear),
    /// a plain close (Escape) playing the same collapse (not measured; the help text says closing has an effect too), and one
    /// duration for every window (the 9-12 frames measured do not follow the windows' sizes).
    /// </para>
    /// </summary>
    public static class StockUiWindowEffect
    {
        /// <summary>Retail's effects run at 30 frames a second; the steps below are in those frames.</summary>
        public const double FrameSeconds = 1.0 / 30;

        /// <summary>From the first panel to the window's contents: 12 frames (the main menu and the Items list).</summary>
        public const int OpenFrames = 12;

        /// <summary>A replaced window's collapse: about 3 frames (the Options window the item action menu replaced).</summary>
        public const int CollapseFrames = 3;

        /// <summary>The opening's length in seconds.</summary>
        public const double OpenSeconds = OpenFrames * FrameSeconds;

        /// <summary>The collapse's length in seconds.</summary>
        public const double CollapseSeconds = CollapseFrames * FrameSeconds;

        /// <summary>The ghost panel: frames 0-7, 0.13 of the size growing 0.125 a frame (1.0 at frame 7).</summary>
        internal const float GhostStart = 0.13f, GhostGrowth = 0.125f, GhostFrames = 8;

        /// <summary>The filled panel: frames 3-8, 0.05 growing 0.1 a frame.</summary>
        internal const float PanelFirstFrame = 3, PanelStart = 0.05f, PanelGrowth = 0.1f;

        /// <summary>The oversized panel: frames 9-11, 1.30 growing 0.09 a frame (1.48 at frame 11).</summary>
        internal const float OversizeFirstFrame = 9, OversizeStart = 1.30f, OversizeGrowth = 0.09f, OversizeOpacity = 0.75f;

        /// <summary>
        /// The opening effect <paramref name="seconds"/> after its first panel; negative while the window waits for the one it
        /// replaces to collapse.
        /// </summary>
        public static StockUiWindowEffectFrame Opening(double seconds)
        {
            if (seconds < 0) return StockUiWindowEffectFrame.Nothing;
            if (seconds >= OpenSeconds) return StockUiWindowEffectFrame.Done;
            float f = (float)(seconds / FrameSeconds);
            float ghost = 0, ghostOpacity = 0;
            if (f < GhostFrames)
            {
                ghost = Math.Min(1f, GhostStart + GhostGrowth * f);
                float fade = 1 - f / GhostFrames;
                ghostOpacity = fade * fade;
            }
            float panel = 0, panelOpacity = 0;
            if (f >= OversizeFirstFrame)
            {
                panel = OversizeStart + OversizeGrowth * (f - OversizeFirstFrame);
                panelOpacity = OversizeOpacity;
            }
            else if (f >= PanelFirstFrame)
            {
                panel = PanelStart + PanelGrowth * (f - PanelFirstFrame);
                panelOpacity = 1;
            }
            return new StockUiWindowEffectFrame(ghost, ghostOpacity, panel, panelOpacity, false);
        }

        /// <summary>The closing effect <paramref name="seconds"/> after the window closed: the oversized panel shrinking away.</summary>
        public static StockUiWindowEffectFrame Closing(double seconds)
        {
            if (seconds < 0 || seconds >= CollapseSeconds) return StockUiWindowEffectFrame.Nothing;
            float share = 1 - (float)(seconds / CollapseSeconds);
            return new StockUiWindowEffectFrame(0, 0, OversizeStart * share, OversizeOpacity, false);
        }
    }

    /// <summary>A window that has closed (or that a window opened over it hides) and is collapsing where it was last drawn.</summary>
    public readonly record struct StockUiClosingWindow(StockUiOpenMenu Menu, StockUiPlacement Placement, double ClosedAt);

    /// <summary>
    /// Keeps the opening and closing effects of the open stock menus (#698), fed by the HUD once a frame: <see cref="Update"/>
    /// with the stack, <see cref="Placed"/> for each window drawn, then <see cref="EndFrame"/>. Presentation only: the menus
    /// take input the moment they open, as in retail, whatever the effect shows (a Confirm during the opening goes to the
    /// opening window).
    /// <para>
    /// A window seen for the first time opens. A window drawn last frame and not this one (closed, or hidden by the window
    /// opened over it) collapses where it was. A window that opens as another collapses keeps the same 12-frame clock but
    /// shows nothing during the collapse: retail's item action menu showed its first panel 9 frames before its contents,
    /// after the 3-frame collapse of the window it replaced. A window that takes the place of another with the same frame at
    /// the same depth of the stack (the main menu's pages, a list rebuilt) is the same window to the eye and does not open
    /// again. A window shown again when the one over it closes is not opened again (PROVISIONAL: not measured).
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
        private bool _active;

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
            _closing.RemoveAll(c => now - c.ClosedAt >= StockUiWindowEffect.CollapseSeconds);
            (_placedBefore, _placed) = (_placed, _placedBefore);
            _placed.Clear();
            _rebuilt.Clear();
            _opened.Clear();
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
                if (_started.ContainsKey(menu)) continue;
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
            foreach (var (menu, at) in _placedBefore)
            {
                if (_placed.ContainsKey(menu) || _rebuilt.Contains(menu)) continue;
                _closing.Add(new StockUiClosingWindow(menu, at, now));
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
}
