using UniGetUI.Core.Data;
using UniGetUI.Core.Logging;
using UniGetUI.Extensions.Drivers;

namespace UniGetUI.Pages.SettingsPages.GeneralPages;

public sealed partial class DriversPage
{
    private static readonly TimeSpan FailedCheckRetryInterval = TimeSpan.FromHours(1);
    private static CancellationTokenSource? _backgroundScan;
    private static DateTimeOffset? _lastBackgroundFailure;
    private static event Action<DriverScanSnapshot>? BackgroundSnapshotChanged;

    internal static event Action<int>? AvailableCountChanged;

    internal static int AvailableCount { get; private set; }

    private static DriverScanCache DriverCache => new(Path.Combine(CoreData.UniGetUICacheDirectory_Data, "drivers.json"));

    // The caller must dispatch to the WinUI thread, like other extension update checks.
    // This runs the read-only Windows Update search, never an installation.
    internal static async Task CheckForUpdatesInBackgroundAsync()
    {
        if (!IsEnabled || !DriverOperations.Wait(0))
            return;

        using var scan = new CancellationTokenSource();
        _backgroundScan = scan;
        try
        {
            DriverScanCache cache = DriverCache;
            DateTimeOffset now = DateTimeOffset.Now;
            if (cache.Load() is { } snapshot)
            {
                PublishAvailableCount(snapshot.Updates);
                if (IsRecent(snapshot.CheckedAt, now, CacheLifetime))
                    return;
            }
            if (_lastBackgroundFailure is { } failure && IsRecent(failure, now, FailedCheckRetryInterval))
                return;

            IReadOnlyList<DriverUpdate> updates = await Service.ScanAsync(scan.Token);
            if (scan.IsCancellationRequested || !IsEnabled)
                return;

            DriverScanSnapshot current = new(updates, DateTimeOffset.Now);
            cache.Save(current);
            _lastBackgroundFailure = null;
            PublishAvailableCount(updates);
            BackgroundSnapshotChanged?.Invoke(current);
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _lastBackgroundFailure = DateTimeOffset.Now;
            Logger.Warn(ex);
        }
        finally
        {
            _backgroundScan = null;
            DriverOperations.Release();
        }
    }

    internal static void StopBackgroundChecks()
    {
        _backgroundScan?.Cancel();
        _lastBackgroundFailure = null;
        PublishAvailableCount([]);
    }

    private static bool IsRecent(DateTimeOffset checkedAt, DateTimeOffset now, TimeSpan lifetime)
    {
        TimeSpan age = now - checkedAt;
        return age >= TimeSpan.Zero && age < lifetime;
    }

    private static void PublishAvailableCount(IReadOnlyList<DriverUpdate> available)
    {
        int count = IsEnabled
            ? available.DistinctBy(update => update.Id, StringComparer.OrdinalIgnoreCase).Count()
            : 0;
        if (AvailableCount == count)
            return;
        AvailableCount = count;
        AvailableCountChanged?.Invoke(count);
    }

    private void OnBackgroundSnapshotChanged(DriverScanSnapshot snapshot)
    {
        if (!_active || _busy || !IsEnabled || _checkedAt >= snapshot.CheckedAt)
            return;
        ApplyScan(snapshot.Updates, snapshot.CheckedAt);
        Feedback.IsOpen = false;
        RefreshPage();
    }
}
