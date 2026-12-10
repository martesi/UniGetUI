using System.Globalization;
using System.Text.Json.Nodes;
using UniGetUI.Core.Data;
using UniGetUI.Core.SettingsEngine;
using UniGetUI.Core.SettingsEngine.SecureSettings;
using UniGetUI.Interface.Enums;
using UniGetUI.PackageEngine.Classes.Packages.Classes;
using UniGetUI.PackageEngine.Classes.Serializable;
using UniGetUI.PackageEngine.Interfaces;
using UniGetUI.PackageEngine.PackageClasses;
using UniGetUI.PackageEngine.PackageLoader;
using UniGetUI.PackageEngine.Serializable;
using UniGetUI.PackageEngine.Structs;
using UniGetUI.PackageEngine.Tests.Infrastructure.Builders;
using UniGetUI.PackageEngine.Tests.Infrastructure.Fakes;

namespace UniGetUI.PackageEngine.Tests;

public sealed class UpgradablePackagesLoaderTests : IDisposable
{
    private readonly string _testRoot = Path.Combine(
        Path.GetTempPath(),
        nameof(UpgradablePackagesLoaderTests),
        Guid.NewGuid().ToString("N")
    );

    public UpgradablePackagesLoaderTests()
    {
        Directory.CreateDirectory(_testRoot);
        CoreData.TEST_DataDirectoryOverride = Path.Combine(_testRoot, "Data");
        SecureSettings.TEST_SecureSettingsRootOverride = Path.Combine(_testRoot, "SecureSettings");
        Directory.CreateDirectory(CoreData.UniGetUIUserConfigurationDirectory);
        Directory.CreateDirectory(CoreData.UniGetUIInstallationOptionsDirectory);
        Settings.ResetSettings();
    }

    public void Dispose()
    {
        Settings.ResetSettings();
        CoreData.TEST_DataDirectoryOverride = null;
        SecureSettings.TEST_SecureSettingsRootOverride = null;
        if (Directory.Exists(_testRoot))
        {
            Directory.Delete(_testRoot, recursive: true);
        }
    }

    [Fact]
    public async Task EvaluatePackageAsync_SkipsMinorUpdatesWhenConfigured()
    {
        var manager = new PackageManagerBuilder().Build();
        _ = new InstalledPackagesLoader([manager]);
        _ = new DiscoverablePackagesLoader([manager]);
        var loader = new TestUpgradablePackagesLoader([manager]);
        var package = new PackageBuilder()
            .WithManager(manager)
            .WithId("Contoso.Tool")
            .WithVersion("1.0.0")
            .WithNewVersion("1.0.1")
            .Build();

        InstallOptionsFactory.SaveForPackage(
            new InstallOptions
            {
                OverridesNextLevelOpts = true,
                SkipMinorUpdates = true,
            },
            package
        );

        Assert.False(await loader.EvaluatePackageAsync(package));
    }

    [Fact]
    public async Task EvaluatePackageAsync_RespectsSkipMinorLevel()
    {
        var manager = new PackageManagerBuilder().Build();
        _ = new InstalledPackagesLoader([manager]);
        _ = new DiscoverablePackagesLoader([manager]);
        var loader = new TestUpgradablePackagesLoader([manager]);
        var package = new PackageBuilder()
            .WithManager(manager)
            .WithId("Contoso.FourPart")
            .WithVersion("3.4.5.6")
            .WithNewVersion("3.4.6.6")
            .Build();

        InstallOptionsFactory.SaveForPackage(
            new InstallOptions
            {
                OverridesNextLevelOpts = true,
                SkipMinorUpdates = true,
                SkipMinorUpdatesLevel = 4,
            },
            package
        );
        Assert.True(await loader.EvaluatePackageAsync(package));

        InstallOptionsFactory.SaveForPackage(
            new InstallOptions
            {
                OverridesNextLevelOpts = true,
                SkipMinorUpdates = true,
                SkipMinorUpdatesLevel = InstallOptions.DefaultSkipMinorLevel,
            },
            package
        );
        Assert.False(await loader.EvaluatePackageAsync(package));
    }

    [Fact]
    public async Task EvaluatePackageAsync_SkipsIgnoredAndSupersededPackages()
    {
        var manager = new PackageManagerBuilder().Build();
        var installedLoader = new InstalledPackagesLoader([manager]);
        _ = new DiscoverablePackagesLoader([manager]);
        var loader = new TestUpgradablePackagesLoader([manager]);
        var ignoredPackage = new PackageBuilder()
            .WithManager(manager)
            .WithId("Contoso.Ignored")
            .WithVersion("1.0.0")
            .WithNewVersion("2.0.0")
            .Build();
        var supersededPackage = new PackageBuilder()
            .WithManager(manager)
            .WithId("Contoso.Superseded")
            .WithVersion("1.0.0")
            .WithNewVersion("2.0.0")
            .Build();

        await ignoredPackage.AddToIgnoredUpdatesAsync("2.0.0");
        await installedLoader.AddForeign(
            new PackageBuilder()
                .WithManager(manager)
                .WithId("Contoso.Superseded")
                .WithVersion("3.0.0")
                .Build()
        );

        Assert.False(await loader.EvaluatePackageAsync(ignoredPackage));
        Assert.Contains("Contoso.Ignored", loader.IgnoredPackages.Keys);
        Assert.False(await loader.EvaluatePackageAsync(supersededPackage));
    }

    [Theory]
    [InlineData("2.0.0")]
    [InlineData("*")]
    public async Task IgnoreRuleSurvivesABundleRoundTrip(string ignoredVersion)
    {
        var (manager, installed) = InstalledPackageForBundle();
        await installed.AddToIgnoredUpdatesAsync(ignoredVersion);
        string bundleEntry = (await installed.AsSerializableAsync()).AsJsonString();
        await installed.RemoveFromIgnoredUpdatesAsync();

        var registered = await ImportBundleEntry(bundleEntry, manager, installed);

        Assert.Equal(ignoredVersion, await registered.GetIgnoredUpdatesVersionAsync());
    }

    [Theory]
    [InlineData(-5)]
    [InlineData(5)]
    public async Task ImportRestoresOnlyAnActivePause(int days)
    {
        var (manager, installed) = InstalledPackageForBundle();
        string pause = "<" + DateTime.Today.AddDays(days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var entry = await installed.AsSerializableAsync();
        entry.Updates.IgnoredVersion = pause;
        entry.Updates.UpdatesIgnored = true;

        var registered = await ImportBundleEntry(entry.AsJsonString(), manager, installed);

        Assert.Equal(days > 0 ? pause : "", await registered.GetIgnoredUpdatesVersionAsync());
    }

    private static (IPackageManager Manager, IPackage Installed) InstalledPackageForBundle()
    {
        var manager = new PackageManagerBuilder().Build();
        _ = new InstalledPackagesLoader([manager]);
        _ = new DiscoverablePackagesLoader([manager]);
        _ = new TestUpgradablePackagesLoader([manager]);
        var installed = new PackageBuilder()
            .WithManager(manager)
            .WithId("Contoso.Tool")
            .WithVersion("1.0.0")
            .Build();
        return (manager, installed);
    }

    private static Task<Package> ImportBundleEntry(string entry, IPackageManager manager, IPackage installed) =>
        new ImportedPackage(
            new SerializablePackage(JsonNode.Parse(entry)!),
            manager,
            installed.Source
        ).RegisterAndGetPackageAsync();

    // Regression test for issue #5293: the installed version carried a Homebrew build revision
    // ("18.4_1"), which the version parser read as 18.41. That compared as greater than the
    // available 18.6, so the loader discarded the update and it never reached the UI.
    [Fact]
    public async Task EvaluatePackageAsync_KeepsUpdateWhenInstalledVersionHasBuildRevision()
    {
        var manager = new PackageManagerBuilder().Build();
        var installedLoader = new InstalledPackagesLoader([manager]);
        _ = new DiscoverablePackagesLoader([manager]);
        var loader = new TestUpgradablePackagesLoader([manager]);

        await installedLoader.AddForeign(
            new PackageBuilder()
                .WithManager(manager)
                .WithId("postgresql@18")
                .WithVersion("18.4_1")
                .Build()
        );

        var package = new PackageBuilder()
            .WithManager(manager)
            .WithId("postgresql@18")
            .WithVersion("18.4_1")
            .WithNewVersion("18.6")
            .Build();

        Assert.True(await loader.EvaluatePackageAsync(package));
    }

    [Fact]
    public async Task EvaluatePackageAsync_RejectsOlderOfferedVersionWithoutTheInstalledList()
    {
        var manager = new PackageManagerBuilder().Build();
        _ = new InstalledPackagesLoader([manager]);
        _ = new DiscoverablePackagesLoader([manager]);
        var loader = new TestUpgradablePackagesLoader([manager]);

        var package = new PackageBuilder()
            .WithManager(manager)
            .WithId("Daum.PotPlayer")
            .WithVersion("260819")
            .WithNewVersion("210428")
            .Build();

        Assert.False(await loader.EvaluatePackageAsync(package));
    }

    [Theory]
    [InlineData("stable")]
    [InlineData("latest")]
    [InlineData("2.0.0_rc1")]
    public async Task EvaluatePackageAsync_KeepsUpdatesWhoseOfferedVersionCannotBeParsed(string newVersion)
    {
        var manager = new PackageManagerBuilder().Build();
        _ = new InstalledPackagesLoader([manager]);
        _ = new DiscoverablePackagesLoader([manager]);
        var loader = new TestUpgradablePackagesLoader([manager]);

        var package = new PackageBuilder()
            .WithManager(manager)
            .WithId("org.contoso.Flatpak")
            .WithVersion("3.2.1")
            .WithNewVersion(newVersion)
            .Build();

        Assert.True(await loader.EvaluatePackageAsync(package));
    }

    [Fact]
    public async Task EvaluatePackageAsync_KeepsUpdatesWhenTheInstalledVersionIsUnknown()
    {
        var manager = new PackageManagerBuilder().Build();
        _ = new InstalledPackagesLoader([manager]);
        _ = new DiscoverablePackagesLoader([manager]);
        var loader = new TestUpgradablePackagesLoader([manager]);

        var package = new PackageBuilder()
            .WithManager(manager)
            .WithId("Contoso.Unversioned")
            .WithVersion("Unknown")
            .WithNewVersion("210428")
            .Build();

        Assert.True(await loader.EvaluatePackageAsync(package));
    }

    [Fact]
    public async Task ApplyWhenAddingPackageAsync_UpdatesDiscoverableAndInstalledTags()
    {
        var manager = new PackageManagerBuilder().Build();
        var installedLoader = new InstalledPackagesLoader([manager]);
        var discoverableLoader = new DiscoverablePackagesLoader([manager]);
        var loader = new TestUpgradablePackagesLoader([manager]);
        var availablePackage = new PackageBuilder().WithManager(manager).WithId("Contoso.Tagged").Build();
        var installedPackage = new PackageBuilder().WithManager(manager).WithId("Contoso.Tagged").Build();
        var upgradablePackage = new PackageBuilder()
            .WithManager(manager)
            .WithId("Contoso.Tagged")
            .WithVersion("1.0.0")
            .WithNewVersion("2.0.0")
            .Build();

        await discoverableLoader.AddForeign(availablePackage);
        await installedLoader.AddForeign(installedPackage);

        await loader.ApplyWhenAddingPackageAsync(upgradablePackage);

        Assert.Equal(PackageTag.IsUpgradable, availablePackage.Tag);
        Assert.Equal(PackageTag.IsUpgradable, installedPackage.Tag);
    }

    [Fact]
    public void IgnoredUpdateLookupMatchesManagerAndFullPackageId()
    {
        var manager = new PackageManagerBuilder().WithName("Alpha").Build();
        var otherManager = new PackageManagerBuilder().WithName("Beta").Build();
        _ = new InstalledPackagesLoader([manager, otherManager]);
        var loader = new TestUpgradablePackagesLoader([manager, otherManager]);
        var update = new PackageBuilder()
            .WithManager(manager)
            .WithId("MSIX\\Contoso.Tool")
            .WithVersion("1.0.0")
            .WithNewVersion("2.0.0")
            .Build();
        loader.IgnoredPackages[update.Id] = update;

        Assert.Same(update, IgnoredUpdatesDatabase.GetAvailableUpdate("alpha\\MSIX\\Contoso.Tool"));
        Assert.Null(IgnoredUpdatesDatabase.GetAvailableUpdate("beta\\MSIX\\Contoso.Tool"));
        Assert.Null(IgnoredUpdatesDatabase.GetAvailableUpdate("alpha\\Contoso.Tool"));
    }

    [Theory]
    [InlineData("2.0.0", false)]
    [InlineData("2.1.0", false)]
    [InlineData("1.5.0", true)]
    public void IgnoredUpdateCacheRetainsOnlyVersionsNewerThanTheInstalledVersion(
        string installedVersion,
        bool kept
    )
    {
        var manager = new PackageManagerBuilder().WithName("Alpha").Build();
        var loader = new TestUpgradablePackagesLoader([manager]);
        var update = new PackageBuilder()
            .WithManager(manager)
            .WithId("Contoso.Tool")
            .WithVersion("1.0.0")
            .WithNewVersion("2.0.0")
            .Build();
        loader.IgnoredPackages[update.Id] = update;

        IgnoredUpdatesDatabase.ForgetAvailableUpdate(update, installedVersion);

        Assert.Equal(kept, loader.IgnoredPackages.ContainsKey(update.Id));
    }

    [Theory]
    [InlineData("120", 120000)]
    [InlineData("not-a-number", 3600000)]
    public void StartTimer_UsesConfiguredIntervalOrDefault(string configuredValue, double expectedInterval)
    {
        var manager = new PackageManagerBuilder().Build();
        _ = new InstalledPackagesLoader([manager]);
        _ = new DiscoverablePackagesLoader([manager]);
        var loader = new TestUpgradablePackagesLoader([manager]);
        Settings.Set(Settings.K.DisableAutoCheckforUpdates, false);
        Settings.SetValue(Settings.K.UpdatesCheckInterval, configuredValue);

        loader.StartTimer();

        Assert.Equal(expectedInterval, loader.GetTimerIntervalMilliseconds());
    }
}
