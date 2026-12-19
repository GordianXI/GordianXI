// src/Gordian.Engine/Ui/StockUiMenuController.Actions.cs
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Gordian.Engine.Actions;
using Gordian.Core.Diagnostics;
using Gordian.Core.Resources.Ui;

namespace Gordian.Engine.Ui
{
    public sealed partial class StockUiOpenMenu
    {
        /// <summary>Which action list this window shows (<see cref="StockUiActionMenu"/>), if any.</summary>
        public StockUiActionList ActionList { get; init; }

        public bool IsActionList => ActionList != StockUiActionList.None;

        /// <summary>The spell kind a spell list shows (0: every kind but Trust).</summary>
        public int ActionCategory { get; init; }

        /// <summary>The action list's rows, parallel to <see cref="Rows"/>.</summary>
        public IReadOnlyList<StockUiActionRow> ActionRows { get; internal set; } = Array.Empty<StockUiActionRow>();

        /// <summary>The row under the action list's cursor, if it shows one.</summary>
        public StockUiActionRow? SelectedActionRow
        {
            get
            {
                int index = EntryIndex(SelectedButtonId);
                var rows = ActionRows;
                return index >= 0 && index < rows.Count ? rows[index] : null;
            }
        }

        /// <summary>The command menu target the list was opened for (null from the main menu).</summary>
        public StockUiTargetContext? ActionTarget { get; init; }

        /// <summary>What an empty action list writes in its window ("No mounts available."); null when it has rows.</summary>
        public string? EmptyText { get; internal set; }

        /// <summary>
        /// An action list's Options window opened over it with + / Y: the spell lists' <see cref="StockUiActionMenu.OptionsMenu"/>,
        /// Job Abil.'s, Weapon Skl.'s and Mount's <see cref="StockUiActionMenu.AbilityOptionsMenu"/>.
        /// </summary>
        public bool IsActionOptions { get; init; }

        /// <summary>
        /// Whether this list shows its Options window at the top right: the spell lists, Job Abil., Weapon Skl. and Mount
        /// (<see cref="StockUiActionMenu.HasOptions"/>, #1071). The spell lists show it from the command menu too: retail's
        /// command menu magic lists have none (image-14), but the maintainer wants them anyway (#476 round 2). The ability
        /// lists show it from the main menu alone, as retail (Job Abil. and Weapon Skl. from the engaged command menu, local
        /// LSB 2026-12-18 and 2026-12-19, #1426).
        /// </summary>
        public bool ShowsActionOptions => StockUiActionMenu.HasOptions(ActionList) && (ActionTarget == null || ActionList == StockUiActionList.Spells);

        /// <summary>
        /// Whether the main menu's category window (Magic, Abilities) steps aside while this list is open: for the Options window
        /// at its place, and on Pet Command and its pet lists, which have no Options window but leave the top right empty too
        /// (retail SMN/RDM with Carbuncle on local LSB, 2026-12-12, #1071). Job Traits leaves the Abilities window up.
        /// </summary>
        public bool HidesActionCategories => StockUiActionMenu.HasOptions(ActionList) || ActionList is StockUiActionList.PetCommands or StockUiActionList.PetAbilities;
    }

    public sealed partial class StockUiMenuController
    {
        /// <summary>
        /// Composes an action list's rows for the character (the action service's catalog and state): the list, the spell
        /// kind for a spell list, and the command menu's target (whose lists hold only what you can use). Null when the
        /// session has no catalog (no game DATs).
        /// </summary>
        public Func<StockUiActionList, int, StockUiTargetContext?, IReadOnlyList<StockUiActionRow>?>? ActionRowsProvider { get; set; }

        /// <summary>Runs an action chosen in the Magic or Abilities windows (the action service opens the sub-target cursor).</summary>
        public Func<StockUiActionRequest, Task<PlayerActionResult>>? ActionRequested { get; set; }

        private volatile bool _suspended;

        /// <summary>
        /// The open menus are set aside (not drawn, no input) while the sub-target cursor picks the target of an action
        /// chosen in them, and come back as they were when it ends (retail video 2026-10-11).
        /// </summary>
        public bool Suspended
        {
            get => _suspended;
            set
            {
                if (_suspended == value) return;
                _suspended = value;
                Changed?.Invoke();
            }
        }

        private volatile bool _inputHeld;

        /// <summary>
        /// The open menus stay on screen but take no keys, buttons, clicks or wheel: the sub-target cursor drawn over them has
        /// them, and a click on a row confirms the cursor (the engaged command menu's Switch Target, #770). The pointer still
        /// moves their highlight, and the help bar with it (retail on local LSB, 2026-12-03: hovering Disengage showed
        /// "Cancel auto-attack.", and the click then sent change-target, not Disengage).
        /// </summary>
        public bool InputHeld
        {
            get => _inputHeld;
            set => _inputHeld = value;
        }

        /// <summary>
        /// The sub-target cursor has the keys, buttons, clicks and wheel: the menus are set aside (<see cref="Suspended"/>) or
        /// held on screen (<see cref="InputHeld"/>). Mouse input to set-aside menus is refused too: their last placements are
        /// stale.
        /// </summary>
        private bool CursorHasInput => _suspended || _inputHeld;

        /// <summary>
        /// Opens a spell, job ability, weapon skill, trait, pet command or mount list over <paramref name="parent"/>. An
        /// empty list opens with its "No ... available." text. Returns the list, or null without the window or the tables.
        /// </summary>
        public StockUiOpenMenu? OpenActionList(StockUiActionList list, int category, StockUiOpenMenu? parent)
        {
            var library = _library;
            string menuName = list switch
            {
                StockUiActionList.Spells => StockUiActionMenu.SpellListMenu,
                StockUiActionList.Mounts => StockUiActionMenu.MountListMenu,
                _ => StockUiActionMenu.AbilityListMenu,
            };
            if (library == null || !library.TryGetMenu(menuName, out var definition))
            {
                GordianLog.Warn(LogCategories.Ui, $"Stock menu '{menuName}' is not available.");
                return null;
            }
            var target = CommandTargetOf(parent);
            IReadOnlyList<StockUiActionRow>? rows = ActionRowsProvider?.Invoke(list, category, target)
                ?? (list == StockUiActionList.Mounts ? Array.Empty<StockUiActionRow>() : null);
            if (rows != null) rows = OrderedActionRows(list, category, rows);
            if (rows == null)
            {
                NoticePosted?.Invoke("Magic and abilities are not available in this session (the game's spell tables are not loaded).");
                return null;
            }
            GordianLog.Debug(LogCategories.Ui, $"{list} list {category} opened from the {(target != null ? $"command menu on {target.Value.TargetName}" : "main menu")}: "
                + $"{rows.Count} rows, {rows.Count(r => r.IsGreyed)} greyed.");
            var menu = new StockUiOpenMenu(definition, parent, Array.Empty<string>(), null, StockUiActionMenu.VisibleRows)
            {
                ActionList = list,
                ActionCategory = category,
                ActionTarget = target,
            };
            SetActionRows(menu, rows);
            menu.SelectedButtonId = rows.Count > 0 ? 1 : 0;
            if (_lastAction.TryGetValue((list, category), out ushort lastId))
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    if (rows[i].Id != lastId) continue;
                    menu.FirstRow = Math.Clamp(i - menu.VisibleRows + 1, 0, Math.Max(0, rows.Count - menu.VisibleRows));
                    menu.ScrollFrom = menu.FirstRow;
                    menu.SelectedButtonId = i - menu.FirstRow + 1;
                    break;
                }
            }
            lock (_sync)
            {
                var open = new StockUiOpenMenu[_open.Length + 1];
                Array.Copy(_open, open, _open.Length);
                open[^1] = menu;
                _open = open;
            }
            Changed?.Invoke();
            return menu;
        }

        private static void SetActionRows(StockUiOpenMenu menu, IReadOnlyList<StockUiActionRow> rows)
        {
            var listRows = new List<StockUiListRow>(rows.Count);
            for (int i = 0; i < rows.Count; i++) listRows.Add(new StockUiListRow(i + 1, rows[i].Name, false));
            menu.ActionRows = rows;
            menu.Rows = listRows;
            menu.EmptyText = rows.Count == 0 ? StockUiActionMenu.EmptyText(menu.ActionList) : null;
        }

        /// <summary>
        /// The character's state changed (MP, TP, recasts, learned lists): open action lists take fresh rows, keeping the
        /// cursor on its action.
        /// </summary>
        public void RefreshActionLists()
        {
            var provider = ActionRowsProvider;
            if (provider == null) return;
            bool changed = false;
            foreach (var menu in _open)
            {
                if (!menu.IsActionList) continue;
                var rows = provider(menu.ActionList, menu.ActionCategory, menu.ActionTarget);
                if (rows == null) continue;
                lock (_sync)
                {
                    rows = OrderedActionRows(menu.ActionList, menu.ActionCategory, rows);
                    ushort? id = menu.SelectedActionRow?.Id;
                    SetActionRows(menu, rows);
                    int index = -1;
                    for (int i = 0; i < rows.Count && id != null; i++)
                    {
                        if (rows[i].Id == id) index = i;
                    }
                    int maxFirst = Math.Max(0, rows.Count - menu.VisibleRows);
                    if (rows.Count == 0)
                    {
                        menu.FirstRow = 0;
                        menu.SelectedButtonId = 0;
                    }
                    else if (index >= 0)
                    {
                        if (index < menu.FirstRow || index >= menu.FirstRow + menu.VisibleRows) menu.FirstRow = Math.Clamp(index, 0, maxFirst);
                        menu.SelectedButtonId = index - menu.FirstRow + 1;
                    }
                    else
                    {
                        menu.FirstRow = Math.Clamp(menu.FirstRow, 0, maxFirst);
                        menu.SelectedButtonId = Math.Clamp(menu.SelectedButtonId, 1, Math.Max(1, Math.Min(menu.VisibleRows, rows.Count - menu.FirstRow)));
                    }
                    menu.ScrollFrom = menu.FirstRow;
                }
                changed = true;
            }
            if (changed) Changed?.Invoke();
        }

        /// <summary>
        /// Confirm on an action list's row: a refused one posts why (<see cref="RowRefusal"/>), a trait does nothing, a
        /// mount is called and closes the Mount list; otherwise the action service opens the sub-target cursor and the menus
        /// step aside until it ends.
        /// </summary>
        private void ActivateActionRow(StockUiOpenMenu list)
        {
            if (list.IsManualSort)
            {
                ActionManualSortStep(list);
                return;
            }
            if (list.SelectedActionRow is not { } row || row.Type == StockUiActionType.Trait) return;
            if (row.Type is StockUiActionType.PetList or StockUiActionType.AbilityList)
            {
                // Blood Pact: Rage / Ward (and Ready) open their own lists (retail image-41, -42), as Quick Draw does (#1340).
                OpenActionList(row.Type == StockUiActionType.PetList ? StockUiActionList.PetAbilities : StockUiActionList.AbilityGroup,
                    row.OpensListType, list);
                return;
            }
            if (RowRefusal(row, Stopwatch.GetTimestamp()) is { } refusal)
            {
                GordianLog.Info(LogCategories.Ui, $"{row.Name} refused in the list: {refusal.Message}");
                (refusal.Channel switch
                {
                    ChatLogChannel.Error => ErrorPosted,
                    ChatLogChannel.System => SystemPosted,
                    _ => NoticePosted,
                })?.Invoke(refusal.Message);
                return;
            }
            // A mount that goes out closes the Mount list, back on the window it was opened from with Mount still selected; a
            // refused one (already mounted) leaves it open (retail on local LSB, 2026-12-13 and 2026-12-14, #1249).
            _ = RequestActionAsync(new StockUiActionRequest(row.Type, row.Id, row.Name, row.TargetFlags, list.ActionTarget),
                row.Type == StockUiActionType.Mount ? list : null);
        }

        /// <summary>
        /// <see cref="ActionRefusal"/> with the character's state: a mount while riding one is refused first with retail's
        /// "You cannot use that command while mounted." in red, nothing sent and the list left open, even while the mount
        /// recast runs (retail on local LSB, 2026-12-14; the maintainer's review of #1249).
        /// </summary>
        private (string Message, ChatLogChannel Channel)? RowRefusal(in StockUiActionRow row, long now) =>
            row.Type == StockUiActionType.Mount && Mounted?.Invoke() == true
                ? (PlayerActionService.MountedRefusalMessage, ChatLogChannel.Error)
                : ActionRefusal(row, now);

        /// <summary>
        /// Why the list refuses Confirm on an action row at <paramref name="now"/>, and the log channel its line goes to; null when
        /// it goes ahead. A recast that greys the row prints retail's "You must wait longer to use that spell." / "...ability."
        /// (#1068), a mount still recasting retail's red "You must wait a little while before calling forth your mount.", a weapon
        /// skill out of combat retail's error line (#1072), any other greyed row its reason. Ready keeps going
        /// while it has charges. Confirm on a refused row buzzes (<see cref="RefusesConfirm"/>).
        /// </summary>
        internal static (string Message, ChatLogChannel Channel)? ActionRefusal(in StockUiActionRow row, long now)
        {
            if (row.Type is StockUiActionType.Trait or StockUiActionType.PetList or StockUiActionType.AbilityList) return null;
            if (row.GreyedReason is { } reason)
            {
                return (reason, reason == StockUiActionMenu.BattleOnlyMessage ? ChatLogChannel.Error : ChatLogChannel.Notice);
            }
            // The mount list stays white through its recast, yet retail refuses a mount still recasting itself, with its own
            // line in red and nothing sent (S2C 0x119's recast; the maintainer's retail capture, 2026-12-11, #1097 review).
            if (row.Type == StockUiActionType.Mount)
            {
                return row.RecastLeft(now) > TimeSpan.Zero ? (StockUiActionMenu.MountRecastMessage, ChatLogChannel.Error) : null;
            }
            if (!row.GreyedInRecast || !row.InRecastAt(now)) return null;
            return (row.Type == StockUiActionType.Spell ? StockUiActionMenu.SpellRecastMessage : StockUiActionMenu.AbilityRecastMessage, ChatLogChannel.System);
        }

        /// <summary>Abilities' Ranged Atk.: a ranged attack, through the sub-target cursor on enemies.</summary>
        private void RunRangedAttack(StockUiOpenMenu from) =>
            _ = RequestActionAsync(new StockUiActionRequest(StockUiActionType.RangedAttack, 0, "Ranged Attack", ActionTargetFlags.Enemy, CommandTargetOf(from)));

        /// <summary>
        /// The command menu target a window was opened under (walking up its parents), or null for one opened from the main
        /// menu, which can now sit over the command menu.
        /// </summary>
        private static StockUiTargetContext? CommandTargetOf(StockUiOpenMenu? menu)
        {
            for (var m = menu; m != null; m = m.Parent)
            {
                if (m.IsCommandMenu) return m.Target;
            }
            return null;
        }

        /// <summary>Runs an action chosen in a list; <paramref name="closeOnSuccess"/> closes when the action went out.</summary>
        private async Task RequestActionAsync(StockUiActionRequest request, StockUiOpenMenu? closeOnSuccess = null)
        {
            var run = ActionRequested;
            if (run == null)
            {
                NoticePosted?.Invoke($"{request.Name} is not available in this session.");
                return;
            }
            try
            {
                var result = await run(request).ConfigureAwait(false);
                if (result.Kind is PlayerActionResultKind.Warning or PlayerActionResultKind.Error && !string.IsNullOrEmpty(result.Message))
                {
                    NoticePosted?.Invoke(result.Message);
                }
                if (result.Success && closeOnSuccess != null) CloseMenu(closeOnSuccess);
            }
            catch (Exception ex)
            {
                GordianLog.Warn(LogCategories.Ui, $"{request.Name} failed: {ex.Message}");
                NoticePosted?.Invoke($"{request.Name} failed: {ex.Message}");
            }
        }

        /// <summary>
        /// + on the keyboard or Y on the gamepad over a list with an Options window: the cursor goes to it at the top right
        /// ("+ : Sort", Auto, Manual; retail capture 2026-10-11; Manual alone for the ability lists, #1071), and back again (or
        /// Cancel). Returns whether it applied.
        /// </summary>
        public bool ToggleActionOptions()
        {
            var library = _library;
            var top = Top;
            if (top is { IsActionOptions: true })
            {
                CloseMenu(top);
                return true;
            }
            if (top is not { ShowsActionOptions: true, IsManualSort: false } || library == null) return false;
            if (!library.TryGetMenu(OptionsMenuFor(top.ActionList, top.ActionCategory), out var definition)) return false;
            var options = NewActionOptions(definition, top);
            options.SelectedButtonId = FirstSelectable(definition);
            lock (_sync)
            {
                var open = new StockUiOpenMenu[_open.Length + 1];
                Array.Copy(_open, open, _open.Length);
                open[^1] = options;
                _open = open;
            }
            Changed?.Invoke();
            return true;
        }

        /// <summary>
        /// The Options window of an action list: Job Abil.'s, Weapon Skl.'s and Mount's is <c>abisortw</c> (#1071). A spell list's:
        /// Blue Magic's is <c>blusortw</c> with a working Set Spells when Blue Mage is a job of yours (#363), else <c>mgcsortw</c>,
        /// whose Set Spells is baked in greyed (image-17); the other kinds' is <c>mgcsort</c>.
        /// </summary>
        public string OptionsMenuFor(StockUiActionList list, int category) => list != StockUiActionList.Spells ? StockUiActionMenu.AbilityOptionsMenu
            : category != StockUiActionMenu.BlueMagicKind ? StockUiActionMenu.OptionsMenu
            : CanSetBlueSpells ? StockUiBlueMagic.OptionsMenu : StockUiActionMenu.BlueOptionsMenu;

        /// <summary>A list's Options window: Mount's Manual reads "Rearrange your mounts." (help 997, retail 2026-12-12, #1071).</summary>
        private static StockUiOpenMenu NewActionOptions(UiMenuDefinition definition, StockUiOpenMenu list) => new(definition, list, Array.Empty<string>(), null)
        {
            IsActionOptions = true,
            HelpOverrides = list.ActionList == StockUiActionList.Mounts
                ? new Dictionary<int, int> { [StockUiActionMenu.AbilityOptionsManualButton] = StockUiActionMenu.MountOptionsHelp }
                : null,
        };

        /// <summary>The Manual button of an Options window: button 1 of <c>abisortw</c>, which has no Auto; button 2 of the spell lists'.</summary>
        internal static int ManualButtonOf(StockUiOpenMenu options) =>
            options.Name.Equals(StockUiActionMenu.AbilityOptionsMenu, StringComparison.OrdinalIgnoreCase) ? StockUiActionMenu.AbilityOptionsManualButton : StockUiActionMenu.OptionsManualButton;

        /// <summary>
        /// The Options window: Auto sorts the list's spells by menu index (<see cref="StockUiActionOrder"/>) and
        /// returns to it; Manual returns to the list to move spells, as the item list's Manual (#476; the maintainer: every
        /// Manual sort works the same).
        /// </summary>
        private void ActivateActionOptions(StockUiOpenMenu options, int buttonId)
        {
            if (buttonId == StockUiBlueMagic.OptionsSetSpellsButton && options.Name.Equals(StockUiBlueMagic.OptionsMenu, StringComparison.OrdinalIgnoreCase))
            {
                // Set Spells (#363) opens over the Blue Magic list.
                var spells = options.Parent;
                CloseMenu(options);
                OpenSetSpells(spells);
                return;
            }
            if (buttonId == ManualButtonOf(options))
            {
                var sorted = options.Parent;
                CloseMenu(options);
                if (sorted != null)
                {
                    lock (_sync)
                    {
                        sorted.IsManualSort = true;
                        sorted.ManualSortFrom = null;
                    }
                    Changed?.Invoke();
                }
                return;
            }
            CloseMenu(options);
            // Auto is the spell lists' alone: the ability lists' window has only Manual (#1071).
            if (options.Parent is { ActionList: StockUiActionList.Spells } list)
            {
                // Auto in a type's list sorts only that type; in the list of all magic, every type (#897, #1174).
                OrderOf(StockUiActionList.Spells)!.SortAuto(list.ActionCategory);
                lock (_sync)
                {
                    list.FirstRow = 0;
                    list.ScrollFrom = 0;
                    list.SelectedButtonId = list.ActionRows.Count > 0 ? 1 : 0;
                }
            }
            RefreshActionLists();
        }

        private readonly ConcurrentDictionary<StockUiActionList, StockUiActionOrder> _orders = new();

        /// <summary>
        /// The order <paramref name="list"/> shows its rows in (<see cref="StockUiActionOrder.Files"/>): the character's one spell
        /// order (#897), which every spell list shows filtered to its magic type (the command menu's list of all magic
        /// unfiltered), and one each for Job Abil., Weapon Skl. and Mount (#1071). The session sets them from its per-character
        /// store (<see cref="SetOrder"/>); a fresh default order until then. Null for a list without Manual sort (composed order).
        /// </summary>
        public StockUiActionOrder? OrderOf(StockUiActionList list) =>
            StockUiActionOrder.Files.ContainsKey(StockUiActionOrder.KeptIn(list)) ? _orders.GetOrAdd(StockUiActionOrder.KeptIn(list), _ => new StockUiActionOrder()) : null;

        /// <summary>Sets the order <paramref name="list"/> shows (one of <see cref="StockUiActionOrder.Files"/>' lists).</summary>
        public void SetOrder(StockUiActionList list, StockUiActionOrder order)
        {
            ArgumentNullException.ThrowIfNull(order);
            if (!StockUiActionOrder.Files.ContainsKey(list)) throw new ArgumentOutOfRangeException(nameof(list), list, "The list keeps no order.");
            _orders[list] = order;
        }

        /// <summary>A list's rows in its order (<see cref="OrderOf"/>); other lists keep the order they were composed in.</summary>
        private IReadOnlyList<StockUiActionRow> OrderedActionRows(StockUiActionList list, int category, IReadOnlyList<StockUiActionRow> rows) =>
            OrderOf(list) is { } order ? order.Arrange(rows, r => OrderEntry(r, list, category)) : rows;

        /// <summary>
        /// A row's place key: a spell's magic type, or the list's when the row does not carry one; one group for the other lists,
        /// which the provider composes in id order (as the default places them).
        /// </summary>
        private static StockUiActionOrderEntry OrderEntry(StockUiActionRow row, StockUiActionList list, int category) =>
            list != StockUiActionList.Spells ? new(row.Id, StockUiActionOrder.SingleKind) : new(row.Id, row.SpellKind != 0 ? row.SpellKind : category, row.MenuIndex);

        /// <summary>
        /// Manual sort: the first Confirm picks the action, the second the place; the first takes the second's place and the
        /// mode stays for the next pair until Cancel, as <see cref="ManualSortStep"/> for the item lists.
        /// </summary>
        private void ActionManualSortStep(StockUiOpenMenu list)
        {
            int index = list.EntryIndex(list.SelectedButtonId);
            if (index < 0 || index >= list.ActionRows.Count) return;
            lock (_sync)
            {
                if (list.ManualSortFrom is not { } from)
                {
                    list.ManualSortFrom = index;
                }
                else
                {
                    var rows = list.ActionRows.ToList();
                    var moved = rows[from];
                    rows.RemoveAt(from);
                    rows.Insert(index, moved);
                    // The list's actions take the places they held in its order (#897, #1071).
                    OrderOf(list.ActionList)?.Reorder(rows.ConvertAll(r => OrderEntry(r, list.ActionList, list.ActionCategory)));
                    list.ManualSortFrom = null;
                    SetActionRows(list, rows);
                }
            }
            Changed?.Invoke();
        }
    }
}
