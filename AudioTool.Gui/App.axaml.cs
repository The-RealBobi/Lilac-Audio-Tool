using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Platform.Storage;

namespace Level5.AudioTool.Gui;

public sealed partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            string? startupBank = desktop.Args?.FirstOrDefault(FileAssociations.IsBankPath);
            var window = new MainWindow(restorePreviousBank: startupBank is null);
            desktop.MainWindow = window;
            if (startupBank is not null)
                window.Opened += async (_, _) => await window.OpenAssociatedBankAsync(startupBank);

            if (this.TryGetFeature<IActivatableLifetime>() is { } activation)
            {
                activation.Activated += OpenFile;
                window.Closed += (_, _) => activation.Activated -= OpenFile;
            }

            async void OpenFile(object? sender, ActivatedEventArgs args)
            {
                if (args is not FileActivatedEventArgs files)
                    return;
                string? path = files.Files.Select(file => file.TryGetLocalPath())
                    .FirstOrDefault(FileAssociations.IsBankPath);
                if (path is not null)
                    await window.OpenAssociatedBankAsync(path);
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
