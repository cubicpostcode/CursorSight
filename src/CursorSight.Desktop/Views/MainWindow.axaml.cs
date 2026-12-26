// Copyright (C) 2026 Cubic Postcode
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program. If not, see <https://www.gnu.org/licenses/>.

using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using CursorSight.Desktop.ViewModels;

namespace CursorSight.Desktop.Views;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnF10, RoutingStrategies.Tunnel, handledEventsToo: true);
        DataContextChanged += (_, _) => AddShortcuts();
        // Something must have the focus from the start: a screen reader reads it, and Alt does nothing without it.
        Opened += (_, _) => StatusBox.Focus();
    }

    /// <summary>Opens or leaves the menu bar. Without this, F10 does not move the focus there, and a screen reader stays silent.</summary>
    private void OnF10(object? sender, KeyEventArgs e)
    {
        if (e is { Key: Key.F10, KeyModifiers: KeyModifiers.None })
        {
            if (MainMenu.IsKeyboardFocusWithin)
            {
                MainMenu.Close();
                StatusBox.Focus();
            }
            else
            {
                MainMenu.ContainerFromIndex(0)?.Focus(NavigationMethod.Directional);
            }
            e.Handled = true;
        }
    }

    /// <summary>Menu gestures are only labels until they are also bound to the window.</summary>
    private void AddShortcuts()
    {
        KeyBindings.Clear();
        if (DataContext is not MainViewModel model) return;
        foreach (MenuNode node in model.Menu.SelectMany(m => m.SelfAndDescendants()))
        {
            if (node is { Gesture: { } gesture, Command: { } command }) KeyBindings.Add(new KeyBinding { Gesture = gesture, Command = command });
        }
    }

    public void ShowAndActivate()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    public void OpenFirstMenu()
    {
        if (MainMenu.ContainerFromIndex(0) is MenuItem file)
        {
            file.Focus(NavigationMethod.Directional);
            file.IsSubMenuOpen = true;
        }
    }
}
