// src/Gordian.App/Graphics/StockUiPeopleWindow.cs
using System;
using Gordian.Core.Resources.Ui;
using Gordian.Core.World;
using Gordian.Engine.Ui;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// The people lists' rows (#489, #490: Member List, Find Member, Level Sync, the search results, a linkshell's members, the
    /// friend list) as retail draws them in <c>scresult</c> and its sister windows (round 1 image-26, image-28, image-33,
    /// image-44, all at about 1:1 to the 366-px frame): the jobs and race in the log font at 0.8 from x 21 ("[MNK99/RDM49]Elv",
    /// round 2 image-54: 106 px for those 16 characters, 9 px tall with the brackets; 0.7 since round 4), the nation's emblem at x 132 with the
    /// mission rank's digit at its right edge, a seeker's Seek Party icon or an anonymous player's "?" left of the jobs, the search comment's dot just before the name (in the comment type's colour,
    /// round 2), the name in the menu font from x 154, pale yellow for your party's leader, pale cyan for its members and a dim
    /// grey-white for the rest, the seeker's languages at x 247 ("E F") and the area at the right, blank for your own. On the
    /// cursor's row, over a red bar from the frame's left edge, the text turns a warm off-white, a member's name white and the
    /// leader's stays yellow (#1279; round 2: the selection's orange was too close to the leader's yellow), and the nation's
    /// emblem is added dimly in both. A search's list starts with the "Search Results [3]  ▶more..." bar, its count the server's total (#643). A linkshell's members show their rank's
    /// item icon (shell, sack, pearl) tinted with the shell's colour at the row's left. The Linkshell window's items (image-30)
    /// show the item's icon with its worn slot's digit, its kind ("Linkshell") at x 20, green while worn, and the shell's name
    /// at x 163 (both in the log font), under <c>link6</c> with the item's large icon and name (with no items, "No linkshell items in inventory." and
    /// "No linkshell items equipped." in pink, #1148); the friend list shows "No friends registered." in pink
    /// while it is empty (image-39), the message list its "From To Type Date" bar (image-40), the Emote List the emotes in the
    /// log font (image-42).
    /// </summary>
    internal static class StockUiPeopleWindow
    {
        internal const float JobsX = 21, RankBoxX = 132, RankBoxWidth = 15, RankBoxHeight = 15, NameX = 154, LanguagesX = 247;

        /// <summary>
        /// The jobs column's log font scale. Round 2 (image-54) set 0.8; round 4 found that too big (the race ran under the
        /// emblem) and asked for the name's size.
        /// </summary>
        internal const float JobsScale = 0.7f;

        /// <summary>
        /// The jobs column's cell: retail draws the column monospaced, each letter, digit, space and slash in a 7-px cell and
        /// the brackets at their own width, so every row's slash, bracket and race line up and a blank job slot is five
        /// cells wide (#642; retail client on local LSB, 2026-12-03, 1:1: "[RDM75/NIN37]Hum", "[THF09/     ]Elv" and
        /// "[     /     ]" with their slashes and closing brackets in the same columns, 16 characters over 106 px as image-54).
        /// </summary>
        internal const float JobsCellWidth = 7;

        /// <summary>The comment dot: 6 px, its left 2 px before the name, 4 px below the row's top (image-54).</summary>
        private const float CommentDotSize = 6, CommentDotX = NameX - 6, CommentDotY = 4;
        /// <summary>
        /// The search bar's columns: the title, the count, and "▶more...": a right-pointing triangle in the bar's colour, then the
        /// text (#643; retail client on local LSB, 2026-12-03, 1:1: a cream triangle about 8 x 9 px at 282, the text at 295;
        /// the menu font has no ▶). The triangle is the number control's right arrow (<c>numctrl</c> #1, 10 x 12 of
        /// <c>keytop</c> with a clear margin, red by its corner colours) drawn in the bar's colour.
        /// </summary>
        private const float HeaderTitleX = 9, HeaderCountX = 157, HeaderArrowX = 282, HeaderMoreX = 295;
        internal const string HeaderArrowGroup = "numctrl";
        internal const int HeaderArrowImage = 1;

        /// <summary>
        /// An anonymous player's icon: the blue "?" of <c>keytops3</c> #96 (the friend list's "Invisible"), in the Seek Party
        /// icon's place and size (#642; retail client on local LSB, 2026-12-03, an anonymous Bevel in <c>/sea all</c>).
        /// </summary>
        internal const string AnonymousIconGroup = "keytops3";
        internal const int AnonymousIconImage = 96;
        private const float IconX = 3, IconSize = 16, SeekIconX = 7, SeekIconScale = 0.7f, SeekIconDrop = 1.5f;

        /// <summary>
        /// A person row's text (a name not in your party, the languages and the area, and the jobs and rank digit off the
        /// cursor): a dim grey-white off the cursor and a warm off-white on its row (#1279; retail client on local LSB,
        /// 2026-12-14, 1:1, a Bastok Markets search: the names peak at (198-206, 198-206, 205-212) and (255, 242, 219), the jobs at
        /// (198-202, 198-201, 202-204) off the cursor; half scale).
        /// </summary>
        internal static readonly UiColor RowTint = new(0x64, 0x64, 0x67, 0x80), SelectedRowTint = new(0x80, 0x79, 0x6D, 0x80);

        /// <summary>
        /// The jobs and the rank's digit on the cursor's row: warmer than the name (#1279, the same search and the Member List:
        /// peaks (255, 228-233, 205-212); half scale).
        /// </summary>
        internal static readonly UiColor SelectedJobsTint = new(0x80, 0x73, 0x68, 0x80);

        /// <summary>
        /// Your party's names, off the cursor and on it (half scale): the leader pale yellow both ways, a member pale cyan and
        /// white on the cursor's row (#1279; retail client on local LSB, 2026-12-14, 1:1, the Member List of a two-person party:
        /// the leader peaks at (255, 255, 194) and (255, 255, 202), a member at (194, 255, 255) and (255, 255, 255); round 1's
        /// image-28 had read about FFE070 and 90E8FF).
        /// </summary>
        internal static readonly UiColor LeaderTint = new(0x80, 0x80, 0x61, 0x80), SelectedLeaderTint = new(0x80, 0x80, 0x65, 0x80),
            PartyTint = new(0x61, 0x80, 0x80, 0x80), SelectedPartyTint = new(0x80, 0x80, 0x80, 0x80);

        /// <summary>
        /// The nation's emblem in a row: added to the row behind it at about 0.37 of its colour, on and off the cursor (#1279,
        /// the same search: the emblems' 11-px centres are the window or the red bar plus 0.34-0.41 of ours, in every channel).
        /// </summary>
        internal static readonly UiColor EmblemTint = new(0x30, 0x30, 0x30, 0x80);

        /// <summary>
        /// The rank boxes' nation colours (half scale): San d'Oria red (round 1 image-28), Bastok blue, Windurst green
        /// (PROVISIONAL); only drawn when the nation's emblem (<c>StockUiStatusWindow.DrawNationEmblem</c>, round 4) is missing.
        /// </summary>
        private static readonly UiColor[] NationTints =
        {
            new(0x58, 0x10, 0x14, 0x80), new(0x14, 0x28, 0x60, 0x80), new(0x18, 0x48, 0x18, 0x80),
        };

        /// <summary>
        /// The search bar's text and triangle, near-white whether the cursor is on the bar or not, never the selection's orange
        /// (retail client on local LSB, 2026-12-14, 1:1, #1260: "Search Results", "[0]" / "[2]" and "▶more..." peak at
        /// (255, 255, 242) under the cursor and (229, 229, 234) while it is on a person; half scale).
        /// </summary>
        private static readonly UiColor SearchHeaderSelectedTint = new(0x80, 0x80, 0x79, 0x80), SearchHeaderTint = new(0x72, 0x72, 0x75, 0x80);

        /// <summary>The message list's column bar text (PROVISIONAL: not compared with retail).</summary>
        private static readonly UiColor HeaderTint = new(0x80, 0x70, 0x60, 0x80);

        /// <summary>
        /// The search bar's own bars, top to bottom, as drawn over the window: under the cursor a red one brighter than the
        /// other rows' (<see cref="StockUiMenuWindow.DrawMapRowBar"/>), and a grey-lavender one while the cursor is on a
        /// person (retail client on local LSB, 2026-12-14, 1:1, #1260: sampled down x 230 of a "Search Results [0]" and a
        /// "[2]" list, rows 52-67).
        /// </summary>
        private static readonly (byte R, byte G, byte B)[] HeaderSelectedBarShades =
        [
            (96, 83, 98), (101, 83, 94), (103, 79, 87), (111, 83, 88), (133, 93, 98), (141, 96, 98), (159, 91, 92), (169, 94, 93),
            (174, 104, 100), (166, 102, 100), (153, 92, 92), (147, 91, 95), (134, 92, 99), (125, 87, 97), (98, 68, 82), (89, 62, 80),
        ], HeaderIdleBarShades =
        [
            (74, 74, 97), (71, 70, 93), (64, 61, 85), (64, 61, 85), (76, 68, 92), (75, 68, 91), (83, 60, 84), (83, 60, 84),
            (82, 67, 91), (82, 68, 92), (78, 61, 85), (80, 63, 89), (77, 67, 93), (76, 66, 92), (58, 51, 78), (57, 50, 77),
        ];

        /// <summary>The friend list's empty text: pink (image-39, about FF96C8), 35, 30 into the frame.</summary>
        private static readonly UiColor EmptyTint = new(0x80, 0x4B, 0x64, 0x80);
        private const float EmptyX = 35, EmptyY = 30;

        /// <summary>The Linkshell window's "No linkshell items in inventory." sits 3 px higher than the friend list's line (#1148, retail at UI 1:1).</summary>
        private const float LinkshellEmptyY = 27;

        /// <summary>
        /// The Linkshell window's columns (image-30, 1:1): icon at 5, kind at 20, name at 163 in the log font (#1148: retail on
        /// local LSB 2026-12-12, the glyphs' first lit columns at screen x 38 and 181 at UI 1:1); worn kinds green (about 70F070).
        /// </summary>
        private const float ItemIconX = 5, ItemKindX = 20, ItemNameX = 163;
        private static readonly UiColor WornTint = new(0x38, 0x78, 0x38, 0x80);

        /// <summary><c>link6</c>'s large icon at (10, 12) and the name at x 64 in the log font (image-30; #1148, the name's first lit column at screen x 81).</summary>
        private const float HeaderIconX = 10, HeaderIconY = 12, HeaderIconSize = 32, HeaderNameX = 64;

        /// <summary>The emotes' text in the log font 20 px into the row (image-42).</summary>
        private const float EmoteX = 20;

        public static void Draw(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont, StockUiOpenMenu menu,
            StockUiPlacement placement, UiMenuButton firstRow, UiMenuButton? secondRow, long timestamp, bool hideBar = false)
        {
            var frame = menu.Menu.Frame;
            float s = placement.Scale;
            float pitch = StockUiMenuWindow.RowPitch(firstRow, secondRow);
            float first = StockUiMenuWindow.ScrolledFirstRow(menu, timestamp);
            float areaX = placement.X + firstRow.X * s, areaY = placement.Y + firstRow.Y * s;
            if (menu.ShowsLinkshellHeader) DrawLinkshellHeader(renderer, library, font, logFont, menu, placement);
            if (menu.EmptyText is { Length: > 0 } empty && menu.People.Count == 0)
            {
                float emptyY = placement.Y + (menu.PeoplePurpose == StockUiPeoplePurpose.LinkshellItems ? LinkshellEmptyY : EmptyY) * s;
                if (logFont != null) logFont.Draw(renderer, empty, placement.X + EmptyX * s, emptyY, s, EmptyTint);
                else renderer.DrawText(font, empty, placement.X + EmptyX * s, emptyY, s, EmptyTint);
            }
            if (menu.PeoplePurpose == StockUiPeoplePurpose.Messages)
            {
                // PlayOnline's message list: only its column bar (GordianXI has no PlayOnline messages).
                StockUiMenuWindow.DrawMapRowBar(renderer, placement.X + StockUiMenuWindow.ListClipInset * s, areaY,
                    placement.X + (frame.Width - StockUiMenuWindow.ScrollbarWidth) * s, firstRow.Height * s);
                foreach (var (text, x) in StockUiSearch.MessageColumns)
                    renderer.DrawText(font, text, areaX + x * s, areaY + (firstRow.Height * s - font.LineHeight * s) * 0.5f, s, HeaderTint);
                return;
            }
            // The rows clip at the frame's left edge, where their bars start (#1279), left of the linkshell lists' icons 3-5 px in
            // (image-30, image-33; round 2: an 8-px clip cut them off).
            renderer.SetClip(placement.X, areaY, frame.Width * s, menu.VisibleRows * pitch * s);
            int selected = menu.EntryIndex(menu.SelectedButtonId);
            int from = Math.Max(0, (int)Math.Floor(first) - 1), to = Math.Min(menu.Rows.Count - 1, (int)Math.Ceiling(first) + menu.VisibleRows);
            float logY = (firstRow.Height - StockUiLogFont.CellHeight) * 0.5f * s;
            float fontY = (firstRow.Height * s - font.LineHeight * s) * 0.5f;
            for (int i = from; i <= to; i++)
            {
                float ry = areaY + (i - first) * pitch * s;
                float barLeft = placement.X, barRight = placement.X + (frame.Width - StockUiMenuWindow.ScrollbarWidth) * s;
                if (i < menu.PeopleOffset)
                {
                    // The search's bar: its own bar, then its title, the count and "more...".
                    StockUiMenuWindow.DrawShades(renderer, i == selected ? HeaderSelectedBarShades : HeaderIdleBarShades, barLeft, ry, barRight, firstRow.Height * s);
                    var header = menu.Rows[i];
                    UiColor tint = i == selected ? SearchHeaderSelectedTint : SearchHeaderTint;
                    renderer.DrawText(font, header.Text, areaX + HeaderTitleX * s, ry + fontY, s, tint);
                    if (header.Value is { Length: > 0 } count) renderer.DrawText(font, count, areaX + HeaderCountX * s, ry + fontY, s, tint);
                    DrawHeaderArrow(renderer, library, areaX + HeaderArrowX * s, ry, firstRow.Height, s, tint);
                    renderer.DrawText(font, "more...", areaX + HeaderMoreX * s, ry + fontY, s, tint);
                    continue;
                }
                if (i == selected && !hideBar) StockUiMenuWindow.DrawMapRowBar(renderer, barLeft, ry, barRight, firstRow.Height * s);
                int p = i - menu.PeopleOffset;
                if (p >= menu.People.Count) continue;
                var person = menu.People[p];
                if (menu.PeoplePurpose == StockUiPeoplePurpose.LinkshellItems && p < menu.LinkshellItems.Count)
                {
                    DrawLinkshellItem(renderer, font, logFont, menu, menu.LinkshellItems[p], areaX, ry, s, fontY, logY);
                    continue;
                }
                if (menu.PeoplePurpose == StockUiPeoplePurpose.Emotes)
                {
                    UiColor emoteTint = i == selected ? StockUiMenuWindow.SelectedGlyphTint : StockUiMenuWindow.White;
                    if (logFont != null) logFont.Draw(renderer, person.Name, areaX + EmoteX * s, ry + logY, s, emoteTint);
                    else renderer.DrawText(font, person.Name, areaX + EmoteX * s, ry + fontY, s, emoteTint);
                    continue;
                }
                if (person.LinkshellRank != 0)
                {
                    ushort item = person.LinkshellRank switch { 1 => LinkshellItemIds.Linkshell, 2 => LinkshellItemIds.Pearlsack, _ => LinkshellItemIds.Linkpearl };
                    // In the shell's colour, as the Linkshell window's items (the maintainer's request in round 6; round 4 had
                    // drawn them untinted after retail's image-33).
                    var (r, g, b) = StockUiLinkshellColors.Rgb(person.LinkshellColor);
                    StockUiMenuWindow.DrawItemIcon(renderer, menu, item, areaX + IconX * s, ry, IconSize * s, StockUiNamePlates.PearlTint(r, g, b));
                }
                // A linkshell member's rank icon has the seeker's and the anonymous player's place: retail's Link List shows a
                // seeking member's rank icon only (#803; the retail client on local LSB, 2026-12-05).
                float iconY = ry + ((firstRow.Height - IconSize * SeekIconScale) * 0.5f + SeekIconDrop) * s;
                if (person.LinkshellRank == 0 && person.IsSeeking) DrawSeekIcon(renderer, font, areaX + SeekIconX * s, iconY, s * SeekIconScale);
                else if (person.LinkshellRank == 0 && person.IsAnonymous)
                    StockUiMenuWindow.DrawImageInBox(renderer, library, AnonymousIconGroup, AnonymousIconImage, areaX + SeekIconX * s, iconY, IconSize * SeekIconScale, s);
                bool onCursor = i == selected;
                UiColor rowTint = onCursor ? SelectedRowTint : RowTint, jobsTint = onCursor ? SelectedJobsTint : RowTint;
                if (person.Jobs is { Length: > 0 } jobs)
                {
                    if (logFont != null) DrawJobs(renderer, logFont, jobs, areaX + JobsX * s, ry + (firstRow.Height - StockUiLogFont.CellHeight * JobsScale) * 0.5f * s, s, jobsTint);
                    else renderer.DrawText(font, jobs, areaX + JobsX * s, ry + fontY, s * StockUiPartyWindow.TextScale, jobsTint);
                }
                if (person.MissionRank != 0)
                {
                    // The nation's emblem, the Profile's (round 4: a coloured square was not it).
                    float bx = areaX + RankBoxX * s, by = ry + (firstRow.Height - RankBoxHeight) * 0.5f * s;
                    if (!StockUiStatusWindow.DrawNationEmblem(renderer, library, person.Nation, bx, by, RankBoxWidth, s, EmblemTint, UiBlendMode.Add))
                    {
                        var box = NationTints[Math.Min(person.Nation, (byte)(NationTints.Length - 1))];
                        renderer.DrawTextureRect(StockUiMenuWindow.SolidTexture, StockUiMenuWindow.SolidTexelX, StockUiMenuWindow.SolidTexelY, 1, 1,
                            bx, by, RankBoxWidth * s, RankBoxHeight * s, box);
                    }
                    // The digit at the flag's right edge, its foot on the flag's (image-54: "1" and "3" over the flag's right third).
                    string digit = person.MissionRank.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    float ts = s * StockUiPartyWindow.TextScale;
                    renderer.DrawText(font, digit, bx + RankBoxWidth * s - font.MeasureWidth(digit) * ts, by + (RankBoxHeight * s - font.LineHeight * ts), ts, jobsTint);
                }
                if (person.CommentType != 0)
                {
                    int genre = StockUiSearch.CommentGenreOf(person.CommentType);
                    renderer.DrawTextureRect("colorbal", genre % 4 * 16, genre / 4 * 16, 16, 16, areaX + CommentDotX * s, ry + CommentDotY * s,
                        CommentDotSize * s, CommentDotSize * s, StockUiMenuWindow.White);
                }
                UiColor nameTint = person.Standing switch
                {
                    StockUiPersonStanding.PartyLeader => onCursor ? SelectedLeaderTint : LeaderTint,
                    StockUiPersonStanding.PartyMember => onCursor ? SelectedPartyTint : PartyTint,
                    _ => rowTint,
                };
                bool plain = person.Jobs == null && person.MissionRank == 0 && person.LinkshellRank == 0;
                renderer.DrawText(font, person.Name, areaX + (plain ? JobsX : NameX) * s, ry + fontY, s, nameTint);
                if (person.Languages is { Length: > 0 } languages) renderer.DrawText(font, languages, areaX + LanguagesX * s, ry + fontY, s, nameTint);
                if ((person.Area ?? person.Detail) is { Length: > 0 } right)
                {
                    // The area in the name's font and size (round 3; image-76: "LowJeuno", "ZvahlBails").
                    float rightEdge = placement.X + (frame.Width - StockUiMenuWindow.MapValueRightPad) * s;
                    renderer.DrawText(font, right, rightEdge - font.MeasureWidth(right) * s, ry + fontY, s, rowTint);
                }
            }
            renderer.ClearClip();
            if (menu.CanScroll) StockUiMenuWindow.DrawScrollbar(renderer, library, placement, frame, first, menu.Rows.Count, menu.VisibleRows);
        }

        /// <summary>The search bar's "▶", centred on the row, in <paramref name="color"/> (<see cref="HeaderArrowGroup"/>).</summary>
        private static void DrawHeaderArrow(StockUiRenderer renderer, UiResourceLibrary library, float x, float rowY, float rowHeight, float s, UiColor color)
        {
            if (!library.TryGetGroup(HeaderArrowGroup, out var group) || HeaderArrowImage >= group.Images.Count || group.Images[HeaderArrowImage].Parts.Length == 0) return;
            var part = group.Images[HeaderArrowImage].Parts[0];
            float width = (part.TopRight.X - part.TopLeft.X) * s, height = (part.BottomLeft.Y - part.TopLeft.Y) * s;
            renderer.DrawTextureRect(part.TrimmedTextureName, part.SourceX, part.SourceY, part.SourceWidth, part.SourceHeight,
                x, rowY + (rowHeight * s - height) * 0.5f, width, height, color);
        }

        /// <summary>
        /// A bracket's cell in the jobs column, in frame pixels: the 7-px advance the log font gave a bracket when the column was
        /// fitted to retail (2026-12-03), at <see cref="JobsScale"/>. The log font now takes retail's own bracket advance, 8
        /// (#823), which would put the closing bracket a pixel nearer the rank emblem than retail's.
        /// </summary>
        internal const float JobsBracketWidth = 7 * JobsScale;

        /// <summary>
        /// A character's cell in the jobs column, in frame pixels: <see cref="JobsCellWidth"/>, or <see cref="JobsBracketWidth"/>
        /// for a bracket (retail, 2026-12-03).
        /// </summary>
        internal static float JobsCellOf(char c) => c is '[' or ']' ? JobsBracketWidth : JobsCellWidth;

        /// <summary>
        /// The jobs column in the log font at <see cref="JobsScale"/>, monospaced as retail draws it: each character centred in
        /// its cell (<see cref="JobsCellOf"/>).
        /// </summary>
        private static void DrawJobs(StockUiRenderer renderer, StockUiLogFont logFont, string jobs, float x, float y, float s, UiColor tint)
        {
            float glyphScale = s * JobsScale;
            for (int i = 0; i < jobs.Length; i++)
            {
                char c = jobs[i];
                float advance = logFont.GetAdvance(c) * glyphScale;
                float cell = JobsCellOf(c) * s;
                if (c != ' ') logFont.Draw(renderer, jobs.AsSpan(i, 1), x + (cell - advance) * 0.5f, y, glyphScale, tint);
                x += cell;
            }
        }

        /// <summary>
        /// The Seek Party icon (the name plate's, <see cref="StockUiPartyWindow.SeekPartyIconIndex"/>) in the space left of the
        /// jobs (round 2 of the 2026-11-03 test): about 11 px, 7 px into the frame (retail client on local LSB, 2026-11-06,
        /// Search_Results_Seek_Icon.png).
        /// </summary>
        private static void DrawSeekIcon(StockUiRenderer renderer, UiFont font, float x, float y, float s)
        {
            if (StockUiPartyWindow.SeekPartyIconIndex >= font.Group.Images.Count) return;
            var image = font.Group.Images[StockUiPartyWindow.SeekPartyIconIndex];
            if (image.Parts.Length > 0) renderer.DrawImage(image, x, y, s);
        }

        /// <summary>A Linkshell window row: the item's icon in its colour with the worn slot's digit, its kind, the shell's name.</summary>
        /// <summary>
        /// A Linkshell window row: the icon with its worn slot's digit, then the kind and the shell's name in the log font, white
        /// on the cursor's row too, the kind green while worn (#1148: retail on local LSB 2026-12-12 draws both upright and white,
        /// "Linkshell  Gordiantest", and a pearl with no shell name shows only its kind).
        /// </summary>
        private static void DrawLinkshellItem(StockUiRenderer renderer, UiFont font, StockUiLogFont? logFont, StockUiOpenMenu menu, StockUiLinkshellItem item,
            float areaX, float ry, float s, float fontY, float logY)
        {
            var (r, g, b) = StockUiLinkshellColors.Rgb(item.Color);
            float iconX = areaX + ItemIconX * s;
            StockUiMenuWindow.DrawItemIcon(renderer, menu, (ushort)item.Kind, iconX, ry, IconSize * s, StockUiNamePlates.PearlTint(r, g, b));
            if (item.WornSlot != 0)
            {
                float ts = s * StockUiPartyWindow.TextScale;
                string digit = item.WornSlot.ToString(System.Globalization.CultureInfo.InvariantCulture);
                renderer.DrawText(font, digit, iconX + IconSize * s - font.MeasureWidth(digit) * ts, ry + IconSize * s - font.LineHeight * ts, ts);
            }
            string kind = item.Kind switch { StockUiLinkshellKind.NewLinkshell => "New Linkshell", StockUiLinkshellKind.Linkshell => "Linkshell", StockUiLinkshellKind.Pearlsack => "Pearlsack", _ => "Linkpearl" };
            UiColor kindTint = item.WornSlot != 0 ? WornTint : StockUiMenuWindow.White;
            Text(kind, ItemKindX, kindTint);
            if (item.Name.Length > 0) Text(item.Name, ItemNameX, StockUiMenuWindow.White);

            void Text(string text, float x, UiColor tint)
            {
                if (logFont != null) logFont.Draw(renderer, text, areaX + x * s, ry + logY, s, tint);
                else renderer.DrawText(font, text, areaX + x * s, ry + fontY, s, tint);
            }
        }

        /// <summary>
        /// <c>link6</c> above the Linkshell window and a linkshell's member list (image-30, image-33): the item under the cursor
        /// (or the list's item) as its large icon in the shell's colour and its name. A Linkshell window with no items shows
        /// <c>link6</c> with its empty slot and "No linkshell items equipped." in pink where the name goes (#1148).
        /// </summary>
        private static void DrawLinkshellHeader(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont,
            StockUiOpenMenu menu, StockUiPlacement placement)
        {
            StockUiLinkshellItem? item = menu.LinkshellItem;
            bool none = false;
            if (menu.PeoplePurpose == StockUiPeoplePurpose.LinkshellItems)
            {
                int index = menu.EntryIndex(menu.SelectedButtonId);
                if (index >= 0 && index < menu.LinkshellItems.Count) item = menu.LinkshellItems[index];
                none = menu.LinkshellItems.Count == 0;
            }
            if ((item == null && !none) || !library.TryGetMenu(StockUiSearch.LinkshellHeader, out var header)) return;
            var at = StockUiWindowPlacement.Beside(placement, menu.Menu.Frame, header.Frame);
            float s = at.Scale;
            renderer.DrawMenu(header, at, includeButtons: false, opaqueBody: true);
            if (item is not { } shown)
            {
                float x = at.X + HeaderNameX * s;
                if (logFont != null) logFont.Draw(renderer, StockUiSearch.NoLinkshellEquippedText, x, at.Y + (header.Frame.Height - StockUiLogFont.CellHeight) * 0.5f * s, s, EmptyTint);
                else renderer.DrawText(font, StockUiSearch.NoLinkshellEquippedText, x, at.Y + (header.Frame.Height * s - font.LineHeight * s) * 0.5f, s, EmptyTint);
                return;
            }
            var (r, g, b) = StockUiLinkshellColors.Rgb(shown.Color);
            StockUiMenuWindow.DrawItemIcon(renderer, menu, (ushort)shown.Kind, at.X + HeaderIconX * s, at.Y + HeaderIconY * s, HeaderIconSize * s,
                StockUiNamePlates.PearlTint(r, g, b));
            float nameY = at.Y + (header.Frame.Height - StockUiLogFont.CellHeight) * 0.5f * s;
            if (logFont != null) logFont.Draw(renderer, shown.Name, at.X + HeaderNameX * s, nameY, s, StockUiMenuWindow.White);
            else renderer.DrawText(font, shown.Name, at.X + HeaderNameX * s, at.Y + (header.Frame.Height * s - font.LineHeight * s) * 0.5f, s);
        }
    }

    /// <summary>
    /// The linkshell naming window's client-drawn parts (<c>link11</c>, #1164; places and colours from retail on local LSB,
    /// 2026-12-18, UI 1:1): the New Linkshell's large icon in the colour the sliders are at, where <c>link6</c> has it, and the
    /// name field over the DAT's box, near black, blue while it has the cursor, with the name in the menu font at the party
    /// rows' 7/8 size, or in the log font while it is typed.
    /// </summary>
    internal static class StockUiLinkshellNamingWindow
    {
        /// <summary>A slider's fill: from 12 px into its 82-px button, 65 px at level 15 (30 at 7, 43 at 10), rows 1-6.</summary>
        public static readonly (float Left, float Width, float FillTop, float FillHeight) SliderTrack = (12, 65, 1, 6);

        /// <summary>The fills' colours, retail's (194, 59, 59), (0, 57, 0) and (0, 0, 60).</summary>
        public static UiColor SliderTint(int buttonId) => buttonId switch
        {
            StockUiSearch.NamingRedButton => new UiColor(0x62, 0x1E, 0x1E, 0x80),
            StockUiSearch.NamingRedButton + 1 => new UiColor(0x00, 0x1C, 0x00, 0x80),
            _ => new UiColor(0x00, 0x00, 0x1D, 0x80),
        };

        private const float IconX = 10, IconY = 12, IconSize = 32;
        private const float FieldWidth = 166, FieldHeight = 24;
        private const float TypedX = 0, TypedY = 7, NameX = 1, NameY = 9;

        /// <summary>The field under the cursor (about (0, 14, 90) on screen) and without it (about (0, 0, 20)), and the name's pale grey.</summary>
        private static readonly UiColor FieldSelected = new(0x00, 0x0A, 0x49, 0x80), FieldIdle = new(0x00, 0x00, 0x10, 0x80),
            NameTint = new(0x60, 0x63, 0x70, 0x80);

        public static void Draw(StockUiRenderer renderer, UiFont font, StockUiLogFont? logFont, StockUiOpenMenu menu, StockUiPlacement placement, long timestamp)
        {
            if (menu.Naming is not { } naming || menu.Menu.FindButton(StockUiSearch.NamingFieldButton) is not { } field) return;
            float s = placement.Scale;
            var (r, g, b) = StockUiLinkshellColors.Rgb(naming.Color);
            StockUiMenuWindow.DrawItemIcon(renderer, menu, (ushort)naming.Item.Kind, placement.X + IconX * s, placement.Y + IconY * s, IconSize * s,
                StockUiNamePlates.PearlTint(r, g, b));
            float x = placement.X + field.X * s, y = placement.Y + field.Y * s;
            bool selected = menu.SelectedButtonId == StockUiSearch.NamingFieldButton;
            renderer.DrawTextureRect("colorbal", 7, 23, 1, 1, x - s, y - s, FieldWidth * s, FieldHeight * s,
                selected ? FieldSelected : FieldIdle);
            if (menu.SocialField is { IsOpen: true } typed)
                StockUiTextFieldView.Draw(renderer, font, logFont, typed, x + TypedX * s, y + TypedY * s, s, timestamp, field.Width);
            else renderer.DrawText(font, naming.Name, x + NameX * s, y + NameY * s, s * StockUiPartyWindow.TextScale, NameTint);
        }
    }

    /// <summary>A linkshell's colour as the name plates and the check window tint the pearl.</summary>
    internal static class StockUiLinkshellColors
    {
        /// <summary>
        /// The 4-bit channels of a linkshell item's colour (extra data offset 6: R in the low nibble, then G, B) widened as
        /// the entity updates carry them ((c &lt;&lt; 4) + 15, <c>EquipInspectInfo.LinkshellRgb</c>); grey for 0.
        /// </summary>
        public static (byte R, byte G, byte B) Rgb(ushort color)
        {
            if (color == 0) return (0x80, 0x80, 0x80);
            static byte Widen(int nibble) => (byte)((nibble << 4) + 15);
            return (Widen(color & 0xF), Widen((color >> 4) & 0xF), Widen((color >> 8) & 0xF));
        }
    }
}
