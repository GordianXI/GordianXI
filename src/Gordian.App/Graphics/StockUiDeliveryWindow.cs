// src/Gordian.App/Graphics/StockUiDeliveryWindow.cs
using System.Globalization;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Ui;
using Gordian.Core.World;
using Gordian.Engine.Ui;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Draws a delivery box window's client content (#1153, <see cref="StockUiDelivery"/>) over its upper DAT frame
    /// (<c>post1</c> for Receive, <c>delivery</c> for Send): the slots' items with their counts, the gil they hold, the lower
    /// window (<c>post2</c> / <c>stringdl</c>) with the sender or the recipient and its buttons, the inventory at x 198, the help
    /// bar, "Current Gil" and the item described under them. Placed as retail at UI scale 1 (local LSB, 2026-12-15): as the trade
    /// window, the part without the cursor is see-through and keeps its last selection tinted. An item already sent is drawn
    /// darkened.
    /// </summary>
    public static class StockUiDeliveryWindow
    {
        private const float CountRight = 31, CountBottom = 33;
        private const float GilFieldY = 7, GilFieldHeight = 16, GilDigitsRight = 154, GilMarkX = 162;

        /// <summary>The lower window's label and name, from its frame's left and top; the name sits in Send's field.</summary>
        private const float LabelX = 10, LabelY = 8, NameX = 20, NameY = 32, FieldWidth = 140;

        /// <summary>A name that is not being typed: retail's yellow (#D2D22F).</summary>
        private static readonly UiColor NameTint = new(0x69, 0x69, 0x18, 0x80);

        /// <summary>An item on its way: retail draws its icon at about half brightness.</summary>
        private static readonly UiColor SentTint = new(0x40, 0x40, 0x40, 0x80);

        /// <summary>A button that cannot be pressed (Return on what an Auction House sent).</summary>
        private static readonly UiColor GreyedTint = new(0x80, 0x80, 0x80, 0x28);

        public static void Draw(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont, StockUiOpenMenu menu,
            StockUiPlacement placement, StockUiScreen screen, long timestamp)
        {
            if (menu.Delivery is not { } view) return;
            var frame = menu.Menu.Frame;
            DrawSlots(renderer, font, menu, view, placement);
            if (library.TryGetMenu(view.IsSend ? StockUiDelivery.SendPanel : StockUiDelivery.ReceivePanel, out var panel))
                DrawPanel(renderer, library, font, logFont, menu, view, panel, StockUiWindowPlacement.Beside(placement, frame, frame.X, StockUiDelivery.PanelY), timestamp);

            bool listOpen = menu.IsListOpen;
            if (!listOpen && library.TryGetMenu(StockUiItems.ListMenu, out var list))
            {
                StockUiItemWindow.DrawCompanion(renderer, library, font, logFont, menu, list,
                    StockUiWindowPlacement.Beside(placement, frame, StockUiTrade.ListX, list.Frame.Y), menu.CompanionRows);
            }
            if (menu.ItemHelpBar is { } bar) StockUiItemWindow.DrawHelpBar(renderer, library, font, logFont, menu, bar, placement, screen);
            // The count prompt stands in "Current Gil"'s place, the gil prompt in the description's and draws "Current Gil" itself.
            bool promptOver = menu.HasTradePromptOver;
            if (!promptOver && menu.Inventory is { } inventory && library.TryGetMenu(StockUiItems.GilMenu, out var gil))
                StockUiMenuWindow.DrawGilWindow(renderer, font, gil, StockUiWindowPlacement.Beside(placement, frame, gil.Frame), inventory.Gil);
            if (listOpen || promptOver) return;
            StockUiItemInfoWindow.Draw(renderer, library, font, logFont, menu,
                StockUiWindowPlacement.Beside(placement, frame, StockUiTrade.DescriptionX, StockUiItemInfoWindow.DefaultTop), emptyWhenNone: true);
        }

        private static void DrawSlots(StockUiRenderer renderer, UiFont font, StockUiOpenMenu menu, StockUiDeliveryView view, StockUiPlacement placement)
        {
            float s = placement.Scale, ts = s * StockUiPartyWindow.TextScale;
            StockUiItemGrid.Draw(renderer, menu.ItemLookup, menu.Menu, placement,
                id => view.SlotOf(id)?.ItemId ?? 0,
                (button, item, bx, by) =>
                {
                    if (view.SlotOf(button.ButtonId) is not { } slot || slot.ItemId == InventoryState.GilItemId
                        || !StockUiTrade.ShowsCount(new StockUiTradeSlot(slot.ItemId, slot.Quantity, 0), menu.ItemLookup)) return;
                    string count = slot.Quantity.ToString(CultureInfo.InvariantCulture);
                    renderer.DrawText(font, count, bx + CountRight * s - font.MeasureWidth(count) * ts, by + CountBottom * s - font.LineHeight * ts, ts);
                },
                id => view.SlotOf(id) is { Stat: DeliveryItemStat.SendDone or DeliveryItemStat.SendGoing } ? SentTint : null);

            string text = StockUiShop.FormatGil(view.Gil);
            float y = placement.Y + GilFieldY * s + (GilFieldHeight * s - font.LineHeight * s) * 0.5f;
            renderer.DrawText(font, text, placement.X + GilDigitsRight * s - font.MeasureWidth(text) * s, y, s);
            renderer.DrawText(font, "G", placement.X + GilMarkX * s, y, s);
        }

        private static void DrawPanel(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont, StockUiOpenMenu menu,
            StockUiDeliveryView view, UiMenuDefinition panel, StockUiPlacement at, long timestamp)
        {
            bool active = menu.DeliveryHasCursor && menu.DeliveryPanelActive;
            float s = at.Scale;
            renderer.DrawMenu(panel, at, includeButtons: false, opaqueBody: active);
            foreach (var button in panel.Buttons)
            {
                int id = StockUiDelivery.PanelBase + button.ButtonId;
                bool field = view.IsSend && id == StockUiDelivery.NameButton;
                // The button under the cursor; with the cursor on Send's slots, the OK that accepted the name.
                bool lit = active ? id == menu.SelectedButtonId : view.IsSend && view.RecipientConfirmed && id == StockUiDelivery.NameOkButton;
                foreach (var shape in button.Shapes)
                {
                    if (shape.Kind != 0 || !library.TryGetImage(shape, out var image)) continue;
                    UiColor? tint = field ? null : menu.IsGreyed(id) ? GreyedTint : lit ? StockUiMenuWindow.SelectedCapsuleTint : null;
                    renderer.DrawImage(image, at.X + button.X * s, at.Y + button.Y * s, s, tint);
                }
                // The name's field is black, and dark blue while it has the cursor, not the buttons' orange.
                if (field)
                {
                    renderer.DrawTextureRect("colorbal", 7, 23, 1, 1, at.X + (button.X - 1) * s, at.Y + (button.Y - 1) * s, FieldFillWidth * s, FieldFillHeight * s,
                        lit ? FieldActiveColor : FieldIdleColor);
                }
            }

            var slot = menu.DescribedDelivery;
            if (view.IsSend)
            {
                var (message, fallback) = StockUiDelivery.RecipientLabel(slot);
                DrawLog(renderer, font, logFont, menu.MenuMessage(message) ?? fallback, at.X + LabelX * s, at.Y + LabelY * s, s, null);
                if (active && menu.SocialField is { IsOpen: true } typed)
                    StockUiTextFieldView.Draw(renderer, font, logFont, typed, at.X + NameX * s, at.Y + NameY * s, s, timestamp, FieldWidth);
                else DrawLog(renderer, font, logFont, slot?.Name ?? view.Recipient, at.X + NameX * s, at.Y + NameY * s, s, NameTint);
            }
            else if (slot != null)
            {
                DrawLog(renderer, font, logFont, menu.MenuMessage(StockUiDelivery.SenderText) ?? "Sender:", at.X + LabelX * s, at.Y + LabelY * s, s, null);
                DrawLog(renderer, font, logFont, slot.Name, at.X + NameX * s, at.Y + NameY * s, s, NameTint);
            }
        }

        /// <summary>The field's fill: #00094C under the cursor, black without, 143 x 24 from 1 px outside the button's corner.</summary>
        private static readonly UiColor FieldActiveColor = new(0x00, 0x05, 0x26, 0x80), FieldIdleColor = new(0x00, 0x00, 0x03, 0x80);
        private const float FieldFillWidth = 143, FieldFillHeight = 24;

        private static void DrawLog(StockUiRenderer renderer, UiFont font, StockUiLogFont? logFont, string text, float x, float y, float scale, UiColor? tint)
        {
            if (text.Length == 0) return;
            if (logFont != null) logFont.Draw(renderer, text, x, y, scale, tint ?? White);
            else renderer.DrawText(font, text, x, y, scale, tint);
        }

        private static readonly UiColor White = new(0x80, 0x80, 0x80, 0x80);
    }
}
