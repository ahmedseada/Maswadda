using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Application.Validation;
using Microsoft.Win32;

namespace Maswadda.App.Validation;

/// <summary>
/// Routed commands of the Validation feature, handled at window level by <see cref="ValidationPanelHost"/>.
/// </summary>
/// <remarks>
/// The card context menu entry is an element action (ValidationPanelViewModel.ContributeCardActions).
/// WAVE2-MERGE: still to wire through F's action descriptors (B1): the card popover "Run tests", a Quick Open
/// "Run tests…" command, the AI workbench (Coding section).
/// </remarks>
public static class ValidationCommands
{
    /// <summary>Validate a card (parameter: the <see cref="CanvasItemViewModel"/>): runs at once and opens the panel.</summary>
    public static readonly RoutedUICommand RunTests = new("Run tests in sandbox", nameof(RunTests), typeof(ValidationCommands));

    /// <summary>Open the panel on a card's last result (parameter: the card id).</summary>
    public static readonly RoutedUICommand ShowResult = new("Show test results", nameof(ShowResult), typeof(ValidationCommands));

    /// <summary>Open a failure's file at its line (parameter: the <see cref="TestFailure"/>).</summary>
    public static readonly RoutedUICommand OpenFailure = new("Open failure location", nameof(OpenFailure), typeof(ValidationCommands));
}

/// <summary>Adds the command bindings to the main window and stops runs when it closes (a few lines in MainWindow).</summary>
public static class ValidationPanelHost
{
    public static void Attach(Window window, ValidationPanelViewModel viewModel)
    {
        window.CommandBindings.Add(new CommandBinding(ValidationCommands.RunTests, async (_, e) =>
        {
            e.Handled = true;
            if (e.Parameter is CanvasItemViewModel card)
            {
                await viewModel.RunForCardAsync(card);
            }
        }));
        window.CommandBindings.Add(new CommandBinding(ValidationCommands.ShowResult, (_, e) =>
        {
            e.Handled = true;
            if (e.Parameter is Guid id)
            {
                viewModel.ShowResultForCard(id);
            }
        }));
        window.CommandBindings.Add(new CommandBinding(ValidationCommands.OpenFailure, (_, e) =>
        {
            e.Handled = true;
            if (e.Parameter is TestFailure failure)
            {
                viewModel.OpenFailureLocation(failure);
            }
        }));
        window.Closed += (_, _) => viewModel.CancelRun();
        _ = viewModel.InitializeAsync();
    }
}

/// <summary>Opens a failure's file at its line: VS Code (vscode://file URL) when installed, else the default app.</summary>
public static class ValidationEditorLauncher
{
    private static readonly Lazy<bool> VsCodeRegistered = new(() =>
    {
        try
        {
            using RegistryKey? key = Registry.ClassesRoot.OpenSubKey("vscode");
            return key?.GetValue("URL Protocol") is not null;
        }
        catch
        {
            return false;
        }
    });

    public static bool IsVsCodeAvailable => VsCodeRegistered.Value;

    /// <summary>The vscode:// URL for a file and line (no shell parsing involved).</summary>
    public static string VsCodeUrl(string path, int? line)
    {
        string absolute = new Uri(Path.GetFullPath(path)).AbsolutePath; // /C:/x/y%20z.cs
        return "vscode://file" + absolute + (line is > 0 ? $":{line}" : string.Empty);
    }

    /// <summary>Opens a line found in the user's files. A file that Windows would run instead of showing is only pointed at in Explorer.</summary>
    public static Task OpenLineAsync(string path, int? line, IShellLauncherPort? shell, INotificationCenter notifications) =>
        shell is null ? Task.CompletedTask
        : !IsVsCodeAvailable && FileTypeClassifier.RunsWhenOpened(path) ? shell.RevealInExplorerAsync(path)
        : OpenAsync(path, line, preferVsCode: true, shell, notifications);

    public static async Task<bool> OpenAsync(string path, int? line, bool preferVsCode, IShellLauncherPort shell, INotificationCenter notifications)
    {
        if (!await QuickDisk.FileExistsAsync(path))
        {
            notifications.Publish("Open file", $"File not found: {path}", ToastSeverity.Warning, NotificationCategory.Feature);
            return false;
        }

        if (preferVsCode && IsVsCodeAvailable)
        {
            try
            {
                await Task.Run(() => Process.Start(new ProcessStartInfo(VsCodeUrl(path, line)) { UseShellExecute = true })?.Dispose());
                return true;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                // Fall back to the default app below.
            }
        }

        return await shell.OpenInDefaultAppAsync(path);
    }
}
