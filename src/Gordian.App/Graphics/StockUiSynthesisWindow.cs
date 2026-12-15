// src/Gordian.App/Graphics/StockUiSynthesisWindow.cs
using System.Globalization;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Draws the synthesis grid's client content (#330) over its DAT frame (<c>tskill1</c>), laid out after the maintainer's
    /// retail capture <c>Synthesis_History.png</c> and the video <c>Synth_Wind_Fire_Lightning_Breaks.mp4</c> (2026-10-16, UI
    /// 1:1): the crystal's icon and its element word ("Heat") in the frame's top band, each slot's item icon with the count
    /// over its bottom right ("3" of three zinc ore), the inventory (or the History recipes) in the list beside the grid at
    /// x 198 while the grid has the cursor, the help bar, and the slot's item described under the grid at (16, 240); an empty
    /// slot, OK and Cancel show the empty description window, a chosen History recipe too (#1255). Measured on 2x crops: the
    /// icon's left edge about 20 px into the frame, the word from about 36 px; the icon 5 px and the word 6 px below the frame's top, under its white border
    /// line (round 1, 2026-10-18: 2 and 3 px overlapped the line).
    /// </summary>
    public static class StockUiSynthesisWindow
    {
        private const float CrystalIconX = 20, CrystalIconY = 5, CrystalIconSize = 14, WordX = 37, WordY = 6;

        /// <summary>
        /// The element word's light grey: retail's peaks at (212, 211, 212) where GordianXI's white peaked at 253 (local LSB,
        /// 2026-12-14, "Heat" at UI 1:1, #1255).
        /// </summary>
        private static readonly UiColor WordTint = new(0x6B, 0x6B, 0x6B, 0x80);
        private const float CountRight = 31, CountBottom = 33;

        public static void Draw(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont, StockUiOpenMenu menu,
            StockUiPlacement placement, StockUiScreen screen)
        {
            float s = placement.Scale;
            var definition = menu.Menu;
            var frame = definition.Frame;
            var crystal = menu.SynthesisCrystal;
            int element = StockUiSynthesis.ElementOf(crystal.ItemId);
            if (element >= 0)
            {
                StockUiMenuWindow.DrawItemIcon(renderer, menu, crystal.ItemId, placement.X + CrystalIconX * s, placement.Y + CrystalIconY * s, CrystalIconSize * s);
                var titles = StockUiTitleText.For(library);
                titles.Draw(renderer, StockUiSynthesis.ElementWord(element), placement.X + WordX * s, placement.Y + WordY * s, s, font, WordTint);
            }

            // Each slot's item, with the count of a stack over its bottom right: "1" too for an item that stacks (retail on local
            // LSB, 2026-12-12, #1156).
            float ts = s * StockUiPartyWindow.TextScale;
            var slots = menu.SynthesisSlots;
            StockUiItemGrid.Draw(renderer, menu.ItemLookup, definition, placement,
                id => id >= 1 && id <= StockUiSynthesis.SlotCount && slots[id - 1] is { } slot ? slot.ItemId : (ushort)0,
                (button, item, bx, by) =>
                {
                    if (item == 0 || slots[button.ButtonId - 1] is not { } slot) return;
                    if (slot.Count <= 1 && (menu.ItemLookup?.Invoke(item)?.StackSize ?? 1) <= 1) return;
                    string count = slot.Count.ToString(CultureInfo.InvariantCulture);
                    renderer.DrawText(font, count, bx + CountRight * s - font.MeasureWidth(count) * ts, by + CountBottom * s - font.LineHeight * ts, ts);
                });

            bool listOpen = menu.IsListOpen;
            if (!listOpen && library.TryGetMenu(menu.IsSynthesisHistory ? StockUiSynthesis.HistoryListMenu : StockUiItems.ListMenu, out var list))
            {
                var at = StockUiWindowPlacement.Beside(placement, frame, StockUiSynthesis.ListX, list.Frame.Y);
                // The material list as it was left (retail keeps its scroll, #1156).
                StockUiItemWindow.DrawCompanion(renderer, library, font, logFont, menu, list, at, menu.CompanionRows,
                    menu.IsSynthesisHistory ? 0 : menu.SynthesisMaterialList?.FirstRow ?? 0);
            }
            if (menu.ItemHelpBar is { } bar) StockUiItemWindow.DrawHelpBar(renderer, library, font, logFont, menu, bar, placement, screen);
            if (listOpen) return;
            // The slot's item under the grid; an empty slot shows the empty description window (the video: its bare slot box).
            StockUiItemInfoWindow.Draw(renderer, library, font, logFont, menu,
                StockUiWindowPlacement.Beside(placement, frame, StockUiSynthesis.DescriptionX, StockUiItemInfoWindow.DefaultTop), emptyWhenNone: true);
        }
    }
}
