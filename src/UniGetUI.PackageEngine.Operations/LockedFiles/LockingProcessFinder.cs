using System.Collections.Concurrent;
using System.Diagnostics;
using UniGetUI.Core.Logging;

namespace UniGetUI.PackageEngine.Operations.LockedFiles;

public static class LockingProcessFinder
{
    internal const int MaxScannedFiles = 4096;
    private const int MaxScanDepth = 12;
    private const int MaxParallelSessions = 8;
    private const int FilesPerSession = 64;
    private static readonly TimeSpan ScanBudget = TimeSpan.FromSeconds(2);

    private static readonly HashSet<string> ScannedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe",
        ".dll",
        ".pyd",
        ".node",
    };

    private static readonly HashSet<string> SharedPackageFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "site-packages",
        "dist-packages",
        "bin",
    };

    internal static Func<string, IReadOnlyList<LockingProcess>>? FindOverride { get; set; }

    public static bool IsAvailable => FindOverride is not null || OperatingSystem.IsWindows();

    public static IReadOnlyList<LockingProcess> FindInFolder(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
            return [];
        if (FindOverride is { } findOverride)
            return findOverride(folder);
        if (!OperatingSystem.IsWindows())
            return [];

        try
        {
            if (!IsScannableFolder(folder))
                return [];

            var files = CollectFiles(folder);
            if (files.Count == 0)
                return [];

            int currentProcessId = Environment.ProcessId;
            var stopwatch = Stopwatch.StartNew();
            int skippedFiles = 0;
            var found = new ConcurrentBag<LockingProcess>();
            var chunks = files
                .OrderBy(file => Path.GetExtension(file).Equals(".exe", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .Chunk(FilesPerSession);
            Parallel.ForEach(
                Partitioner.Create(chunks, EnumerablePartitionerOptions.NoBuffering),
                new ParallelOptions { MaxDegreeOfParallelism = MaxParallelSessions },
                chunk =>
                {
                    if (stopwatch.Elapsed >= ScanBudget)
                    {
                        Interlocked.Add(ref skippedFiles, chunk.Length);
                        return;
                    }
                    if (OperatingSystem.IsWindows())
                    {
                        foreach (var process in RestartManager.FindProcessesUsing(chunk))
                            found.Add(process);
                    }
                });
            if (skippedFiles > 0)
                Logger.Warn($"Stopped looking for the programs using \"{folder}\" after {ScanBudget.TotalSeconds} seconds; {skippedFiles} of {files.Count} files were not checked");

            return found
                .Where(process => process.ProcessId != currentProcessId)
                .GroupBy(process => process.ProcessId)
                .Select(group => group.First())
                .OrderBy(process => process.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex)
        {
            Logger.Warn($"Could not find which programs are using the files in \"{folder}\"");
            Logger.Warn(ex);
            return [];
        }
    }

    public static IReadOnlyList<LockingProcess> Close(
        IReadOnlyList<LockingProcess> processes,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (OperatingSystem.IsWindows())
        {
            var windowed = processes.Where(process =>
                process.CanBeClosed
                && process.ProcessId != Environment.ProcessId
                && HasSameRunningIdentity(process) is true
            ).ToArray();

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                RestartManager.Shutdown(windowed);
            }
            catch (Exception ex)
            {
                Logger.Warn("Could not ask the programs using the package's files to close");
                Logger.Warn(ex);
            }
        }

        return processes.Where(process => HasSameRunningIdentity(process) is not false).ToArray();
    }

    private static bool? HasSameRunningIdentity(LockingProcess locking)
    {
        try
        {
            using var process = Process.GetProcessById(locking.ProcessId);
            return !process.HasExited && process.StartTime.ToFileTime() == locking.StartTime;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch
        {
            // Treat unknown identity as still running, but never ask it to close.
            return null;
        }
    }

    internal static bool IsScannableFolder(string folder)
    {
        string fullPath;
        try
        {
            fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        }
        catch
        {
            return false;
        }

        if (!Directory.Exists(fullPath) || (File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0)
            return false;

        string? root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root) || PathsEqual(Path.TrimEndingDirectorySeparator(root), fullPath))
            return false;

        if (SharedPackageFolderNames.Contains(Path.GetFileName(fullPath)))
            return false;

        if (IsVcpkgTripletFolder(fullPath))
            return false;

        string dotnetTools = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet", "tools");
        if (PathsEqual(Path.TrimEndingDirectorySeparator(dotnetTools), fullPath))
            return false;

        return !BroadFolders().Any(broad => IsSameOrInside(broad, fullPath));
    }

    private static IEnumerable<string> BroadFolders()
    {
        Environment.SpecialFolder[] specialFolders =
        [
            Environment.SpecialFolder.Windows,
            Environment.SpecialFolder.System,
            Environment.SpecialFolder.SystemX86,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.CommonProgramFiles,
            Environment.SpecialFolder.CommonProgramFilesX86,
            Environment.SpecialFolder.CommonApplicationData,
            Environment.SpecialFolder.UserProfile,
            Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolder.Desktop,
            Environment.SpecialFolder.MyDocuments,
        ];

        foreach (var specialFolder in specialFolders)
        {
            string path = Environment.GetFolderPath(specialFolder);
            if (path.Length > 0)
                yield return path;
        }

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (localAppData.Length > 0)
        {
            yield return Path.Join(localAppData, "Programs");
            yield return Path.Join(localAppData, "Microsoft", "WinGet", "Packages");
        }

        if (Environment.GetEnvironmentVariable("ProgramW6432") is { Length: > 0 } programFiles64)
            yield return programFiles64;

        yield return Path.GetTempPath();
    }

    private static bool IsVcpkgTripletFolder(string folder)
    {
        var parent = Directory.GetParent(folder);
        return parent is { Name: "installed", Parent: { } root }
            && File.Exists(Path.Join(root.FullName, ".vcpkg-root"));
    }

    private static bool IsSameOrInside(string path, string folder)
    {
        string normalized;
        try
        {
            normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch
        {
            return false;
        }

        return PathsEqual(normalized, folder)
            || normalized.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static bool PathsEqual(string first, string second)
        => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    private static List<string> CollectFiles(string folder)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Offline,
            MaxRecursionDepth = MaxScanDepth,
        };

        var files = new List<string>();
        foreach (var file in Directory.EnumerateFiles(folder, "*", options))
        {
            if (!ScannedExtensions.Contains(Path.GetExtension(file)))
                continue;
            files.Add(file);
            if (files.Count >= MaxScannedFiles)
                break;
        }
        return files;
    }
}
