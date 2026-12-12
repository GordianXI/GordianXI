// tests/Gordian.Engine.Tests/Ui/MenuKeyboard.cs
using System;
using Gordian.Engine.Input;
using Gordian.Engine.Ui;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>
    /// Presses keys into the stock menus as the viewport routes them (<c>ViewportWindow.OnGameKeyDown</c>): an open text field
    /// takes a key first, and a key it leaves (Price Set's arrows, #944) or any key while no field is open goes through
    /// <see cref="InputState"/> on the compact profile to <see cref="StockUiMenuController.ProcessInput"/>, a few ticks per press.
    /// </summary>
    internal sealed class MenuKeyboard
    {
        private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(16);
        private readonly StockUiMenuController _menus;
        private readonly InputProfile _profile = InputProfile.CreateCompact();
        private readonly InputState _input = new();

        public MenuKeyboard(StockUiMenuController menus) => _menus = menus ?? throw new ArgumentNullException(nameof(menus));

        /// <summary>One press and release of <paramref name="key"/>.</summary>
        public void Press(GordianKey key)
        {
            if (_menus.MacroField.HandleKey(key, InputModifiers.None))
            {
                Update();
                return;
            }
            _input.SetKeyDown(key);
            Update();
            _input.SetKeyUp(key);
            Update();
            Update();
        }

        /// <summary>Several presses in a row.</summary>
        public void Press(params GordianKey[] keys)
        {
            foreach (var key in keys) Press(key);
        }

        private void Update()
        {
            _input.MenuContext = _menus.IsOpen;
            _input.Update(_profile, Tick);
            _menus.ProcessInput(_input, Tick);
        }
    }
}
