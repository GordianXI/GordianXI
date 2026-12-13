// src/Gordian.Engine/Ui/StockUiMenuHelpBar.cs
using System;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// What the help bar at the top of the screen (<c>titlewin</c> + <c>helpwind</c>) shows over an open menu that draws no
    /// bar of its own (#313), from the maintainer's retail captures of 2026-10-16/17 (<c>Config.png</c>, <c>Gameplay.png</c>,
    /// <c>Gameplay_Controls.png</c>, <c>Long_Help.png</c>, <c>Synthesis.png</c>):
    /// <list type="bullet">
    /// <item>The title is the open window's: its frame's <c>TitleTextId</c> (ROM/165/76), which stays while the cursor moves
    /// ("Config" with the cursor on Gameplay: <c>configwi</c>'s frame carries title 54). A frame without one takes the
    /// selected button's: the main menu (<c>menuwind</c>, no frame title) names the window the entry opens ("Config" on page
    /// 2's Config). A window with neither takes its parent's, the same way.</item>
    /// <item>The help line is the selected button's <c>HelpTextId</c> (ROM/165/75), else the frame's: every capture shows the
    /// entry's help, and frame help ("Select an item.") only where the entries carry none. A window can name its own over the
    /// frame's (<c>StockUiOpenMenu.HelpLineId</c>: the search results' "Add condition to search.", #1147; the Linkshell
    /// window's "Select a Linkshell, Pearlsack, or Linkpearl." while it lists items, #1148).</item>
    /// <item>A yes / no prompt names only what its own window carries (the Raise window's "Revival"): the stock prompt
    /// shows an empty bar (#1023).</item>
    /// </list>
    /// </summary>
    public static class StockUiMenuHelpBar
    {
        /// <summary>The bar's title and help line over <paramref name="top"/>; both null when it names neither.</summary>
        public static (string? Title, string? Help) Of(StockUiOpenMenu top, Func<int, string?>? titleText, Func<int, string?>? helpText)
        {
            // The Equipment Sets list and a set's options: the set's name in the bar's left box; over the list the help line is
            // "Equipment Set (#N)", the only place the number shows (#385, retail capture on local LSB 2026-11-08,
            // 385-equipset-list-page1.png / -page10.png: "Set181" and "Equipment Set (#181)").
            if ((top.IsEquipSetList || top.IsEquipSetOptions) && top.EquipSet is { } set)
            {
                if (top.IsEquipSetList) return (set.Name, EquipSetHelp(top.SelectedEquipSet));
                int buttonHelp = top.SelectedButton is { HelpTextId: >= 0 } b ? b.HelpTextId : -1;
                return (set.Name, buttonHelp >= 0 ? helpText?.Invoke(buttonHelp) : null);
            }
            // The shops' lists, counts and Buy / Cancel windows keep the shop's bar (#1010).
            if (StockUiShop.HelpBarIds(top) is { } shop)
            {
                return (titleText?.Invoke(shop.Title), shop.Help >= 0 ? helpText?.Invoke(shop.Help) : null);
            }
            string? title = null;
            // A yes / no prompt does not take the title of the window under it: retail's bar is empty over "Accept Tractor?" and
            // "Return to Home Point?" on the dead window ("K.O.", #1023, retail on local LandSandBoat 2026-12-10).
            for (var menu = top; menu != null && title == null; menu = menu.IsPrompt ? null : menu.Parent)
            {
                title = menu.HelpTitle;
                if (title == null && menu.Menu.Frame.TitleTextId >= 0) title = titleText?.Invoke(menu.Menu.Frame.TitleTextId);
                if (title == null && menu.SelectedButton is { } button && menu.TitleTextIdOf(button) is >= 0 and var titleId) title = titleText?.Invoke(titleId);
            }
            int helpId = HelpIdOf(top);
            string? help = helpId >= 0 ? helpText?.Invoke(helpId) : null;
            // The bar stays up, empty, over a prompt that names nothing (#1023).
            if (title == null && help == null && top.IsPrompt) title = string.Empty;
            return (title, help);
        }

        /// <summary>
        /// The help line's id over <paramref name="top"/> (ROM/165/75): the selected button's (which can be replaced: the main
        /// menu's Mog House, Close Mog; <c>StockUiOpenMenu.HelpOverrides</c>, #509), else the window's own
        /// (<c>StockUiOpenMenu.HelpLineId</c>), else the frame's; -1 for none.
        /// </summary>
        public static int HelpIdOf(StockUiOpenMenu top) =>
            top.SelectedButton is { } selected && top.HelpTextIdOf(selected) is >= 0 and var selectedHelp ? selectedHelp
                : top.HelpLineId >= 0 ? top.HelpLineId : top.Menu.Frame.HelpTextId;

        /// <summary>The help line over the Equipment Sets list for set <paramref name="number"/> (1-200).</summary>
        public static string EquipSetHelp(int number) => $"Equipment Set (#{number})";
    }
}
