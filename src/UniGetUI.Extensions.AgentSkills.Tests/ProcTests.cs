using System.Diagnostics;
using Skills;

namespace UniGetUI.Extensions.AgentSkills.Tests;

public sealed class ProcTests
{
    [UnixShellTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CapturedProcessHonorsDeadlineAfterParentExits(bool cancelByCaller)
    {
        string root = Path.Combine(Path.GetTempPath(), "UniGetUI-Proc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string parentFile = Path.Combine(root, "parent");
        string releaseFile = Path.Combine(root, "release");
        using var testLimit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var caller = new CancellationTokenSource();
        Task<ProcOutput> capture = Task.Run(() =>
        {
            using var context = Sys.Enter(new SysContext { Cancel = caller.Token });
            var proc = Proc.Command("/bin/sh", "-c",
                """printf '%s\n' "$$" > "$1"; (while [ ! -f "$2" ]; do sleep 0.02; done) & exit 0""",
                "proc-tests", parentFile, releaseFile);
            if (!cancelByCaller)
                proc.Timeout(TimeSpan.FromSeconds(2));
            return proc.Output();
        });
        try
        {
            // Do not cancel until the command leader exits, leaving just a pipe-holding child.
            int parentId;
            while (!File.Exists(parentFile) || !int.TryParse(await File.ReadAllTextAsync(parentFile, testLimit.Token), out parentId))
                await Task.Delay(20, testLimit.Token);
            Process? parent = FindProcess(parentId);
            using (parent)
            {
                if (parent is not null)
                    await parent.WaitForExitAsync(testLimit.Token);
            }

            if (cancelByCaller)
            {
                caller.Cancel();
                var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => capture.WaitAsync(testLimit.Token));
                Assert.Equal(caller.Token, error.CancellationToken);
            }
            else
            {
                var error = await Assert.ThrowsAsync<ProcException>(() => capture.WaitAsync(testLimit.Token));
                Assert.Equal(ProcErrorKind.Timeout, error.Kind);
            }
        }
        finally
        {
            await File.WriteAllTextAsync(releaseFile, "");
            try { await capture.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch { /* The assertion above checks the capture's result. */ }
            Directory.Delete(root, recursive: true);
        }
    }

    private static Process? FindProcess(int pid)
    {
        try { return Process.GetProcessById(pid); }
        catch (ArgumentException) { return null; }
    }
}

internal sealed class UnixShellTheoryAttribute : TheoryAttribute
{
    public UnixShellTheoryAttribute()
    {
        if (OperatingSystem.IsWindows() || !File.Exists("/bin/sh"))
            Skip = "Uses the POSIX shell to retain stdout in a background child.";
    }
}
