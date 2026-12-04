using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using sWinShortcuts.Services;
using sWinShortcuts.ViewModels;
using Tests.Fakes;
using Xunit;

namespace Tests;

// UpdateCheckService: the pure parse/compare core is tested directly; the service-level tests use
// the internal seam ctor (inline enqueue, canned fetch, temp-dir settings path).
//
// CI-PIN RULE — every service-level test sets CurrentVersion explicitly. A ci.yml release run
// builds this test project with -p:IsReleaseBuild=true, and that MSBuild global property
// propagates to the referenced app project, so ambient BuildInfo.Version is "X.Y.Z" in a
// release run but "X.Y.Z-dev" locally and in other CI runs. An unpinned test would pass in one host and
// pass vacuously (or fail) in the other.
// Convention: tests expecting >=1 fetch pin "1.0.0"; the dev-build test pins "1.0.0-dev".
public sealed class UpdateCheckServiceTests
{
    private const string NewerReleasePayload = "{\"tag_name\":\"v1.2.0\"}";

    // ---- pure helpers ----

    [Theory]
    [InlineData("v1.0.0", 1, 0, 0)]
    [InlineData("V2.10.3", 2, 10, 3)]     // prefix is OrdinalIgnoreCase
    [InlineData(" v0.4.12 ", 0, 4, 12)]   // surrounding whitespace is trimmed
    public void ParseReleaseTag_SemVerTag_ReturnsVersion(string tagName, int major, int minor, int patch)
    {
        Assert.Equal(new Version(major, minor, patch), UpdateCheckService.ParseReleaseTag(tagName));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1.2.3")]
    [InlineData("build-164")]
    [InlineData("v1.2")]
    [InlineData("v1.2.3.4")]
    [InlineData("v1.2.3-beta.1")]
    [InlineData("v1.2.3+abc")]
    [InlineData("v01.2.3")]
    [InlineData("v1.02.3")]
    [InlineData("v1.2.03")]
    [InlineData("v-1.0.0")]
    [InlineData("v1.x.0")]
    public void ParseReleaseTag_NonReleaseFormat_ReturnsNull(string? tagName)
    {
        Assert.Null(UpdateCheckService.ParseReleaseTag(tagName));
    }

    [Theory]
    [InlineData("1.0.0", 1, 0, 0)]
    [InlineData(" 2.10.3 ", 2, 10, 3)]
    public void ParseCurrent_ReleaseVersion_ReturnsVersion(string version, int major, int minor, int patch)
    {
        Assert.Equal(new Version(major, minor, patch), UpdateCheckService.ParseCurrent(version));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("dev")]
    [InlineData("1.0.0-dev")]
    [InlineData("v1.0.0")]
    [InlineData("1.0")]
    [InlineData("1.0.0.0")]
    [InlineData("01.0.0")]
    public void ParseCurrent_DevOrMalformedVersion_ReturnsNull(string? version)
    {
        Assert.Null(UpdateCheckService.ParseCurrent(version));
    }

    [Fact]
    public void ParseLatestTag_ValidGithubPayload_ReturnsTagName()
    {
        // Trimmed real releases/latest payload shape (irrelevant sibling members included).
        var json = "{\"url\":\"https://api.github.com/repos/luisf371/sWinShortcuts/releases/1\","
            + "\"tag_name\":\"v1.2.0\","
            + "\"html_url\":\"https://github.com/luisf371/sWinShortcuts/releases/tag/v1.2.0\"}";

        Assert.Equal("v1.2.0", UpdateCheckService.ParseLatestTag(json));
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("{\"tag_name\":\"v1.2.0\"")] // truncated JSON
    public void ParseLatestTag_MalformedJson_ReturnsNull(string json)
    {
        Assert.Null(UpdateCheckService.ParseLatestTag(json));
    }

    [Theory]
    [InlineData("{\"name\":\"v1\",\"html_url\":\"https://github.com/x\"}")] // no tag_name
    [InlineData("{\"tag_name\":42}")]                                        // tag_name not a string
    public void ParseLatestTag_MissingTagName_ReturnsNull(string json)
    {
        Assert.Null(UpdateCheckService.ParseLatestTag(json));
    }

    [Theory]
    [InlineData(1, 0, 1, "1.0.0")]
    [InlineData(1, 10, 0, "1.2.0")] // numeric comparison, not string sort
    [InlineData(2, 0, 0, "1.9.9")]
    public void ShouldNotify_LatestGreaterThanCurrent_True(int major, int minor, int patch, string current)
    {
        Assert.True(UpdateCheckService.ShouldNotify(new Version(major, minor, patch), current));
    }

    [Theory]
    [InlineData(1, 0, 0, "1.0.0")] // equal
    [InlineData(1, 0, 0, "1.0.1")] // older patch
    [InlineData(1, 2, 0, "1.10.0")] // older minor
    public void ShouldNotify_EqualOrOlder_ReturnsFalse(int major, int minor, int patch, string current)
    {
        Assert.False(UpdateCheckService.ShouldNotify(new Version(major, minor, patch), current));
    }

    [Theory]
    [InlineData("1.0.0-dev")]
    [InlineData("dev")]
    public void ShouldNotify_CurrentIsDevBuild_ReturnsFalse(string current)
    {
        Assert.False(UpdateCheckService.ShouldNotify(new Version(2, 0, 0), current));
    }

    [Fact]
    public void ShouldNotify_NullLatest_ReturnsFalse()
    {
        Assert.False(UpdateCheckService.ShouldNotify(null, "1.0.0"));
    }

    // ---- service level (seam ctor; CurrentVersion always pinned per the CI-pin rule) ----

    [Fact]
    public async Task CheckAsync_NewerRelease_NotifiesViewModel()
    {
        var vm = BuildViewModel();
        var fetch = new FakeFetch(NewerReleasePayload);
        var service = BuildService(vm, fetch, MakeSettingsPath(), currentVersion: "1.0.0");

        await service.CheckAsync();

        Assert.True(vm.UpdateAvailable);
        Assert.True(vm.ShowUpdateBanner);
        Assert.Contains("v1.2.0", vm.UpdateBannerText);
        Assert.Contains("v1.0.0", vm.UpdateBannerText);
    }

    [Fact]
    public async Task CheckAsync_Disabled_DoesNotFetch()
    {
        var vm = BuildViewModel();
        var fetch = new FakeFetch(NewerReleasePayload);
        // Release version, so this exercises the !Enabled early-out and not the dev-build guard.
        var service = BuildService(vm, fetch, MakeSettingsPath(), currentVersion: "1.0.0");
        service.Enabled = false;

        await service.CheckAsync();

        Assert.Equal(0, fetch.CallCount);
        Assert.False(vm.UpdateAvailable);
    }

    [Fact]
    public async Task CheckAsync_DevBuild_DoesNotFetch()
    {
        var vm = BuildViewModel();
        var fetch = new FakeFetch(NewerReleasePayload);
        // Pinned "1.0.0-dev" (never the ambient stamp): proves the guard precedes the fetch entirely.
        var service = BuildService(vm, fetch, MakeSettingsPath(), currentVersion: "1.0.0-dev");

        await service.CheckAsync();

        Assert.Equal(0, fetch.CallCount);
        Assert.False(vm.UpdateAvailable);
    }

    [Fact]
    public async Task CheckAsync_FetchThrows_DoesNotThrowAndDoesNotNotify()
    {
        var vm = BuildViewModel();
        var fetch = new FakeFetch(_ => throw new InvalidOperationException("offline"));
        var service = BuildService(vm, fetch, MakeSettingsPath(), currentVersion: "1.0.0");

        // D5: any fetch failure is swallowed by the service itself — an escaped exception here
        // fails the test directly, which is exactly the "does not throw" assertion.
        await service.CheckAsync();

        Assert.Equal(1, fetch.CallCount);
        Assert.False(vm.UpdateAvailable);
    }

    [Theory]
    [InlineData("{\"tag_name\":\"build-164\"}")]
    [InlineData("{\"tag_name\":\"v2.0.0-beta.1\"}")]
    [InlineData("{\"tag_name\":\"v1.0\"}")]
    public async Task CheckAsync_UnparseableOrPrereleaseTag_DoesNotNotify(string payload)
    {
        var vm = BuildViewModel();
        var fetch = new FakeFetch(payload);
        var service = BuildService(vm, fetch, MakeSettingsPath(), currentVersion: "1.0.0");

        await service.CheckAsync();

        Assert.Equal(1, fetch.CallCount);
        Assert.False(vm.UpdateAvailable);
    }

    [Fact]
    public async Task CheckAsync_InFlightSecondCall_SkipsFetch()
    {
        var vm = BuildViewModel();
        var entered = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var calls = 0;

        async Task<string?> Gated(CancellationToken ct)
        {
            Interlocked.Increment(ref calls);
            entered.SetResult();
            await release.Task;
            return NewerReleasePayload;
        }

        var service = new UpdateCheckService(vm, new NullLoggerService(), enqueue: a => a(), fetch: Gated,
            settingsPath: MakeSettingsPath())
        {
            Enabled = true,
            CurrentVersion = "1.0.0",
        };

        var first = service.CheckAsync();
        await entered.Task;                 // the first check is now parked inside its fetch
        var second = service.CheckAsync();  // single-flight: must complete without touching fetch
        await second;

        Assert.Equal(1, Volatile.Read(ref calls));

        release.SetResult();
        await first;

        Assert.Equal(1, calls);             // exactly one fetch total
        Assert.True(vm.UpdateAvailable);    // the surviving fetch delivered its result
    }

    [Fact]
    public async Task CheckAsync_DisabledBeforeQueuedNotification_DoesNotNotify()
    {
        var vm = BuildViewModel();
        Action? queued = null;
        var service = new UpdateCheckService(vm, new NullLoggerService(), enqueue: action => queued = action,
            fetch: _ => Task.FromResult<string?>(NewerReleasePayload), settingsPath: MakeSettingsPath())
        {
            Enabled = true,
            CurrentVersion = "1.0.0",
        };

        await service.CheckAsync();
        var notification = Assert.IsType<Action>(queued);

        service.Enabled = false;
        notification();

        Assert.False(vm.UpdateAvailable);
    }

    [Fact]
    public void Start_MissingOrDisabledKey_DoesNotFetch()
    {
        var vm = BuildViewModel();
        var fetch = new FakeFetch(NewerReleasePayload);
        var service = BuildService(vm, fetch, MakeSettingsPath(), currentVersion: "1.0.0");
        service.InitialDelay = TimeSpan.Zero;

        service.Start(); // no INI file in the temp dir -> absent key -> disabled

        Assert.False(service.Enabled);
        Assert.Equal(0, fetch.CallCount);
        Assert.False(vm.UpdateAvailable);
    }

    [Fact]
    public async Task Start_EnabledKey_FetchesAfterDelay()
    {
        var root = Path.Combine(Path.GetTempPath(), "sWinShortcutsTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var settingsPath = Path.Combine(root, "sWinShortcuts.ini");
            File.WriteAllText(settingsPath, "[App]\r\nCheckForUpdates=true\r\n");

            var vm = BuildViewModel();
            var fetch = new FakeFetch(NewerReleasePayload);
            var service = BuildService(vm, fetch, settingsPath, currentVersion: "1.0.0");
            service.InitialDelay = TimeSpan.Zero;

            service.Start();

            // Deterministic wait on observable outcome (no bare Task.Delay): the delayed check has
            // run to completion — exactly one fetch, banner state applied via the enqueue seam.
            await WaitForAsync(() => vm.UpdateAvailable);
            Assert.True(vm.ShowUpdateBanner);
            Assert.Equal(1, fetch.CallCount);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // ---- view model ----

    [Fact]
    public void DismissUpdateBanner_HidesBannerWithoutClearingAvailability()
    {
        var vm = BuildViewModel();
        vm.NotifyUpdateAvailable("1.2.0", "1.0.0");

        Assert.True(vm.UpdateAvailable);
        Assert.True(vm.ShowUpdateBanner);

        vm.DismissUpdateBannerCommand.Execute(null);

        Assert.True(vm.UpdateAvailable);
        Assert.False(vm.ShowUpdateBanner);

        // ACCEPTANCE (D7): dismissal is session-sticky. A second notify that finds another version
        // must NOT re-show the banner — NotifyUpdateAvailable never resets UpdateBannerDismissed;
        // only a process restart clears it.
        vm.NotifyUpdateAvailable("1.3.0", "1.0.0");
        Assert.True(vm.UpdateAvailable);
        Assert.True(vm.UpdateBannerDismissed);
        Assert.False(vm.ShowUpdateBanner);
    }

    // ---- helpers ----

    private static MainViewModel BuildViewModel()
        => new(new ProfileManager(new InMemoryProfileStore()), new FakeDialogService(),
            new FakeDisplayService(), new RecordingColorControlService());

    private static UpdateCheckService BuildService(MainViewModel vm, FakeFetch fetch, string settingsPath,
        string currentVersion)
        => new(vm, new NullLoggerService(), enqueue: a => a(), fetch: fetch.Invoke, settingsPath: settingsPath)
        {
            Enabled = true,
            CurrentVersion = currentVersion,
        };

    // A settings path in a temp dir that is NEVER created: IniDocument.Load no-ops on a missing
    // file and the service only reads it, so no directory is made and nothing needs cleaning up.
    private static string MakeSettingsPath()
        => Path.Combine(Path.GetTempPath(), "sWinShortcutsTests_" + Guid.NewGuid().ToString("N"),
            "sWinShortcuts.ini");

    /// <summary>Fetch fake: counts calls, returns a canned payload (or throws / gates via impl).</summary>
    private sealed class FakeFetch
    {
        private readonly Func<CancellationToken, Task<string?>> _impl;
        private int _callCount;

        public int CallCount => Volatile.Read(ref _callCount);

        public FakeFetch(string? payload)
            => _impl = _ => Task.FromResult(payload);

        public FakeFetch(Func<CancellationToken, Task<string?>> impl)
            => _impl = impl;

        public Task<string?> Invoke(CancellationToken ct)
        {
            Interlocked.Increment(ref _callCount);
            return _impl(ct);
        }
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Timed out waiting for the update-check condition.");
            }

            await Task.Delay(10);
        }
    }
}
