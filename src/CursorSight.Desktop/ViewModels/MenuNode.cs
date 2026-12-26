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

using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KeyGesture = Avalonia.Input.KeyGesture;

namespace CursorSight.Desktop.ViewModels;

/// <summary>One menu item. The whole menu is data, so its names, shortcuts and check marks can be tested without a window.</summary>
public sealed partial class MenuNode : ObservableObject
{
    private readonly Func<bool>? _isChecked;

    [ObservableProperty]
    public partial bool IsChecked { get; set; }

    private MenuNode(string header, Action? action, Func<bool>? isChecked, MenuItemToggleType toggle, string? gesture)
    {
        Header = header;
        Command = action == null ? null : new RelayCommand(action);
        _isChecked = isChecked;
        Toggle = toggle;
        Gesture = gesture == null ? null : KeyGesture.Parse(gesture);
        IsChecked = isChecked?.Invoke() ?? false;
    }

    /// <summary>The text, with an underscore before the access key.</summary>
    public string Header { get; }

    /// <summary>What a screen reader says: the text without the underscore.</summary>
    public string Name => Header.Replace("_", string.Empty, StringComparison.Ordinal).TrimEnd('.');

    public ICommand? Command { get; }
    public MenuItemToggleType Toggle { get; }
    public KeyGesture? Gesture { get; }
    public IReadOnlyList<MenuNode> Children { get; private init; } = [];
    public bool IsSeparator => Header == "-";

    public static readonly Func<MenuNode> Separator = () => new MenuNode("-", null, null, MenuItemToggleType.None, null);
    public static MenuNode Menu(string header, params MenuNode[] children) => new(header, null, null, MenuItemToggleType.None, null) { Children = children };
    public static MenuNode Item(string header, Action action, string? gesture = null) => new(header, action, null, MenuItemToggleType.None, gesture);
    public static MenuNode Check(string header, Func<bool> get, Action<bool> set) => new(header, () => set(!get()), get, MenuItemToggleType.CheckBox, null);

    /// <summary>A submenu in which exactly one choice is checked.</summary>
    public static MenuNode Choice<T>(string header, Func<T> get, Action<T> set, params (string Header, T Value)[] options) =>
        Menu(header, options.Select(o => new MenuNode(o.Header, () => set(o.Value), () => EqualityComparer<T>.Default.Equals(get(), o.Value), MenuItemToggleType.Radio, null)).ToArray());

    /// <summary>Reads every check mark again from the settings.</summary>
    public void Refresh()
    {
        if (_isChecked != null)
        {
            // Raised even when the value is unchanged: the control has already flipped its own check mark when clicked.
            IsChecked = _isChecked();
            OnPropertyChanged(nameof(IsChecked));
        }
        foreach (MenuNode child in Children) child.Refresh();
    }

    public IEnumerable<MenuNode> SelfAndDescendants() => Children.SelectMany(c => c.SelfAndDescendants()).Prepend(this);
}
