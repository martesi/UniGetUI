using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using UniGetUI.Core.Logging;
using UniGetUI.Core.Tools;
using UniGetUI.PackageEngine.Serializable;

namespace UniGetUI.Interface.Dialogs;

public sealed partial class InstallOptionsPage
{
    private void InitializePythonOptions()
    {
        if (!Package.Manager.Capabilities.SupportsCustomPythonInterpreters)
            return;

        PythonOptionsPanel.Visibility = Visibility.Visible;
        AutomationProperties.SetName(PythonInterpreterCombo, CoreTools.Translate("Python interpreter"));
        AutomationProperties.SetName(PythonSourceCombo, CoreTools.Translate("Python source"));
        AutomationProperties.SetName(PythonNoDownloads, CoreTools.Translate("Do not download Python interpreters"));
        string request = Options.Uv_PythonRequest;
        string source = Options.Uv_ManagedPython;
        bool noDownloads = Options.Uv_NoPythonDownloads;
        if (!Options.Uv_PythonOptionsChosen &&
            Package.Manager.OperationHelper.GetLastUsedPythonOptions(Package) is { } recorded)
        {
            if (request.Length == 0)
                request = recorded.Request ?? "";
            if (source.Length == 0 && recorded.ManagedPython is bool managed)
                source = managed ? "true" : "false";
            noDownloads |= recorded.NoPythonDownloads;
        }

        PythonInterpreterCombo.Items.Add(PythonChoice("Default", ""));
        if (request.Length > 0)
            PythonInterpreterCombo.Items.Add(new ComboBoxItem { Content = request, Tag = request });
        PythonInterpreterCombo.SelectedIndex = request.Length == 0 ? 0 : 1;

        PythonSourceCombo.Items.Add(PythonChoice("Default", ""));
        PythonSourceCombo.Items.Add(PythonChoice("uv-managed Python", "true"));
        PythonSourceCombo.Items.Add(PythonChoice("system Python", "false"));
        PythonSourceCombo.SelectedIndex = source switch { "true" => 1, "false" => 2, _ => 0 };
        PythonNoDownloads.IsChecked = noDownloads;

        PythonInterpreterCombo.SelectionChanged += (_, _) => _ = GenerateCommand();
        PythonSourceCombo.SelectionChanged += (_, _) => _ = GenerateCommand();
        PythonNoDownloads.Checked += (_, _) => _ = GenerateCommand();
        PythonNoDownloads.Unchecked += (_, _) => _ = GenerateCommand();
        _ = LoadPythonInterpretersAsync();
    }

    private async Task LoadPythonInterpretersAsync()
    {
        try
        {
            var interpreters = await Task.Run(Package.Manager.OperationHelper.ListPythonInterpreters);
            var choices = PythonInterpreterCombo.Items.OfType<ComboBoxItem>()
                .ToDictionary(item => (string)item.Tag, StringComparer.Ordinal);
            foreach (var choice in interpreters)
            {
                if (choices.TryGetValue(choice.Request, out var existing))
                {
                    if (choice.Request.Length > 0)
                        existing.Content = choice.DisplayName;
                    continue;
                }
                var item = new ComboBoxItem { Content = choice.DisplayName, Tag = choice.Request };
                choices.Add(choice.Request, item);
                PythonInterpreterCombo.Items.Add(item);
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"Could not list Python interpreters: {ex.Message}");
        }
    }

    private void ReadPythonOptions(InstallOptions options)
    {
        if (!Package.Manager.Capabilities.SupportsCustomPythonInterpreters)
            return;

        options.Uv_PythonRequest = (PythonInterpreterCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        options.Uv_ManagedPython = (PythonSourceCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        options.Uv_NoPythonDownloads = PythonNoDownloads.IsChecked == true;
        options.Uv_PythonOptionsChosen = true;
    }

    private static ComboBoxItem PythonChoice(string label, string request) =>
        new() { Content = CoreTools.Translate(label), Tag = request };
}
