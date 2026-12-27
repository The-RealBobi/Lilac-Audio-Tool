using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Level5.AudioTool.Core.Cri;
using Avalonia;

namespace Level5.AudioTool.Gui;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--cri")
        {
            try
            {
                string root = MainWindow.ResolveAudioRoot();
                string data = MainWindow.ResolveDataRoot();
                Console.WriteLine(CriCommands.Run(args[1..], root, data));
                return 0;
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine(exception.Message);
                return 1;
            }
        }

        string? bank = args.FirstOrDefault(FileAssociations.IsBankPath);
        using var relay = new BankActivationRelay(MainWindow.ResolveDataRoot());
        if (!relay.TryAcquire())
        {
            if (relay.Forward(bank is null ? null : Path.GetFullPath(bank)))
                return 0;

            // The original instance may have exited during the handoff.
            if (!relay.TryAcquire())
                return 1;
        }

        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
        return BuildAvaloniaApp(relay).StartWithClassicDesktopLifetime(args);
    }

    private static AppBuilder BuildAvaloniaApp(BankActivationRelay relay)
    {
        return AppBuilder.Configure(() => new App { ActivationRelay = relay })
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
    }
}
