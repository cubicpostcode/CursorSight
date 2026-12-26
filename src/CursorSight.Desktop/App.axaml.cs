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

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using CursorSight.Core.Diagnostics;
using CursorSight.Core.Engine;
using CursorSight.Core.Inspection;
using CursorSight.Core.Settings;
using CursorSight.Desktop.ViewModels;
using CursorSight.Desktop.Views;

namespace CursorSight.Desktop;

/// <summary>Builds the object graph once, by hand: platform services, engine, view model, windows.</summary>
public sealed class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) Start(desktop);
        base.OnFrameworkInitializationCompleted();
    }

    private void Start(IClassicDesktopStyleApplicationLifetime desktop)
    {
        // A failed button press must never close an accessibility tool.
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            ErrorLog.Write(e.Exception);
            e.Handled = e.Exception is not OutOfMemoryException;
        };

        SettingsStore store = Program.Store;
        bool firstStart = !File.Exists(store.FilePath);
        var engine = new CursorSightEngine(PlatformFactory.Create(), store.Load(), s => store.Save(s), new OcrEngine());
        var window = new MainWindow();
        var model = new MainViewModel(engine, store, new DesktopDialogs(window));
        window.DataContext = model;
        var overlay = new OverlayController(engine);
        var closing = new CancellationTokenSource();

        model.ExitRequested += window.Close;
        model.ShowRequested += window.ShowAndActivate;
        model.HideRequested += window.Hide;
        model.OpenMenuRequested += window.OpenFirstMenu;
        model.SettingsChanged += overlay.Apply;

        TrayIcon? tray = CreateTray(model, window);
        window.Opened += (_, _) =>
        {
            overlay.Apply();
            if (firstStart) _ = model.Vision.WelcomeAsync();
        };
        desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
        desktop.MainWindow = window;
        desktop.Exit += (_, _) =>
        {
            closing.Cancel();
            model.Vision.Dispose();
            tray?.Dispose();
            engine.Dispose();
        };

        engine.Platform.Shortcuts?.Register();
        model.ShortcutsRegistered();
        engine.Start();
        _ = model.Vision.WarmUpQuietlyAsync();
        _ = Program.ListenForOtherInstancesAsync(() => Dispatcher.UIThread.Post(window.ShowAndActivate), closing.Token);
    }

    private static TrayIcon? CreateTray(MainViewModel model, MainWindow window)
    {
        try
        {
            NativeMenuItem Item(string text, Action action)
            {
                var item = new NativeMenuItem(text);
                item.Click += (_, _) => action();
                return item;
            }
            var menu = new NativeMenu();
            menu.Items.Add(Item("Open Window", window.ShowAndActivate));
            menu.Items.Add(Item("Pause or Resume Tracking", model.Engine.TogglePause));
            menu.Items.Add(Item("Describe Under Pointer", () => model.Engine.DescribeHere()));
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(Item("Exit", window.Close));
            var tray = new TrayIcon
            {
                ToolTipText = "CursorSight",
                Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://CursorSight/Assets/CursorSight.ico"))),
                Menu = menu,
                IsVisible = true
            };
            tray.Clicked += (_, _) => window.ShowAndActivate();
            return tray;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or IOException)
        {
            // Some desktops have no tray; everything is also in the main window.
            ErrorLog.Write(ex);
            return null;
        }
    }
}
