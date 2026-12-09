// src/Gordian.App/Graphics/StockUiTradeWindow.cs
using System.Globalization;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Draws a trade window's client content (#486) over its DAT frame (<c>trade</c>, or <c>handover</c> with an NPC): each
    /// slot's item icon with the count over its bottom right (as the synthesis grid; "1" too for an item that stacks, #913),
    /// the gil offered right-aligned in the red field with its "G" over the coin ("0 G" when none, #911), OK in its kind-3 alternate (lit) once pressed, the inventory beside the window at x 198
    /// while the window has the cursor, the help bar, and under the windows "Current Gil" (<c>money</c>, 16,240) with the
    /// slot's item described beside it at x 130 (#868; retail on local LSB, 2026-12-07). With a player the partner's offer
    /// is a second <c>trade</c> frame under ours (layout y 144) with their name in its top band and their OK lit once they
    /// pressed it. PROVISIONAL: the partner window's place and the name's place are ours.
    /// </summary>
    public static class StockUiTradeWindow
    {
        private const float CountRight = 31, CountBottom = 33;
        private const float GilFieldY = 7, GilFieldHeight = 16;

        /// <summary>
        /// Layout x of the gil amount's right edge and of the "G" after it: the digits end inside the red field and the "G"
        /// sits over the coin's left half, on both sides (retail on local LSB, 2026-12-07, #911; measured on "500 G" at a UI
        /// scale of about 1: the digits' ink ends 2 px left of the old "G"'s, the "G" starts 14 px right of it).
        /// </summary>
        private const float GilDigitsRight = 154, GilMarkX = 162;
        private const float NameX = 8, NameY = 6;

        public static void Draw(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont, StockUiOpenMenu menu,
            StockUiPlacement placement, long timestamp, StockUiScreen screen)
        {
            var definition = menu.Menu;
            var frame = definition.Frame;
            DrawOffer(renderer, library, font, menu, definition, placement, menu.TradeSlots, menu.TradeGil, menu.TradeAccepted);
            DrawOk(renderer, library, definition, placement, menu.TradeAccepted);

            if (!menu.IsNpcTrade)
            {
                DrawName(renderer, font, menu.TradeOwnName, placement, menu.TradeAccepted);
                // The partner's offer: the same frame under ours with its slots only (their OK / Cancel are not ours to press,
                // round 1); the cursor reaches the slots through the client's buttons 21-28.
                var at = StockUiWindowPlacement.Beside(placement, frame, frame.X, StockUiTrade.PartnerY);
                // See-through while their side does not have the cursor, their last selected slot tinted (#913 follow-up).
                renderer.DrawMenu(definition, at, includeButtons: false, opaqueBody: menu.TradeActiveSide == StockUiTradeSide.Partner);
                foreach (var button in definition.Buttons)
                {
                    if (button.ButtonId < 1 || button.ButtonId > StockUiTrade.SlotCount) continue;
                    bool selected = button.ButtonId - 1 == menu.TradePartnerSelection;
                    float bx = at.X + button.X * at.Scale, by = at.Y + button.Y * at.Scale;
                    foreach (var shape in button.Shapes)
                    {
                        if (shape.Kind != 0 || !library.TryGetImage(shape, out var image)) continue;
                        renderer.DrawImage(image, bx, by, at.Scale, selected ? StockUiMenuWindow.SelectedCapsuleTint : null);
                    }
                }
                DrawOffer(renderer, library, font, menu, definition, at, menu.PartnerSlots, menu.PartnerGil, menu.PartnerAccepted);
                DrawName(renderer, font, menu.TradePartner.Name, at, menu.PartnerAccepted);
            }

            bool listOpen = menu.IsListOpen;
            if (!listOpen && library.TryGetMenu(StockUiItems.ListMenu, out var list))
            {
                var at = StockUiWindowPlacement.Beside(placement, frame, StockUiTrade.ListX, list.Frame.Y);
                StockUiItemWindow.DrawCompanion(renderer, library, font, menu, list, at, menu.CompanionRows);
            }
            if (menu.ItemHelpBar is { } bar) StockUiItemWindow.DrawHelpBar(renderer, library, font, logFont, menu, bar, placement, screen);
            // "Current Gil" (the gil held, not less the offer) and the description beside it stay under the windows while the
            // picker is open (it draws its own description there); a count or gil prompt stands in the place of one of them.
            bool promptOver = menu.HasTradePromptOver;
            if (!promptOver && menu.Inventory is { } inventory && library.TryGetMenu(StockUiItems.GilMenu, out var gil))
                StockUiMenuWindow.DrawGilWindow(renderer, font, gil, StockUiWindowPlacement.Beside(placement, frame, gil.Frame), inventory.Gil);
            if (listOpen || promptOver) return;
            StockUiItemInfoWindow.Draw(renderer, library, font, logFont, menu,
                StockUiWindowPlacement.Beside(placement, frame, StockUiTrade.DescriptionX, StockUiItemInfoWindow.DefaultTop), timestamp, emptyWhenNone: true);
        }

        /// <summary>One side's offer at a placement of the trade frame: the slot icons and counts, the gil, OK lit when pressed.</summary>
        private static void DrawOffer(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiOpenMenu menu, UiMenuDefinition definition,
            StockUiPlacement placement, StockUiTradeSlot?[] slots, uint gil, bool accepted)
        {
            float s = placement.Scale;
            float ts = s * StockUiPartyWindow.TextScale;
            StockUiItemGrid.Draw(renderer, menu.ItemLookup, definition, placement,
                id => id >= 1 && id <= StockUiTrade.SlotCount && slots[id - 1] is { } slot ? slot.ItemId : (ushort)0,
                (button, item, bx, by) =>
                {
                    if (item == 0 || slots[button.ButtonId - 1] is not { } slot || !StockUiTrade.ShowsCount(slot, menu.ItemLookup)) return;
                    string count = slot.Count.ToString(CultureInfo.InvariantCulture);
                    renderer.DrawText(font, count, bx + CountRight * s - font.MeasureWidth(count) * ts, by + CountBottom * s - font.LineHeight * ts, ts);
                });

            // "1,000" right-aligned in the field and the "G" over the coin (retail, round 1 image-25), "0" while none is
            // offered (#911).
            string text = StockUiShop.FormatGil(gil);
            float y = placement.Y + GilFieldY * s + (GilFieldHeight * s - font.LineHeight * s) * 0.5f;
            renderer.DrawText(font, text, placement.X + GilDigitsRight * s - font.MeasureWidth(text) * s, y, s);
            renderer.DrawText(font, "G", placement.X + GilMarkX * s, y, s);
        }

        /// <summary>Our OK once pressed: the button's kind-3 alternate (keytops3 #54, the lit OK) over it.</summary>
        private static void DrawOk(StockUiRenderer renderer, UiResourceLibrary library, UiMenuDefinition definition, StockUiPlacement placement, bool accepted)
        {
            if (!accepted || definition.FindButton(StockUiTrade.OkButton) is not { } ok) return;
            foreach (var shape in ok.Shapes)
            {
                if (shape.Kind == 3 && library.TryGetImage(shape, out var image))
                    renderer.DrawImage(image, placement.X + ok.X * placement.Scale, placement.Y + ok.Y * placement.Scale, placement.Scale);
            }
        }

        /// <summary>A side's name in its window's top band; orange (the menus' selected tint) once that side pressed OK (round 1, image-24).</summary>
        private static void DrawName(StockUiRenderer renderer, UiFont font, string name, StockUiPlacement placement, bool accepted)
        {
            if (string.IsNullOrEmpty(name)) return;
            float ts = placement.Scale * StockUiPartyWindow.TextScale;
            renderer.DrawText(font, name, placement.X + NameX * placement.Scale, placement.Y + NameY * placement.Scale, ts,
                accepted ? StockUiMenuWindow.SelectedGlyphTint : null);
        }
    }
}
