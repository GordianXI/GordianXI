// src/Gordian.Engine/Actions/SubTargetSelection.cs
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Gordian.Core.Network.Packets;
using Gordian.Engine.Input;
using Gordian.Core.World;

namespace Gordian.Engine.Actions
{
    /// <summary>What the open stock menus do while the sub-target cursor is up.</summary>
    public enum SubTargetMenus
    {
        /// <summary>They close.</summary>
        Close,

        /// <summary>
        /// They leave the screen and take no input, and come back as they were when the cursor ends (an action chosen in a
        /// menu: retail video 2026-10-11).
        /// </summary>
        StepAside,

        /// <summary>
        /// They stay on screen, with their own help bar, while the cursor takes the input (the engaged command menu's Switch
        /// Target, #770: retail on local LSB, 2026-12-03; a typed command's cursor over any menu it may open over, #1567:
        /// 2026-12-23).
        /// </summary>
        Stay,
    }

    /// <summary>
    /// The sub-target cursor (retail's <c>&lt;st&gt;</c>, and what every spell or ability chosen in a menu opens): an
    /// action waiting for its target. The cursor starts on the preferred entity (the command menu's target) when the
    /// action may land on it, else on the current target, else on yourself, else on the nearest entity it may land on,
    /// except that a monster is never the start of an action that may land on yourself (Cure with a mob targeted starts on you);
    /// the target keys move it through the allowed entities in screen order (wrapping), Confirm runs the action on the
    /// one under it and Cancel drops it. Your own target does not change.
    /// <para>
    /// Retail capture 2026-10-11 (maintainer, a 30 fps video at 1:1): choosing Advancing March (target bits 0x01,
    /// yourself only) in the Magic list still opens the cursor; the lists leave the screen while it is up, the help bar
    /// reads "Advancing March" / "Select target of spell.", and the cursor is the target arrow in violet, drawn 12 px above
    /// the gold target arrow when both mark the same entity. After the cast the list is back with its cursor where it was.
    /// </para>
    /// <para>
    /// Retail on local LSB 2026-11-15 (#562): with a mob targeted, Cure chosen from that mob's command menu starts the
    /// cursor on yourself, and Cancel brings the Magic list back with its cursor on Cure. With another player or a party
    /// member targeted, a beneficial spell starts on them (the maintainer's retail check, 2026-11-15 test round).
    /// PROVISIONAL: the screen-order cycling.
    /// </para>
    /// </summary>
    public sealed class SubTargetSelection
    {
        public SubTargetSelection(string name, ActionTargetFlags allowed, WorldEntity start, Func<WorldEntity, Task<PlayerActionResult>> run)
        {
            Name = name ?? string.Empty;
            Allowed = allowed;
            Current = start ?? throw new ArgumentNullException(nameof(start));
            Run = run ?? throw new ArgumentNullException(nameof(run));
        }

        /// <summary>The action's name (the help bar's "Select target of spell." line names it).</summary>
        public string Name { get; }

        /// <summary>The entity kinds the cursor may land on.</summary>
        public ActionTargetFlags Allowed { get; }

        /// <summary>
        /// When set, what the cursor may land on in place of <see cref="Allowed"/>'s kinds: a typed placeholder's
        /// (<c>&lt;stpc&gt;</c>, <c>&lt;stnpc&gt;</c>...) own set (#811).
        /// </summary>
        public Func<WorldEntity, bool>? Accepts { get; init; }

        /// <summary>The entity under the cursor.</summary>
        public WorldEntity Current { get; internal set; }

        /// <summary>Runs the action on the picked entity (Confirm).</summary>
        public Func<WorldEntity, Task<PlayerActionResult>> Run { get; }

        /// <summary>What the open stock menus do while the cursor is up.</summary>
        public SubTargetMenus Menus { get; init; }

        /// <summary>
        /// What waits: a spell, ability or weapon skill (<see cref="Id"/>), an item (<see cref="ItemContainer"/> /
        /// <see cref="ItemSlot"/>), or a monster to fight (<see cref="ActionKind.Attack"/>, Switch Target and <c>/attack &lt;st&gt;</c>).
        /// </summary>
        public ActionKind Kind { get; init; }

        /// <summary>The spell, ability or weapon skill id, or the item id for an item.</summary>
        public ushort Id { get; init; }

        /// <summary>
        /// Whether a party-only cursor's walk down the party window's rows includes you: the Party menu's own cursors do
        /// (#489); an action's (Curaga, Regen) leaves you out, as retail's Tab never comes back to the caster (#811).
        /// </summary>
        public bool WalksYou { get; init; }

        /// <summary>
        /// Whether a typed <c>&lt;stpt&gt;</c> or <c>&lt;stal&gt;</c> started the cursor: it leaves a target kept through a
        /// knockout unseen (<see cref="PlayerActionService.IsTargetUnseen"/>).
        /// </summary>
        public bool PicksFromPartyList { get; init; }

        /// <summary>Whether a typed command or a macro opened the cursor: it draws no help bar (retail on local LSB, 2026-12-22, #1589).</summary>
        public bool IsTyped { get; init; }

        /// <summary>
        /// The help bar's line under <see cref="Name"/>, for a cursor that is not a spell, ability or item (Trade's "Select
        /// target to trade with.", #756); null for the line <see cref="Kind"/> picks.
        /// </summary>
        public string? Help { get; init; }

        /// <summary>
        /// The help bar's title box instead of <see cref="Name"/>: "Items" for an item used from the Items windows (retail on
        /// local LSB, 2026-12-11, #1090); null for the name.
        /// </summary>
        public string? HelpTitle { get; init; }

        /// <summary>
        /// Narrows <see cref="Allowed"/> for a cursor whose flags take more than it may land on (Trade: players and NPCs
        /// only, #756); null for none.
        /// </summary>
        public Func<WorldEntity, bool>? Filter { get; init; }

        /// <summary>Runs once when the cursor ends, after Confirm (the use sent) or Cancel: Lane B's Items list comes back through it.</summary>
        public Action? OnFinished { get; init; }

        /// <summary>
        /// The locked-on target the cursor unlocked to let the player pick (retail note C3, 2026-10-12); the lock comes back
        /// to it when the cursor ends, if it is still the target.
        /// </summary>
        public WorldEntity? RestoreLockOn { get; init; }

        /// <summary>The container and slot of the item being used (<see cref="ActionKind.Item"/> only).</summary>
        public ContainerId ItemContainer { get; init; }
        public byte ItemSlot { get; init; }

        /// <summary>
        /// The server id the cursor moves to: the next candidate to the right (<paramref name="step"/> &gt; 0) or left in
        /// screen order from <paramref name="currentServerId"/>, wrapping at the ends, passing over
        /// <paramref name="skipServerId"/> (yourself: retail's Tab leaves the caster for the next one to the right and never
        /// comes back, #811); 0 when there is none.
        /// </summary>
        public static uint Step(IReadOnlyList<TargetCycling.Candidate> candidates, uint currentServerId, int step, uint skipServerId = 0)
        {
            if (candidates.Count == 0) return 0;
            var ordered = new List<TargetCycling.Candidate>(candidates);
            ordered.Sort((a, b) =>
            {
                int byX = a.ScreenX.CompareTo(b.ScreenX);
                if (byX != 0) return byX;
                int byDistance = a.DistanceSquared.CompareTo(b.DistanceSquared);
                return byDistance != 0 ? byDistance : a.ServerId.CompareTo(b.ServerId);
            });
            int index = ordered.FindIndex(c => c.ServerId == currentServerId);
            // Gone from the ring (a monster that died under the cursor): from just past the end the step comes in from.
            int next = index >= 0 ? index : step >= 0 ? -1 : ordered.Count;
            for (int tries = 0; tries < ordered.Count; tries++)
            {
                next = ((next + (step >= 0 ? 1 : -1)) % ordered.Count + ordered.Count) % ordered.Count;
                if (ordered[next].ServerId != skipServerId) return ordered[next].ServerId == currentServerId ? 0 : ordered[next].ServerId;
            }
            return 0;
        }
    }
}
