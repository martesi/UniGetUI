using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using UniGetUI.Core.Data;
using UniGetUI.Core.Logging;
using UniGetUI.Core.Tools;
using UniGetUI.PackageEngine.Interfaces;
using UniGetUI.PackageEngine.Serializable;

namespace UniGetUI.PackageEngine.Operations.LockedFiles;

public sealed record RestartUpdateRetry(
    Guid Id,
    string Manager,
    string PackageId,
    string Source,
    string SourceKey,
    string Version,
    string BootId,
    JsonObject Options,
    bool KeepUpdatesPaused
)
{
    public bool Matches(IPackage package) =>
        IsExactTargetVersion(Version)
        && SamePackage(package)
        && string.Equals(SourceKey, GetSourceKey(package), StringComparison.Ordinal)
        && string.Equals(Version, package.NewVersionString, StringComparison.Ordinal);

    // Reuse the shared package-version syntax; a deferred retry also needs a numeric
    // version component so moving aliases such as Latest and Unknown cannot identify it.
    internal static bool IsExactTargetVersion(string? version) =>
        version is not null && CoreTools.IsValidPackageVersion(version) && version.Any(char.IsAsciiDigit);

    internal static string GetSourceKey(IPackage package) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(package.Source.Url.OriginalString)));

    internal bool SamePackage(IPackage package) =>
        string.Equals(Manager, package.Manager.Id, StringComparison.OrdinalIgnoreCase)
        && string.Equals(PackageId, package.Id, StringComparison.Ordinal)
        && string.Equals(Source, package.Source.Name, StringComparison.Ordinal);
}

[JsonSerializable(typeof(List<RestartUpdateRetry>))]
internal sealed partial class RestartUpdateRetryJsonContext : JsonSerializerContext { }

public static class RestartUpdateRetryStore
{
    private const int MaximumEntries = 32;
    private const long MaximumBytes = 1024 * 1024;
    private static readonly object Gate = new();
    private static readonly Lazy<string> CurrentBootId = new(ReadBootId);
    private static JsonTypeInfo<List<RestartUpdateRetry>> EntriesJsonTypeInfo =>
        RestartUpdateRetryJsonContext.Default.ListRestartUpdateRetry;

    private static string FilePath => Path.Join(CoreData.UniGetUIUserConfigurationDirectory, "RetryUpdatesAfterRestart.json");

    public static bool CanDetectRestart => OperatingSystem.IsWindows() && CurrentBootId.Value.Length > 0;

    public static bool IsQueued(IPackage package) =>
        Access(() => Load().Any(entry => entry.SamePackage(package)), false);

    public static bool Queue(UpdatePackageOperation operation)
    {
        if (!operation.CanRetryAfterRestart || !CanDetectRestart)
            return false;

        var package = operation.Package;
        InstallOptions options = operation.Options.Copy();
        // The confirmed retry never carries a process-close request over a reboot.
        options.KillBeforeOperation = [];
        var entry = new RestartUpdateRetry(
            Guid.NewGuid(),
            package.Manager.Id,
            package.Id,
            package.Source.Name,
            RestartUpdateRetry.GetSourceKey(package),
            package.NewVersionString,
            CurrentBootId.Value,
            options.AsJsonNode(),
            operation.KeepUpdatesPaused
        );

        return Access(() =>
        {
            var entries = Load();
            entries.RemoveAll(existing => existing.SamePackage(package));
            if (entries.Count >= MaximumEntries)
                return false;
            entries.Add(entry);
            Save(entries);
            return true;
        }, false);
    }

    public static bool Cancel(IPackage package) => Remove(entry => entry.SamePackage(package));

    public static IReadOnlyList<RestartUpdateRetry> GetDue()
    {
        return Access<IReadOnlyList<RestartUpdateRetry>>(() =>
        {
            var entries = Load();
            if (entries.Count > 0 && !CanDetectRestart)
            {
                Logger.Warn("Windows boot identity is unavailable. Queued updates were kept; retry them manually after restarting Windows.");
                return [];
            }

            return entries.Where(entry =>
                RestartUpdateRetry.IsExactTargetVersion(entry.Version)
                && HasRestarted(entry.BootId, CurrentBootId.Value)
            ).ToArray();
        }, []);
    }

    public static bool Claim(RestartUpdateRetry entry) => Remove(current => current.Id == entry.Id);

    internal static bool HasRestarted(string previousId, string currentId) =>
        previousId.Length > 0 && currentId.Length > 0
        && !string.Equals(previousId, currentId, StringComparison.Ordinal);

    private static bool Remove(Predicate<RestartUpdateRetry> predicate) => Access(() =>
    {
        var entries = Load();
        if (entries.RemoveAll(predicate) == 0)
            return false;
        Save(entries);
        return true;
    }, false);

    private static T Access<T>(Func<T> operation, T fallback)
    {
        lock (Gate)
        {
            try
            {
                return operation();
            }
            catch (Exception ex)
            {
                Logger.Warn("Could not access the update retry queue");
                Logger.Warn(ex);
                return fallback;
            }
        }
    }

    private static List<RestartUpdateRetry> Load()
    {
        var file = new FileInfo(FilePath);
        if (!file.Exists)
            return [];
        if (file.Length > MaximumBytes)
            throw new InvalidDataException("The update retry queue is too large");
        return JsonSerializer.Deserialize(File.ReadAllBytes(file.FullName), EntriesJsonTypeInfo) ?? [];
    }

    private static void Save(List<RestartUpdateRetry> entries)
    {
        string path = FilePath;
        if (entries.Count == 0)
        {
            File.Delete(path);
            return;
        }

        byte[] data = JsonSerializer.SerializeToUtf8Bytes(entries, EntriesJsonTypeInfo);
        if (data.Length > MaximumBytes)
            throw new InvalidDataException("The update retry queue is too large");
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, data);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private static string ReadBootId()
    {
        if (!OperatingSystem.IsWindows())
            return "";
        try
        {
            const string bootCounterPath =
                @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters";
            return Microsoft.Win32.Registry.GetValue(bootCounterPath, "BootId", null) is int counter && counter > 0
                ? counter.ToString(CultureInfo.InvariantCulture)
                : "";
        }
        catch (Exception ex)
        {
            Logger.Warn("Could not read the Windows boot counter for the update retry queue");
            Logger.Warn(ex);
            return "";
        }
    }
}
