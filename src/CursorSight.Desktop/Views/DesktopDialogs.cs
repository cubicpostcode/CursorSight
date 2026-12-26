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

using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CursorSight.Core.Vision;
using CursorSight.Desktop.ViewModels;

namespace CursorSight.Desktop.Views;

/// <summary>Plain, keyboard-first dialogs. Text is in a read-only box, so a screen reader can read it line by line.</summary>
internal sealed class DesktopDialogs(Window owner) : IDialogs
{
    private static readonly FilePickerFileType Json = new("CursorSight settings") { Patterns = ["*.json"], MimeTypes = ["application/json"] };

    public void ShowText(string title, string text)
    {
        var box = new TextBox { Text = text, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontSize = 18 };
        AutomationProperties.SetName(box, title);
        Window window = Build(title, box, 680, 520, out StackPanel buttons);
        var close = NamedButton("_Close", isCancel: true);
        close.Click += (_, _) => window.Close();
        buttons.Children.Add(close);
        window.Opened += (_, _) => box.Focus();
        _ = window.ShowDialog(owner);
    }

    public void ShowSettings(SettingsViewModel settings) => _ = new SettingsWindow { DataContext = settings }.ShowDialog(owner);

    public Task<bool> ConfirmAsync(string title, string question, string yes, bool focusYes = false)
    {
        var text = new TextBlock { Text = question, TextWrapping = TextWrapping.Wrap, FontSize = 18 };
        Window window = Build(title, text, 560, 280, out StackPanel buttons);
        // The harmless answer has the focus, unless the question is a step the user is already taking. Escape always cancels.
        var no = NamedButton("_Cancel", isCancel: true);
        var ok = NamedButton(yes);
        AutomationProperties.SetHelpText(focusYes ? ok : no, question);
        no.Click += (_, _) => window.Close(false);
        ok.Click += (_, _) => window.Close(true);
        buttons.Children.AddRange([ok, no]);
        window.Opened += (_, _) => (focusYes ? ok : no).Focus(NavigationMethod.Tab); // Tab: with the visible outline.
        return window.ShowDialog<bool>(owner);
    }

    public async Task<SetupAnswer> AskSetupAsync(string title, string question, string yes, bool canChooseFolder)
    {
        var text = new ScrollViewer { Content = new TextBlock { Text = question, TextWrapping = TextWrapping.Wrap, FontSize = 18 } };
        Window window = Build(title, text, 680, question.Length > 300 ? 480 : 280, out StackPanel buttons);
        var ok = NamedButton(yes);
        AutomationProperties.SetHelpText(ok, question);
        ok.Click += (_, _) => window.Close(SetupAnswer.Yes);
        buttons.Children.Add(ok);
        if (canChooseFolder)
        {
            var other = NamedButton("Choose Another _Folder...");
            other.Click += (_, _) => window.Close(SetupAnswer.OtherFolder);
            buttons.Children.Add(other);
        }
        var no = NamedButton("_Cancel", isCancel: true);
        no.Click += (_, _) => window.Close(SetupAnswer.No);
        buttons.Children.Add(no);
        window.Opened += (_, _) => ok.Focus(NavigationMethod.Tab);
        return await window.ShowDialog<SetupAnswer?>(owner) ?? SetupAnswer.No;
    }

    public async Task<string?> PickFolderAsync(string title) =>
        (await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title })).FirstOrDefault()?.TryGetLocalPath();

    /// <summary>Without its own name, a screen reader would also read the underscore before the access key.</summary>
    private static Button NamedButton(string text, bool isCancel = false)
    {
        var button = new Button { Content = text, IsCancel = isCancel };
        AutomationProperties.SetName(button, text.Replace("_", string.Empty, StringComparison.Ordinal));
        return button;
    }

    /// <summary>
    /// Some Linux window managers leave the keyboard with the window behind. The dialog would look and sound focused, but
    /// the first key press would be lost.
    /// </summary>
    internal static void TakeKeyboard(Window window) => window.Opened += (_, _) => Dispatcher.UIThread.Post(window.Activate, DispatcherPriority.Background);

    private static Window Build(string title, Control content, double width, double height, out StackPanel buttons)
    {
        buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new(0, 12, 0, 0) };
        var panel = new DockPanel { Margin = new(16) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(content);
        var window = new Window { Title = title, Content = panel, Width = width, Height = height, Background = Brushes.Black, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        TakeKeyboard(window);
        return window;
    }

    public async Task<string?> PickFileToOpenAsync(string title) =>
        (await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, FileTypeFilter = [Json] })).FirstOrDefault()?.TryGetLocalPath();

    public async Task<string?> PickFileToSaveAsync(string title, string suggestedName) =>
        (await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = title, SuggestedFileName = suggestedName, DefaultExtension = "json", FileTypeChoices = [Json] }))?.TryGetLocalPath();
}
