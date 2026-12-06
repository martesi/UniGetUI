using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using UniGetUI.Core.Data;
using UniGetUI.Core.Logging;
using UniGetUI.Core.SettingsEngine;
using UniGetUI.Core.Tools;
using UniGetUI.Extensions.Drivers;

namespace UniGetUI.Pages.SettingsPages.GeneralPages;

public sealed partial class DriversPage : Page, ISettingsPage
{
    private static readonly SemaphoreSlim DriverOperations = new(1, 1);
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromHours(12);
    private static readonly DriverUpdateService Service = new(new PowerShellDriverScriptRunner(
        () => new DriversElevation(
            CoreTools.IsAdministrator(),
            Settings.Get(Settings.K.ProhibitElevation),
            CoreData.ElevatorPath,
            CoreData.ElevatorArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries),
            CoreTools.PrepareForegroundForElevation
        )
    ));

    private readonly DriverScanCache _cache = DriverCache;
    private List<DriverRow> _rows = [];
    private CancellationTokenSource? _scan;
    private bool _active;
    private bool _busy;
    private bool _checked;
    private bool _confirming;
    private bool _rendering;
    private DateTimeOffset? _checkedAt;

    public bool CanGoBack => true;
    public string ShortTitle => CoreTools.Translate("Drivers");

    public event EventHandler? RestartRequired
    {
        add { }
        remove { }
    }

    public event EventHandler<Type>? NavigationRequested
    {
        add { }
        remove { }
    }

    public DriversPage()
    {
        InitializeComponent();
        OpenWindowsUpdate.Content = CoreTools.Translate("Open Windows Update");
        CheckUpdates.Content = CoreTools.Translate("Check for driver updates");
        RestartNotice.Title = CoreTools.Translate("Restart required");
        RestartNotice.Message = CoreTools.Translate("Restart your computer to finish installing the drivers.");
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private static bool IsEnabled => DriverUpdateService.IsSupported && Settings.Get(Settings.K.EnableDrivers);

    private bool HasFreshSnapshot => _checkedAt is { } time && IsRecent(time, DateTimeOffset.Now, CacheLifetime);

    private bool CanRequestInstall => IsEnabled && HasFreshSnapshot && !Settings.Get(Settings.K.ProhibitElevation);

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _active = true;
        BackgroundSnapshotChanged -= OnBackgroundSnapshotChanged;
        BackgroundSnapshotChanged += OnBackgroundSnapshotChanged;
        if (IsEnabled && !_busy && _checkedAt is null && _cache.Load() is { } snapshot)
            ApplyScan(snapshot.Updates, snapshot.CheckedAt);
        RefreshPage();
        if (IsEnabled && !_busy && !HasFreshSnapshot)
            await ScanAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _active = false;
        BackgroundSnapshotChanged -= OnBackgroundSnapshotChanged;
        _scan?.Cancel();
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e) => await ScanAsync();

    private void OpenWindowsUpdate_Click(object sender, RoutedEventArgs e) =>
        CoreTools.Launch("ms-settings:windowsupdate-optionalupdates");

    private void SelectUpdates_Click(object sender, RoutedEventArgs e)
    {
        bool select = _rows.Any(row => row.CanInstall && !row.Selected);
        foreach (var row in _rows.Where(row => row.CanInstall))
            row.Selected = select;
        RefreshPage();
    }

    private async void InstallSelected_Click(object sender, RoutedEventArgs e) =>
        await ConfirmAndInstallAsync([.. _rows.Where(row => row.CanInstall && row.Selected)]);

    private async Task ScanAsync()
    {
        if (!_active || _confirming || _busy || !IsEnabled)
            return;

        if (!DriverOperations.Wait(0))
        {
            ShowNotice(CoreTools.Translate("Another driver operation is in progress. Try again when it finishes."), InfoBarSeverity.Informational);
            return;
        }

        using CancellationTokenSource scan = new();
        _scan = scan;
        _busy = true;
        Feedback.IsOpen = false;
        try
        {
            RefreshPage();
            IReadOnlyList<DriverUpdate> updates = await Service.ScanAsync(scan.Token);
            if (scan.IsCancellationRequested || !IsEnabled)
                return;
            DateTimeOffset now = DateTimeOffset.Now;
            ApplyScan(updates, now);
            _cache.Save(new DriverScanSnapshot(updates, now));
            PublishAvailableCount(updates);
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested)
        {
        }
        catch (DriversException ex)
        {
            ShowNotice(Describe(ex), InfoBarSeverity.Error);
        }
        catch (Exception ex)
        {
            Logger.Error(ex);
            ShowNotice(CoreTools.Translate("Windows Update failed: {0}", ex.Message), InfoBarSeverity.Error);
        }
        finally
        {
            _scan = null;
            _busy = false;
            DriverOperations.Release();
            RefreshPage();
        }
    }

    private async Task ConfirmAndInstallAsync(IReadOnlyList<DriverRow> rows)
    {
        if (rows.Count == 0 || !_active || _busy || _confirming || !CanRequestInstall || XamlRoot is null)
            return;

        _confirming = true;
        RefreshControls();
        bool confirmed = false;
        try
        {
            var confirmation = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = CoreTools.Translate("Install selected drivers?"),
                Content = new ScrollViewer
                {
                    MaxHeight = 360,
                    Content = Label(
                        CoreTools.Translate("Windows Update will install these drivers and may require a restart.")
                        + "\n\n" + string.Join("\n", rows.Select(row => row.Update.Title))
                    ),
                },
                PrimaryButtonText = CoreTools.Translate("Install"),
                CloseButtonText = CoreTools.Translate("Cancel"),
                DefaultButton = ContentDialogButton.Close,
            };
            confirmed = await confirmation.ShowAsync() == ContentDialogResult.Primary;
        }
        catch (Exception ex)
        {
            Logger.Error(ex);
            ShowNotice(CoreTools.Translate("The confirmation dialog could not be opened."), InfoBarSeverity.Error);
        }
        finally
        {
            _confirming = false;
            RefreshControls();
        }

        if (!confirmed || !_active || !CanRequestInstall)
            return;
        await InstallAsync(rows);
    }

    private async Task InstallAsync(IReadOnlyList<DriverRow> rows)
    {
        if (!DriverOperations.Wait(0))
        {
            ShowNotice(CoreTools.Translate("Another driver operation is in progress. Try again when it finishes."), InfoBarSeverity.Informational);
            return;
        }

        _busy = true;
        Feedback.IsOpen = false;
        foreach (var row in rows)
            row.Status = CoreTools.Translate("Installing...");
        try
        {
            RefreshPage();
            DriverInstallReport report = await Service.InstallAsync([.. rows.Select(row => row.Update.Id)]);
            var results = report.Results
                .GroupBy(result => result.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Last(), StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                if (!results.TryGetValue(row.Update.Id, out var result))
                {
                    row.MarkUnknown();
                    continue;
                }

                row.Installed = result.Succeeded;
                row.Selected = false;
                row.Status = ResultText(result);
            }

            RestartNotice.IsOpen |= report.RebootRequired;
            SaveAfterInstall(rows.Any(row => row.Unknown));
        }
        catch (DriversException ex) when (ex.Kind is DriversErrorKind.ElevationCancelled
            or DriversErrorKind.ElevationProhibited or DriversErrorKind.NoElevator or DriversErrorKind.NotSupported)
        {
            foreach (var row in rows)
                row.Status = "";
            ShowNotice(Describe(ex), InfoBarSeverity.Warning);
        }
        catch (Exception ex)
        {
            Logger.Error(ex);
            foreach (var row in rows)
                row.MarkUnknown();
            SaveAfterInstall(needsScan: true);
            ShowNotice(CoreTools.Translate("The installation result is unknown. Check Windows Update before trying again."), InfoBarSeverity.Error);
        }
        finally
        {
            _busy = false;
            DriverOperations.Release();
            RefreshPage();
        }
    }

    private void SaveAfterInstall(bool needsScan)
    {
        // Cache only the updates still offered before installation. If any outcome is unknown,
        // require a new Windows Update scan before offering another install, even after re-opening.
        DateTimeOffset time = needsScan ? DateTimeOffset.MinValue : _checkedAt ?? DateTimeOffset.MinValue;
        _checkedAt = time;
        DriverUpdate[] remaining = [.. _rows.Where(row => !row.Installed).Select(row => row.Update)];
        _cache.Save(new DriverScanSnapshot(remaining, time));
        PublishAvailableCount(remaining);
    }

    private void ApplyScan(IReadOnlyList<DriverUpdate> updates, DateTimeOffset time)
    {
        var previous = _rows.ToDictionary(row => row.Update.Id, StringComparer.OrdinalIgnoreCase);
        var next = new List<DriverRow>();
        foreach (var update in updates.DistinctBy(update => update.Id, StringComparer.OrdinalIgnoreCase))
        {
            previous.Remove(update.Id, out var row);
            if (row is null || row.Installed || row.Update.Revision != update.Revision)
                next.Add(new DriverRow(update) { Selected = row?.Selected ?? true });
            else
            {
                row.Update = update;
                if (row.Unknown)
                    row.Status = "";
                row.Unknown = false;
                next.Add(row);
            }
        }
        next.AddRange(previous.Values.Where(row => row.Installed));
        _rows = [.. next.OrderBy(row => row.Update.DriverClass).ThenBy(row => row.Update.Title)];
        _checked = true;
        _checkedAt = time;
    }

    private void ShowNotice(string message, InfoBarSeverity severity)
    {
        Feedback.Title = CoreTools.Translate("Windows Update");
        Feedback.Message = message;
        Feedback.Severity = severity;
        Feedback.IsOpen = true;
    }

    private static string ResultText(DriverInstallResult result) => result.ResultCode switch
    {
        _ when result.Succeeded && result.RebootRequired => CoreTools.Translate("Restart required"),
        _ when result.Succeeded => CoreTools.Translate("Installed"),
        DriverInstallResultCode.RequiresLicense => CoreTools.Translate("Its license must be accepted in Windows Update"),
        DriverInstallResultCode.NotFound => CoreTools.Translate("No longer offered by Windows Update"),
        DriverInstallResultCode.Aborted => CoreTools.Translate("Cancelled"),
        DriverInstallResultCode.DownloadFailed => CoreTools.Translate("Download failed ({0})", $"0x{result.HResult:X8}"),
        _ => CoreTools.Translate("Installation failed ({0})", $"0x{result.HResult:X8}"),
    };

    private static string Describe(DriversException ex) => ex.Kind switch
    {
        DriversErrorKind.Offline => CoreTools.Translate("Windows Update could not be reached. Check your internet connection and try again."),
        DriversErrorKind.DisabledByPolicy => CoreTools.Translate("Windows Update is managed by your organization, and does not let this computer look for drivers."),
        DriversErrorKind.ServiceUnavailable => CoreTools.Translate("The Windows Update service is not running."),
        DriversErrorKind.AccessDenied => CoreTools.Translate("Windows Update refused the request because administrator rights are missing."),
        DriversErrorKind.ElevationProhibited => CoreTools.Translate("Installing drivers requires administrator rights, which are prohibited in UniGetUI's settings."),
        DriversErrorKind.ElevationCancelled => CoreTools.Translate("The administrator prompt was cancelled, so no driver was installed."),
        DriversErrorKind.NoElevator => CoreTools.Translate("UniGetUI could not find its elevator to ask for administrator rights."),
        DriversErrorKind.NotSupported => CoreTools.Translate("Driver updates are only available on Windows."),
        DriversErrorKind.UnreadableOutput => CoreTools.Translate("Windows Update did not return a result UniGetUI could read. The UniGetUI log has the details."),
        _ => CoreTools.Translate("Windows Update failed: {0}", ex.Message),
    };

    private sealed class DriverRow(DriverUpdate update)
    {
        public DriverUpdate Update { get; set; } = update;
        public bool Selected { get; set; } = true;
        public bool Installed { get; set; }
        public bool Unknown { get; set; }
        public bool Expanded { get; set; }
        public string Status { get; set; } = "";
        public bool CanInstall => !Installed && !Unknown && Update.EulaAccepted;

        public void MarkUnknown()
        {
            Unknown = true;
            Selected = false;
            Status = CoreTools.Translate("Result unknown");
        }
    }
}
