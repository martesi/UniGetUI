#if WINDOWS
using System.Collections.Concurrent;
using System.Diagnostics;
using Devolutions.Pinget.Core;
using UniGetUI.Core.Data;
using UniGetUI.Core.SettingsEngine;
using UniGetUI.PackageEngine.Classes.Manager;
using UniGetUI.PackageEngine.Enums;
using UniGetUI.PackageEngine.Interfaces;
using UniGetUI.PackageEngine.Managers.WingetManager;
using UniGetUI.PackageEngine.ManagerClasses.Classes;
using UniGetUI.PackageEngine.PackageClasses;
using UniGetUI.PackageEngine.Serializable;
using UniGetUI.PackageEngine.Tests.Infrastructure.Assertions;
using UniGetUI.PackageEngine.Tests.Infrastructure.Builders;
using UniGetUI.PackageEngine.Tests.Infrastructure.Fakes;
using UniGetUI.PackageEngine.PackageLoader;

namespace UniGetUI.PackageEngine.Tests;

[CollectionDefinition("WinGet manager tests", DisableParallelization = true)]
public sealed class WinGetManagerTestCollection
{
    public const string Name = "WinGet manager tests";
}

[Collection(WinGetManagerTestCollection.Name)]
public sealed class WinGetManagerTests : IDisposable
{
    // Issue #3889: WinGet reports an installed version outside every range its manifests map as
    // "< X" or "> X", and orders it by X first, then "< X" < "X" < "> X".
    [Theory]
    [InlineData("< 3.15.2", "3.15.2", -1)]
    [InlineData("3.15.2", "< 3.15.2", 1)]
    [InlineData("> 3.15.2", "3.15.2", 1)]
    [InlineData("3.15.2", "> 3.15.2", -1)]
    [InlineData("< 3.15.2", "> 3.15.2", -1)]
    [InlineData("< 3.15.2", "< 3.15.2", 0)]
    [InlineData("< 3.15.2", "3.16.0", -1)]
    [InlineData("> 3.15.2", "3.14.0", 1)]
    [InlineData("< 12.11.0.7065", "12.11.0.7065", -1)]
    [InlineData("1.2.3", "1.2.4", -1)]
    public void CompareVersionsOrdersApproximateVersionsAsWinGetDoes(string a, string b, int expected)
    {
        var comparison = new WinGet().CompareVersions(a, b);

        Assert.NotNull(comparison);
        Assert.Equal(expected, Math.Sign(comparison.Value));
    }

    [Fact]
    public async Task UpdateFromAnApproximateInstalledVersionToItsBaseVersionIsListed()
    {
        var manager = new WinGet();
        var installed = new InstalledPackagesLoader([manager]);
        _ = new DiscoverablePackagesLoader([manager]);
        var loader = new TestUpgradablePackagesLoader([manager]);
        await installed.AddForeign(
            new PackageBuilder()
                .WithManager(manager)
                .WithId("Python.Launcher")
                .WithVersion("< 3.15.2")
                .Build()
        );
        var update = new PackageBuilder()
            .WithManager(manager)
            .WithId("Python.Launcher")
            .WithVersion("< 3.15.2")
            .WithNewVersion("3.15.2")
            .Build();

        Assert.True(await loader.EvaluatePackageAsync(update));
    }

    private readonly string _testRoot = Path.Combine(
        AppContext.BaseDirectory,
        "WinGetManagerTests",
        Guid.NewGuid().ToString("N")
    );

    public WinGetManagerTests()
    {
        Directory.CreateDirectory(_testRoot);
        CoreData.TEST_DataDirectoryOverride = Path.Combine(_testRoot, "Data");
        SetNoPackagesHaveBeenLoaded(false);
        Settings.Set(Settings.K.EnableProxy, false);
        Settings.Set(Settings.K.EnableProxyAuth, false);
        Settings.SetValue(Settings.K.ProxyURL, "");
        Settings.SetValue(Settings.K.WinGetCliToolPreference, "");
        Settings.SetValue(Settings.K.WinGetComApiPolicy, "");
    }

    public void Dispose()
    {
        SetNoPackagesHaveBeenLoaded(false);
        NativePackageHandler.Clear();
        WinGetHelper.Instance = null!;
        CoreData.TEST_DataDirectoryOverride = null;
        if (Directory.Exists(_testRoot))
        {
            Directory.Delete(_testRoot, recursive: true);
        }
    }

    [Fact]
    public void ReinstallBeforeUpdateIsDisabledUntilTargetCanBeValidated()
    {
        Assert.False(new WinGet().Capabilities.CanReinstallOnUpdate);
    }

    [Fact]
    public void GetProxyArgumentReturnsEmptyStringWhenProxyIsDisabled()
    {
        Settings.Set(Settings.K.EnableProxy, false);
        Settings.SetValue(Settings.K.ProxyURL, "http://proxy.example.test:3128/");

        Assert.Equal("", WinGet.GetProxyArgument());
    }

    [Fact]
    public void GetProxyArgumentReturnsTrimmedProxyArgumentWhenProxyIsEnabled()
    {
        Settings.Set(Settings.K.EnableProxy, true);
        Settings.Set(Settings.K.EnableProxyAuth, false);
        Settings.SetValue(Settings.K.ProxyURL, "http://proxy.example.test:3128/");

        Assert.Equal("--proxy http://proxy.example.test:3128", WinGet.GetProxyArgument());
    }

    [Fact]
    public void GetProxyArgumentReturnsEmptyStringWhenProxyAuthIsEnabled()
    {
        Settings.Set(Settings.K.EnableProxy, true);
        Settings.Set(Settings.K.EnableProxyAuth, true);
        Settings.SetValue(Settings.K.ProxyURL, "http://proxy.example.test:3128/");

        Assert.Equal("", WinGet.GetProxyArgument());
    }

    [Theory]
    [MemberData(nameof(LocalSourceCases))]
    public void GetLocalSourceClassifiesKnownSourceFamilies(
        string id,
        LocalSourceKind expectedSourceKind
    )
    {
        var manager = new WinGet();

        var source = manager.GetLocalSource(id);

        Assert.Same(GetExpectedSource(manager, expectedSourceKind), source);
    }

    public static TheoryData<string, LocalSourceKind> LocalSourceCases =>
        new()
        {
            { "MSIX\\Microsoft.WindowsStore_8wekyb3d8bbwe", LocalSourceKind.MicrosoftStore },
            { "Programs\\{12345678-1234-1234-1234-123456789ABC}", LocalSourceKind.LocalPc },
            { "Apps\\com.example.android.app", LocalSourceKind.Android },
            { "Games\\Steam", LocalSourceKind.Steam },
            { "Games\\Steam App 12345", LocalSourceKind.Steam },
            { "Games\\Uplay", LocalSourceKind.Ubisoft },
            { "Games\\Uplay Install 12345", LocalSourceKind.Ubisoft },
            { "Games\\123456789_is1", LocalSourceKind.Gog },
            { "Programs\\Contoso.App", LocalSourceKind.LocalPc },
        };

    [Fact]
    public void GetInstalledPackagesUpdatesNoPackagesFlagForFailureAndRecovery()
    {
        var manager = new TestableWinGet();
        var expectedPackage = new PackageBuilder()
            .WithManager(manager)
            .WithName("Contoso Tool")
            .WithId("Contoso.Tool")
            .WithVersion("1.2.3")
            .Build();
        var helper = new TestWinGetManagerHelper
        {
            GetInstalledPackagesHandler = () => throw new InvalidOperationException("boom"),
        };
        WinGetHelper.Instance = helper;

        Assert.Throws<InvalidOperationException>(manager.InvokeGetInstalledPackages);
        Assert.True(WinGet.NO_PACKAGES_HAVE_BEEN_LOADED);

        helper.GetInstalledPackagesHandler = () => [expectedPackage];

        var packages = manager.InvokeGetInstalledPackages();

        Assert.False(WinGet.NO_PACKAGES_HAVE_BEEN_LOADED);
        PackageAssert.Matches(Assert.Single(packages), "Contoso Tool", "Contoso.Tool", "1.2.3");
    }

    [Theory]
    [InlineData(Microsoft.Management.Deployment.ElevationRequirement.ElevatesSelf, Microsoft.Management.Deployment.PackageInstallerScope.User)]
    [InlineData(Microsoft.Management.Deployment.ElevationRequirement.ElevatesSelf, Microsoft.Management.Deployment.PackageInstallerScope.System)]
    [InlineData(Microsoft.Management.Deployment.ElevationRequirement.Unknown, Microsoft.Management.Deployment.PackageInstallerScope.System)]
    public void PerUserTargetIsNotPreElevatedWhenTheInstallerCanElevateItself(
        Microsoft.Management.Deployment.ElevationRequirement requirement,
        Microsoft.Management.Deployment.PackageInstallerScope installerScope
    )
    {
        Assert.False(WinGetPkgOperationHelper.PreElevatesInstaller(requirement, installerScope, PackageScope.User));
    }

    [Theory]
    [InlineData(Microsoft.Management.Deployment.ElevationRequirement.ElevatesSelf, Microsoft.Management.Deployment.PackageInstallerScope.User, null)]
    [InlineData(Microsoft.Management.Deployment.ElevationRequirement.ElevatesSelf, Microsoft.Management.Deployment.PackageInstallerScope.Unknown, PackageScope.Machine)]
    [InlineData(Microsoft.Management.Deployment.ElevationRequirement.Unknown, Microsoft.Management.Deployment.PackageInstallerScope.System, null)]
    [InlineData(Microsoft.Management.Deployment.ElevationRequirement.ElevationRequired, Microsoft.Management.Deployment.PackageInstallerScope.User, PackageScope.User)]
    [InlineData(Microsoft.Management.Deployment.ElevationRequirement.ElevationRequired, Microsoft.Management.Deployment.PackageInstallerScope.Unknown, null)]
    public void InstallerIsPreElevatedWhenItRequiresElevationOrTargetsTheMachine(
        Microsoft.Management.Deployment.ElevationRequirement requirement,
        Microsoft.Management.Deployment.PackageInstallerScope installerScope,
        string? targetScope
    )
    {
        Assert.True(WinGetPkgOperationHelper.PreElevatesInstaller(requirement, installerScope, targetScope));
    }

    [Theory]
    [InlineData(Microsoft.Management.Deployment.ElevationRequirement.ElevationProhibited, Microsoft.Management.Deployment.PackageInstallerScope.System, null)]
    [InlineData(Microsoft.Management.Deployment.ElevationRequirement.Unknown, Microsoft.Management.Deployment.PackageInstallerScope.User, null)]
    [InlineData(Microsoft.Management.Deployment.ElevationRequirement.Unknown, Microsoft.Management.Deployment.PackageInstallerScope.Unknown, PackageScope.Machine)]
    public void InstallerIsNotPreElevatedWithoutAnElevationOrMachineScopeRequirement(
        Microsoft.Management.Deployment.ElevationRequirement requirement,
        Microsoft.Management.Deployment.PackageInstallerScope installerScope,
        string? targetScope
    )
    {
        Assert.False(WinGetPkgOperationHelper.PreElevatesInstaller(requirement, installerScope, targetScope));
    }

    [Theory]
    [InlineData(null, OperationType.Update, "User", PackageScope.User)]
    [InlineData(null, OperationType.Uninstall, "user", PackageScope.User)]
    [InlineData(null, OperationType.Update, "System", PackageScope.Machine)]
    [InlineData(null, OperationType.Update, "", null)]
    [InlineData(null, OperationType.Update, null, null)]
    [InlineData(PackageScope.Machine, OperationType.Update, "User", PackageScope.Machine)]
    [InlineData(PackageScope.User, OperationType.Update, "System", PackageScope.User)]
    [InlineData(null, OperationType.Install, "User", null)]
    public void PreElevationTargetsTheChosenScopeElseTheInstalledOne(
        string? effectiveScope,
        OperationType operation,
        string? installedScope,
        string? expected
    )
    {
        Assert.Equal(
            expected,
            WinGetPkgOperationHelper.GetPreElevationTargetScope(effectiveScope, operation, () => installedScope)
        );
    }

    [Fact]
    public void NativeWinGetHelperPrefersSystemComBeforeBundledActivation()
    {
        Assert.Equal(
            ["packaged COM registration", "lower-trust COM registration"],
            NativeWinGetHelper.PreferredActivationModes
        );
    }

    [Fact]
    public void NativeWinGetHelperSearchesEmptyQueryThroughCatalogDefaultSelector()
    {
        var request = Assert.Single(NativeWinGetHelper.GetSearchRequests(""));

        Assert.Equal(Microsoft.Management.Deployment.PackageMatchField.CatalogDefault, request.Field);
        Assert.True(request.IsSelector);
        Assert.Equal((uint)SearchLimits.MaxEmptyQueryResultsPerSource, request.ResultLimit);
    }

    [Fact]
    public void NativeWinGetHelperSearchesQueryByNameIdAndMonikerFilters()
    {
        var requests = NativeWinGetHelper.GetSearchRequests("contoso");

        Assert.Equal(
            [
                Microsoft.Management.Deployment.PackageMatchField.Name,
                Microsoft.Management.Deployment.PackageMatchField.Id,
                Microsoft.Management.Deployment.PackageMatchField.Moniker,
            ],
            requests.Select(request => request.Field)
        );
        Assert.All(requests, request => Assert.False(request.IsSelector));
        Assert.All(requests, request => Assert.Null(request.ResultLimit));
    }

    [Fact]
    public void GetBundledPingetExecutablePathPrefersRootExecutable()
    {
        const string installDir = @"C:\Program Files\UniGetUI";
        string rootPinget = Path.Join(installDir, "pinget.exe");
        string avaloniaPinget = Path.Join(installDir, "Avalonia", "pinget.exe");

        string path = WinGet.GetBundledPingetExecutablePath(
            installDir,
            filePath => filePath == rootPinget || filePath == avaloniaPinget
        );

        Assert.Equal(rootPinget, path);
    }

    [Fact]
    public void GetBundledPingetExecutablePathFindsRootExecutableFromAvaloniaDirectory()
    {
        const string installDir = @"C:\Program Files\UniGetUI";
        string avaloniaDir = Path.Join(installDir, "Avalonia");
        string rootPinget = Path.Join(installDir, "pinget.exe");

        string path = WinGet.GetBundledPingetExecutablePath(
            avaloniaDir,
            filePath => filePath == rootPinget
        );

        Assert.Equal(rootPinget, path);
    }

    [Fact]
    public void GetBundledPingetExecutablePathFallsBackToAvaloniaExecutable()
    {
        const string installDir = @"C:\Program Files\UniGetUI";
        string avaloniaPinget = Path.Join(installDir, "Avalonia", "pinget.exe");

        string path = WinGet.GetBundledPingetExecutablePath(
            installDir,
            filePath => filePath == avaloniaPinget
        );

        Assert.Equal(avaloniaPinget, path);
    }

    [Fact]
    public void GetBundledPingetExecutablePathReturnsRootPathWhenNoExecutableExists()
    {
        const string installDir = @"C:\Program Files\UniGetUI";
        string rootPinget = Path.Join(installDir, "pinget.exe");

        string path = WinGet.GetBundledPingetExecutablePath(installDir, static _ => false);

        Assert.Equal(rootPinget, path);
    }

    [Fact]
    public void FindCandidateExecutableFilesPrefersSystemWinGetBeforeBundledPinget()
    {
        const string systemWinGet = @"C:\WindowsApps\winget.exe";
        const string bundledPinget = @"C:\Program Files\UniGetUI\pinget.exe";

        var candidates = WinGet.FindCandidateExecutableFiles(
            static executableName => executableName == "winget.exe" ? [systemWinGet] : [],
            path => path == bundledPinget,
            bundledPinget
        );

        Assert.Equal([systemWinGet, bundledPinget], candidates);
    }

    [Fact]
    public void FindCandidateExecutableFilesUsesBundledPingetWhenSystemWinGetIsMissing()
    {
        const string bundledPinget = @"C:\Program Files\UniGetUI\pinget.exe";

        var candidates = WinGet.FindCandidateExecutableFiles(
            static _ => [],
            path => path == bundledPinget,
            bundledPinget
        );

        Assert.Equal([bundledPinget], candidates);
    }

    [Fact]
    public void FindCandidateExecutableFilesCanUseSystemWinGetWithoutBundledPingetFallback()
    {
        const string systemWinGet = @"C:\WindowsApps\winget.exe";
        const string bundledPinget = @"C:\Program Files\UniGetUI\pinget.exe";

        var candidates = WinGet.FindCandidateExecutableFiles(
            static executableName => executableName == "winget.exe" ? [systemWinGet] : [],
            path => path == bundledPinget,
            bundledPinget,
            WinGetCliToolPreference.SystemWinGet
        );

        Assert.Equal([systemWinGet], candidates);
    }

    [Fact]
    public void FindCandidateExecutableFilesCanUseBundledPingetWithoutSystemWinGetFallback()
    {
        const string systemWinGet = @"C:\WindowsApps\winget.exe";
        const string bundledPinget = @"C:\Program Files\UniGetUI\pinget.exe";

        var candidates = WinGet.FindCandidateExecutableFiles(
            static executableName => executableName == "winget.exe" ? [systemWinGet] : [],
            path => path == bundledPinget,
            bundledPinget,
            WinGetCliToolPreference.BundledPinget
        );

        Assert.Equal([bundledPinget], candidates);
    }

    [Fact]
    public void FindCandidateExecutableFilesCanUsePathPingetWithoutSystemWinGetFallback()
    {
        const string bundledPinget = @"C:\Program Files\UniGetUI\pinget.exe";
        const string pathPinget = @"C:\Tools\pinget.exe";

        var candidates = WinGet.FindCandidateExecutableFiles(
            static executableName =>
                executableName switch
                {
                    "winget.exe" => throw new InvalidOperationException(
                        "System WinGet should not be queried in Pinget mode."
                    ),
                    "pinget.exe" => [pathPinget],
                    _ => [],
                },
            static _ => false,
            bundledPinget,
            WinGetCliToolPreference.BundledPinget
        );

        Assert.Equal([pathPinget], candidates);
    }

    [Fact]
    public void FindCandidateExecutableFilesReturnsEmptyWhenNoCliToolExists()
    {
        var candidates = WinGet.FindCandidateExecutableFiles(
            static _ => [],
            static _ => false,
            @"C:\Program Files\UniGetUI\pinget.exe"
        );

        Assert.Empty(candidates);
    }

    [Fact]
    public void FindCandidateExecutableFilesPrefersOffPathSystemWinGetOverBundledPinget()
    {
        const string bundledPinget = @"C:\Program Files\UniGetUI\pinget.exe";
        const string packagedWinGet =
            @"C:\Program Files\WindowsApps\Microsoft.DesktopAppInstaller_1.29.290.0_x64__8wekyb3d8bbwe\winget.exe";

        var candidates = WinGet.FindCandidateExecutableFiles(
            static _ => [],
            path => path == bundledPinget,
            bundledPinget,
            WinGetCliToolPreference.Default,
            static () => [packagedWinGet]
        );

        Assert.Equal([packagedWinGet, bundledPinget], candidates);
    }

    [Fact]
    public void FindCandidateExecutableFilesDeduplicatesOffPathSystemWinGetAlreadyFoundOnPath()
    {
        const string systemWinGet = @"C:\WindowsApps\winget.exe";
        const string bundledPinget = @"C:\Program Files\UniGetUI\pinget.exe";

        var candidates = WinGet.FindCandidateExecutableFiles(
            static executableName => executableName == "winget.exe" ? [systemWinGet] : [],
            path => path == bundledPinget,
            bundledPinget,
            WinGetCliToolPreference.Default,
            static () => [systemWinGet]
        );

        Assert.Equal([systemWinGet, bundledPinget], candidates);
    }

    [Fact]
    public void FindCandidateExecutableFilesIgnoresOffPathSystemWinGetInPingetMode()
    {
        const string bundledPinget = @"C:\Program Files\UniGetUI\pinget.exe";

        var candidates = WinGet.FindCandidateExecutableFiles(
            static _ => [],
            path => path == bundledPinget,
            bundledPinget,
            WinGetCliToolPreference.BundledPinget,
            static () =>
                throw new InvalidOperationException(
                    "System WinGet should not be queried in Pinget mode."
                )
        );

        Assert.Equal([bundledPinget], candidates);
    }

    [Fact]
    public void ManagerStaysNotReadyWhenNoCandidateExecutableCanBeStarted()
    {
        string brokenWinGet = Path.Combine(_testRoot, "winget.exe");
        File.WriteAllBytes(brokenWinGet, []);

        var manager = new ScriptedCandidatesWinGet([brokenWinGet]);
        manager.Initialize();

        Assert.True(manager.Status.Found);
        Assert.False(manager.IsReady());
        Assert.Equal(brokenWinGet, manager.Status.ExecutablePath);
    }

    [Fact]
    public void ManagerStaysNotReadyWhenTheOnlyCandidateExecutableReportsNoVersion()
    {
        string failingExecutable = Path.Combine(Environment.SystemDirectory, "timeout.exe");
        Assert.True(File.Exists(failingExecutable));

        var manager = new ScriptedCandidatesWinGet([failingExecutable]);
        manager.Initialize();

        Assert.True(manager.Status.Found);
        Assert.False(manager.IsReady());
    }

    [Fact]
    public void TryReadExecutableVersionFailsOnAnExecutableThatCannotBeStarted()
    {
        string brokenWinGet = Path.Combine(_testRoot, "winget.exe");
        File.WriteAllBytes(brokenWinGet, []);

        var (succeeded, output, failureReason) = WinGet.TryReadExecutableVersion(brokenWinGet, "");

        Assert.False(succeeded);
        Assert.Empty(output);
        Assert.NotEmpty(failureReason);
    }

    [Fact]
    public void TryReadExecutableVersionFailsOnAMissingExecutable()
    {
        string missingWinGet = Path.Combine(_testRoot, "missing", "winget.exe");

        var (succeeded, output, failureReason) = WinGet.TryReadExecutableVersion(missingWinGet, "");

        Assert.False(succeeded);
        Assert.Empty(output);
        Assert.NotEmpty(failureReason);
    }

    [Fact]
    public void ResolveLaunchableExecutableFileKeepsThePreferredExecutableWhenItCanBeRun()
    {
        const string systemWinGet = @"C:\WindowsApps\winget.exe";

        var (resolved, versionOutput, failureReason) = WinGet.ResolveLaunchableExecutableFile(
            systemWinGet,
            _ => (true, "v1.11.400", ""),
            () => throw new InvalidOperationException(
                "Other candidates should not be looked up when the preferred executable runs."
            )
        );

        Assert.Equal(systemWinGet, resolved);
        Assert.Equal("v1.11.400", versionOutput);
        Assert.Null(failureReason);
    }

    [Fact]
    public void ResolveLaunchableExecutableFileFallsBackToTheFirstCandidateThatCanBeRun()
    {
        const string systemWinGet = @"C:\WindowsApps\winget.exe";
        const string packagedWinGet =
            @"C:\Program Files\WindowsApps\Microsoft.DesktopAppInstaller_1.29.290.0_x64__8wekyb3d8bbwe\winget.exe";
        const string bundledPinget = @"C:\Program Files\UniGetUI\pinget.exe";
        List<string> attempted = [];

        var (resolved, versionOutput, failureReason) = WinGet.ResolveLaunchableExecutableFile(
            systemWinGet,
            executablePath =>
            {
                attempted.Add(executablePath);
                return executablePath == bundledPinget
                    ? (true, "pinget 0.12.0", "")
                    : (false, "", "no applicable app licenses found");
            },
            () => [systemWinGet, packagedWinGet, bundledPinget]
        );

        Assert.Equal(bundledPinget, resolved);
        Assert.Equal("pinget 0.12.0", versionOutput);
        Assert.Null(failureReason);
        Assert.Equal([systemWinGet, packagedWinGet, bundledPinget], attempted);
    }

    [Fact]
    public void ResolveLaunchableExecutableFileKeepsThePreferredExecutableWhenNoCandidateCanBeRun()
    {
        const string systemWinGet = @"C:\WindowsApps\winget.exe";
        const string bundledPinget = @"C:\Program Files\UniGetUI\pinget.exe";

        var (resolved, versionOutput, failureReason) = WinGet.ResolveLaunchableExecutableFile(
            systemWinGet,
            _ => (false, "", "no applicable app licenses found"),
            () => [systemWinGet, bundledPinget]
        );

        Assert.Equal(systemWinGet, resolved);
        Assert.Null(versionOutput);
        Assert.Equal("no applicable app licenses found", failureReason);
    }

    [Fact]
    public void EnumerateOffPathExecutablesReturnsExecutionAliasAndAppInstallerLocations()
    {
        const string localAppData = @"C:\Users\test\AppData\Local";
        string alias = Path.Join(localAppData, "Microsoft", "WindowsApps", "winget.exe");
        const string packageRoot =
            @"C:\Program Files\WindowsApps\Microsoft.DesktopAppInstaller_1.29.290.0_x64__8wekyb3d8bbwe";
        string packagedWinGet = Path.Join(packageRoot, "winget.exe");

        var executables = SystemWinGetLocator
            .EnumerateOffPathExecutables(
                path => path == alias || path == packagedWinGet,
                localAppData,
                () => [packageRoot]
            )
            .ToArray();

        Assert.Equal([alias, packagedWinGet], executables);
    }

    [Fact]
    public void EnumerateOffPathExecutablesSkipsDirectoriesWithoutWinGet()
    {
        const string packageRoot =
            @"C:\Program Files\WindowsApps\Microsoft.DesktopAppInstaller_1.29.290.0_x64__8wekyb3d8bbwe";
        string packagedWinGet = Path.Join(packageRoot, "winget.exe");

        var executables = SystemWinGetLocator
            .EnumerateOffPathExecutables(
                path => path == packagedWinGet,
                @"C:\Users\test\AppData\Local",
                () => [@"C:\Program Files\WindowsApps\Microsoft.DesktopAppInstaller_0.0.0.0_x64__8wekyb3d8bbwe", packageRoot]
            )
            .ToArray();

        Assert.Equal([packagedWinGet], executables);
    }

    [Fact]
    public void EnumerateOffPathExecutablesIgnoresTheExecutionAliasWhenAppInstallerIsNotRegistered()
    {
        const string localAppData = @"C:\Users\test\AppData\Local";
        string alias = Path.Join(localAppData, "Microsoft", "WindowsApps", "winget.exe");

        var executables = SystemWinGetLocator
            .EnumerateOffPathExecutables(path => path == alias, localAppData, static () => [])
            .ToArray();

        Assert.Empty(executables);
    }

    [Theory]
    [InlineData("Microsoft.DesktopAppInstaller_1.29.290.0_x64__8wekyb3d8bbwe", true)]
    [InlineData("Microsoft.DesktopAppInstaller_1.29.290.0_neutral_split.scale-100_8wekyb3d8bbwe", true)]
    [InlineData("Microsoft.DesktopAppInstaller_9.9.9.0_x64__1abcdefghijkl", false)]
    [InlineData("Microsoft.DesktopAppInstallerExtra_1.0.0.0_x64__8wekyb3d8bbwe", false)]
    [InlineData("Contoso.DesktopAppInstaller_1.0.0.0_x64__8wekyb3d8bbwe", false)]
    [InlineData("Microsoft.WindowsTerminal_1.0.0.0_x64__8wekyb3d8bbwe", false)]
    [InlineData("Microsoft.DesktopAppInstaller_8wekyb3d8bbwe", false)]
    [InlineData("Microsoft.DesktopAppInstaller", false)]
    public void IsAppInstallerPackageFullNameRequiresTheMicrosoftPublisherId(
        string packageFullName,
        bool expected
    )
    {
        Assert.Equal(
            expected,
            SystemWinGetLocator.IsAppInstallerPackageFullName(packageFullName)
        );
    }

    [Theory]
    [InlineData("Microsoft.DesktopAppInstaller_1.29.290.0_x64__8wekyb3d8bbwe", "1.29.290.0")]
    [InlineData("Microsoft.DesktopAppInstaller_1.2_neutral__8wekyb3d8bbwe", "1.2")]
    [InlineData("Microsoft.DesktopAppInstaller", "0.0")]
    [InlineData("Microsoft.DesktopAppInstaller_notaversion_x64__8wekyb3d8bbwe", "0.0")]
    public void ParsePackageVersionReadsTheVersionPieceOfThePackageFullName(
        string packageFullName,
        string expected
    )
    {
        Assert.Equal(
            Version.Parse(expected),
            SystemWinGetLocator.ParsePackageVersion(packageFullName)
        );
    }

    [Fact]
    public void PingetCliHelperDeserializesListResponsesWithGeneratedContext()
    {
        // Pinget emits PascalCase keys.
        const string json = """
            {
                "Matches": [
                    {
                        "Name": "Contoso Tool",
                        "Id": "Contoso.Tool",
                        "LocalId": null,
                        "InstalledVersion": "1.2.3",
                        "AvailableVersion": "2.0.0",
                        "SourceName": "winget",
                        "Publisher": null,
                        "Scope": null,
                        "InstallerCategory": null,
                        "InstallLocation": null,
                        "PackageFamilyNames": [],
                        "ProductCodes": [],
                        "UpgradeCodes": []
                    }
                ],
                "Warnings": [],
                "Truncated": false
            }
            """;

        ListResponse response = PingetCliHelper.DeserializeJson<ListResponse>(json);

        ListMatch match = Assert.Single(response.Matches);
        Assert.Equal("Contoso Tool", match.Name);
        Assert.Equal("Contoso.Tool", match.Id);
        Assert.Equal("1.2.3", match.InstalledVersion);
        Assert.Equal("2.0.0", match.AvailableVersion);
        Assert.Equal("winget", match.SourceName);
    }

    [Fact]
    public void PingetCliHelperInfersWingetSourceWhenInstalledSourceNameIsMissing()
    {
        const string json = """
            {
                "Matches": [
                    {
                        "Name": "Contoso Tool",
                        "Id": "ARP\\User\\X64\\Contoso.Tool_Microsoft.Winget.Source_8wekyb3d8bbwe",
                        "LocalId": null,
                        "InstalledVersion": "1.2.3",
                        "AvailableVersion": null,
                        "SourceName": null,
                        "Publisher": "Contoso",
                        "Scope": "User",
                        "InstallerCategory": "exe",
                        "InstallLocation": "C:\\Users\\example\\AppData\\Local\\Microsoft\\WinGet\\Packages\\Contoso.Tool_Microsoft.Winget.Source_8wekyb3d8bbwe",
                        "PackageFamilyNames": [],
                        "ProductCodes": [],
                        "UpgradeCodes": []
                    }
                ],
                "Warnings": [],
                "Truncated": false
            }
            """;

        ListMatch match = Assert.Single(PingetCliHelper.DeserializeJson<ListResponse>(json).Matches);

        Assert.Equal("winget", PingetCliHelper.InferSourceName(match));
    }

    private static ListMatch PingetListMatch(string name, string id, string? localId)
    {
        static string Quote(string? value) => value is null ? "null" : "\"" + value.Replace("\\", "\\\\") + "\"";

        string json = $$"""
            {
                "Matches": [
                    {
                        "Name": {{Quote(name)}},
                        "Id": {{Quote(id)}},
                        "LocalId": {{Quote(localId)}},
                        "InstalledVersion": "1.0.0.0",
                        "AvailableVersion": null,
                        "SourceName": null,
                        "PackageFamilyNames": [],
                        "ProductCodes": [],
                        "UpgradeCodes": []
                    }
                ],
                "Warnings": [],
                "Truncated": false
            }
            """;
        return Assert.Single(PingetCliHelper.DeserializeJson<ListResponse>(json).Matches);
    }

    [Fact]
    public void PingetCliHelperKeepsPlainDisplayNames()
    {
        ListMatch match = PingetListMatch("Contoso Tool", "Contoso.Tool", null);

        Assert.Equal(
            "Contoso Tool",
            PingetCliHelper.ResolveDisplayName(match, _ => throw new InvalidOperationException(), new())
        );
    }

    [Theory]
    [InlineData(
        "ms-resource:AppStoreName",
        "@{Microsoft.WindowsTerminal_1.25.2733.0_x64__8wekyb3d8bbwe?ms-resource://Microsoft.WindowsTerminal/Resources/AppStoreName}"
    )]
    [InlineData(
        "ms-resource:Resources/AppStoreName",
        "@{Microsoft.WindowsTerminal_1.25.2733.0_x64__8wekyb3d8bbwe?ms-resource://Microsoft.WindowsTerminal/Resources/AppStoreName}"
    )]
    [InlineData(
        "ms-resource:/Resources/AppStoreName",
        "@{Microsoft.WindowsTerminal_1.25.2733.0_x64__8wekyb3d8bbwe?ms-resource://Microsoft.WindowsTerminal/Resources/AppStoreName}"
    )]
    [InlineData(
        "ms-resource://Microsoft.WindowsTerminal/Resources/AppStoreName",
        "@{Microsoft.WindowsTerminal_1.25.2733.0_x64__8wekyb3d8bbwe?ms-resource://Microsoft.WindowsTerminal/Resources/AppStoreName}"
    )]
    public void PingetCliHelperResolvesMsResourceDisplayNamesAgainstThePackage(string name, string expectedSource)
    {
        ListMatch match = PingetListMatch(
            name,
            "Microsoft.WindowsTerminal",
            "MSIX\\Microsoft.WindowsTerminal_1.25.2733.0_x64__8wekyb3d8bbwe"
        );

        Assert.Equal(
            "Windows Terminal",
            PingetCliHelper.ResolveDisplayName(
                match,
                source => source == expectedSource ? "Windows Terminal" : null,
                new()
            )
        );
    }

    [Fact]
    public void PingetCliHelperFallsBackToThePackageNameWhenTheResourceDoesNotResolve()
    {
        List<string> requested = [];
        ListMatch match = PingetListMatch(
            "ms-resource:AppStoreName",
            "MSIX\\Microsoft.WindowsCalculator_11.2607.0.0_x64__8wekyb3d8bbwe",
            null
        );

        string name = PingetCliHelper.ResolveDisplayName(
            match,
            source =>
            {
                requested.Add(source);
                return null;
            },
            new()
        );

        Assert.Equal("Microsoft.WindowsCalculator", name);
        Assert.Equal(
            [
                "@{Microsoft.WindowsCalculator_11.2607.0.0_x64__8wekyb3d8bbwe?ms-resource://Microsoft.WindowsCalculator/Resources/AppStoreName}",
                "@{Microsoft.WindowsCalculator_11.2607.0.0_x64__8wekyb3d8bbwe?ms-resource://Microsoft.WindowsCalculator/AppStoreName}",
            ],
            requested
        );
    }

    [Fact]
    public void PingetCliHelperFallsBackToTheIdWhenTheMsResourceNameHasNoMsixPackage()
    {
        ListMatch match = PingetListMatch("ms-resource:AppStoreName", "Contoso.Tool", null);

        Assert.Equal(
            "Contoso.Tool",
            PingetCliHelper.ResolveDisplayName(match, _ => throw new InvalidOperationException(), new())
        );
    }

    [Fact]
    public void PingetCliHelperKeepsTheMsResourceNameOfANonMsixLocalPackage()
    {
        ListMatch match = PingetListMatch("ms-resource:AppStoreName", "ARP\\Machine\\X64\\{8F2A}", null);

        Assert.Equal(
            "ms-resource:AppStoreName",
            PingetCliHelper.ResolveDisplayName(match, _ => throw new InvalidOperationException(), new())
        );
    }

    [Fact]
    public void PingetCliHelperResolvesEachMsResourceDisplayNameOnce()
    {
        int calls = 0;
        ConcurrentDictionary<(string Identity, string Name), string> cache = new();
        ListMatch match = PingetListMatch(
            "ms-resource:AppStoreName",
            "MSIX\\Microsoft.WindowsCalculator_11.2607.0.0_x64__8wekyb3d8bbwe",
            null
        );

        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(
                "Windows Calculator",
                PingetCliHelper.ResolveDisplayName(
                    match,
                    _ =>
                    {
                        calls++;
                        return "Windows Calculator";
                    },
                    cache
                )
            );
        }

        Assert.Equal(1, calls);
    }

    [Fact]
    public void PingetCliHelperResolvesMsResourceNamesInTheInstalledAndUpdateLists()
    {
        var helper = new PingetCliHelper(new WinGet(), @"C:\Program Files\UniGetUI\pinget.exe");
        const string json = """
            {
                "Matches": [
                    {
                        "Name": "ms-resource:AppStoreName",
                        "Id": "Contoso.StoreApp",
                        "LocalId": null,
                        "InstalledVersion": "1.0.0",
                        "AvailableVersion": "2.0.0",
                        "SourceName": "winget",
                        "PackageFamilyNames": [],
                        "ProductCodes": [],
                        "UpgradeCodes": []
                    }
                ],
                "Warnings": [],
                "Truncated": false
            }
            """;
        ListResponse response = PingetCliHelper.DeserializeJson<ListResponse>(json);

        Assert.Equal("Contoso.StoreApp", Assert.Single(helper.BuildInstalledPackages(response)).Name);
        Assert.Equal("Contoso.StoreApp", Assert.Single(helper.BuildUpdatePackages(response)).Name);
    }

    [Fact]
    public void GetCliToolPreferenceUsesEnvironmentBeforeSettings()
    {
        var preference = WinGet.GetCliToolPreference(
            name => name == WinGet.CliToolPreferenceEnvironmentVariable ? "pinget" : null,
            key => key == Settings.K.WinGetCliToolPreference ? "winget" : ""
        );

        Assert.Equal(WinGetCliToolPreference.BundledPinget, preference);
    }

    [Fact]
    public void GetCliToolPreferenceFallsBackToSettings()
    {
        var preference = WinGet.GetCliToolPreference(
            static _ => null,
            key => key == Settings.K.WinGetCliToolPreference ? "pinget" : ""
        );

        Assert.Equal(WinGetCliToolPreference.BundledPinget, preference);
    }

    [Theory]
    [InlineData("default", 0)]
    [InlineData("winget", 1)]
    [InlineData("pinget", 2)]
    public void GetCliToolPreferenceAcceptsSupportedValues(
        string value,
        int expectedPreference
    )
    {
        var preference = WinGet.GetCliToolPreference(
            static _ => null,
            key => key == Settings.K.WinGetCliToolPreference ? value : ""
        );

        Assert.Equal((WinGetCliToolPreference)expectedPreference, preference);
    }

    [Theory]
    [InlineData(@"C:\Program Files\UniGetUI\pinget.exe", 1)]
    [InlineData(@"C:\Tools\pinget.exe", 1)]
    [InlineData(@"C:\WindowsApps\winget.exe", 0)]
    [InlineData(
        @"C:\Program Files\WindowsApps\Microsoft.DesktopAppInstaller_1.29.290.0_x64__8wekyb3d8bbwe\winget.exe",
        0
    )]
    public void GetCliToolKindRecognizesPingetExecutableName(
        string executablePath,
        int expectedKind
    )
    {
        Assert.Equal((WinGetCliToolKind)expectedKind, WinGet.GetCliToolKind(executablePath));
    }

    [Theory]
    [InlineData("auto")]
    [InlineData("system")]
    [InlineData("bundled-pinget")]
    [InlineData("pinget-only")]
    public void GetCliToolPreferenceIgnoresUnsupportedValues(string value)
    {
        var preference = WinGet.GetCliToolPreference(
            static _ => null,
            key => key == Settings.K.WinGetCliToolPreference ? value : ""
        );

        Assert.Equal(WinGetCliToolPreference.Default, preference);
    }

    [Fact]
    public void GetComApiPolicyUsesEnvironmentBeforeSettings()
    {
        var policy = WinGet.GetComApiPolicy(
            name => name == WinGet.ComApiPolicyEnvironmentVariable ? "disabled" : null,
            key => key == Settings.K.WinGetComApiPolicy ? "enabled" : ""
        );

        Assert.Equal(WinGetComApiPolicy.Disabled, policy);
    }

    [Fact]
    public void GetComApiPolicyAcceptsDefaultValue()
    {
        var policy = WinGet.GetComApiPolicy(
            static _ => null,
            key => key == Settings.K.WinGetComApiPolicy ? "default" : ""
        );

        Assert.Equal(WinGetComApiPolicy.Default, policy);
    }

    [Fact]
    public void ShouldUseWinGetComApiAllowsSystemCliToolWhenPolicyAllowsComApi()
    {
        Assert.True(
            WinGet.ShouldUseWinGetComApi(
                WinGetCliToolKind.SystemWinGet,
                WinGetComApiPolicy.Default
            )
        );
        Assert.True(
            WinGet.ShouldUseWinGetComApi(
                WinGetCliToolKind.SystemWinGet,
                WinGetComApiPolicy.Enabled
            )
        );
    }

    [Fact]
    public void ShouldUseWinGetComApiCanDisableComForSystemCliTool()
    {
        Assert.False(
            WinGet.ShouldUseWinGetComApi(
                WinGetCliToolKind.SystemWinGet,
                WinGetComApiPolicy.Disabled
            )
        );
    }

    [Fact]
    public void ShouldUseWinGetComApiNeverUsesComForBundledPingetCliTool()
    {
        Assert.False(
            WinGet.ShouldUseWinGetComApi(
                WinGetCliToolKind.BundledPinget,
                WinGetComApiPolicy.Default
            )
        );
        Assert.False(
            WinGet.ShouldUseWinGetComApi(
                WinGetCliToolKind.BundledPinget,
                WinGetComApiPolicy.Enabled
            )
        );
    }

    [Fact]
    public void NativeWinGetHelperUsesSystemCliFallbackForInstalledPackagesWhenCompositeCatalogFails()
    {
        var manager = new TestableWinGet();
        var expectedPackage = new PackageBuilder()
            .WithManager(manager)
            .WithName("Contoso Tool")
            .WithId("Contoso.Tool")
            .WithVersion("1.2.3")
            .Build();
        var systemCliFallbackHelper = new TestWinGetManagerHelper
        {
            GetInstalledPackagesHandler = () => [expectedPackage],
        };
        var helper = new NativeWinGetHelper(
            manager,
            systemCliHelperFactory: _ => systemCliFallbackHelper,
            skipInitialization: true,
            localPackagesProvider: () =>
                throw new InvalidOperationException("WinGet: Failed to connect to composite catalog.")
        );

        var packages = helper.GetInstalledPackages_UnSafe();

        PackageAssert.Matches(Assert.Single(packages), "Contoso Tool", "Contoso.Tool", "1.2.3");
    }

    [Fact]
    public void NativeWinGetHelperUsesSystemCliFallbackForUpdatesWhenCompositeCatalogFails()
    {
        var manager = new TestableWinGet();
        var expectedPackage = new PackageBuilder()
            .WithManager(manager)
            .WithName("Contoso Tool")
            .WithId("Contoso.Tool")
            .WithVersion("1.2.3")
            .WithNewVersion("2.0.0")
            .Build();
        var systemCliFallbackHelper = new TestWinGetManagerHelper
        {
            GetAvailableUpdatesHandler = () => [expectedPackage],
        };
        var helper = new NativeWinGetHelper(
            manager,
            systemCliHelperFactory: _ => systemCliFallbackHelper,
            skipInitialization: true,
            localPackagesProvider: () =>
                throw new InvalidOperationException("WinGet: Failed to connect to composite catalog.")
        );

        var packages = helper.GetAvailableUpdates_UnSafe();

        var package = Assert.Single(packages);
        Assert.Equal("Contoso.Tool", package.Id);
        Assert.Equal("2.0.0", package.NewVersionString);
    }

    [Fact]
    public void NativeWinGetHelperTakesANewCatalogSnapshotAfterTheSourceIndexIsRefreshed()
    {
        WinGet.MarkSourceIndexRefreshed();
        int snapshots = 0;
        var helper = new NativeWinGetHelper(
            new TestableWinGet(),
            systemCliHelperFactory: null,
            skipInitialization: true,
            localPackagesProvider: () =>
            {
                snapshots++;
                return [];
            }
        );

        helper.GetInstalledPackages_UnSafe();
        Assert.Equal(1, snapshots);

        WinGet.MarkSourceIndexRefreshed();
        helper.GetAvailableUpdates_UnSafe();

        Assert.Equal(2, snapshots);
    }

    [Fact]
    public void NativeWinGetHelperReusesTheCatalogSnapshotWhileTheSourceIndexIsUnchanged()
    {
        WinGet.MarkSourceIndexRefreshed();
        int snapshots = 0;
        var helper = new NativeWinGetHelper(
            new TestableWinGet(),
            systemCliHelperFactory: null,
            skipInitialization: true,
            localPackagesProvider: () =>
            {
                snapshots++;
                return [];
            }
        );

        helper.GetInstalledPackages_UnSafe();
        helper.GetAvailableUpdates_UnSafe();
        helper.GetAvailableUpdates_UnSafe();

        Assert.Equal(1, snapshots);
    }

    [Fact]
    public void NativeWinGetHelperTakesAFreshSnapshotOnceTheInstalledPackagesAreInvalidated()
    {
        WinGet.MarkSourceIndexRefreshed();
        var manager = new TestableWinGet();
        int snapshots = 0;
        var helper = new NativeWinGetHelper(
            manager,
            systemCliHelperFactory: null,
            skipInitialization: true,
            localPackagesProvider: () =>
            {
                snapshots++;
                return [];
            }
        );

        helper.GetInstalledPackages_UnSafe();
        manager.InvalidateInstalledPackages();
        helper.GetInstalledPackages_UnSafe();
        helper.GetAvailableUpdates_UnSafe();

        Assert.Equal(2, snapshots);
    }

    [Fact]
    public void RefreshPackageIndexesAdvancesTheSourceIndexGenerationWhenTheCliCallFails()
    {
        var manager = new TestableWinGet();
        long generationBefore = WinGet.SourceIndexGeneration;

        Assert.ThrowsAny<Exception>(manager.RefreshPackageIndexes);

        Assert.NotEqual(generationBefore, WinGet.SourceIndexGeneration);
    }

    [Fact]
    public void NativeWinGetHelperSelectReachableCatalogsSkipsUnavailableSources()
    {
        var reachableCatalogs = NativeWinGetHelper.SelectReachableCatalogs(
            ["winget", "offline", "msstore"],
            static catalog => catalog,
            static catalog => catalog != "offline"
        );

        Assert.Equal(["winget", "msstore"], reachableCatalogs);
    }

    [Fact]
    public void NativeWinGetHelperSelectReachableCatalogsThrowsWhenAllSourcesAreUnavailable()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            NativeWinGetHelper.SelectReachableCatalogs(
                ["offline-a", "offline-b"],
                static catalog => catalog,
                static _ => false
            )
        );

        Assert.Equal("WinGet: Failed to connect to composite catalog.", exception.Message);
    }

    [Theory]
    [InlineData("msstore,winget", "", "msstore+winget|winget|(installed)")]
    [InlineData("winget", "", "winget|(installed)")]
    [InlineData("msstore", "", "msstore|(installed)")]
    [InlineData("msstore,winget", "winget", "msstore+winget|winget")]
    [InlineData("msstore,winget", "msstore+winget", "msstore+winget")]
    [InlineData("msstore,winget", "none", "msstore+winget|winget|(installed)")]
    public void NativeWinGetHelperFallsBackToTheInstalledCatalogAlone(
        string catalogList,
        string succeedsWith,
        string expectedAttempts
    )
    {
        List<string> attempts = [];
        List<string> retries = [];
        string[] catalogs = catalogList.Split(',');

        string result = NativeWinGetHelper.FindWithFallbacks(
            catalogs,
            static catalog => catalog == "msstore",
            selected =>
            {
                string attempt = selected.Count == 0 ? "(installed)" : string.Join("+", selected);
                attempts.Add(attempt);
                return attempt;
            },
            attempt => attempt == succeedsWith || (succeedsWith == "" && attempt == "(installed)"),
            (_, next) => retries.Add(next)
        );

        Assert.Equal(expectedAttempts, string.Join("|", attempts));
        Assert.Equal(attempts[^1], result);
        Assert.Equal(attempts.Count - 1, retries.Count);
    }

    [Theory]
    [InlineData("Microsoft.Rest", true)]
    [InlineData("microsoft.rest", true)]
    [InlineData("Microsoft.PreIndexed.Package", false)]
    [InlineData("Microsoft.Test.Configurable", false)]
    [InlineData(null, false)]
    public void NativeWinGetHelperTreatsOnlyRestCatalogsAsOnlineOnly(string? type, bool onlineOnly)
    {
        Assert.Equal(onlineOnly, NativeWinGetHelper.IsOnlineOnlyCatalogType(type));
    }

    [Fact]
    public void AttemptFastRepairKeepsNativeHelperWhileLocalPackageEnumerationIsStillRunning()
    {
        var manager = new TestableWinGet();
        var helper = new NativeWinGetHelper(
            manager,
            systemCliHelperFactory: null,
            skipInitialization: true,
            localPackagesProvider: null
        );
        helper.SetLocalPackageQueryInProgressForTesting(true);
        WinGetHelper.Instance = helper;

        manager.AttemptFastRepair();

        Assert.Same(helper, WinGetHelper.Instance);
    }

    [Fact]
    public void PingetPackageDetailsProviderMapsShowResultToPackageDetails()
    {
        var manager = new WinGet();
        var package = new PackageBuilder()
            .WithManager(manager)
            .WithName("Contoso Tool")
            .WithId("Contoso.Tool")
            .WithVersion("1.0.0")
            .Build();
        var details = new PackageDetails(package);
        PackageQuery? capturedQuery = null;
        var provider = new PingetPackageDetailsProvider(
            query =>
            {
                capturedQuery = query;
                return CreatePingetShowResult();
            },
            installerSizeResolver: _ => 1234
        );

        provider.LoadPackageDetails(details, new TestNativeTaskLogger());

        Assert.NotNull(capturedQuery);
        Assert.Equal("Contoso.Tool", capturedQuery.Id);
        Assert.Equal("winget", capturedQuery.Source);
        Assert.True(capturedQuery.Exact);
        Assert.Equal("https://example.test/installer.exe", details.InstallerUrl?.ToString());
        Assert.Equal("ABC123", details.InstallerHash);
        Assert.Equal("exe", details.InstallerType);
        Assert.Equal("2026-04-27", details.UpdateDate);
        Assert.Equal(1234, details.InstallerSize);
        Assert.Contains(details.Dependencies, dependency =>
            dependency.Name == "Contoso.Dependency" && dependency.Version == "2.0"
        );
        Assert.Contains("utility", details.Tags);
    }

    [Fact]
    public void PingetPackageDetailsProviderSelectsTheInstallerOfTheConfiguredScope()
    {
        var details = new PackageDetails(CreateContosoToolPackage());
        List<PackageQuery> queries = [];
        var provider = new PingetPackageDetailsProvider(
            query =>
            {
                queries.Add(query);
                return CreateScopedPingetShowResult(query.InstallScope);
            },
            installerSizeResolver: _ => 1234,
            installerPreferenceResolver: _ => new(PackageScope.Machine, Architecture.x64)
        );

        provider.LoadPackageDetails(details, new TestNativeTaskLogger());

        PackageQuery query = Assert.Single(queries);
        Assert.Equal(PackageScope.Machine, query.InstallScope);
        Assert.Equal(Architecture.x64, query.InstallerArchitecture);
        Assert.Equal("https://example.test/machine.exe", details.InstallerUrl?.ToString());
    }

    [Fact]
    public void PingetPackageDetailsProviderRetriesWithoutPreferenceWhenItExcludesEveryInstaller()
    {
        var details = new PackageDetails(CreateContosoToolPackage());
        List<PackageQuery> queries = [];
        var provider = new PingetPackageDetailsProvider(
            query =>
            {
                queries.Add(query);
                ShowResult result = CreateScopedPingetShowResult(null, [PackageScope.User]);
                return query.InstallScope is null
                    ? result
                    : result with { SelectedInstaller = null };
            },
            installerSizeResolver: _ => 1234,
            installerPreferenceResolver: _ => new(PackageScope.Machine, Architecture.x64)
        );

        provider.LoadPackageDetails(details, new TestNativeTaskLogger());

        Assert.Equal(2, queries.Count);
        Assert.Null(queries[1].InstallScope);
        Assert.Null(queries[1].InstallerArchitecture);
        Assert.Equal("https://example.test/user.exe", details.InstallerUrl?.ToString());
    }

    [Fact]
    public void PingetPackageDetailsProviderDoesNotRetryWhenThePreferenceExcludedNothing()
    {
        var details = new PackageDetails(CreateContosoToolPackage());
        int lookups = 0;
        var provider = new PingetPackageDetailsProvider(
            _ =>
            {
                lookups++;
                return CreatePingetShowResult() with { SelectedInstaller = null };
            },
            installerSizeResolver: _ => 1234,
            installerPreferenceResolver: _ => new(PackageScope.Machine, Architecture.x64)
        );

        provider.LoadPackageDetails(details, new TestNativeTaskLogger());

        Assert.Equal(1, lookups);
    }

    [Theory]
    [InlineData(PackageScope.Machine, Architecture.x64, "https://example.test/x64-machine.exe")]
    [InlineData(PackageScope.User, Architecture.x64, "https://example.test/x64-user.exe")]
    [InlineData(PackageScope.Machine, Architecture.arm64, "https://example.test/arm64-machine.exe")]
    public void PingetCliPackageDetailsProviderSelectsTheInstallerOfTheConfiguredPreference(
        string scope,
        string architecture,
        string expectedUrl
    )
    {
        var details = new PackageDetails(CreateContosoToolPackage());
        const string manifestJson = """
            {
              "PackageIdentifier": "Contoso.Tool",
              "Installers": [
                { "Architecture": "x64", "Scope": "user", "InstallerUrl": "https://example.test/x64-user.exe" },
                { "Architecture": "arm64", "Scope": "machine", "InstallerUrl": "https://example.test/arm64-machine.exe" },
                { "Architecture": "x64", "Scope": "machine", "InstallerUrl": "https://example.test/x64-machine.exe" }
              ]
            }
            """;

        PingetCliPackageDetailsProvider.ApplyManifestJson(
            details,
            manifestJson,
            new InstallerPreference(scope, architecture),
            installerSizeResolver: _ => 0
        );

        Assert.Equal(expectedUrl, details.InstallerUrl?.ToString());
    }

    [Fact]
    public void PingetCliPackageDetailsProviderTreatsAnInstallerWithoutScopeAsMatching()
    {
        var details = new PackageDetails(CreateContosoToolPackage());
        const string manifestJson = """
            {
              "PackageIdentifier": "Contoso.Tool",
              "Installers": [
                { "Architecture": "x64", "InstallerUrl": "https://example.test/x64-any.exe" },
                { "Architecture": "arm64", "Scope": "machine", "InstallerUrl": "https://example.test/arm64-machine.exe" }
              ]
            }
            """;

        PingetCliPackageDetailsProvider.ApplyManifestJson(
            details,
            manifestJson,
            new InstallerPreference(PackageScope.Machine, Architecture.x64),
            installerSizeResolver: _ => 0
        );

        Assert.Equal("https://example.test/x64-any.exe", details.InstallerUrl?.ToString());
    }

    [Fact]
    public void PingetCliPackageDetailsProviderFallsBackWhenThePreferenceExcludesEveryInstaller()
    {
        var details = new PackageDetails(CreateContosoToolPackage());
        const string manifestJson = """
            {
              "PackageIdentifier": "Contoso.Tool",
              "Installers": [
                { "Architecture": "x64", "Scope": "user", "InstallerUrl": "https://example.test/x64-user.exe" }
              ]
            }
            """;

        PingetCliPackageDetailsProvider.ApplyManifestJson(
            details,
            manifestJson,
            new InstallerPreference(PackageScope.Machine, Architecture.x86),
            installerSizeResolver: _ => 0
        );

        Assert.Equal("https://example.test/x64-user.exe", details.InstallerUrl?.ToString());
    }

    [Fact]
    public void PingetCliPackageDetailsProviderReadsPingetOutputAsUtf8()
    {
        ProcessStartInfo startInfo = PingetCliPackageDetailsProvider.CreatePingetStartInfo(
            "pinget.exe",
            ["show", "--id", "Contoso.Tool", "--output", "json"]
        );

        Assert.Equal(System.Text.Encoding.UTF8, startInfo.StandardOutputEncoding);
        Assert.Equal(System.Text.Encoding.UTF8, startInfo.StandardErrorEncoding);
        Assert.Equal(
            ["show", "--id", "Contoso.Tool", "--output", "json"],
            startInfo.ArgumentList
        );
    }

    [Fact]
    public void PingetCliPackageDetailsProviderDecodesUtf8ProcessOutputWithoutMojibake()
    {
        const string text = "Müller — Straße äö";
        string file = Path.Combine(_testRoot, "utf8-output.txt");
        File.WriteAllBytes(file, new System.Text.UTF8Encoding(false).GetBytes(text));

        ProcessStartInfo startInfo = PingetCliPackageDetailsProvider.CreatePingetStartInfo(
            "cmd.exe",
            ["/d", "/c", "type", file]
        );
        using Process process = Process.Start(startInfo)!;
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        Assert.Equal(text, output);
    }

    [Fact]
    public void PingetCliPackageDetailsProviderResolvesTheManifestRootScope()
    {
        var details = new PackageDetails(CreateContosoToolPackage());
        const string manifestJson = """
            {
              "PackageIdentifier": "Contoso.Tool",
              "Scope": "user",
              "Installers": [
                { "Architecture": "x64", "InstallerUrl": "https://example.test/x64-inherited-user.exe" },
                { "Architecture": "x64", "Scope": "machine", "InstallerUrl": "https://example.test/x64-machine.exe" }
              ]
            }
            """;

        PingetCliPackageDetailsProvider.ApplyManifestJson(
            details,
            manifestJson,
            new InstallerPreference(PackageScope.Machine, Architecture.x64),
            installerSizeResolver: _ => 0
        );

        Assert.Equal("https://example.test/x64-machine.exe", details.InstallerUrl?.ToString());
    }

    [Fact]
    public void PingetCliPackageDetailsProviderSkipsInstallersThatNeedANewerWindows()
    {
        var details = new PackageDetails(CreateContosoToolPackage());
        const string manifestJson = """
            {
              "PackageIdentifier": "Contoso.Tool",
              "Installers": [
                { "Architecture": "x86", "InstallerUrl": "https://example.test/x86.exe" },
                { "Architecture": "x64", "MinimumOSVersion": "99.0.0.0", "InstallerUrl": "https://example.test/x64-future.exe" }
              ]
            }
            """;

        PingetCliPackageDetailsProvider.ApplyManifestJson(
            details,
            manifestJson,
            installerSizeResolver: _ => 0
        );

        Assert.Equal("https://example.test/x86.exe", details.InstallerUrl?.ToString());
    }

    [Fact]
    public void PingetCliPackageDetailsProviderSkipsInstallersForAnotherPlatform()
    {
        var details = new PackageDetails(CreateContosoToolPackage());
        const string manifestJson = """
            {
              "PackageIdentifier": "Contoso.Tool",
              "Installers": [
                { "Architecture": "x64", "Platform": ["Windows.Universal"], "InstallerUrl": "https://example.test/universal.exe" },
                { "Architecture": "x64", "Platform": ["Windows.Desktop"], "InstallerUrl": "https://example.test/desktop.exe" }
              ]
            }
            """;

        PingetCliPackageDetailsProvider.ApplyManifestJson(
            details,
            manifestJson,
            new InstallerPreference(null, Architecture.x64),
            installerSizeResolver: _ => 0
        );

        Assert.Equal("https://example.test/desktop.exe", details.InstallerUrl?.ToString());
    }

    [Theory]
    [InlineData("10.0.19045.0", "10.0.22000.0", false)]
    [InlineData("10.0.22631.0", "10.0.22000.0", true)]
    [InlineData("10.0.19045.0", null, true)]
    [InlineData("10.0.19045.0", "10.0.19045", true)]
    public void MatchesCurrentOsVersionComparesNumerically(
        string currentOsVersion,
        string? minimumOsVersion,
        bool expected
    )
    {
        Assert.Equal(
            expected,
            PingetPackageDetailsProvider.MatchesCurrentOsVersion(minimumOsVersion, currentOsVersion)
        );
    }

    [Theory]
    [InlineData("Contoso Tool 32-bit", "Contoso.Tool", false, Architecture.x64)]
    [InlineData("Contoso Tool 32-bit", "Contoso.Tool", true, Architecture.x86)]
    [InlineData("Contoso Tool", "Contoso.Tool.x64", true, Architecture.x64)]
    [InlineData("Contoso Tool", "Contoso.Tool", true, Architecture.x64)]
    public void GetEffectiveArchitectureAppliesTheUpdateOverrideOnlyForUpdates(
        string name,
        string id,
        bool forUpdate,
        string expected
    )
    {
        var package = new PackageBuilder()
            .WithManager(new WinGet())
            .WithName(name)
            .WithId(id)
            .WithVersion("1.0.0")
            .Build();
        var options = new InstallOptions { Architecture = Architecture.x64 };

        Assert.Equal(
            expected,
            WinGetPkgOperationHelper.GetEffectiveArchitecture(package, options, forUpdate)
        );
    }

    [Theory]
    [InlineData(OperationType.Update, Architecture.x86)]
    [InlineData(OperationType.Install, Architecture.x64)]
    public void ApplyOperationOverridesForcesThePackageArchitectureOnlyOnUpdate(
        OperationType operation,
        string expected
    )
    {
        var manager = new WinGet();
        var package = new PackageBuilder()
            .WithManager(manager)
            .WithName("Contoso Tool 32-bit")
            .WithId("Contoso.Tool")
            .WithVersion("1.0.0")
            .Build();
        var options = new InstallOptions { Architecture = Architecture.x64 };

        manager.OperationHelper.ApplyOperationOverrides(package, options, operation);

        Assert.Equal(expected, options.Architecture);
    }

    private static Package CreateContosoToolPackage() =>
        new PackageBuilder()
            .WithManager(new WinGet())
            .WithName("Contoso Tool")
            .WithId("Contoso.Tool")
            .WithVersion("1.0.0")
            .Build();

    [Fact]
    public void TryGetInstallerUrlsCollectsEveryInstallerUrlWithoutDuplicates()
    {
        var package = CreatePingetQueryPackage();
        var urls = PingetPackageDetailsProvider.TryGetInstallerUrls(
            package,
            null,
            _ => CreatePingetShowResult(
                installerUrls:
                [
                    "https://example.test/tool-x64.exe",
                    "https://EXAMPLE.test/TOOL-X64.exe",
                    "",
                    "https://cdn.example.test/tool-arm64.exe",
                ]
            )
        );

        Assert.Equal(
            ["https://example.test/tool-x64.exe", "https://cdn.example.test/tool-arm64.exe"],
            urls
        );
    }

    [Fact]
    public void TryGetInstallerUrlsFallsBackToTheLatestManifestWhenTheVersionIsNotIndexed()
    {
        var package = CreatePingetQueryPackage();
        List<string?> requestedVersions = [];

        var urls = PingetPackageDetailsProvider.TryGetInstallerUrls(
            package,
            "9.9.9",
            query =>
            {
                requestedVersions.Add(query.Version);
                if (query.Version is not null)
                    throw new InvalidOperationException("version not found in index");

                return CreatePingetShowResult(installerUrls: ["https://example.test/latest.exe"]);
            }
        );

        Assert.Equal(["9.9.9", null], requestedVersions);
        Assert.Equal(["https://example.test/latest.exe"], urls);
    }

    [Fact]
    public void TryGetInstallerUrlsReturnsNullWhenTheManifestHasNoInstaller()
    {
        var package = CreatePingetQueryPackage();

        Assert.Null(
            PingetPackageDetailsProvider.TryGetInstallerUrls(
                package,
                null,
                _ => CreatePingetShowResult(installerUrls: [])
            )
        );
    }

    [Fact]
    public void TryGetInstallerHostsForVersionRejectsAManifestOfAnotherVersion()
    {
        var package = CreatePingetQueryPackage();

        Assert.Null(
            PingetPackageDetailsProvider.TryGetInstallerHostsForVersion(
                package,
                "9.9.9",
                _ => CreatePingetShowResult(installerUrls: ["https://example.test/latest.exe"])
            )
        );
    }

    [Fact]
    public void TryGetInstallerHostsForVersionFallsBackToTheTrimmedMsixVersion()
    {
        var package = CreatePingetQueryPackage();

        var hosts = PingetPackageDetailsProvider.TryGetInstallerHostsForVersion(
            package,
            "1.2.3.0",
            _ => CreatePingetShowResult(installerUrls: ["https://example.test/tool.msixbundle"])
        );

        Assert.NotNull(hosts);
        Assert.Equal(["example.test"], hosts.Order());
    }

    [Fact]
    public void TryGetInstallerHostsForVersionDoesNotRetryWhenThereIsNothingToTrim()
    {
        var package = CreatePingetQueryPackage();
        int lookups = 0;

        var hosts = PingetPackageDetailsProvider.TryGetInstallerHostsForVersion(
            package,
            "9.9.9",
            _ =>
            {
                lookups++;
                return CreatePingetShowResult(installerUrls: ["https://example.test/tool.exe"]);
            }
        );

        Assert.Null(hosts);
        Assert.Equal(1, lookups);
    }

    [Theory]
    [InlineData("2.7.11.0", "2.7.11")]
    [InlineData("2.7.11.0.0", "2.7.11")]
    [InlineData("1.0.0.0", "1")]
    [InlineData("0.0.0.0", "0")]
    [InlineData("2.7.11", null)]
    [InlineData("2.7.0.11", null)]
    [InlineData("1.2.3-beta.0", null)]
    [InlineData("4", null)]
    [InlineData("", null)]
    public void TrimTrailingZeroSegmentsOnlyTrimsPlainDottedVersions(
        string version,
        string? expected
    )
    {
        Assert.Equal(expected, PingetPackageDetailsProvider.TrimTrailingZeroSegments(version));
    }

    [Fact]
    public void TryGetInstallerHostsForVersionReturnsTheHostsOfTheRequestedVersion()
    {
        var package = CreatePingetQueryPackage();

        var hosts = PingetPackageDetailsProvider.TryGetInstallerHostsForVersion(
            package,
            "1.2.3",
            _ => CreatePingetShowResult(
                installerUrls:
                [
                    "https://example.test/tool-x64.exe",
                    "https://cdn.example.test/tool-arm64.exe",
                ]
            )
        );

        Assert.NotNull(hosts);
        Assert.Equal(["cdn.example.test", "example.test"], hosts.Order());
    }

    [Fact]
    public void PingetPackageDetailsProviderKeepsExistingDetailsWhenShowFails()
    {
        var manager = new WinGet();
        var package = new PackageBuilder()
            .WithManager(manager)
            .WithName("Contoso Tool")
            .WithId("Contoso.Tool")
            .WithVersion("1.0.0")
            .Build();
        var details = new PackageDetailsBuilder()
            .WithDescription("Native description")
            .WithPublisher("Native publisher")
            .Build(package);
        var provider = new PingetPackageDetailsProvider(
            _ => throw new InvalidOperationException("source cache missing")
        );

        provider.LoadPackageDetails(details, new TestNativeTaskLogger());

        Assert.Equal("Native description", details.Description);
        Assert.Equal("Native publisher", details.Publisher);
        Assert.Null(details.InstallerUrl);
        Assert.Empty(details.Dependencies);
    }

    [Fact]
    public void PingetPackageDetailsProviderUsesShortDescriptionWhenDescriptionIsMissing()
    {
        var manager = new WinGet();
        var package = new PackageBuilder()
            .WithManager(manager)
            .WithName("tessl")
            .WithId("tessl.tessl")
            .WithVersion("0.77.0")
            .Build();
        var details = new PackageDetails(package);
        var provider = new PingetPackageDetailsProvider(
            _ => CreatePingetShowResult(description: null, shortDescription: "The package manager for agent skills and context"),
            installerSizeResolver: _ => 1234
        );

        provider.LoadPackageDetails(details, new TestNativeTaskLogger());

        Assert.Equal("The package manager for agent skills and context", details.Description);
    }

    [Fact]
    public void PingetPackageDetailsProviderOmitsEllipsizedSourceFromQuery()
    {
        var manager = new WinGet();
        var package = new PackageBuilder()
            .WithManager(manager)
            .WithName("Contoso Tool")
            .WithId("Contoso.Tool")
            .WithVersion("1.0.0")
            .WithSource(new ManagerSource(manager, "winge…", new Uri("https://example.test")))
            .Build();

        PackageQuery query = PingetPackageDetailsProvider.CreateQuery(package);

        Assert.Null(query.Source);
    }

    [Fact]
    public void PingetPackageDetailsProviderUsesSystemWingetRepositorySources()
    {
        RepositoryOptions options = PingetPackageDetailsProvider.CreateRepositoryOptions();

        Assert.Null(options.AppRoot);
        Assert.False(string.IsNullOrWhiteSpace(options.UserAgent));
    }

    [Fact]
    public void WinGetCliHelperUsesPingetProviderForPackageDetails()
    {
        var manager = new WinGet();
        var package = new PackageBuilder()
            .WithManager(manager)
            .WithName("Contoso Tool")
            .WithId("Contoso.Tool")
            .WithVersion("1.0.0")
            .Build();
        var details = new PackageDetails(package);
        int providerCallCount = 0;
        var provider = new TestPingetPackageDetailsProvider(packageDetails =>
        {
            providerCallCount++;
            packageDetails.Publisher = "Pinget publisher";
            packageDetails.InstallerHash = "PINGET-HASH";
        });
        var helper = new WinGetCliHelper(manager, @"C:\missing\winget.exe", provider);

        helper.GetPackageDetails_UnSafe(details);

        Assert.Equal(1, providerCallCount);
        Assert.Equal("Pinget publisher", details.Publisher);
        Assert.Equal("PINGET-HASH", details.InstallerHash);
        Assert.Equal(
            "https://github.com/microsoft/winget-pkgs/tree/master/manifests/c/Contoso/Tool",
            details.ManifestUrl?.ToString()
        );
    }

    [Theory]
    [InlineData(0)] // OperationType.Install
    [InlineData(1)] // OperationType.Update
    [InlineData(2)] // OperationType.Uninstall
    public void WinGetOperationHelperEmitsWinGetCompatibleFlagsForSystemCli(int operationType)
    {
        var manager = new WinGet();
        SetCliToolKind(manager, WinGetCliToolKind.SystemWinGet);
        var package = new PackageBuilder()
            .WithManager(manager)
            .WithId("Contoso.Tool")
            .WithVersion("1.0.0")
            .WithNewVersion("2.0.0")
            .Build();

        var parameters = manager.OperationHelper.GetParameters(
            package,
            new InstallOptions(),
            (OperationType)operationType
        );

        Assert.Contains("--accept-source-agreements", parameters);
        Assert.Contains("--disable-interactivity", parameters);
    }

    [Fact]
    public void WinGetOperationHelperSkipsUnsupportedFlagsForPingetInstall()
    {
        var manager = new WinGet();
        SetCliToolKind(manager, WinGetCliToolKind.BundledPinget);
        var package = new PackageBuilder()
            .WithManager(manager)
            .WithId("Spotify.Spotify")
            .Build();

        var parameters = manager.OperationHelper.GetParameters(
            package,
            new InstallOptions(),
            OperationType.Install
        );

        Assert.DoesNotContain("--accept-source-agreements", parameters);
        Assert.DoesNotContain("--disable-interactivity", parameters);
        // pinget install does accept these.
        Assert.Contains("--accept-package-agreements", parameters);
        Assert.Contains("--force", parameters);
        Assert.Contains("--silent", parameters);
    }

    [Fact]
    public void WinGetOperationHelperSkipsUnsupportedFlagsForPingetUpgrade()
    {
        var manager = new WinGet();
        SetCliToolKind(manager, WinGetCliToolKind.BundledPinget);
        var package = new PackageBuilder()
            .WithManager(manager)
            .WithId("Contoso.Tool")
            .WithVersion("1.0.0")
            .WithNewVersion("2.0.0")
            .Build();
        var options = new InstallOptions
        {
            InteractiveInstallation = true,
            CustomInstallLocation = @"C:\Apps\Contoso",
        };

        var parameters = manager.OperationHelper.GetParameters(
            package,
            options,
            OperationType.Update
        );

        Assert.DoesNotContain("--accept-source-agreements", parameters);
        Assert.DoesNotContain("--disable-interactivity", parameters);
        // pinget upgrade does NOT accept these even though winget upgrade does.
        Assert.DoesNotContain("--accept-package-agreements", parameters);
        Assert.DoesNotContain("--force", parameters);
        Assert.DoesNotContain("--interactive", parameters);
        Assert.DoesNotContain("--location", parameters);
        // pinget upgrade still supports --include-unknown and --silent.
        Assert.Contains("--include-unknown", parameters);
        Assert.Contains("--silent", parameters);
    }

    [Fact]
    public void WinGetUpdateEmitsExplicitLocationEvenWhenForceSettingIsOff()
    {
        // #5164: a location set explicitly for this package is honored on update on its own.
        Settings.Set(Settings.K.WinGetForceLocationOnUpdate, false);
        var manager = new WinGet();
        SetCliToolKind(manager, WinGetCliToolKind.SystemWinGet);
        var package = new PackageBuilder()
            .WithManager(manager)
            .WithId("Contoso.ExplicitLocation")
            .WithVersion("1.0.0")
            .WithNewVersion("2.0.0")
            .Build();
        var options = new InstallOptions
        {
            CustomInstallLocation = @"D:\dev\contoso",
            CustomInstallLocationIsExplicit = true,
        };

        var parameters = manager.OperationHelper.GetParameters(package, options, OperationType.Update);

        Assert.Contains("--location", parameters);
        Assert.Contains("\"D:\\dev\\contoso\"", parameters);
    }

    [Fact]
    public void WinGetUpdateOmitsInheritedLocationWhenForceSettingIsOff()
    {
        // #4210: a location inherited from the manager-wide default must not relocate installs
        // on update unless the user opts in.
        Settings.Set(Settings.K.WinGetForceLocationOnUpdate, false);
        var manager = new WinGet();
        SetCliToolKind(manager, WinGetCliToolKind.SystemWinGet);
        var package = new PackageBuilder()
            .WithManager(manager)
            .WithId("Contoso.InheritedLocation")
            .WithVersion("1.0.0")
            .WithNewVersion("2.0.0")
            .Build();
        var options = new InstallOptions
        {
            CustomInstallLocation = @"D:\Apps\Contoso.InheritedLocation",
            CustomInstallLocationIsExplicit = false,
        };

        var parameters = manager.OperationHelper.GetParameters(package, options, OperationType.Update);

        Assert.DoesNotContain("--location", parameters);
    }

    [Fact]
    public void WinGetUpdateEmitsInheritedLocationWhenForceSettingIsOn()
    {
        // #4210: the manager-wide default is still applied on update when the user opts in.
        Settings.Set(Settings.K.WinGetForceLocationOnUpdate, true);
        var manager = new WinGet();
        SetCliToolKind(manager, WinGetCliToolKind.SystemWinGet);
        var package = new PackageBuilder()
            .WithManager(manager)
            .WithId("Contoso.InheritedForced")
            .WithVersion("1.0.0")
            .WithNewVersion("2.0.0")
            .Build();
        var options = new InstallOptions
        {
            CustomInstallLocation = @"D:\Apps\Contoso.InheritedForced",
            CustomInstallLocationIsExplicit = false,
        };

        var parameters = manager.OperationHelper.GetParameters(package, options, OperationType.Update);

        Assert.Contains("--location", parameters);
        Assert.Contains("\"D:\\Apps\\Contoso.InheritedForced\"", parameters);
    }

    [Fact]
    public void WinGetUpdateOmitsExplicitLocationForPingetUpgrade()
    {
        // Pinget upgrade rejects --location, so #5164's explicit-location behavior is scoped to
        // system WinGet: even an explicit location (with the setting on) must not be emitted.
        Settings.Set(Settings.K.WinGetForceLocationOnUpdate, true);
        var manager = new WinGet();
        SetCliToolKind(manager, WinGetCliToolKind.BundledPinget);
        var package = new PackageBuilder()
            .WithManager(manager)
            .WithId("Contoso.PingetExplicit")
            .WithVersion("1.0.0")
            .WithNewVersion("2.0.0")
            .Build();
        var options = new InstallOptions
        {
            CustomInstallLocation = @"D:\dev\contoso",
            CustomInstallLocationIsExplicit = true,
        };

        var parameters = manager.OperationHelper.GetParameters(package, options, OperationType.Update);

        Assert.DoesNotContain("--location", parameters);
    }

    [Fact]
    public void WinGetOperationHelperSkipsUnsupportedFlagsForPingetUninstall()
    {
        var manager = new WinGet();
        SetCliToolKind(manager, WinGetCliToolKind.BundledPinget);
        var package = new PackageBuilder()
            .WithManager(manager)
            .WithId("Contoso.Tool")
            .WithVersion("1.0.0")
            .Build();

        var parameters = manager.OperationHelper.GetParameters(
            package,
            new InstallOptions(),
            OperationType.Uninstall
        );

        Assert.DoesNotContain("--accept-source-agreements", parameters);
        Assert.DoesNotContain("--disable-interactivity", parameters);
    }

    [Fact]
    public void WinGetOperationHelperOmitsProxyArgumentForPinget()
    {
        Settings.Set(Settings.K.EnableProxy, true);
        Settings.Set(Settings.K.EnableProxyAuth, false);
        Settings.SetValue(Settings.K.ProxyURL, "http://proxy.example.test:3128/");
        try
        {
            var manager = new WinGet();
            SetCliToolKind(manager, WinGetCliToolKind.BundledPinget);
            var package = new PackageBuilder()
                .WithManager(manager)
                .WithId("Contoso.Tool")
                .Build();

            var parameters = manager.OperationHelper.GetParameters(
                package,
                new InstallOptions(),
                OperationType.Install
            );

            Assert.DoesNotContain(parameters, p => p.StartsWith("--proxy", StringComparison.Ordinal));
        }
        finally
        {
            Settings.Set(Settings.K.EnableProxy, false);
            Settings.SetValue(Settings.K.ProxyURL, "");
        }
    }

    [Fact]
    public void WinGetUpdateNotApplicableRetriesOnceWithoutScopeAndArchitecture()
    {
        var manager = new WinGet();
        SetCliToolKind(manager, WinGetCliToolKind.SystemWinGet);
        var package = new PackageBuilder()
            .WithManager(manager)
            .WithId("Klocman.BulkCrapUninstaller")
            .WithVersion("6.1")
            .WithNewVersion("6.2")
            .Build();
        package.OverridenOptions.Scope = PackageScope.Machine;
        var options = new InstallOptions
        {
            Architecture = UniGetUI.PackageEngine.Enums.Architecture.x64,
        };

        var firstAttempt = manager.OperationHelper.GetParameters(
            package,
            options,
            OperationType.Update
        );
        Assert.Contains("--scope", firstAttempt);
        Assert.Contains("--architecture", firstAttempt);

        var veredict = manager.OperationHelper.GetResult(
            package,
            OperationType.Update,
            [],
            unchecked((int)0x8A15002B)
        );

        OperationAssert.HasVeredict(veredict, OperationVeredict.AutoRetry);
        Assert.True(package.OverridenOptions.WinGet_DropArchAndScope);

        var retryAttempt = manager.OperationHelper.GetParameters(
            package,
            options,
            OperationType.Update
        );
        Assert.DoesNotContain("--scope", retryAttempt);
        Assert.DoesNotContain("--architecture", retryAttempt);
    }

    [Fact]
    public void WinGetUpdateNotApplicableDoesNotRetryASecondTime()
    {
        var manager = new WinGet();
        var package = new PackageBuilder()
            .WithManager(manager)
            .WithId("Klocman.BulkCrapUninstaller")
            .WithVersion("6.1")
            .WithNewVersion("6.2")
            .Build();
        package.OverridenOptions.Scope = PackageScope.Machine;
        package.OverridenOptions.WinGet_DropArchAndScope = true;

        var veredict = manager.OperationHelper.GetResult(
            package,
            OperationType.Update,
            [],
            unchecked((int)0x8A15002B)
        );

        OperationAssert.HasVeredict(veredict, OperationVeredict.Failure);
    }

    [Fact]
    public void WinGetUpdateNotApplicableFailsWhenThereIsNothingToRelax()
    {
        var manager = new WinGet();
        var package = new PackageBuilder()
            .WithManager(manager)
            .WithId("Contoso.Tool")
            .WithVersion("1.0.0")
            .WithNewVersion("2.0.0")
            .Build();

        var veredict = manager.OperationHelper.GetResult(
            package,
            OperationType.Update,
            [],
            unchecked((int)0x8A15002B)
        );

        OperationAssert.HasVeredict(veredict, OperationVeredict.Failure);
        Assert.False(package.OverridenOptions.WinGet_DropArchAndScope);
    }

    private const string NodeJsLocalIdentifier =
        @"ARP\Machine\X64\{9292CBD9-B395-42D4-8847-C0E8004C6F25}";

    private static Package BuildNodeJsPackage(WinGet manager, string id) =>
        new PackageBuilder()
            .WithManager(manager)
            .WithId(id)
            .WithVersion("24.12.0")
            .WithNewVersion("26.7.0")
            .Build();

    [Fact]
    public void WinGetUpdateRetriesWithTheLocalIdentifierWhenNoInstalledPackageMatches()
    {
        var manager = new WinGet();
        SetCliToolKind(manager, WinGetCliToolKind.SystemWinGet);
        var package = BuildNodeJsPackage(manager, "OpenJS.NodeJS");
        NativePackageHandler.AddLocalIdentifier(package, NodeJsLocalIdentifier);

        var firstAttempt = manager.OperationHelper.GetParameters(
            package,
            new InstallOptions(),
            OperationType.Update
        );
        Assert.Contains("\"OpenJS.NodeJS\"", firstAttempt);

        var veredict = manager.OperationHelper.GetResult(
            package,
            OperationType.Update,
            [],
            unchecked((int)0x8A150014)
        );

        OperationAssert.HasVeredict(veredict, OperationVeredict.AutoRetry);
        Assert.True(package.OverridenOptions.WinGet_UseLocalIdentifier);

        var retryAttempt = manager.OperationHelper.GetParameters(
            package,
            new InstallOptions(),
            OperationType.Update
        );
        Assert.Contains($"\"{NodeJsLocalIdentifier}\"", retryAttempt);
        Assert.DoesNotContain("\"OpenJS.NodeJS\"", retryAttempt);
        Assert.Contains("--exact", retryAttempt);
    }

    [Fact]
    public void WinGetLocalIdentifierRetryDropsTheScopeAndArchitectureThatHidTheInstalledEntry()
    {
        const string fanControlLocalIdentifier =
            @"ARP\Machine\X86\{141A88F8-31AC-49EA-B428-2BE8C19DED83}_is1";
        var manager = new WinGet();
        SetCliToolKind(manager, WinGetCliToolKind.SystemWinGet);
        var package = new PackageBuilder()
            .WithManager(manager)
            .WithId("Rem0o.FanControl")
            .WithVersion("251")
            .WithNewVersion("268")
            .Build();
        NativePackageHandler.AddLocalIdentifier(package, fanControlLocalIdentifier);
        static InstallOptions UserScopeX64() =>
            new() { InstallationScope = PackageScope.User, Architecture = Architecture.x64 };

        var firstAttempt = manager.OperationHelper.GetParameters(
            package,
            UserScopeX64(),
            OperationType.Update
        );
        Assert.Contains("--scope", firstAttempt);
        Assert.Contains("--architecture", firstAttempt);

        var veredict = manager.OperationHelper.GetResult(
            package,
            OperationType.Update,
            [],
            unchecked((int)0x8A150014)
        );
        OperationAssert.HasVeredict(veredict, OperationVeredict.AutoRetry);

        var retryAttempt = manager.OperationHelper.GetParameters(
            package,
            UserScopeX64(),
            OperationType.Update
        );
        Assert.Contains($"\"{fanControlLocalIdentifier}\"", retryAttempt);
        Assert.DoesNotContain("--scope", retryAttempt);
        Assert.DoesNotContain("--architecture", retryAttempt);

        var manualCommand = manager.OperationHelper.GetStandaloneParameters(
            package,
            UserScopeX64(),
            OperationType.Update
        );
        Assert.Contains($"\"{fanControlLocalIdentifier}\"", manualCommand);
        Assert.DoesNotContain("--scope", manualCommand);
        Assert.DoesNotContain("--architecture", manualCommand);
    }

    [Fact]
    public void WinGetUninstallRetriesWithTheLocalIdentifierWhenNoInstalledPackageMatches()
    {
        var manager = new WinGet();
        SetCliToolKind(manager, WinGetCliToolKind.SystemWinGet);
        var package = BuildNodeJsPackage(manager, "OpenJS.NodeJS.Uninstall");
        NativePackageHandler.AddLocalIdentifier(package, NodeJsLocalIdentifier);

        var veredict = manager.OperationHelper.GetResult(
            package,
            OperationType.Uninstall,
            [],
            unchecked((int)0x8A150014)
        );

        OperationAssert.HasVeredict(veredict, OperationVeredict.AutoRetry);

        var retryAttempt = manager.OperationHelper.GetParameters(
            package,
            new InstallOptions(),
            OperationType.Uninstall
        );
        Assert.Contains($"\"{NodeJsLocalIdentifier}\"", retryAttempt);
    }

    [Fact]
    public void WinGetUpdateDoesNotRetryWithTheLocalIdentifierASecondTime()
    {
        var manager = new WinGet();
        var package = BuildNodeJsPackage(manager, "OpenJS.NodeJS.Twice");
        NativePackageHandler.AddLocalIdentifier(package, NodeJsLocalIdentifier);
        package.OverridenOptions.WinGet_UseLocalIdentifier = true;

        var veredict = manager.OperationHelper.GetResult(
            package,
            OperationType.Update,
            [],
            unchecked((int)0x8A150014)
        );

        OperationAssert.HasVeredict(veredict, OperationVeredict.Failure);
    }

    [Fact]
    public void WinGetUpdateReturnsToTheCatalogIdentifierAfterTheLocalIdentifierAlsoFindsNothing()
    {
        const string ventoyLocalIdentifier =
            @"ARP\User\X64\Ventoy.Ventoy_Microsoft.Winget.Source_8wekyb3d8bbwe";
        var manager = new WinGet();
        SetCliToolKind(manager, WinGetCliToolKind.SystemWinGet);
        var package = new PackageBuilder()
            .WithManager(manager)
            .WithId("Ventoy.Ventoy")
            .WithVersion("1.1.17")
            .WithNewVersion("1.1.18")
            .Build();
        NativePackageHandler.AddLocalIdentifier(package, ventoyLocalIdentifier);

        var firstVeredict = manager.OperationHelper.GetResult(
            package,
            OperationType.Update,
            [],
            unchecked((int)0x8A150014)
        );
        OperationAssert.HasVeredict(firstVeredict, OperationVeredict.AutoRetry);

        var localIdentifierAttempt = manager.OperationHelper.GetParameters(
            package,
            new InstallOptions(),
            OperationType.Update
        );
        Assert.Contains($"\"{ventoyLocalIdentifier}\"", localIdentifierAttempt);

        var secondVeredict = manager.OperationHelper.GetResult(
            package,
            OperationType.Update,
            [],
            unchecked((int)0x8A150014)
        );
        OperationAssert.HasVeredict(secondVeredict, OperationVeredict.Failure);

        var manualRetry = manager.OperationHelper.GetParameters(
            package,
            new InstallOptions(),
            OperationType.Update
        );
        Assert.Contains("\"Ventoy.Ventoy\"", manualRetry);
        Assert.DoesNotContain($"\"{ventoyLocalIdentifier}\"", manualRetry);
    }

    [Fact]
    public void WinGetUpdateDoesNotRetryWhenTheLocalIdentifierIsUnknown()
    {
        var manager = new WinGet();
        var package = BuildNodeJsPackage(manager, "OpenJS.NodeJS.Unknown");

        var veredict = manager.OperationHelper.GetResult(
            package,
            OperationType.Update,
            [],
            unchecked((int)0x8A150014)
        );

        OperationAssert.HasVeredict(veredict, OperationVeredict.Failure);
        Assert.False(package.OverridenOptions.WinGet_UseLocalIdentifier);
    }

    [Fact]
    public void WinGetUpdateDoesNotRetryWhenThePackageIsAlreadyIdentifiedLocally()
    {
        var manager = new WinGet();
        var package = BuildNodeJsPackage(manager, NodeJsLocalIdentifier);
        NativePackageHandler.AddLocalIdentifier(package, NodeJsLocalIdentifier);

        var veredict = manager.OperationHelper.GetResult(
            package,
            OperationType.Update,
            [],
            unchecked((int)0x8A150014)
        );

        OperationAssert.HasVeredict(veredict, OperationVeredict.Failure);
        Assert.False(package.OverridenOptions.WinGet_UseLocalIdentifier);
    }

    [Fact]
    public void WinGetUpdateDoesNotRetryWhenTheLocalIdentifierWouldBeReadAsAnOption()
    {
        var manager = new WinGet();
        var package = BuildNodeJsPackage(manager, "OpenJS.NodeJS.Unsafe");
        NativePackageHandler.AddLocalIdentifier(package, "--source");

        var veredict = manager.OperationHelper.GetResult(
            package,
            OperationType.Update,
            [],
            unchecked((int)0x8A150014)
        );

        OperationAssert.HasVeredict(veredict, OperationVeredict.Failure);
        Assert.False(package.OverridenOptions.WinGet_UseLocalIdentifier);
    }

    [Fact]
    public void WinGetUpdateUsesTheLocalIdentifierFromTheLatestListing()
    {
        var manager = new WinGet();
        SetCliToolKind(manager, WinGetCliToolKind.SystemWinGet);
        var package = BuildNodeJsPackage(manager, "OpenJS.NodeJS.Relisted");
        NativePackageHandler.AddLocalIdentifier(
            package,
            @"ARP\Machine\X64\{00000000-0000-0000-0000-000000000000}"
        );
        NativePackageHandler.AddLocalIdentifier(package, NodeJsLocalIdentifier);
        package.OverridenOptions.WinGet_UseLocalIdentifier = true;

        var parameters = manager.OperationHelper.GetParameters(
            package,
            new InstallOptions(),
            OperationType.Update
        );

        Assert.Contains($"\"{NodeJsLocalIdentifier}\"", parameters);
        Assert.DoesNotContain(
            "\"ARP\\Machine\\X64\\{00000000-0000-0000-0000-000000000000}\"",
            parameters
        );
    }

    [Fact]
    public void WinGetInstallDoesNotRetryWithTheLocalIdentifier()
    {
        var manager = new WinGet();
        var package = BuildNodeJsPackage(manager, "OpenJS.NodeJS.Install");
        NativePackageHandler.AddLocalIdentifier(package, NodeJsLocalIdentifier);

        var veredict = manager.OperationHelper.GetResult(
            package,
            OperationType.Install,
            [],
            unchecked((int)0x8A150014)
        );

        OperationAssert.HasVeredict(veredict, OperationVeredict.Failure);
        Assert.False(package.OverridenOptions.WinGet_UseLocalIdentifier);
    }

    [Fact]
    public void WinGetUpdateNotApplicableViaPingetRetriesWithoutScopeAndArchitecture()
    {
        var manager = new WinGet();
        SetCliToolKind(manager, WinGetCliToolKind.BundledPinget);
        var package = new PackageBuilder()
            .WithManager(manager)
            .WithId("JRSoftware.InnoSetup")
            .WithVersion("6.7.1")
            .WithNewVersion("6.7.3")
            .Build();
        package.OverridenOptions.Scope = PackageScope.Machine;

        var veredict = manager.OperationHelper.GetResult(
            package,
            OperationType.Update,
            [
                "Selecting applicable installer for this system...",
                "Error upgrading JRSoftware.InnoSetup: No applicable installer found",
            ],
            1
        );

        OperationAssert.HasVeredict(veredict, OperationVeredict.AutoRetry);
        Assert.True(package.OverridenOptions.WinGet_DropArchAndScope);
    }

    [Fact]
    public void WinGetGenericPingetFailureDoesNotRetry()
    {
        var manager = new WinGet();
        SetCliToolKind(manager, WinGetCliToolKind.BundledPinget);
        var package = new PackageBuilder()
            .WithManager(manager)
            .WithId("JRSoftware.InnoSetup")
            .WithVersion("6.7.1")
            .WithNewVersion("6.7.3")
            .Build();
        package.OverridenOptions.Scope = PackageScope.Machine;

        var veredict = manager.OperationHelper.GetResult(
            package,
            OperationType.Update,
            ["error: download failed"],
            1
        );

        OperationAssert.HasVeredict(veredict, OperationVeredict.Failure);
        Assert.False(package.OverridenOptions.WinGet_DropArchAndScope);
    }

    [Fact]
    public void WinGetUpdateNotApplicableViaPingetWithZeroExitCodeFails()
    {
        var manager = new WinGet();
        SetCliToolKind(manager, WinGetCliToolKind.BundledPinget);
        var package = new PackageBuilder()
            .WithManager(manager)
            .WithId("Contoso.Tool.NoUpgrade")
            .WithVersion("1.0.0")
            .WithNewVersion("2.0.0")
            .Build();

        var veredict = RunPingetNoUpgradeResult(manager, package, _ => ListResponseWith([], []));

        OperationAssert.HasVeredict(veredict, OperationVeredict.Failure);
        Assert.True(WinGetPkgOperationHelper.IsStuckUpgradeLoop(package));
    }

    [Fact]
    public void WinGetPingetNoUpgradeKeepsTheUpdateWhenASecondLookupStillOffersIt()
    {
        var manager = new WinGet();
        SetCliToolKind(manager, WinGetCliToolKind.BundledPinget);
        var package = new PackageBuilder()
            .WithManager(manager)
            .WithId("Contoso.Tool.StillOffered")
            .WithVersion("1.0.0")
            .WithNewVersion("2.0.0")
            .Build();

        var result = RunPingetNoUpgradeResult(
            manager,
            package,
            _ => ListResponseWith(
                [
                    new ListMatch
                    {
                        Name = "Contoso Tool",
                        Id = "Contoso.Tool.StillOffered",
                        LocalId = "Contoso.Tool.StillOffered",
                        InstalledVersion = "1.0.0",
                        AvailableVersion = "2.0.0",
                    },
                ],
                []
            )
        );

        OperationAssert.HasVeredict(result, OperationVeredict.Failure);
        Assert.False(WinGetPkgOperationHelper.IsStuckUpgradeLoop(package));
        Assert.True(WinGetPkgOperationHelper.ReportedUnconfirmedUpgradeLookup(package));
    }

    [Fact]
    public void WinGetPingetRecheckUsesLocalIdentifierAndTheEffectiveScope()
    {
        var manager = new WinGet();
        SetCliToolKind(manager, WinGetCliToolKind.BundledPinget);
        var package = BuildNodeJsPackage(manager, "OpenJS.NodeJS");
        NativePackageHandler.AddLocalIdentifier(package, NodeJsLocalIdentifier);
        package.OverridenOptions.WinGet_UseLocalIdentifier = true;
        ListQuery query = WinGetPkgOperationHelper.CreateUpgradeRecheckQuery(package);

        Assert.Equal(NodeJsLocalIdentifier, query.Id);
        Assert.Null(query.Name);
        Assert.True(query.Exact);
        Assert.Null(query.InstallScope);
    }

    [Fact]
    public void WinGetPingetRecheckPreservesAnExplicitPackageScope()
    {
        var manager = new WinGet();
        SetCliToolKind(manager, WinGetCliToolKind.BundledPinget);
        var package = BuildNodeJsPackage(manager, "OpenJS.NodeJS");
        package.OverridenOptions.Scope = PackageScope.User;
        ListQuery query = WinGetPkgOperationHelper.CreateUpgradeRecheckQuery(package);

        Assert.Equal(PackageScope.User, query.InstallScope);
    }

    [Fact]
    public void WinGetPingetNoUpgradeKeepsTheUpdateWhenTheSourceCannotBeRead()
    {
        var manager = new WinGet();
        SetCliToolKind(manager, WinGetCliToolKind.BundledPinget);
        var package = new PackageBuilder()
            .WithManager(manager)
            .WithId("Contoso.Tool.UnavailableSource")
            .WithVersion("1.0.0")
            .WithNewVersion("2.0.0")
            .Build();

        var result = RunPingetNoUpgradeResult(
            manager,
            package,
            _ => ListResponseWith([], ["source unavailable"])
        );

        OperationAssert.HasVeredict(result, OperationVeredict.Failure);
        Assert.False(WinGetPkgOperationHelper.IsStuckUpgradeLoop(package));
        Assert.True(WinGetPkgOperationHelper.ReportedUnconfirmedUpgradeLookup(package));
    }

    [Fact]
    public void WinGetPingetNoUpgradeKeepsTheUpdateWhenTheSecondLookupThrows()
    {
        var manager = new WinGet();
        SetCliToolKind(manager, WinGetCliToolKind.BundledPinget);
        var package = new PackageBuilder()
            .WithManager(manager)
            .WithId("Contoso.Tool.LookupError")
            .WithVersion("1.0.0")
            .WithNewVersion("2.0.0")
            .Build();

        var result = RunPingetNoUpgradeResult(
            manager,
            package,
            _ => throw new IOException("The index is locked")
        );

        OperationAssert.HasVeredict(result, OperationVeredict.Failure);
        Assert.False(WinGetPkgOperationHelper.IsStuckUpgradeLoop(package));
        Assert.True(WinGetPkgOperationHelper.ReportedUnconfirmedUpgradeLookup(package));
    }

    private static OperationVeredict RunPingetNoUpgradeResult(
        WinGet manager,
        IPackage package,
        Func<ListQuery, ListResponse> listUpgrades
    )
    {
        var original = WinGetPkgOperationHelper.ListUpgrades;
        WinGetPkgOperationHelper.ListUpgrades = listUpgrades;
        try
        {
            return manager.OperationHelper.GetResult(
                package,
                OperationType.Update,
                ["No applicable upgrade found."],
                0
            );
        }
        finally
        {
            WinGetPkgOperationHelper.ListUpgrades = original;
        }
    }

    private static ListResponse ListResponseWith(List<ListMatch> matches, List<string> warnings) =>
        new() { Matches = matches, Warnings = warnings };

    [Fact]
    public void WinGetUpdateNotApplicableSuppressesPhantomUpdate()
    {
        var manager = new WinGet();
        SetCliToolKind(manager, WinGetCliToolKind.SystemWinGet);
        var package = new PackageBuilder()
            .WithManager(manager)
            .WithId("Hugin.Hugin")
            .WithVersion("20.25.0")
            .WithNewVersion("2025.0.1")
            .Build();

        Assert.False(WinGetPkgOperationHelper.IsStuckUpgradeLoop(package));

        var veredict = manager.OperationHelper.GetResult(
            package,
            OperationType.Update,
            [],
            unchecked((int)0x8A15002B)
        );

        OperationAssert.HasVeredict(veredict, OperationVeredict.Failure);
        Assert.True(WinGetPkgOperationHelper.IsStuckUpgradeLoop(package));

        var newerUpdate = new PackageBuilder()
            .WithManager(manager)
            .WithId("Hugin.Hugin")
            .WithVersion("20.25.0")
            .WithNewVersion("2026.0.0")
            .Build();
        Assert.False(WinGetPkgOperationHelper.IsStuckUpgradeLoop(newerUpdate));
    }

    private static void SetCliToolKind(WinGet manager, WinGetCliToolKind kind)
    {
        typeof(WinGet)
            .GetProperty(nameof(WinGet.SelectedCliToolKind), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetSetMethod(nonPublic: true)!
            .Invoke(manager, [kind]);
    }

    private sealed class TestableWinGet : WinGet
    {
        public IReadOnlyList<Package> InvokeGetInstalledPackages() => base.GetInstalledPackages_UnSafe();
    }

    private static IManagerSource GetExpectedSource(WinGet manager, LocalSourceKind expectedSourceKind) =>
        expectedSourceKind switch
        {
            LocalSourceKind.MicrosoftStore => manager.MicrosoftStoreSource,
            LocalSourceKind.LocalPc => manager.LocalPcSource,
            LocalSourceKind.Android => manager.AndroidSubsystemSource,
            LocalSourceKind.Steam => manager.SteamSource,
            LocalSourceKind.Ubisoft => manager.UbisoftConnectSource,
            LocalSourceKind.Gog => manager.GOGSource,
            _ => throw new ArgumentOutOfRangeException(nameof(expectedSourceKind)),
        };

    private static void SetNoPackagesHaveBeenLoaded(bool value)
    {
        typeof(WinGet)
            .GetProperty(nameof(WinGet.NO_PACKAGES_HAVE_BEEN_LOADED))!
            .GetSetMethod(nonPublic: true)!
            .Invoke(null, [value]);
    }

    private static IPackage CreatePingetQueryPackage()
    {
        return new PackageBuilder()
            .WithManager(new WinGet())
            .WithName("Contoso Tool")
            .WithId("Contoso.Tool")
            .WithVersion("1.2.3")
            .Build();
    }

    private static ShowResult CreatePingetShowResult(
        string? description = "Contoso description",
        string? shortDescription = null,
        IReadOnlyList<string>? installerUrls = null
    )
    {
        var package = new SearchMatch
        {
            SourceName = "winget",
            SourceKind = SourceKind.PreIndexed,
            Id = "Contoso.Tool",
            Name = "Contoso Tool",
            Version = "1.2.3",
        };
        var installer = new Installer
        {
            Architecture = "x64",
            InstallerType = "exe",
            Url = "https://example.test/installer.exe",
            Sha256 = "ABC123",
            ReleaseDate = "2026-04-27",
            PackageDependencies = ["Contoso.Dependency [2.0]"],
        };
        List<Installer> installers = installerUrls is null
            ? [installer]
            : [.. installerUrls.Select(url => installer with { Url = url })];

        return new ShowResult
        {
            Package = package,
            Manifest = new Manifest
            {
                Id = "Contoso.Tool",
                Name = "Contoso Tool",
                Version = "1.2.3",
                Author = "Contoso",
                Description = description,
                ShortDescription = shortDescription,
                License = "MIT",
                PackageUrl = "https://example.test/tool",
                Publisher = "Contoso Ltd.",
                ReleaseNotes = "Release notes",
                Tags = ["utility"],
                PackageDependencies = ["Contoso.Runtime"],
                Installers = installers,
            },
            SelectedInstaller = installers.FirstOrDefault(),
            StructuredDocument = new Dictionary<string, object?>(),
        };
    }

    private static ShowResult CreateScopedPingetShowResult(
        string? requestedScope,
        IReadOnlyList<string>? scopes = null
    )
    {
        ShowResult result = CreatePingetShowResult();
        Installer template = result.Manifest.Installers[0];
        List<Installer> installers =
        [
            .. (scopes ?? [PackageScope.User, PackageScope.Machine]).Select(scope =>
                template with { Scope = scope, Url = $"https://example.test/{scope}.exe" }
            ),
        ];

        return result with
        {
            Manifest = result.Manifest with { Installers = installers },
            SelectedInstaller = installers.FirstOrDefault(installer =>
                requestedScope is null || installer.Scope == requestedScope
            ),
        };
    }

    public enum LocalSourceKind
    {
        MicrosoftStore,
        LocalPc,
        Android,
        Steam,
        Ubisoft,
        Gog,
    }

    private sealed class TestWinGetManagerHelper : IWinGetManagerHelper
    {
        public Func<IReadOnlyList<Package>> GetAvailableUpdatesHandler { get; set; } = static () => [];
        public Func<IReadOnlyList<Package>> GetInstalledPackagesHandler { get; set; } = static () => [];
        public Func<string, IReadOnlyList<Package>> FindPackagesHandler { get; set; } = static _ => [];
        public Func<IReadOnlyList<IManagerSource>> GetSourcesHandler { get; set; } = static () => [];
        public Func<IPackage, IReadOnlyList<string>> GetInstallableVersionsHandler { get; set; } =
            static _ => [];
        public Action<IPackageDetails> GetPackageDetailsHandler { get; set; } = static _ => { };

        public IReadOnlyList<Package> GetAvailableUpdates_UnSafe() => GetAvailableUpdatesHandler();

        public IReadOnlyList<Package> GetInstalledPackages_UnSafe() => GetInstalledPackagesHandler();

        public IReadOnlyList<Package> FindPackages_UnSafe(string query) => FindPackagesHandler(query);

        public IReadOnlyList<IManagerSource> GetSources_UnSafe() => GetSourcesHandler();

        public IReadOnlyList<string> GetInstallableVersions_Unsafe(IPackage package) =>
            GetInstallableVersionsHandler(package);

        public void GetPackageDetails_UnSafe(IPackageDetails details) => GetPackageDetailsHandler(details);
    }

    private sealed class TestPingetPackageDetailsProvider(Action<IPackageDetails> handler)
        : IPingetPackageDetailsProvider
    {
        public bool LoadPackageDetails(IPackageDetails details, INativeTaskLogger logger)
        {
            handler(details);
            return true;
        }
    }

    private sealed class TestNativeTaskLogger : INativeTaskLogger
    {
        public List<string> Lines { get; } = [];
        public int? ReturnCode { get; private set; }

        public IReadOnlyList<string> AsColoredString(bool verbose = false) => Lines;

        public void Close(int returnCode) => ReturnCode = returnCode;

        public void Error(Exception? e) => Lines.Add(e?.Message ?? "");

        public void Error(IReadOnlyList<string> lines) => Lines.AddRange(lines);

        public void Error(string? line) => Lines.Add(line ?? "");

        public void Log(IReadOnlyList<string> lines) => Lines.AddRange(lines);

        public void Log(string? line) => Lines.Add(line ?? "");
    }
}
#endif
