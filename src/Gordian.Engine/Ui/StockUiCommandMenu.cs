// src/Gordian.Engine/Ui/StockUiCommandMenu.cs
using System;
using System.Collections.Generic;
using Gordian.Core.Resources.Ui;

namespace Gordian.Engine.Ui
{
    /// <summary>What the command menu was opened on (None: nothing targeted, id 0, #1375); decides which entries it shows.</summary>
    public enum StockUiTargetKind
    {
        None = 0,
        Self,
        Player,
        Monster,
        Pet,
        Trust,
    }

    /// <summary>
    /// The target the command menu is composed for: its kind and id, whether you are engaged (with it), whether
    /// an Invite would be allowed (you lead your party, or have none), whether you ride a mount (#87) and can dig on it,
    /// and, for a Trust, whether it is one of yours (#1067).
    /// </summary>
    public readonly record struct StockUiTargetContext(StockUiTargetKind Kind, uint TargetServerId, string TargetName,
        bool Engaged = false, bool EngagedWithTarget = false, bool CanInvite = true, bool HasTreasure = false,
        bool Mounted = false, bool CanDig = false, bool OwnTrust = false);

    /// <summary>A label sprite of the command menus: the DAT menu and button that carry it.</summary>
    /// <param name="Sprite">An image of <paramref name="SpriteGroup"/> (<c>windowps</c> unless given) to draw instead of a DAT button's label, for labels no menu button carries (Release, #668; Call for Help, <c>keytops3</c> 23); -1 for none.</param>
    /// <param name="SpriteGroup">The element group <paramref name="Sprite"/> is in.</param>
    /// <param name="HelpTextId">The help line (menu help, ROM/165/75) retail shows for the row where it is not the DAT button's own; -1 for the button's.</param>
    public readonly record struct StockUiCommandLabel(string Text, string Menu, int Button, int Sprite = -1, string SpriteGroup = "menu    windowps",
        int HelpTextId = -1);

    /// <summary>One row of a composed command menu: its label sprite, what it does, and whether it is greyed.</summary>
    public readonly record struct StockUiCommandRow(StockUiCommandLabel Label, StockUiMenuEntry Entry, bool Greyed = false);

    /// <summary>
    /// The target command menu retail opens at the bottom left when Confirm is pressed on a target (yourself, another
    /// player, a monster, a pet or trust). The English menu DAT (ROM/119/51) authors several fixed lists for it:
    /// "playermo" (Chat, Abilities, Magic, Items, Trade, Invite, Treasure, Check, Trust, Request), "normalmo",
    /// "battlemo" (Attack...), "attackmo" (Switch Target... Disengage), "mp_pmode", "chocopc", "myroom"; retail does not
    /// draw those as-is but composes a subset in its own order from their label sprites (the maintainer's retail
    /// check, 2026-09-27: yourself shows Chat, Magic, Abilities, Trust, Items, Trade, Check). The lists here do the
    /// same: each row takes its sprite from the DAT button that carries that label, the rows are laid out at the
    /// DAT's 16 px pitch from (21, 5), and the frame is rebuilt from "playermo"'s (a "newtex" background plus one
    /// "buttonto" capsule pair per row, every variant's frame image has the same make-up) at the height the rows
    /// need, its bottom at layout y 296 where every variant's frame ends (2 px above the eight-line log window).
    /// Only the self list is from a retail capture; the others are the DAT's authored lists with Magic before
    /// Abilities as the self list has, and want retail captures ([#50](https://github.com/GordianXI/GordianXI/issues/50)).
    /// </summary>
    public static class StockUiCommandMenu
    {
        /// <summary>The composed menu's name (not a DAT menu); the controller remembers its cursor under it.</summary>
        public const string Name = "cmdmenu";

        /// <summary>The DAT menu whose frame art and label sprites the composition is built from.</summary>
        public const string Template = "playermo";

        public const string ChatMenu = StockUiMenuEntries.ChatModeMenu;

        // Row geometry shared by every variant: rows of 88 x 16 at x 21 from y 5, 8 px of frame padding.
        public const int FrameX = 16, FrameWidth = 112, FrameBottom = 296, FramePadding = 8;
        public const int RowX = 21, FirstRowY = 5, RowPitch = 16, RowWidth = 88, RowHeight = 16;

        // Labels and the DAT buttons that carry their sprites (read from the composited menus, 2026-09-28).
        public static readonly StockUiCommandLabel Chat = new("Chat", Template, 1);
        /// <summary>
        /// Chat ▶ with yourself or another player targeted: help 23 "Chat in "tell" mode. Press right directional button to change
        /// chat modes." where the button's own is 22 "Open input window. ..." (retail on local LSB, 2026-12-11, #1066).
        /// </summary>
        public static readonly StockUiCommandLabel ChatTell = Chat with { HelpTextId = 23 };
        public static readonly StockUiCommandLabel Abilities = new("Abilities", Template, 2);
        public static readonly StockUiCommandLabel Magic = new("Magic", Template, 3);
        public static readonly StockUiCommandLabel Items = new("Items", Template, 4);
        public static readonly StockUiCommandLabel Trade = new("Trade", Template, 5);
        public static readonly StockUiCommandLabel Invite = new("Invite", Template, 6); // kind-4 alternate: greyed
        public static readonly StockUiCommandLabel Treasure = new("Treasure", Template, 7);
        public static readonly StockUiCommandLabel Check = new("Check", Template, 8);
        public static readonly StockUiCommandLabel Trust = new("Trust", Template, 9);
        public static readonly StockUiCommandLabel Request = new("Request", Template, 10);
        public static readonly StockUiCommandLabel Attack = new("Attack", "battlemo", 1);
        /// <summary>
        /// Switch Target: <c>attackmo</c> 1's label, with help 37 "Select a target to auto-attack." as retail shows it (local LSB,
        /// 2026-12-03, #770), not the button's own 513 "Change auto-attack target.".
        /// </summary>
        public static readonly StockUiCommandLabel SwitchTarget = new("Switch Target", "attackmo", 1, HelpTextId: 37);
        public static readonly StockUiCommandLabel Disengage = new("Disengage", "attackmo", 5); // retail draws the arrowed sprite; "mp_pmode" 6 is the plain one

        /// <summary>The mounted list's labels (#87): the DAT's <c>choconor</c> list (Chat ▶, Dig, Treasure, Dismount).</summary>
        public const string MountedTemplate = "choconor";
        public static readonly StockUiCommandLabel Dig = new("Dig", MountedTemplate, 2); // help 106 "Make your chocobo dig a hole."
        public static readonly StockUiCommandLabel Dismount = new("Dismount", MountedTemplate, 4); // help 36 "Dismount."

        /// <summary>
        /// Call for Help ▶ (retail, maintainer 2026-10-18: Right on the engaged list's Disengage ▶ swaps the row to this and Right
        /// again swaps it back): the <c>keytops3</c> 23 label, which no <c>attackmo</c> button carries.
        /// </summary>
        public static readonly StockUiCommandLabel CallForHelp = new("Call for Help", "attackmo", 5, Sprite: 23, SpriteGroup: "menu    keytops3");

        /// <summary>The engaged list's Disengage row, or its Call for Help alternate (<paramref name="callForHelp"/>).</summary>
        public static StockUiCommandRow DisengageRow(bool callForHelp = false) => callForHelp
            ? Row(CallForHelp, StockUiMenuCommand.CallForHelp)
            : Row(Disengage, StockUiMenuCommand.Disengage);

        /// <summary>
        /// Release (a Trust's command menu, retail image-25, 2026-10-12): the <c>windowps</c> #668 label, which no DAT menu uses
        /// (found by reading every label sprite's <c>menu2fon</c> glyphs; help 719 "Release an alter ego under your service.").
        /// </summary>
        public static readonly StockUiCommandLabel Release = new("Release", Template, 0, Sprite: 668);

        private static StockUiCommandRow Row(StockUiCommandLabel label, StockUiMenuCommand command, bool greyed = false) =>
            new(label, new StockUiMenuEntry(label.Text, Command: command), greyed);

        /// <summary>
        /// Treasure (help 27 "Distribute currently pooled treasure among party members."), offered while the treasure pool
        /// holds an item and placed before Check as the DAT lists ("playermo": ... Invite, Treasure, Check; "attackmo":
        /// ... Disengage, Treasure, Check). PROVISIONAL: that retail shows it only with items in the pool (#143).
        /// </summary>
        private static readonly StockUiCommandRow TreasureRow = Row(Treasure, StockUiMenuCommand.TreasurePool);

        /// <summary>
        /// Magic ▶: Confirm lists all the magic you can cast, right opens the categories beside the menu (<c>magselec</c>; retail
        /// capture 2026-10-11, maintainer). Abilities opens <c>abiselec</c> (#240, #353).
        /// </summary>
        private static readonly StockUiCommandRow MagicRow = new(Magic, new StockUiMenuEntry(Magic.Text, Opens: StockUiActionMenu.CommandMagicCategoryMenu,
            Command: StockUiMenuCommand.SpellList, Argument: 0));
        private static readonly StockUiCommandRow AbilitiesRow = new(Abilities, new StockUiMenuEntry(Abilities.Text, Opens: StockUiActionMenu.CommandAbilityMenu));

        /// <summary>Trust opens the Trust spell list at once (PROVISIONAL: retail's window for it is not captured).</summary>
        private static readonly StockUiCommandRow TrustRow = new(Trust,
            new StockUiMenuEntry(Trust.Text, Command: StockUiMenuCommand.SpellList, Argument: StockUiActionMenu.TrustKind));

        /// <summary>
        /// Chat ▶ on yourself or another player: Confirm opens the input line with "/tell &lt;target&gt; " typed, Right the
        /// chat-mode list with the target on its Tell row (#1066).
        /// </summary>
        private static readonly StockUiCommandRow ChatTellRow = new(ChatTell,
            new StockUiMenuEntry(Chat.Text, Opens: ChatMenu, Command: StockUiMenuCommand.TellTarget));

        /// <summary>Items: the Items window (#351), its items used on the menu's target.</summary>
        private static readonly StockUiCommandRow ItemsRow = Row(Items, StockUiMenuCommand.Items);

        /// <summary>The rows the menu shows for a target, or with nothing targeted.</summary>
        public static IReadOnlyList<StockUiCommandRow> Compose(in StockUiTargetContext context)
        {
            var rows = new List<StockUiCommandRow>(8);
            // Mounted (#87; retail capture Mounts.mp4, a Hume on a personal chocobo): Chat ▶, Dig, Dismount, whatever is
            // targeted, in the order of the DAT's "choconor" list (Chat, Dig, Treasure, Dismount). Dig only on a chocobo.
            // PROVISIONAL: Treasure's place (choconor's), the list for a monster target (the DAT's "chocobat" has
            // "Dismount and attack", Dig, Treasure, Check; not captured), and Dig on a rental chocobo (LandSandBoat lets
            // rentals dig; the capture is a personal one).
            if (context.Mounted)
            {
                rows.Add(new StockUiCommandRow(Chat, new StockUiMenuEntry(Chat.Text, Opens: ChatMenu)));
                if (context.CanDig) rows.Add(Row(Dig, StockUiMenuCommand.ChocoboDig));
                if (context.HasTreasure) rows.Add(TreasureRow);
                rows.Add(Row(Dismount, StockUiMenuCommand.Dismount));
                return rows;
            }
            // Engaged = one menu (retail captures 2026-10-16/17, #63): whatever is targeted (yourself, a player, a
            // monster), the engaged list shows. Pets and trusts keep their own lists. Switch Target opens the sub-target
            // cursor over the menu (#770).
            if (context.Engaged && context.Kind is StockUiTargetKind.Self or StockUiTargetKind.Player or StockUiTargetKind.Monster)
            {
                rows.Add(Row(SwitchTarget, StockUiMenuCommand.SwitchTarget));
                rows.Add(MagicRow);
                rows.Add(AbilitiesRow);
                rows.Add(TrustRow);
                rows.Add(ItemsRow);
                rows.Add(DisengageRow());
                if (context.HasTreasure) rows.Add(TreasureRow);
                rows.Add(Row(Check, StockUiMenuCommand.Check));
                return rows;
            }
            switch (context.Kind)
            {
                case StockUiTargetKind.None:
                    // Nothing targeted: a left click over the world (retail, the maintainer's screenshot, 2026-12-17, #1375).
                    // Chat opens the chat modes on Confirm as mounted, matching retail in the maintainer's side-by-side check,
                    // 2026-12-17. PROVISIONAL: Treasure, as the other lists have it.
                    rows.Add(new StockUiCommandRow(Chat, new StockUiMenuEntry(Chat.Text, Opens: ChatMenu)));
                    rows.Add(MagicRow);
                    rows.Add(AbilitiesRow);
                    rows.Add(TrustRow);
                    rows.Add(ItemsRow);
                    if (context.HasTreasure) rows.Add(TreasureRow);
                    break;

                case StockUiTargetKind.Self:
                case StockUiTargetKind.Player:
                    // Retail (captures 2026-09-28, 2026-10-16): yourself and another player both show
                    // Chat, Magic, Abilities, Trust, Items, Trade, Check. Confirm on Chat opens the input line with
                    // "/tell <target> " typed, Right the chat-mode list (retail on local LSB, 2026-12-11, #1066).
                    rows.Add(ChatTellRow);
                    rows.Add(MagicRow);
                    rows.Add(AbilitiesRow);
                    rows.Add(TrustRow);
                    rows.Add(ItemsRow);
                    rows.Add(Row(Trade, StockUiMenuCommand.Trade));
                    if (context.HasTreasure) rows.Add(TreasureRow);
                    rows.Add(Row(Check, StockUiMenuCommand.Check));
                    break;

                case StockUiTargetKind.Monster:
                    // Retail (in-game check 2026-09-28): Attack, Magic, Abilities, Trust, Items, Check.
                    rows.Add(Row(Attack, StockUiMenuCommand.Attack));
                    rows.Add(MagicRow);
                    rows.Add(AbilitiesRow);
                    rows.Add(TrustRow);
                    rows.Add(ItemsRow);
                    if (context.HasTreasure) rows.Add(TreasureRow);
                    rows.Add(Row(Check, StockUiMenuCommand.Check));
                    break;

                case StockUiTargetKind.Pet:
                    // Retail Command_Pet.png (2026-10-16): Magic, Abilities, Trust, Items; no Check.
                    rows.Add(MagicRow);
                    rows.Add(AbilitiesRow);
                    rows.Add(TrustRow);
                    rows.Add(ItemsRow);
                    if (context.HasTreasure) rows.Add(TreasureRow);
                    break;

                case StockUiTargetKind.Trust:
                    // Retail Command_Trust.png: Magic, Abilities, Trust, Items (white, usable), Release; another player's
                    // Trust has no Release (retail on local LSB, 2026-12-11, #1067).
                    rows.Add(MagicRow);
                    rows.Add(AbilitiesRow);
                    rows.Add(TrustRow);
                    rows.Add(ItemsRow);
                    if (context.HasTreasure) rows.Add(TreasureRow);
                    if (context.OwnTrust) rows.Add(Row(Release, StockUiMenuCommand.ReleaseTrust));
                    break;
            }
            return rows;
        }

        /// <summary>
        /// Builds the composed menu: one 88 x 16 button per row, each carrying the label sprite of the DAT button it
        /// is taken from (its kind-0 image, and the kind-4 greyed alternate where the DAT has one), linked up/down in
        /// a ring and left/right to itself as the DAT lists are; the frame keeps the template's anchor, cursor group
        /// and cursor offsets, sized to the rows. <paramref name="frameImage"/> is the template frame image rebuilt
        /// for that height (null when the template's image is missing, in which case the window has no background).
        /// Returns null when the template menu is not in the library.
        /// </summary>
        public static UiMenuDefinition? Build(UiResourceLibrary library, IReadOnlyList<StockUiCommandRow> rows, out UiImage? frameImage)
        {
            frameImage = null;
            if (rows.Count == 0 || !library.TryGetMenu(Template, out var template)) return null;

            var buttons = new List<UiMenuButton>(rows.Count);
            for (int i = 0; i < rows.Count; i++)
            {
                var label = rows[i].Label;
                UiMenuButton? source = library.TryGetMenu(label.Menu, out var menu) ? menu.FindButton(label.Button) : null;
                buttons.Add(new UiMenuButton
                {
                    ButtonId = (short)(i + 1),
                    X = RowX,
                    Y = (short)(FirstRowY + i * RowPitch),
                    Width = RowWidth,
                    Height = RowHeight,
                    CursorOffsetX = source?.CursorOffsetX ?? 0,
                    CursorOffsetY = source?.CursorOffsetY ?? 0,
                    NavUp = (sbyte)(i == 0 ? rows.Count : i),
                    NavDown = (sbyte)(i == rows.Count - 1 ? 1 : i + 2),
                    NavLeft = (sbyte)(i + 1),
                    NavRight = (sbyte)(i + 1),
                    Shapes = label.Sprite >= 0 ? new[] { new UiShapeReference(0, (ushort)label.Sprite, label.SpriteGroup) }
                        : source?.Shapes ?? Array.Empty<UiShapeReference>(),
                    HelpTextId = label.HelpTextId >= 0 ? label.HelpTextId : label.Sprite >= 0 ? -1 : source?.HelpTextId ?? -1,
                });
            }

            short height = (short)(FramePadding + rows.Count * RowPitch);
            var shapes = new List<UiShapeReference>();
            foreach (var shape in template.Frame.Shapes)
            {
                if (shape.Kind == 0)
                {
                    if (frameImage == null && library.TryGetImage(shape, out var image)) frameImage = ResizeFrame(image, template.Frame.Height, height, rows.Count);
                }
                else
                {
                    shapes.Add(shape);
                }
            }
            var frame = new UiMenuFrame
            {
                X = FrameX,
                Y = (short)(FrameBottom - height),
                Width = FrameWidth,
                Height = height,
                Anchor = template.Frame.Anchor,
                CursorOffsetX = template.Frame.CursorOffsetX,
                CursorOffsetY = template.Frame.CursorOffsetY,
                DrawOffsetX = template.Frame.DrawOffsetX,
                DrawOffsetY = template.Frame.DrawOffsetY,
                Shapes = shapes,
                HelpTextId = template.Frame.HelpTextId,
                TitleTextId = template.Frame.TitleTextId,
            };
            return new UiMenuDefinition
            {
                DatId = template.DatId,
                Category = template.Category,
                Name = Name,
                MenuType = template.MenuType,
                Frame = frame,
                Buttons = buttons,
            };
        }

        /// <summary>
        /// Rebuilds a command-menu frame image for another row count: parts as tall as the frame (the "newtex"
        /// background) are resized to the new height, parts inside the first row (the capsule pair) are repeated per
        /// row, and any other part above the first row is kept.
        /// </summary>
        public static UiImage ResizeFrame(UiImage template, int templateHeight, int height, int rows)
        {
            var parts = new List<UiSpritePart>(1 + rows * 2);
            var rowParts = new List<UiSpritePart>(2);
            foreach (var part in template.Parts)
            {
                int top = part.TopLeft.Y, bottom = part.BottomLeft.Y;
                if (top <= 0 && bottom >= templateHeight)
                {
                    parts.Add(Clone(part, 0, 0, bottom: height, sourceHeight: (ushort)Math.Max(1, part.SourceHeight * height / Math.Max(1, bottom - top))));
                }
                else if (top >= FirstRowY && top < FirstRowY + RowPitch)
                {
                    rowParts.Add(part);
                }
                else if (top < FirstRowY)
                {
                    parts.Add(part);
                }
            }
            for (int i = 0; i < rows; i++)
            {
                foreach (var part in rowParts) parts.Add(Clone(part, 0, i * RowPitch));
            }
            return new UiImage { Parts = [.. parts] };
        }

        private static UiSpritePart Clone(UiSpritePart part, int dx, int dy, int? bottom = null, ushort? sourceHeight = null)
        {
            short by = (short)(bottom ?? part.BottomLeft.Y + dy);
            return new UiSpritePart
            {
                TopLeft = new UiPoint((short)(part.TopLeft.X + dx), (short)(part.TopLeft.Y + dy)),
                TopRight = new UiPoint((short)(part.TopRight.X + dx), (short)(part.TopRight.Y + dy)),
                BottomLeft = new UiPoint((short)(part.BottomLeft.X + dx), by),
                BottomRight = new UiPoint((short)(part.BottomRight.X + dx), by),
                SourceX = part.SourceX,
                SourceY = part.SourceY,
                SourceWidth = part.SourceWidth,
                SourceHeight = sourceHeight ?? part.SourceHeight,
                Flags = part.Flags,
                ColorTopLeft = part.ColorTopLeft,
                ColorTopRight = part.ColorTopRight,
                ColorBottomLeft = part.ColorBottomLeft,
                ColorBottomRight = part.ColorBottomRight,
                TextureAttributes = part.TextureAttributes,
                TextureName = part.TextureName,
            };
        }
    }
}
