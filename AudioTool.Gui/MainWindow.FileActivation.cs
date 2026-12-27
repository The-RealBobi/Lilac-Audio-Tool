using System;
using System.ComponentModel;
using System.IO;
using System.Security;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Media;

namespace Level5.AudioTool.Gui;

public sealed partial class MainWindow
{
    private Task bankActivation = Task.CompletedTask;
    private readonly Task associationRegistration;
    private bool isBankActivationClosed;

    internal Task OpenAssociatedBankAsync(string path)
    {
        bankActivation = LoadAssociatedBankAsync(bankActivation, path);
        return bankActivation;
    }

    internal void ActivateFromFileManager()
    {
        if (isBankActivationClosed)
            return;
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    private async Task LoadAssociatedBankAsync(Task previous, string path)
    {
        await previous;
        while (!isBankActivationClosed && (_busy || _publishing || _confirmingClose))
            await Task.Delay(50);
        if (isBankActivationClosed)
            return;

        try
        {
            if (!FileAssociations.IsBankPath(path) || !File.Exists(path))
                return;
            ActivateFromFileManager();
            await LoadBankPairAsync(Path.GetFullPath(path));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowStatus(Local("Could not open the bank. See the log.", "No se pudo abrir el banco. Consulta el registro."));
            AppendLog(exception.Message);
        }
    }

    private async Task RegisterFileAssociationsAsync()
    {
        try
        {
            await Task.Run(FileAssociations.Register);
        }
        catch (Exception exception) when (IsAssociationError(exception))
        {
            AppendLog(exception.Message);
        }
    }

    private void AddAssociationSettings(StackPanel content, Window dialog)
    {
        if (!FileAssociations.CanConfigure)
            return;

        var button = new Button
        {
            Content = OperatingSystem.IsWindows()
                ? Local("Default app for ACB/AWB…", "Aplicación predeterminada para ACB/AWB…")
                : Local("Make Lilac the default for ACB/AWB", "Usar Lilac por defecto para ACB/AWB")
        };
        var result = new TextBlock { IsVisible = false, TextWrapping = TextWrapping.Wrap };
        content.Children.Add(button);
        content.Children.Add(result);
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            result.IsVisible = false;
            try
            {
                await associationRegistration;
                await Task.Run(FileAssociations.SetDefault);
                if (!OperatingSystem.IsWindows())
                    SetResult(Local("Lilac is the default for ACB and AWB.", "Lilac es la aplicación predeterminada para ACB y AWB."));
            }
            catch (FileAssociations.DefaultAssociationException exception)
            {
                AppendLog(exception.Message);
                string failed = string.Join(", ", exception.FailedExtensions);
                SetResult(Local($"Could not set Lilac as the default for {failed}.",
                    $"No se pudo usar Lilac por defecto para {failed}."));
            }
            catch (Exception exception) when (IsAssociationError(exception))
            {
                AppendLog(exception.Message);
                SetResult(Local("Could not set file associations. See the log.", "No se pudieron configurar las asociaciones. Consulta el registro."));
            }
            finally
            {
                button.IsEnabled = true;
            }
        };

        void SetResult(string text)
        {
            if (!dialog.IsVisible)
                return;
            result.Text = text;
            result.IsVisible = true;
        }
    }

    private static bool IsAssociationError(Exception exception) => exception is IOException or UnauthorizedAccessException or
        Win32Exception or SecurityException or InvalidOperationException;
}
