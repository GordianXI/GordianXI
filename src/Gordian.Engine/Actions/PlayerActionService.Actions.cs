// src/Gordian.Engine/Actions/PlayerActionService.Actions.cs
// Spell, job ability and weapon skill use by name (#240, #353): /ma, /ja, /ws, the Magic and Abilities windows and the
// sub-target cursor. The action packet is C2S 0x01A (LandSandBoat c2s/0x01a_action.cpp; XiPackets world/client/0x001A).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Gordian.Core.Diagnostics;
using Gordian.Engine.Input;
using Gordian.Core.Network;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Tables;
using Gordian.Engine.Ui;
using Gordian.Core.World;

namespace Gordian.Engine.Actions
{
    public sealed partial class PlayerActionService
    {
        private ActionCatalog? _catalog;
        private volatile SubTargetSelection? _subTarget;

        /// <summary>
        /// The spells, abilities and weapon skills by name and id: set explicitly (tests), else the app's shared
        /// <see cref="ActionCatalog.Provider"/>. Null without the game's tables, when only numeric ids are understood.
        /// </summary>
        public ActionCatalog? Catalog
        {
            get => _catalog ?? ActionCatalog.Provider?.Invoke();
            set => _catalog = value;
        }

        /// <summary>The sub-target cursor while an action waits for its target, else null.</summary>
        public SubTargetSelection? SubTargeting => _subTarget;

        /// <summary>
        /// The sub-target cursor as the screen shows it: null as well while a target kept through a knockout is unseen
        /// (<see cref="IsTargetUnseen"/>).
        /// </summary>
        public SubTargetSelection? VisibleSubTargeting => IsTargetUnseen ? null : _subTarget;

        /// <summary>
        /// The sub-target cursor whose entity flashes and has the larger name plate: a typed <c>&lt;stpt&gt;</c>'s or
        /// <c>&lt;stal&gt;</c>'s does also while <see cref="VisibleSubTargeting"/> is null.
        /// </summary>
        public SubTargetSelection? HighlightedSubTargeting => IsTargetUnseen && _subTarget is { PicksFromPartyList: false } ? null : _subTarget;

        /// <summary>The entity last picked with the sub-target cursor (<c>&lt;lastst&gt;</c>).</summary>
        public WorldEntity? LastSubTarget { get; private set; }

        /// <summary>The entity the target cursor marks: the sub-target while one is being picked, else the current target (also one kept through a KO, which no cursor marks, <see cref="IsTargetUnseen"/>).</summary>
        public WorldEntity? DisplayedTarget => _subTarget?.Current ?? CurrentTarget;

        /// <summary>Raised when the sub-target cursor starts, moves or ends.</summary>
        public event Action? SubTargetChanged;

        /// <summary>Connects the Magic and Abilities windows to the catalog and the character's state (from the constructor).</summary>
        private void WireActionMenus()
        {
            Menus.ActionRowsProvider = ComposeActionRows;
            Menus.ActionRequested = RunMenuActionAsync;
            Menus.InCombat = () => Combat?.IsEngaged == true;
            Menus.Mounted = () => _localPlayer.IsMounted;
            Action refresh = () =>
            {
                if (Menus.IsOpen) Menus.RefreshActionLists();
            };
            _localPlayer.MagicLearnedUpdated += refresh;
            _localPlayer.ExtendedJobUpdated += refresh;
            _localPlayer.BuffsUpdated += refresh;
            _localPlayer.CommandsUpdated += refresh;
            _localPlayer.VitalsUpdated += refresh;
            _combatModule.State.RecastsUpdated += refresh;
        }

        private IReadOnlyList<StockUiActionRow>? ComposeActionRows(StockUiActionList list, int category, StockUiTargetContext? target)
        {
            if (list == StockUiActionList.Mounts)
            {
                // The mount list needs only the mount names (#87), not the spell and ability tables.
                var names = MountName;
                return names == null
                    ? Array.Empty<StockUiActionRow>()
                    : StockUiActionMenu.MountRows(UnlockedMounts, names, id => MountHelp?.Invoke(id),
                        _combatModule.State.GetMountRecastRemaining(), System.Diagnostics.Stopwatch.GetTimestamp());
            }
            var catalog = Catalog;
            if (catalog == null) return null;
            var combat = _combatModule.State;
            var state = new StockUiActionState
            {
                HasSpell = _localPlayer.HasSpell,
                IsBlueSpellSet = _localPlayer.IsBlueSpellSet,
                HasStatusEffect = _localPlayer.HasStatusEffect,
                HasJobAbility = _localPlayer.HasJobAbility,
                HasWeaponSkill = _localPlayer.HasWeaponSkill,
                HasTrait = _localPlayer.HasTrait,
                HasPetAbility = _localPlayer.HasPetAbility,
                Engaged = combat.IsEngaged,
                MainJob = _localPlayer.MainJob,
                MainJobLevel = _localPlayer.MainJobLevel,
                SubJob = _localPlayer.SubJob,
                SubJobLevel = _localPlayer.SubJobLevel,
                CurrentMp = _localPlayer.CurrentMp,
                CurrentTp = _localPlayer.CurrentTp,
                SpellRecast = combat.GetSpellRecastRemaining,
                AbilityRecast = combat.GetAbilityRecastRemaining,
                AbilityRecastCalc = combat.GetAbilityRecastCalc,
            };
            return list switch
            {
                // The command menu's lists hold only what you can use (retail capture 2026-10-11).
                StockUiActionList.Spells => StockUiActionMenu.SpellRows(catalog, state, category, target, usableOnly: target != null),
                StockUiActionList.JobAbilities => StockUiActionMenu.JobAbilityRows(catalog, state, target),
                StockUiActionList.WeaponSkills => StockUiActionMenu.WeaponSkillRows(catalog, state, target),
                StockUiActionList.JobTraits => StockUiActionMenu.TraitRows(catalog, state),
                StockUiActionList.PetCommands => StockUiActionMenu.PetCommandRows(catalog, state, target),
                StockUiActionList.PetAbilities => StockUiActionMenu.PetAbilityRows(catalog, state, category),
                StockUiActionList.AbilityGroup => StockUiActionMenu.AbilityGroupRows(catalog, state, category),
                _ => Array.Empty<StockUiActionRow>(),
            };
        }

        /// <summary>
        /// An action chosen in a Magic or Abilities window: the sub-target cursor opens (even for an action only you can
        /// take: retail video 2026-10-11, Advancing March), on the command menu's target when it may be the target, while
        /// the menus step aside; they come back when the cursor ends.
        /// </summary>
        private Task<PlayerActionResult> RunMenuActionAsync(StockUiActionRequest request)
        {
            WorldEntity? preferred = null;
            if (request.Target is { TargetServerId: not 0 } context && (!_world.TryGetByServerId(context.TargetServerId, out preferred) || preferred == null))
            {
                return Task.FromResult(PlayerActionResult.Warn($"{context.TargetName} is no longer here."));
            }
            if (request.Type == StockUiActionType.Mount)
            {
                // Calling a mount needs no target (retail capture Mounts.mp4: the mount comes at once). The list refuses it
                // while mounted itself (Menus.Mounted, #1249).
                return MountAsync(request.Id);
            }
            if (request.Type == StockUiActionType.RangedAttack)
            {
                return Task.FromResult(PostNoValidTarget(StartSubTarget(request.Name, ActionTargetFlags.Enemy,
                    entity => ShootAsync(entity.ServerId, entity.TargetIndex), preferred, SubTargetMenus.StepAside, ActionKind.WeaponSkill, 0, default, 0), null));
            }
            var kind = request.Type switch
            {
                StockUiActionType.Spell => ActionKind.Spell,
                StockUiActionType.JobAbility => ActionKind.JobAbility,
                _ => ActionKind.WeaponSkill,
            };
            ushort id = request.Id;
            var allowed = WithPianissimo(kind, id, request.TargetFlags == ActionTargetFlags.None ? ActionTargetFlags.Self : request.TargetFlags);
            return Task.FromResult(PostNoValidTarget(StartSubTarget(request.Name, allowed, entity => UseActionAsync(kind, id, entity), preferred, SubTargetMenus.StepAside, kind, id, default, 0),
                kind == ActionKind.Spell ? NoValidSpellTargetText : NoValidAbilityTargetText));
        }

        /// <summary>
        /// Prints retail's line for an action chosen in a window with nobody to put the cursor on, and leaves the window open:
        /// <paramref name="line"/> in the Standard battle messages row, or without one <see cref="NoValidTargetText"/> in the error
        /// pink (Ranged Attack). Returns the result with nothing left to print. A cursor that opened passes through.
        /// </summary>
        private PlayerActionResult PostNoValidTarget(PlayerActionResult opened, string? line)
        {
            if (opened.Success) return opened;
            if (line == null) Menus.PostError(NoValidTargetText);
            else Menus.PostSystem(line);
            return PlayerActionResult.Warn(string.Empty);
        }

        /// <summary>
        /// <c>/ma</c>, <c>/ja</c>, <c>/ws</c>: the action by name (quoted or not, any case) or id, then the target: a name, a
        /// placeholder (<c>&lt;t&gt;</c>, <c>&lt;me&gt;</c>, <c>&lt;bt&gt;</c>, <c>&lt;p0&gt;</c>-<c>&lt;p5&gt;</c>,
        /// <c>&lt;lastst&gt;</c>, or the sub-target cursor <c>&lt;st&gt;</c>, <c>&lt;stpc&gt;</c>, <c>&lt;stnpc&gt;</c>,
        /// <c>&lt;stpt&gt;</c>, <c>&lt;stal&gt;</c>). Retail refuses the rest with its command error and sends nothing: no
        /// action, an unknown name, a name nobody here has, and no target at all, even for an action only you can take and
        /// with something targeted (<c>/ma "Cure"</c>, <c>/ma "Stoneskin"</c>, <c>/ja "Divine Seal"</c>, <c>/ma "Dia"</c> on a
        /// targeted monster) (retail on local LSB, 2026-12-11, WHM/WAR, #1064), and a spell <c>/ninjutsu</c> or <c>/song</c>
        /// does not cast (<see cref="ChatCommandResult.SpellKind"/>, #1286). A weapon skill out of battle, with a target or
        /// without, gets "You can only use that command during battle." instead and sends nothing (#1064; #627: on yourself,
        /// on a monster and with no target, BLM/RDM, 2026-12-10). Without the game's tables, numeric ids only, and no target
        /// means the current target (else yourself).
        /// </summary>
        private async Task<PlayerActionResult> RunTypedActionAsync(ActionKind kind, ChatCommandResult cmd)
        {
            var resultKind = ResultKind(kind);
            string name = cmd.Message;
            string targetArg = cmd.TargetName;
            var catalog = Catalog;

            int? id = ushort.TryParse(name, out ushort numeric) ? numeric : catalog?.Find(kind, name);
            if (id == null && targetArg.Length == 0 && cmd.TargetServerId == 0 && name.LastIndexOf(' ') is > 0 and int split)
            {
                // "/ma Cure Gemini": the last word is the target when the whole text is not a known name.
                string shorter = name[..split].TrimEnd();
                if (catalog?.Find(kind, shorter) is { } found)
                {
                    id = found;
                    targetArg = name[(split + 1)..];
                    name = shorter;
                }
            }
            if (catalog != null && kind == ActionKind.WeaponSkill && Combat?.IsEngaged != true)
            {
                GordianLog.Info(LogCategories.Action, $"Not sending weapon skill \"{name}\": not engaged (retail's battle-only line).");
                return PlayerActionResult.Warn(OnlyDuringBattleText, resultKind);
            }
            if (id == null)
            {
                if (name.Length == 0) return PlayerActionResult.CommandError(resultKind); // /ma alone (#1064)
                if (catalog == null) return PlayerActionResult.Warn($"Cannot use \"{name}\" by name: the game's spell and ability tables are not loaded. Use its number.", resultKind);
                GordianLog.Info(LogCategories.Action, $"Not sending {Describe(kind)} \"{name}\": no such name (retail's command error).");
                return PlayerActionResult.CommandError(resultKind);
            }
            ushort actionId = (ushort)id.Value;
            if (catalog != null && kind == ActionKind.Spell && cmd.SpellKind != 0
                && (actionId >= catalog.Tables.Spells.Count || catalog.Tables.Spells[actionId]?.Kind != cmd.SpellKind))
            {
                GordianLog.Info(LogCategories.Action, $"Not sending spell {catalog.Name(kind, actionId) ?? $"#{actionId}"}: not of the kind /ninjutsu or /song casts (retail's command error).");
                return PlayerActionResult.CommandError(resultKind);
            }
            if (catalog != null && !CanUse(catalog, kind, actionId))
            {
                GordianLog.Info(LogCategories.Action, $"Not sending {Describe(kind)} {catalog.Name(kind, actionId) ?? $"#{actionId}"}: the character cannot use it on its jobs (retail's command error).");
                return PlayerActionResult.CommandError(resultKind);
            }
            string label = catalog?.Name(kind, actionId) ?? $"{Describe(kind)} #{actionId}";
            var flags = WithPianissimo(kind, actionId, TargetFlagsOf(catalog, kind, actionId));

            // An explicit target: resolved by the router (a name), or a placeholder.
            if (cmd.TargetServerId != 0)
            {
                var (sid, sidx, _) = ResolveTarget(cmd.TargetServerId, cmd.TargetIndex, cmd.TargetName);
                return await SendActionAsync(kind, actionId, sid, sidx).ConfigureAwait(false);
            }
            if (targetArg.Length > 0)
            {
                if (ChatCommandRouter.IsTargetToken(targetArg))
                {
                    return await RunOnPlaceholderAsync(targetArg, label, flags, kind, actionId, resultKind,
                        entity => UseActionAsync(kind, actionId, entity)).ConfigureAwait(false);
                }
                if (_world.TryGetByName(targetArg, out var named) && named != null)
                {
                    return await UseActionAsync(kind, actionId, named).ConfigureAwait(false);
                }
                GordianLog.Info(LogCategories.Action, $"Not sending {Describe(kind)} {label}: no \"{targetArg}\" here (retail's command error).");
                return PlayerActionResult.CommandError(resultKind);
            }
            if (catalog == null) return await LegacyNoTargetAsync(kind, actionId).ConfigureAwait(false);
            GordianLog.Info(LogCategories.Action, $"Not sending {Describe(kind)} {label}: no target given (retail's command error).");
            return PlayerActionResult.CommandError(resultKind);
        }

        /// <summary>
        /// Runs a typed action, ranged attack or item on the entity its placeholder (brackets and all) stands for, or opens the
        /// sub-target cursor for <c>&lt;st&gt;</c> and its kin. One that stands for nobody is retail's command error, whatever
        /// is targeted, and sends nothing: <c>&lt;t&gt;</c> with nothing targeted, <c>&lt;bt&gt;</c> with nothing claimed,
        /// <c>&lt;lastst&gt;</c>, <c>&lt;pet&gt;</c>, <c>&lt;p1&gt;</c>, <c>&lt;a10&gt;</c>, <c>&lt;r&gt;</c>, <c>&lt;ht&gt;</c>,
        /// <c>&lt;scan&gt;</c>, <c>&lt;ft&gt;</c>, <c>&lt;focust&gt;</c> and an unknown <c>&lt;foo&gt;</c> alike (retail on local
        /// LSB, 2026-12-22, #1548). The log keeps the reason.
        /// </summary>
        private async Task<PlayerActionResult> RunOnPlaceholderAsync(string placeholder, string label, ActionTargetFlags flags, ActionKind kind, ushort id,
            ChatCommandResultKind resultKind, Func<WorldEntity, Task<PlayerActionResult>> run, ContainerId container = default, byte slot = 0)
        {
            string token = placeholder[1..^1].Trim().ToLowerInvariant();
            if (TypedSubTarget(token) is { } typed)
            {
                // The placeholder alone says what the target keys move through, whatever the action's bits (retail,
                // #811); the bits still pick where the cursor starts and the area guide.
                // <stpt> and <stal> open on yourself even for an action that takes only monsters or other members (retail on
                // local LSB, 2026-12-22, #1548: /ra <stpt>, /ja "Provoke" <stpt>, /ma "Raise" <stpt>, all solo).
                var bits = typed.Bits is { } narrowed
                    ? ((flags & narrowed) == ActionTargetFlags.None ? narrowed : ActionTargetFlags.Self | (flags & (narrowed | ActionTargetFlags.NoTrust)))
                    : (flags == ActionTargetFlags.None ? AnyKind : flags);
                // The menus it may open over (the main and command menus, Magic and Abilities: RefusesTypedCursor) stay on
                // screen with their own help bar, and are still there after Cancel or Confirm (retail on local LSB, 2026-12-23, #1567).
                return StartSubTarget(label, bits, run, null, SubTargetMenus.Stay, kind, id, container, slot,
                    picks: typed.Picks, placeholder: token, typed: true);
            }
            if (ResolveTargetToken(token, out string? problem) is { } entity) return await run(entity).ConfigureAwait(false);
            GordianLog.Info(LogCategories.Action, $"Not sending {label}: {placeholder} stands for nobody ({problem}) (retail's command error).");
            return PlayerActionResult.CommandError(resultKind);
        }

        /// <summary>
        /// Runs <c>/attack</c>, <c>/assist</c> or <c>/check</c> on whom its placeholder stands for, or opens the sub-target
        /// cursor for <c>&lt;st&gt;</c> and its kin. Unlike a typed action (<see cref="RunOnPlaceholderAsync"/>), one that stands
        /// for nobody here (<c>&lt;p2&gt;</c>, a <c>&lt;p1&gt;</c> in another zone, <c>&lt;bt&gt;</c> with nothing claimed, an unknown
        /// <c>&lt;foo&gt;</c>) takes the current target. Retail on local LSB with a packet log: <c>/check</c>
        /// 2026-12-13 (#1177), the other two and the cursor 2026-12-24 (#1648).
        /// </summary>
        private async Task<PlayerActionResult> RunOnPlaceholderOrTargetAsync(ChatCommandResult cmd, string label, ActionKind cursorKind,
            Func<uint, ushort, Task<PlayerActionResult>> run)
        {
            if (cmd.TargetServerId == 0 && cmd.TargetName is { Length: > 0 } name) // the router took the brackets off
            {
                string token = name.ToLowerInvariant();
                if (TypedSubTarget(token) != null)
                {
                    return await RunOnPlaceholderAsync($"<{token}>", label, ActionTargetFlags.None, cursorKind, 0, cmd.Kind,
                        entity => run(entity.ServerId, entity.TargetIndex)).ConfigureAwait(false);
                }
                if (ResolveTargetToken(token, out string? problem) is { } placed) return await run(placed.ServerId, placed.TargetIndex).ConfigureAwait(false);
                GordianLog.Info(LogCategories.Action, $"{label}: <{token}> stands for nobody ({problem}); taking the current target.");
            }
            return await run(cmd.TargetServerId, cmd.TargetIndex).ConfigureAwait(false);
        }

        /// <summary>
        /// Retail's line, in the error pink and with no echo, for a sub-target placeholder with nobody to put the cursor on
        /// (<c>/ra &lt;stnpc&gt;</c> and <c>/ma "Dia" &lt;stnpc&gt;</c> with no monster or NPC around, retail on local LSB,
        /// 2026-12-22, #1548), and for Ranged Attack chosen in the Abilities menu. PROVISIONAL: the same for an item from the
        /// Items windows.
        /// </summary>
        public const string NoValidTargetText = "You must specify a valid target.";

        /// <summary>
        /// Retail's lines for a spell or ability chosen in its window with nobody to put the cursor on; the window stays open
        /// (Dia and Provoke with no monster around, retail on local LSB, 2026-12-22, #1548). They take the Standard battle
        /// messages row: beside "Bevel starts casting Cure on Bevel." Dia's line is the same yellow, and "Equipment removed."
        /// (Basic system messages) is paler. PROVISIONAL: a weapon skill takes the ability's.
        /// </summary>
        public const string NoValidSpellTargetText = "You must specify a valid target for that spell.",
            NoValidAbilityTargetText = "You must specify a valid target for that ability.";

        /// <summary>
        /// Retail's line for a weapon skill typed out of battle, with a target or without, in place of its command error (retail
        /// on local LSB, 2026-12-11, #1064: <c>/ws</c> and <c>/ws "Hexa Strike"</c> unengaged; #627: on yourself and on a monster).
        /// </summary>
        public const string OnlyDuringBattleText = "You can only use that command during battle.";

        /// <summary>
        /// Whether the character can use a typed action at all: a spell it has learned that its main or support job casts at
        /// its level, a job ability or pet command S2C 0x0AC lists for it. Retail refuses the others itself with its command
        /// error and sends nothing (on local LSB, #627: <c>/ma "Holy"</c> and <c>/ja "Provoke"</c> on a BLM/RDM; #1015:
        /// <c>/ma "Meteor"</c>). Weapon skills are left to the server, and so is a job point gift
        /// (<see cref="StockUiActionMenu.IsCastable"/>).
        /// </summary>
        private bool CanUse(ActionCatalog catalog, ActionKind kind, ushort id)
        {
            switch (kind)
            {
                case ActionKind.Spell:
                    var spells = catalog.Tables.Spells;
                    if (id >= spells.Count || spells[id] is not { } spell || !_localPlayer.HasSpell(id)) return false;
                    return StockUiActionMenu.IsCastable(spell, (int)_localPlayer.MainJob, _localPlayer.MainJobLevel, (int)_localPlayer.SubJob, _localPlayer.SubJobLevel);
                case ActionKind.JobAbility:
                    // Pet abilities (Blood Pacts, Ready moves) are job abilities 512 + their bit in 0x0AC's pet list.
                    const int petAbilityBase = StockUiActionMenu.PetCommandBase - CommandRecord.JobAbilityBase;
                    return id < petAbilityBase ? _localPlayer.HasJobAbility(id) : _localPlayer.HasPetAbility((ushort)(id - petAbilityBase));
                default:
                    return true;
            }
        }

        /// <summary>The behaviour before name lookup (no tables): the current target, else yourself; a weapon skill needs a target.</summary>
        private Task<PlayerActionResult> LegacyNoTargetAsync(ActionKind kind, ushort id) => kind switch
        {
            ActionKind.Spell => CastMagicAsync(id),
            ActionKind.JobAbility => JobAbilityAsync(id),
            _ => WeaponskillAsync(id),
        };

        /// <summary>Runs an action on an entity (no check of its target bits: the server decides).</summary>
        public Task<PlayerActionResult> UseActionAsync(ActionKind kind, ushort id, WorldEntity target)
        {
            ArgumentNullException.ThrowIfNull(target);
            return SendActionAsync(kind, id, target.ServerId, target.TargetIndex);
        }

        private Task<PlayerActionResult> SendActionAsync(ActionKind kind, ushort id, uint targetId, ushort targetIndex) => kind switch
        {
            ActionKind.Spell => CastMagicAsync(id, targetId, targetIndex),
            ActionKind.JobAbility => JobAbilityAsync(id, targetId, targetIndex),
            ActionKind.WeaponSkill => WeaponskillAsync(id, targetId, targetIndex),
            _ => Task.FromResult(PlayerActionResult.Warn("An item is used through BeginItemSubTarget (it needs its container and slot).")),
        };

        private static ChatCommandResultKind ResultKind(ActionKind kind) => kind switch
        {
            ActionKind.Spell => ChatCommandResultKind.CombatCast,
            ActionKind.JobAbility => ChatCommandResultKind.CombatJobAbility,
            _ => ChatCommandResultKind.CombatWeaponskill,
        };

        private static string Describe(ActionKind kind) => kind switch
        {
            ActionKind.Spell => "spell",
            ActionKind.JobAbility => "job ability",
            _ => "weapon skill",
        };

        /// <summary>The target bits of an action from the client's table; None when unknown.</summary>
        private static ActionTargetFlags TargetFlagsOf(ActionCatalog? catalog, ActionKind kind, ushort id)
        {
            if (catalog == null) return ActionTargetFlags.None;
            int flags = kind switch
            {
                ActionKind.Spell => catalog.GetSpell(id)?.TargetFlags ?? 0,
                ActionKind.JobAbility => catalog.GetJobAbility(id)?.TargetFlags ?? 0,
                _ => catalog.GetWeaponSkill(id)?.TargetFlags ?? 0,
            };
            return TableTargetFlags.From(flags);
        }

        /// <summary>Every kind of entity a cursor can take (<c>&lt;st&gt;</c> without the game's tables).</summary>
        private const ActionTargetFlags AnyKind = ActionTargetFlags.Self | ActionTargetFlags.Pet | ActionTargetFlags.Party | ActionTargetFlags.Alliance
            | ActionTargetFlags.Outsider | ActionTargetFlags.Enemy | ActionTargetFlags.Npc;

        /// <summary>
        /// A typed sub-target placeholder (without its brackets): what its cursor's target keys move through, whatever the
        /// action's bits (<c>Picks</c>), or for <c>stpt</c> and <c>stal</c> the kinds the action's bits are narrowed to
        /// (<c>Bits</c>), always with yourself, and all of them when the action takes none (#1548); null for
        /// other tokens. Retail on local LandSandBoat (#811, 2026-12-06 and -07): <c>/ma "Curaga"
        /// &lt;st&gt;</c> offers everyone and everything targetable, NPCs and monsters too (so do Cure, Protect, Regen,
        /// Raise, Protectra and Dia); <c>/ma "Curaga" &lt;stpc&gt;</c> offers players outside the party and every pet;
        /// <c>/ma "Cure" &lt;stnpc&gt;</c> offers monsters and your pet, not players. Trusts follow <c>stpc</c> and stay
        /// out of <c>stnpc</c> (PROVISIONAL). <c>stpt</c> is checked solo only, where it opens on you; <c>stal</c> is not
        /// checked.
        /// </summary>
        private (ActionTargetFlags? Bits, Func<WorldEntity, bool>? Picks)? TypedSubTarget(string token) => token switch
        {
            "st" => (null, _ => true),
            "stpc" => (null, entity => entity.Type is EntityType.Player or EntityType.Trust or EntityType.Pet),
            "stnpc" => (null, entity => entity.Type is not (EntityType.Player or EntityType.Trust)),
            "stpt" => (ActionTargetFlags.Self | ActionTargetFlags.Party, null),
            "stal" => (ActionTargetFlags.Self | ActionTargetFlags.Party | ActionTargetFlags.Alliance, null),
            _ => null,
        };

        /// <summary>A target placeholder without the brackets (<c>t</c>, <c>me</c>, <c>bt</c>, <c>p0</c>-<c>p5</c>, <c>lastst</c>).</summary>
        public WorldEntity? ResolveTargetToken(string token, out string? problem)
        {
            problem = null;
            switch (token)
            {
                case "t":
                    if (CurrentTarget == null) problem = "Nothing is targeted.";
                    return CurrentTarget;
                case "me":
                case "p0":
                    var self = LocalEntity();
                    if (self == null) problem = "Your character is not in the zone yet.";
                    return self;
                case "bt":
                    if (BattleTarget() is { } claimed) return claimed;
                    problem = "Your party has nothing claimed.";
                    return null;
                case "lastst":
                    if (LastSubTarget == null) problem = "No sub-target has been selected yet.";
                    return LastSubTarget;
            }
            switch (token)
            {
                case "pet":
                    // Your pet: the actor index S2C 0x037 / 0x067 report for it.
                    if (_localPlayer.PetActorIndex != 0 && _world.TryGetByTargetIndex(_localPlayer.PetActorIndex, out var pet) && pet != null) return pet;
                    problem = "You have no pet.";
                    return null;
                case "r":
                    // The last person you exchanged tells with (the chat's tell partner; retail: the last who sent you one).
                    if (Menus.TellTarget?.Invoke() is { Length: > 0 } teller && _world.TryGetByName(teller, out var tellEntity) && tellEntity != null) return tellEntity;
                    problem = "No one who sent you a tell is here.";
                    return null;
                case "scan":
                    // The entity the wide scan is tracking (S2C 0x0F5).
                    if (CommandModule?.State.WideScan.Track is { } track && _world.TryGetByTargetIndex(track.ActIndex, out var tracked) && tracked != null) return tracked;
                    problem = "Nothing is being tracked.";
                    return null;
                case "ht":
                    // The nearest monster someone called for help on (its name plate's CalledForHelp flag).
                    if (LocalEntity() is { } me)
                    {
                        WorldEntity? best = null;
                        float bestDistance = float.MaxValue;
                        foreach (var entity in _world.GetEntitiesInRadius(me.Position, TargetCycling.Range))
                        {
                            if (entity.Type != EntityType.Monster || (entity.NamePlate & NamePlateFlags.CalledForHelp) == 0) continue;
                            float d = System.Numerics.Vector3.DistanceSquared(me.Position, entity.Position);
                            if (d < bestDistance) { bestDistance = d; best = entity; }
                        }
                        if (best != null) return best;
                    }
                    problem = "No one has called for help nearby.";
                    return null;
                case "ft":
                case "focust":
                    problem = $"<{token}> is not supported yet (no adventuring fellow or focus target in this client).";
                    return null;
            }
            if (IsAllianceSlot(token) || IsPartySlot(token))
            {
                if (SlotMember(token) is { } member && _world.TryGetByServerId(member.ServerId, out var present) && present != null) return present;
                problem = $"<{token}>: no {(IsPartySlot(token) ? "party" : "alliance")} member in that slot here.";
                return null;
            }
            problem = $"<{token}> is not a target this client understands.";
            return null;
        }

        /// <summary>
        /// <c>&lt;bt&gt;</c>: the living entity whose claim (S2C 0x00E) is yours or a party member's, whether or not you are
        /// fighting it; with several, the one with the lowest target index. Retail on local LandSandBoat (#1592, 2026-12-22
        /// and -23): an engaged monster nobody has hit is not it, and the order of the claims, whose they are, the distance
        /// (0.7 to 46 yalms), your target and the monster you are engaged on change nothing. LandSandBoat sends a Trust's
        /// summoner as its claim, so with no monster of a lower index claimed it is your Trust, on retail too; a pet has no
        /// claim. PROVISIONAL: a claim of the alliance's other parties counts, as it does for the name's colour.
        /// </summary>
        private WorldEntity? BattleTarget()
        {
            WorldEntity? first = null;
            foreach (var entity in _world.GetAllEntities())
            {
                // A player's field is their battle target (S2C 0x00D), not a claim.
                if (entity.Type == EntityType.Player || entity.ClaimServerId == 0 || !entity.IsSpawned || entity.IsDeadBattleEntity) continue;
                if (entity.ClaimServerId != _localPlayer.ServerId && !_partyModule.State.HasMember(entity.ClaimServerId)) continue;
                if (first == null || entity.TargetIndex < first.TargetIndex) first = entity;
            }
            return first;
        }

        private WorldEntity? LocalEntity() =>
            _world.TryGetByServerId(_localPlayer.ServerId, out var self) ? self : null;

        private static bool IsAllianceSlot(string token) => token.Length == 3 && token[0] == 'a' && token[1] is '1' or '2' && token[2] is >= '0' and <= '5';

        private static bool IsPartySlot(string token) => token.Length == 2 && token[0] == 'p' && token[1] is >= '1' and <= '5';

        /// <summary>The member a party (<c>p1</c>-<c>p5</c>) or alliance (<c>a10</c>-<c>a25</c>) slot placeholder names, in any zone; null for an empty slot or another placeholder.</summary>
        private PartyMember? SlotMember(string token) =>
            IsPartySlot(token) ? PartySlotMember(token[1] - '0')
            : IsAllianceSlot(token) ? AllianceSlotMember(token[1] - '0', token[2] - '0')
            : null;

        /// <summary>
        /// <c>&lt;a10&gt;</c>-<c>&lt;a25&gt;</c>: the member in a slot (0-5) of the alliance's other parties, the first (1) and
        /// second (2) in party-number order, as the alliance windows list them. PROVISIONAL: whether retail's first party is
        /// the first other party or the alliance's first party (possibly your own).
        /// </summary>
        private PartyMember? AllianceSlotMember(int party, int slot)
        {
            var others = PartyWindowOrder.OtherParties(_partyModule.State.Members, _localPlayer.ServerId).ToList();
            if (party < 1 || party > others.Count) return null;
            var list = others[party - 1];
            return slot < 0 || slot >= list.Count ? null : list[slot];
        }

        /// <summary>The member in a slot (1-5) of your own party, in party window order.</summary>
        private PartyMember? PartySlotMember(int slot)
        {
            var others = OwnPartyMembers().Where(m => m.ServerId != _localPlayer.ServerId).ToList();
            return slot < 1 || slot > others.Count ? null : others[slot - 1];
        }

        /// <summary>
        /// The area-of-effect range guide of the sub-target cursor (#356), or null when its action has none. A party song
        /// keeps its circle under Pianissimo too, around the member under the cursor (the maintainer's retail check,
        /// 2026-11-15 test round 3), though the song then lands on that member alone.
        /// </summary>
        public AreaOfEffectGuide? AreaOfEffect => AreaOfEffectGuide.For(SubTargeting, Catalog);

        /// <summary>Whether Pianissimo (status effect 409) is on you.</summary>
        private bool PianissimoActive => Pianissimo.IsActive(_localPlayer.GetStatusEffectIds());

        /// <summary>An action's target bits as they stand now: a party song under Pianissimo also takes party members (<see cref="Pianissimo"/>).</summary>
        private ActionTargetFlags WithPianissimo(ActionKind kind, ushort id, ActionTargetFlags flags) =>
            kind == ActionKind.Spell && Pianissimo.IsPartySong(Catalog?.GetSpell(id)) ? Pianissimo.Targets(flags, Catalog?.GetSpell(id), PianissimoActive) : flags;

        /// <summary>The sub-target cursor's range colour band now (#589); in range when there is no cursor. Read every frame.</summary>
        public SubTargetRangeBand SubTargetBand => _subTarget is { } selection ? SubTargetRange.For(selection, Catalog, LocalEntity()) : SubTargetRangeBand.InRange;

        /// <summary>
        /// The entities inside the sub-target cursor's AoE circle that its action would affect (#356, the maintainer's retail
        /// checks: their name plates show at twice the size, and the characters among them flash like the sub-target): for an
        /// action that may land on yourself or your party (Curaga, Protectra, Advancing March, Horde Lullaby on yourself...),
        /// yourself and your party's players and trusts whose horizontal distance to the circle's centre is within its
        /// drawn radius. For an action that lands on enemies (Diaga, Firaga; round 2, TESTING-2026-11-12 D2), the living
        /// monsters inside the circle instead. Empty without a guide.
        /// </summary>
        public IReadOnlyList<WorldEntity> AreaOfEffectTargets()
        {
            if (SubTargeting is not { } selection || AreaOfEffect is not { } guide) return Array.Empty<WorldEntity>();
            if ((selection.Allowed & (ActionTargetFlags.Self | ActionTargetFlags.Party)) == 0)
            {
                return (selection.Allowed & ActionTargetFlags.Enemy) != 0 ? EnemiesInside(guide) : Array.Empty<WorldEntity>();
            }
            var center = guide.Center.Position;
            float radiusSquared = guide.Radius * guide.Radius;
            var affected = new List<WorldEntity>();
            var candidates = _world.GetEntitiesInRadius(center, guide.Radius + 1f);
            if (_world.TryGetByServerId(_localPlayer.ServerId, out var self) && self != null && !candidates.Contains(self)) candidates.Add(self);
            foreach (var entity in candidates)
            {
                if (entity.Type is not (EntityType.Player or EntityType.Trust) || !entity.IsSpawned && entity.ServerId != _localPlayer.ServerId) continue;
                float dx = entity.Position.X - center.X, dz = entity.Position.Z - center.Z;
                if (dx * dx + dz * dz > radiusSquared) continue;
                if (!AcceptsTarget(ActionTargetFlags.Self | ActionTargetFlags.Party, entity)) continue;
                affected.Add(entity);
            }
            return affected;
        }

        /// <summary>The living, spawned monsters whose horizontal distance to the guide's centre is within its drawn radius.</summary>
        private List<WorldEntity> EnemiesInside(AreaOfEffectGuide guide)
        {
            var center = guide.Center.Position;
            float radiusSquared = guide.Radius * guide.Radius;
            var affected = new List<WorldEntity>();
            foreach (var entity in _world.GetEntitiesInRadius(center, guide.Radius + 1f))
            {
                if (entity.Type != EntityType.Monster || !entity.IsSpawned || entity.Hpp == 0) continue;
                float dx = entity.Position.X - center.X, dz = entity.Position.Z - center.Z;
                if (dx * dx + dz * dz <= radiusSquared) affected.Add(entity);
            }
            return affected;
        }

        /// <summary>
        /// Whether an action with these target bits may land on an entity (<see cref="ActionTargetFlags"/>; retail, #811):
        /// yourself (Self); a player in your party or one of your trusts (Party); a player in the alliance's other parties
        /// (Alliance); any player's pet (Outsider; your own also Pet), which the server sends as a monster and Core types
        /// as a pet (#906); any other player or trust (Outsider), no trust with NoTrust; monsters (Enemy); NPCs and
        /// doors (Npc).
        /// </summary>
        public bool AcceptsTarget(ActionTargetFlags flags, WorldEntity entity) =>
            !(entity.Type == EntityType.Trust && (flags & ActionTargetFlags.NoTrust) != 0) && (flags & TargetKindOf(entity)) != 0;

        /// <summary>The target bits that cover an entity (see <see cref="AcceptsTarget"/>); None for one no bit covers.</summary>
        private ActionTargetFlags TargetKindOf(WorldEntity entity)
        {
            if (entity.ServerId == _localPlayer.ServerId) return ActionTargetFlags.Self;
            switch (entity.Type)
            {
                case EntityType.Monster:
                    return ActionTargetFlags.Enemy;
                case EntityType.Pet:
                    // Every player's pet, the server's monster entity Core types as a pet (#906).
                    return IsOwnPet(entity) ? ActionTargetFlags.Pet | ActionTargetFlags.Outsider : ActionTargetFlags.Outsider;
                case EntityType.Npc:
                case EntityType.Door:
                    return ActionTargetFlags.Npc;
                case EntityType.Trust:
                    return IsOwnTrust(entity) ? ActionTargetFlags.Party : ActionTargetFlags.Outsider;
                case EntityType.Player:
                    var members = _partyModule.State.Members;
                    var me = members.FirstOrDefault(m => m.ServerId == _localPlayer.ServerId);
                    var them = members.FirstOrDefault(m => m.ServerId == entity.ServerId);
                    if (them != null && me != null && them.PartyNumber == me.PartyNumber) return ActionTargetFlags.Party;
                    if (them != null) return ActionTargetFlags.Alliance;
                    return ActionTargetFlags.Outsider;
                default:
                    return ActionTargetFlags.None;
            }
        }

        /// <summary>
        /// Whether a trust is one of yours, for the cursor's Party bit: in your party's list, or naming you as its summoner
        /// (S2C 0x067), which can arrive before the party list does. <c>/refa</c>'s <c>GetOwnTrusts</c> reads the party list
        /// alone, as it releases only trusts spawned in your party.
        /// </summary>
        private bool IsOwnTrust(WorldEntity trust)
        {
            // Read every frame for the trusts inside an AoE guide: a plain scan of the party list, no sorting.
            var members = _partyModule.State.Members;
            int ownParty = -1;
            foreach (var member in members)
            {
                if (member.ServerId == _localPlayer.ServerId) ownParty = member.PartyNumber;
            }
            foreach (var member in members)
            {
                if (member.ServerId == trust.ServerId && member.PartyNumber == ownParty) return true;
            }
            return trust.OwnerTargetIndex != 0 && trust.OwnerTargetIndex == SelfIndex;
        }

        /// <summary>
        /// Starts the sub-target cursor for an action of a known kind and id as a typed placeholder does, but closing the menus
        /// and without its checks (the area guide tests); see
        /// <see cref="BeginSubTarget(string, ActionTargetFlags, Func{WorldEntity, Task{PlayerActionResult}}, WorldEntity?, SubTargetMenus, bool, string?, Func{WorldEntity, bool}?)"/>.
        /// </summary>
        internal PlayerActionResult BeginSubTarget(ActionKind kind, ushort id, string name, ActionTargetFlags allowed) =>
            StartSubTarget(name, allowed, entity => UseActionAsync(kind, id, entity), null, SubTargetMenus.Close, kind, id, default, 0, typed: true);

        /// <summary>
        /// Starts the sub-target cursor: the entry point for anything that needs a target picked on screen (spells,
        /// abilities, ranged attacks, and item use: Lane B's Items window calls this with the item's target bits and a
        /// callback that sends the use). <paramref name="allowed"/> filters what the cursor may land on;
        /// <paramref name="onConfirm"/> runs on the picked entity. The cursor starts on <paramref name="preferred"/> (a
        /// command menu's target) when allowed, else on the current target, else on yourself, else on the nearest allowed
        /// entity; a monster is passed over when the action may land on yourself (#562). <paramref name="menus"/> says what
        /// the open menus do meanwhile: close, step aside (<see cref="StockUiMenuController.Suspended"/>) and come back when
        /// the cursor ends, as retail's do for an action chosen in them, or stay on screen without input
        /// (<see cref="StockUiMenuController.InputHeld"/>). Warns when nothing around may be the target (<see cref="NoValidTargetText"/>).
        /// <paramref name="startOnPreferred"/> starts the cursor on <paramref name="preferred"/> even when the action
        /// may not land on it: retail's Trade starts on yourself, whom the target keys then leave and Confirm refuses (#756).
        /// <paramref name="help"/> replaces the help bar's "Select target of spell." line. <paramref name="filter"/> narrows
        /// what <paramref name="allowed"/> lets through (Trade: players and NPCs, not the pets, trusts and doors the flags
        /// also take, #756). <paramref name="walksYou"/> keeps you in a party-only cursor's walk down the party's rows, as the
        /// Party menu's own cursors do (<see cref="SubTargetSelection.WalksYou"/>).
        /// </summary>
        public PlayerActionResult BeginSubTarget(string name, ActionTargetFlags allowed, Func<WorldEntity, Task<PlayerActionResult>> onConfirm,
            WorldEntity? preferred = null, SubTargetMenus menus = SubTargetMenus.Close, bool startOnPreferred = false, string? help = null,
            Func<WorldEntity, bool>? filter = null, bool walksYou = false) =>
            StartSubTarget(name, allowed, onConfirm, preferred, menus, ActionKind.Spell, 0, default, 0, startOnPreferred: startOnPreferred, help: help,
                filter: filter, walksYou: walksYou);

        private PlayerActionResult StartSubTarget(string name, ActionTargetFlags allowed, Func<WorldEntity, Task<PlayerActionResult>> onConfirm,
            WorldEntity? preferred, SubTargetMenus menus, ActionKind kind, ushort id, ContainerId container, byte slot, Action? onFinished = null,
            bool startOnPreferred = false, string? help = null, Func<WorldEntity, bool>? filter = null,
            Func<WorldEntity, bool>? picks = null, bool walksYou = false, string? placeholder = null, string? helpTitle = null,
            bool typed = false)
        {
            ArgumentNullException.ThrowIfNull(onConfirm);
            var self = LocalEntity();
            // A typed placeholder's cursor (picks) starts where both the action's bits and the placeholder allow, and its
            // target keys then move through what the placeholder allows (#811).
            bool Starts(WorldEntity entity) => Takes(allowed, null, filter, entity) && (picks?.Invoke(entity) ?? true);
            bool selfAllowed = self != null && Starts(self);
            WorldEntity? start = null;
            if (preferred != null && (startOnPreferred || StartsOn(preferred))) start = preferred;
            else if (CurrentTarget is { } current && StartsOn(current) && TargetCycling.IsTargetable(current)) start = current;
            else if (selfAllowed) start = self;
            else if (self != null)
            {
                start = Nearest(self, Starts);
                if (start == null && picks != null) start = Nearest(self, picks);
            }
            if (start == null)
            {
                GordianLog.Info(LogCategories.Action, $"No sub-target cursor for {name}: nobody here to put it on.");
                return PlayerActionResult.Warn(NoValidTargetText);
            }

            // A monster is not where an action that may land on yourself starts, even one that may land on monsters too
            // (Cure, which hurts the undead): retail starts Cure on yourself with a mob targeted, also from that mob's
            // command menu (local LSB 2026-11-15, #562).
            bool StartsOn(WorldEntity entity) =>
                Starts(entity) && !(selfAllowed && entity.Type == EntityType.Monster && entity.ServerId != _localPlayer.ServerId);

            CancelSubTarget();
            if (menus == SubTargetMenus.StepAside && Menus.IsOpen) Menus.Suspended = true;
            else if (menus == SubTargetMenus.Stay) Menus.InputHeld = true;
            else Menus.CloseAll();
            // A lock-on lets go while the player picks, and comes back after (retail note C3, 2026-10-12); the engagement
            // and auto-attacks are not touched: the cursor never changes the battle target.
            WorldEntity? relock = IsLockedOn ? CurrentTarget : null;
            if (relock != null) SetLockOn(false);
            _subTarget = new SubTargetSelection(name, allowed, start, onConfirm)
            {
                Menus = menus,
                Accepts = picks,
                WalksYou = walksYou,
                OnFinished = onFinished,
                RestoreLockOn = relock,
                Kind = kind,
                Id = id,
                Help = help,
                HelpTitle = helpTitle,
                Filter = filter,
                ItemContainer = container,
                ItemSlot = slot,
                PicksFromPartyList = placeholder is "stpt" or "stal",
                IsTyped = typed,
            };
            // A typed self-only action (/ma "Stoneskin" <st>) starts unseen too (retail on local LSB, 2026-12-22, #1540).
            bool typedOnSelf = typed && allowed == ActionTargetFlags.Self;
            if (start.ServerId != CurrentTarget?.ServerId && !typedOnSelf) ShowKeptTarget(_subTarget);
            GordianLog.Info(LogCategories.Action, $"Sub-target cursor for {name} (targets 0x{(int)allowed:X3}{(placeholder != null ? $", typed <{placeholder}>" : "")}) on {start.Name}.");
            SubTargetChanged?.Invoke();
            // A typed command's cursor beeps as it opens away from your target (retail se10 for "/ma "Cure" <st>" with nothing
            // targeted, nothing when it starts on the target you hold; #1073). One a menu Confirm opened adds nothing to that
            // Confirm's se2, whatever it starts on (retail, same day).
            if (typed && start.ServerId != CurrentTarget?.ServerId) Menus.RaiseSoundCue(StockUiSoundCue.TargetSwitch);
            return PlayerActionResult.Ok(string.Empty); // retail prints nothing, typed or from a menu (local LSB, 2026-12-22, #1589)
        }

        /// <summary>
        /// Whether a cursor may land on an entity: its own test when it has one (<paramref name="accepts"/>, a typed
        /// placeholder's, #811), else its target bits; narrowed by <paramref name="filter"/> when it has one (#756).
        /// </summary>
        private bool Takes(ActionTargetFlags allowed, Func<WorldEntity, bool>? accepts, Func<WorldEntity, bool>? filter, WorldEntity entity) =>
            (accepts?.Invoke(entity) ?? AcceptsTarget(allowed, entity)) && (filter?.Invoke(entity) ?? true);

        private bool Takes(SubTargetSelection selection, WorldEntity entity) => Takes(selection.Allowed, selection.Accepts, selection.Filter, entity);

        /// <summary>The nearest targetable entity within cycling range of <paramref name="self"/> that <paramref name="takes"/> lets through; null for none.</summary>
        private WorldEntity? Nearest(WorldEntity self, Func<WorldEntity, bool> takes)
        {
            WorldEntity? nearest = null;
            float best = float.MaxValue;
            foreach (var entity in _world.GetEntitiesInRadius(self.Position, TargetCycling.Range))
            {
                if (!TargetCycling.IsTargetable(entity) || !takes(entity)) continue;
                float d = System.Numerics.Vector3.DistanceSquared(self.Position, entity.Position);
                if (d < best)
                {
                    best = d;
                    nearest = entity;
                }
            }
            return nearest;
        }

        /// <summary>Moves the sub-target cursor to an entity (one the action may land on).</summary>
        public bool MoveSubTarget(uint serverId)
        {
            var selection = _subTarget;
            if (selection == null || serverId == 0) return false;
            if (!_world.TryGetByServerId(serverId, out var entity) || entity == null)
            {
                // A party-only cursor also reaches members in another zone (round 2), who have no entity here.
                if (!IsPartyOnly(selection) || OwnPartyMembers().FirstOrDefault(m => m.ServerId == serverId) is not { } member) return false;
                entity = PartyMemberEntity(member);
            }
            if (!Takes(selection, entity) || entity.ServerId == selection.Current.ServerId) return false;
            selection.Current = entity;
            ShowKeptTarget(selection);
            SubTargetChanged?.Invoke();
            // Retail beeps se10 each time the cursor moves to another entity (#1073: Tab; the other keys follow it).
            Menus.RaiseSoundCue(StockUiSoundCue.TargetSwitch);
            return true;
        }

        /// <summary>Drops the sub-target cursor without acting; menus set aside for it come back.</summary>
        public void CancelSubTarget()
        {
            var selection = _subTarget;
            if (selection == null) return;
            _subTarget = null;
            EndSubTarget(selection);
            selection.OnFinished?.Invoke();
        }

        /// <summary>
        /// The cursor is over: menus set aside come back, menus held on screen take input again, an unlocked lock-on locks
        /// again, and a target kept unseen through a knockout shows again (<see cref="ShowKeptTarget"/>).
        /// </summary>
        private void EndSubTarget(SubTargetSelection selection)
        {
            if (selection.Menus == SubTargetMenus.StepAside) Menus.Suspended = false;
            else if (selection.Menus == SubTargetMenus.Stay) Menus.InputHeld = false;
            if (selection.RestoreLockOn is { } relock && CurrentTarget?.ServerId == relock.ServerId) SetLockOn(true);
            ShowKeptTarget(selection);
            SubTargetChanged?.Invoke();
        }

        /// <summary>
        /// A sub-target cursor off the kept target, or over, shows a target kept unseen through a knockout again; a typed
        /// <c>&lt;stpt&gt;</c> or <c>&lt;stal&gt;</c> never does (<see cref="IsTargetUnseen"/>).
        /// </summary>
        private void ShowKeptTarget(SubTargetSelection selection)
        {
            if (!selection.PicksFromPartyList) IsTargetUnseen = false;
        }

        /// <summary>
        /// Confirm on the sub-target cursor: the action runs on the entity under it, menus set aside for it come back and menus
        /// held on screen take input again. With no target held, the entity under the cursor becomes your target, with "Target
        /// Selection" (se9, #1073); Confirm on the target you hold plays se9 too; on another entity your target stays and
        /// Confirm plays "Target Switch" (se10). Retail on local LSB, 2026-12-12 (#886): Drain through the cursor on a dummy
        /// with nothing targeted took the dummy as the target with se9 (r 0.48-0.51), also when the spell was still on recast
        /// and nothing was cast; with yourself targeted, two takes on the dummy kept your target and played se10 (r 0.26-0.44)
        /// and no se9, and Souleater confirmed on yourself played se9 (r 0.69). With a target held, Switch Target's Confirm plays
        /// nothing itself: moving the engagement to another monster targets it, which plays se10 (<see cref="SetTarget(WorldEntity?)"/>).
        /// </summary>
        public async Task<PlayerActionResult> ConfirmSubTargetAsync()
        {
            var selection = _subTarget;
            if (selection == null) return PlayerActionResult.Warn("No target is being selected.");
            _subTarget = null;
            if (CurrentTarget == null) SetTarget(selection.Current, StockUiSoundCue.TargetSelect);
            else if (CurrentTarget == selection.Current) Menus.RaiseSoundCue(StockUiSoundCue.TargetSelect);
            else if (selection.Kind != ActionKind.Attack) Menus.RaiseSoundCue(StockUiSoundCue.TargetSwitch);
            EndSubTarget(selection);
            var target = selection.Current;
            LastSubTarget = target;
            try
            {
                return await selection.Run(target).ConfigureAwait(false);
            }
            finally
            {
                selection.OnFinished?.Invoke();
            }
        }

        /// <summary>
        /// Item use through the sub-target cursor from the Items windows (a typed <c>/item ... &lt;st&gt;</c> opens it through
        /// <see cref="RunOnPlaceholderAsync"/>): starts the cursor on
        /// the entities the item's <paramref name="validTargets"/> allow (the item DAT's bits, mapped by
        /// <see cref="ItemTargetFlags.ToActionTargets"/>), on <paramref name="preferred"/> (a command menu's target) when
        /// allowed; Confirm sends C2S 0x037 with count 0 (LandSandBoat rejects any other count) for the item at
        /// <paramref name="container"/> / <paramref name="slot"/>. Open menus step aside and come back afterwards (retail
        /// capture 2026-10-11: a potion from the command menu's Items goes to the sub-target cursor). Returns whether the
        /// cursor started; without a target allowed nearby, <see cref="NoValidTargetText"/> is posted and nothing starts. <paramref name="helpTitle"/>
        /// and <paramref name="help"/> replace the help bar's item name and "Select target of item." (the Items windows'
        /// "Items" / "Select target to use item on.", #1090).
        /// </summary>
        public bool BeginItemSubTarget(ContainerId container, byte slot, ushort itemId, int validTargets, WorldEntity? preferred = null,
            Action? onFinished = null, string? helpTitle = null, string? help = null)
        {
            var allowed = ItemTargetFlags.ToActionTargets(validTargets);
            if (allowed == ActionTargetFlags.None) allowed = ActionTargetFlags.Self;
            string name = Menus.ItemLookup?.Invoke(itemId)?.Name is { Length: > 0 } itemName ? itemName : $"Item #{itemId}";
            var result = StartSubTarget(name, allowed, entity => SendItemAsync(container, slot, entity.ServerId, entity.TargetIndex), preferred,
                SubTargetMenus.StepAside, ActionKind.Item, itemId, container, slot, onFinished, help: help, helpTitle: helpTitle);
            if (!result.Success) Menus.PostError(result.Message);
            return result.Success;
        }

        /// <summary>Sends C2S 0x037 (use an item) on a target: count 0, the item's container and slot. Prints nothing: the server's lines answer it (#1089).</summary>
        private async Task<PlayerActionResult> SendItemAsync(ContainerId container, byte slot, uint targetId, ushort targetIndex)
        {
            const ChatCommandResultKind Kind = ChatCommandResultKind.ItemUse;
            var inventory = InventoryModule;
            if (inventory == null) return PlayerActionResult.Warn("Items are not available in this session.", Kind);
            try
            {
                await inventory.UseItemAsync(targetId, targetIndex, 0, slot, container).ConfigureAwait(false);
                return PlayerActionResult.Ok(string.Empty, Kind);
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"Item use failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"Item use failed: {ex.Message}", Kind);
            }
        }

        /// <summary>
        /// The candidates the sub-target cursor's target keys move through, seen from the camera: the allowed entities on
        /// screen within range, yourself included (at the screen's centre when not on it, e.g. in first person) so the first
        /// key press moves from where you stand. The keys pass over you (<see cref="SubTargetSelection.Step"/>): retail's
        /// Tab leaves you and never comes back, from the Magic menu and from a typed <c>&lt;st&gt;</c> alike (local
        /// LandSandBoat, #811, 2026-12-06 and -07); F1 still puts the cursor on you.
        /// </summary>
        public List<TargetCycling.Candidate> SubTargetCandidates(Graphics.ViewportCamera camera)
        {
            var selection = _subTarget;
            var self = LocalEntity();
            if (selection == null || self == null) return new List<TargetCycling.Candidate>();
            var nearby = _world.GetEntitiesInRadius(self.Position, TargetCycling.Range).Where(e => Takes(selection, e)).ToList();
            if (!nearby.Contains(selection.Current)) nearby.Add(selection.Current);
            var candidates = TargetCycling.Gather(nearby, _localPlayer.ServerId, selection.Current.ServerId, self.Position, camera);
            if (Takes(selection, self) && !candidates.Exists(c => c.ServerId == self.ServerId))
            {
                candidates.Add(new TargetCycling.Candidate(self.ServerId, 0.0f, 0.0f, true));
            }
            return candidates;
        }

        /// <summary>
        /// For a cursor that may only land on your party (the Party menu's Chg. Leader, Rmv. Member, Focus and Distribution,
        /// #489): the next member in the party window's order (<paramref name="step"/> &gt; 0 down, else up), wrapping; 0 when
        /// the cursor takes other entities too, or no other member is there to move to. Members in another zone count too
        /// (round 2: the party window's rows are all pickable): <see cref="MoveSubTarget"/> stands in an entity for them.
        /// An action's cursor (Curaga, Regen) leaves yourself out, as retail's Tab never comes back to the caster (#811: retail on
        /// local LandSandBoat, a party with a trust, 2026-12-07); the Party menu's own cursors keep you.
        /// </summary>
        public uint StepPartySubTarget(int step)
        {
            var selection = _subTarget;
            if (selection == null || !IsPartyOnly(selection)) return 0;
            var order = new List<uint>();
            foreach (var member in OwnPartyMembers())
            {
                if (member.ServerId == 0 || !selection.WalksYou && member.ServerId == _localPlayer.ServerId) continue;
                if (Takes(selection, PartyMemberEntity(member))) order.Add(member.ServerId);
            }
            if (order.Count == 0) return 0;
            int index = order.IndexOf(selection.Current.ServerId);
            if (index < 0) return order[step >= 0 ? 0 : order.Count - 1];
            return order[((index + Math.Sign(step)) % order.Count + order.Count) % order.Count];
        }

        /// <summary>
        /// D-pad Up / Down in the sub-target cursor (#675 round 2): the next entity in <see cref="CyclePartyTarget"/>'s order
        /// (your own party in window order, yourself included, then the alliance windows' parties; members not spawned in
        /// this zone skipped) that the cursor may land on, wrapping; <paramref name="step"/> &gt; 0 down, else up. From an
        /// entity off the lists it starts on yourself, or on the first member the cursor takes when it does not take you.
        /// The Party menu's own cursors keep their walk down the party's rows (<see cref="StepPartySubTarget"/>, members
        /// in another zone included). 0 when the cursor takes no member here (a monster-only action): the keys then move
        /// in screen order.
        /// </summary>
        public uint StepAllianceSubTarget(int step)
        {
            var selection = _subTarget;
            if (selection == null) return 0;
            if (IsPartyOnly(selection) && selection.WalksYou) return StepPartySubTarget(step);
            var order = new List<uint>();
            foreach (var member in AllianceMembersInWindowOrder())
            {
                if (member.ServerId == 0 || order.Contains(member.ServerId)) continue;
                if (_world.TryGetByServerId(member.ServerId, out var entity) && entity != null && entity.IsSpawned && Takes(selection, entity))
                {
                    order.Add(member.ServerId);
                }
            }
            if (!order.Contains(_localPlayer.ServerId) && LocalEntity() is { } self && Takes(selection, self)) order.Insert(0, _localPlayer.ServerId);
            if (order.Count == 0) return 0;
            int index = order.IndexOf(selection.Current.ServerId);
            if (index < 0) return order.Contains(_localPlayer.ServerId) ? _localPlayer.ServerId : order[0];
            return order[((index + Math.Sign(step)) % order.Count + order.Count) % order.Count];
        }

        /// <summary>
        /// Whether a cursor may land only on yourself and your party: by its bits alone, not a cursor with its own test
        /// (Switch Target, or a typed placeholder that moves past the action's bits, #811).
        /// </summary>
        private static bool IsPartyOnly(SubTargetSelection selection) =>
            selection.Accepts == null && (selection.Allowed & ~(ActionTargetFlags.Self | ActionTargetFlags.Party | ActionTargetFlags.NoTrust)) == 0;

        /// <summary>Your party's members (not the alliance's other parties) in the party window's order.</summary>
        private IEnumerable<PartyMember> OwnPartyMembers()
        {
            return PartyWindowOrder.OwnParty(_partyModule.State.Members, _localPlayer.ServerId);
        }

        /// <summary>A party member's entity, or one standing in for a member in another zone (name and ids only, not in the world).</summary>
        private WorldEntity PartyMemberEntity(PartyMember member) =>
            _world.TryGetByServerId(member.ServerId, out var entity) && entity != null
                ? entity
                : new WorldEntity(member.ServerId, member.TargetIndex, EntityType.Player) { Name = member.Name };
    }
}
