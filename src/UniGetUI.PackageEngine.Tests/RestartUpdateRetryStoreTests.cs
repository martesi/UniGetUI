using System.Text.Json.Nodes;
using UniGetUI.PackageEngine.Enums;
using UniGetUI.PackageEngine.Interfaces;
using UniGetUI.PackageEngine.Operations;
using UniGetUI.PackageEngine.Operations.LockedFiles;
using UniGetUI.PackageEngine.Serializable;
using UniGetUI.PackageEngine.Tests.Infrastructure.Builders;
using UniGetUI.PackageEngine.Tests.Infrastructure.Fakes;
using UniGetUI.PackageOperations;
using Xunit;

namespace UniGetUI.PackageEngine.Tests;

[Collection(nameof(OperationOrchestrationTestCollection))]
public class RestartUpdateRetryStoreTests
{
    [Theory]
    [InlineData("4", "4", false)]
    [InlineData("4", "5", true)]
    [InlineData("", "5", false)]
    [InlineData("4", "", false)]
    [InlineData("", "", false)]
    public void RequiresKnownBootIdentityChange(string previousId, string currentId, bool expected) =>
        Assert.Equal(expected, RestartUpdateRetryStore.HasRestarted(previousId, currentId));

    [Theory]
    [InlineData(LockingProcessKind.Window, true)]
    [InlineData(LockingProcessKind.Console, false)]
    [InlineData(LockingProcessKind.Unknown, false)]
    [InlineData(LockingProcessKind.Service, false)]
    [InlineData(LockingProcessKind.Explorer, false)]
    [InlineData(LockingProcessKind.Critical, false)]
    public void ProtectedProcessesAreNotOfferedForClose(LockingProcessKind kind, bool closable)
    {
        var process = new LockingProcess(10, 20, "Example program", "example.exe", kind);
        Assert.Equal(closable, process.CanBeClosed);
    }

    [Fact]
    public async Task FailedUpdateNamesOwnersAndOnlyExplicitRetryQueuesAProcessClose()
    {
        var manager = new TestPackageManager();
        string installFolder = Directory.CreateTempSubdirectory("unigetui-locks-test-").FullName;
        manager.TestDetailsHelper.InstallLocationFactory = _ => installFolder;
        var package = new PackageBuilder()
            .WithManager(manager)
            .WithId("Fixture.App")
            .WithVersion("1.0")
            .WithNewVersion("2.0")
            .Build();
        var owner = new LockingProcess(10, 20, "Fixture editor", "editor.exe", LockingProcessKind.Window);
        var service = new LockingProcess(11, 21, "Fixture service", "service.exe", LockingProcessKind.Service);
        var console = new LockingProcess(12, 22, "Fixture console", "console.exe", LockingProcessKind.Console);
        using var operation = new InspectableUpdateOperation(package);
        LockingProcessFinder.FindOverride = folder =>
        {
            Assert.Equal(installFolder, folder);
            return [owner, service, console];
        };
        try
        {
            Assert.Equal(OperationVeredict.Failure, await operation.Evaluate(1));
            Assert.Contains("Fixture editor", operation.Metadata.FailureMessage);
            Assert.Contains("Fixture service", operation.Metadata.FailureMessage);
            Assert.Contains("Fixture console", operation.Metadata.FailureMessage);
            using var configuredKill = new KillProcessOperation("unigetui-test-unused");
            Assert.Empty(operation.Prepare(AbstractOperation.RetryMode.Retry));
            Assert.True(operation.Includes(configuredKill));

            var close = Assert.Single(operation.Prepare(AbstractOperation.RetryMode.Retry_CloseLockingApps));
            Assert.False(operation.Includes(configuredKill));
            Assert.True(operation.Includes(close.Operation));
            Assert.IsType<CloseLockingProcessesOperation>(close.Operation);
            Assert.Contains("Fixture editor", close.Operation.Metadata.Title);
            Assert.DoesNotContain("Fixture service", close.Operation.Metadata.Title);
            Assert.DoesNotContain("Fixture console", close.Operation.Metadata.Title);

            Assert.Equal(OperationVeredict.Success, await operation.Evaluate(0));
            Assert.Empty(operation.LockingProcesses);
            Assert.Empty(operation.Prepare(AbstractOperation.RetryMode.Retry));
            Assert.True(operation.Includes(configuredKill));
        }
        finally
        {
            LockingProcessFinder.FindOverride = null;
            Directory.Delete(installFolder);
        }
    }

    [Fact]
    public async Task DeferredUpdatesRejectRepeatedUnknownOffersAndMatchOnlyAnExactVersion()
    {
        var manager = new TestPackageManager();
        IPackage Offer(string installed, string target) => new PackageBuilder()
            .WithManager(manager)
            .WithId("Fixture.App")
            .WithVersion(installed)
            .WithNewVersion(target)
            .Build();

        var unknown = Offer("1.0", "Latest");
        var laterUnknown = Offer("1.1", "Latest");
        var concrete = Offer("1.0", "2.0");
        var entry = new RestartUpdateRetry(
            Guid.NewGuid(), manager.Id, unknown.Id, unknown.Source.Name,
            RestartUpdateRetry.GetSourceKey(unknown), unknown.NewVersionString, "4", new JsonObject(), false
        );

        Assert.False(entry.Matches(unknown));
        Assert.False(entry.Matches(laterUnknown));
        Assert.True((entry with { Version = "2.0" }).Matches(concrete));
        Assert.False((entry with { Version = "2.0" }).Matches(Offer("1.0", "2.1")));

        using var unknownOperation = new InspectableUpdateOperation(unknown);
        using var concreteOperation = new InspectableUpdateOperation(concrete);
        foreach (var operation in new[] { unknownOperation, concreteOperation })
        {
            Assert.Equal(OperationVeredict.Failure, await operation.Evaluate(1, "[WinError 32] in use"));
            operation.Status = OperationStatus.Failed;
        }

        Assert.False(unknownOperation.CanRetryAfterRestart);
        Assert.True(concreteOperation.CanRetryAfterRestart);
    }

    private sealed class InspectableUpdateOperation(IPackage package)
        : UpdatePackageOperation(package, new InstallOptions())
    {
        public Task<OperationVeredict> Evaluate(int code, params string[] output) =>
            GetProcessVeredict(code, [.. output]);
        public bool Includes(AbstractOperation operation) =>
            ShouldRunPreOperation(new InnerOperation(operation, mustSucceed: true));

        public IReadOnlyList<InnerOperation> Prepare(string mode)
        {
            ApplyRetryAction(mode);
            return GetAttemptPreOperations();
        }
    }
}
