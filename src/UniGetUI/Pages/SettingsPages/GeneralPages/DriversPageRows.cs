using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using UniGetUI.Core.SettingsEngine;
using UniGetUI.Core.Tools;
using UniGetUI.Extensions.Drivers;
using Windows.ApplicationModel.DataTransfer;

namespace UniGetUI.Pages.SettingsPages.GeneralPages;

public sealed partial class DriversPage
{
    private void RefreshPage()
    {
        if (!_active)
            return;

        Catalog.Visibility = IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        Introduction.Text = IsEnabled
            ? CoreTools.Translate("Find driver updates, including optional updates, offered by Windows Update.")
            : CoreTools.Translate("Enable Drivers in Settings > Extensions to use this page.");
        if (Settings.Get(Settings.K.ProhibitElevation) && IsEnabled)
            Introduction.Text += " " + CoreTools.Translate("Administrator rights are prohibited in UniGetUI's settings, so drivers can be listed but not installed.");
        LastChecked.Text = _checkedAt is { } time && time != DateTimeOffset.MinValue
            ? CoreTools.Translate("Last checked: {0}", time.LocalDateTime.ToString("g"))
            : "";

        _rendering = true;
        try
        {
            UpdateCards.Children.Clear();
            foreach (var row in _rows)
                UpdateCards.Children.Add(CreateCard(row));
        }
        finally
        {
            _rendering = false;
        }
        RefreshControls();
    }

    private void RefreshControls()
    {
        if (!_active)
            return;

        int available = _rows.Count(row => row.CanInstall);
        int selected = _rows.Count(row => row.CanInstall && row.Selected);
        bool canEdit = !_busy && !_confirming;
        CheckUpdates.IsEnabled = canEdit && IsEnabled;
        Working.IsActive = _busy;
        Working.Visibility = _busy ? Visibility.Visible : Visibility.Collapsed;
        SelectUpdates.IsEnabled = canEdit && CanRequestInstall && available > 0;
        SelectUpdates.Content = selected == available && available > 0
            ? CoreTools.Translate("Clear selection")
            : CoreTools.Translate("Select all");
        InstallSelected.IsEnabled = canEdit && CanRequestInstall && selected > 0;
        InstallSelected.Content = selected == 0
            ? CoreTools.Translate("Install selected")
            : CoreTools.Translate("Install selected ({0})", selected);
        Summary.Text = _checked && _rows.Count == 0
            ? CoreTools.Translate("No driver updates are available.")
            : _rows.Count == 0
                ? ""
                : CoreTools.Translate("{0} available · {1} selected", available, selected);
    }

    private Expander CreateCard(DriverRow row)
    {
        DriverUpdate update = row.Update;
        var checkbox = new CheckBox
        {
            Content = Label(update.Title),
            IsChecked = row.CanInstall && row.Selected,
            IsEnabled = row.CanInstall && !_busy && CanRequestInstall,
        };
        AutomationProperties.SetName(checkbox, update.Title);
        checkbox.Checked += (_, _) => UpdateSelection(row, true);
        checkbox.Unchecked += (_, _) => UpdateSelection(row, false);

        string installed = string.IsNullOrWhiteSpace(update.InstalledVersion)
            ? CoreTools.Translate("Installed version unknown")
            : CoreTools.Translate("Installed: {0}", update.InstalledVersion);
        string available = update.DriverDate is { Length: > 0 } date
            ? CoreTools.Translate("New driver dated {0}", date)
            : CoreTools.Translate("New driver");
        var heading = new StackPanel { Spacing = 3, Children = { checkbox, Label(installed + " · " + available) } };
        if (!string.IsNullOrWhiteSpace(update.DeviceName))
            heading.Children.Add(Label(update.DeviceName));
        if (row.Status.Length > 0)
            heading.Children.Add(Label(row.Status));
        else if (!update.EulaAccepted)
            heading.Children.Add(Label(CoreTools.Translate("Its license must be accepted in Windows Update")));

        var details = new StackPanel { Spacing = 6 };
        if (!string.IsNullOrWhiteSpace(update.Description) && !string.Equals(update.Description.Trim(), update.Title.Trim(), StringComparison.Ordinal))
            AddDetail(details, "Description", update.Description);
        AddDetail(details, "Manufacturer", update.Manufacturer);
        AddDetail(details, "Driver provider", update.Provider);
        AddDetail(details, "Model", update.Model);
        AddDetail(details, "Device class", update.DriverClass);
        AddDetail(details, "Installed date", update.InstalledDate);
        if (update.Size > 0)
            AddDetail(details, "Download size", CoreTools.FormatAsSize(update.Size));
        AddDetail(details, "Restart", update.RebootBehavior switch
        {
            DriverRebootBehavior.NeverReboots => CoreTools.Translate("Not needed"),
            DriverRebootBehavior.AlwaysRequiresReboot => CoreTools.Translate("Required after installing"),
            _ => CoreTools.Translate("May be needed after installing"),
        });
        AddDetail(details, "Hardware ID", update.HardwareId, canCopy: true);
        AddDetail(details, "Windows Update ID", update.Id, canCopy: true);
        if (update.Revision > 0)
            AddDetail(details, "Revision", update.Revision.ToString());
        if (Uri.TryCreate(update.SupportUrl, UriKind.Absolute, out Uri? link) && link.Scheme is "https" or "http")
            details.Children.Add(new HyperlinkButton { Content = CoreTools.Translate("More information"), NavigateUri = link });

        if (row.CanInstall)
        {
            var install = new Button { Content = CoreTools.Translate("Install"), IsEnabled = !_busy && CanRequestInstall };
            AutomationProperties.SetName(install, CoreTools.Translate("Install {0}", update.Title));
            install.Click += async (_, _) => await ConfirmAndInstallAsync([row]);
            details.Children.Add(install);
        }

        var card = new Expander
        {
            Header = heading,
            Content = details,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IsExpanded = row.Expanded,
        };
        card.Expanding += (_, _) => row.Expanded = true;
        card.Collapsed += (_, _) => row.Expanded = false;
        AutomationProperties.SetName(card, update.Title);
        return card;
    }

    private void UpdateSelection(DriverRow row, bool value)
    {
        if (_rendering || _busy || _confirming || !row.CanInstall || !CanRequestInstall)
            return;
        row.Selected = value;
        RefreshControls();
    }

    private static TextBlock Label(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private static void AddDetail(StackPanel details, string label, string? value, bool canCopy = false)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;

        var field = Label($"{CoreTools.Translate(label)}: {value}");
        field.IsTextSelectionEnabled = true;
        details.Children.Add(field);
        if (!canCopy)
            return;

        var copy = new Button { Content = CoreTools.Translate("Copy {0}", CoreTools.Translate(label)) };
        copy.Click += (_, _) =>
        {
            var clipboard = new DataPackage();
            clipboard.SetText(value);
            Clipboard.SetContent(clipboard);
        };
        details.Children.Add(copy);
    }
}
