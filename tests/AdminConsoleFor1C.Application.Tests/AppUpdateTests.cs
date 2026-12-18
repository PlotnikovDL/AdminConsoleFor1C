using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Settings;
using AdminConsoleFor1C.Infrastructure.Services;

namespace AdminConsoleFor1C.Application.Tests;

public sealed class AppUpdateTests : IDisposable
{
    private readonly string tempDir = Path.Combine(Path.GetTempPath(), "AdminConsoleFor1C-UpdateTests-" + Guid.NewGuid().ToString("N"));
    private readonly string appDir;
    private readonly string updatesDir;

    public AppUpdateTests()
    {
        appDir = Path.Combine(tempDir, "app");
        updatesDir = Path.Combine(tempDir, "updates");
        Directory.CreateDirectory(appDir);
        File.WriteAllText(Path.Combine(appDir, PortableUpdateApplier.ExecutableFileName), "old-exe");
    }

    public void Dispose()
    {
        if (Directory.Exists(tempDir))
            Directory.Delete(tempDir, recursive: true);
    }

    [Fact]
    public void SettingsStoreRoundTripsAndValidatesAutoUpdateFields()
    {
        var path = Path.Combine(tempDir, "settings.json");
        var checkedAt = new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);
        var store = new JsonAppSettingsStore(path);
        store.Save(new AppSettings
        {
            AutoCheckUpdatesOnStartup = false,
            LastUpdateCheckUtc = checkedAt
        });

        var reloaded = new JsonAppSettingsStore(path).Load();
        Assert.False(reloaded.AutoCheckUpdatesOnStartup);
        Assert.Equal(checkedAt, reloaded.LastUpdateCheckUtc);

        File.WriteAllText(path, """{ "autoCheckUpdatesOnStartup": "yes", "lastUpdateCheckUtc": "bad-date" }""", new UTF8Encoding(false));
        var badStore = new JsonAppSettingsStore(path);
        var badLoaded = badStore.Load();
        Assert.NotNull(badStore.LastLoadWarning);
        Assert.True(badLoaded.AutoCheckUpdatesOnStartup);
        Assert.Null(badLoaded.LastUpdateCheckUtc);
    }

    [Fact]
    public async Task ReleaseCheckerParsesValidatedAssetsAndSkipsUnsafeOrUnfinishedOnes()
    {
        const string digest = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        var json = $$"""
            {
              "tag_name": "v1.4.0",
              "html_url": "https://github.com/PlotnikovDL/AdminConsoleFor1C/releases/tag/v1.4.0",
              "published_at": "2026-12-18T12:00:00Z",
              "assets": [
                {
                  "name": "AdminConsoleFor1C-1.4.0-win-x64-setup.exe",
                  "size": 12345,
                  "state": "uploaded",
                  "digest": "sha256:{{digest}}",
                  "browser_download_url": "https://github.com/PlotnikovDL/AdminConsoleFor1C/releases/download/v1.4.0/AdminConsoleFor1C-1.4.0-win-x64-setup.exe"
                },
                {
                  "name": "unfinished.exe",
                  "state": "starter",
                  "browser_download_url": "https://github.com/PlotnikovDL/AdminConsoleFor1C/releases/download/v1.4.0/unfinished.exe"
                },
                {
                  "name": "evil.exe",
                  "state": "uploaded",
                  "browser_download_url": "https://evil.example/evil.exe"
                },
                {
                  "name": "traversal.exe",
                  "state": "uploaded",
                  "browser_download_url": "https://github.com/PlotnikovDL/AdminConsoleFor1C/releases/download/../../../evil/repo/x.exe"
                },
                {
                  "name": "../slash.exe",
                  "state": "uploaded",
                  "browser_download_url": "https://github.com/PlotnikovDL/AdminConsoleFor1C/releases/download/v1.4.0/slash.exe"
                }
              ]
            }
            """;

        using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        }));

        var result = await new GitHubReleaseChecker(client).CheckLatestAsync(new Version(1, 3, 1));
        Assert.Equal(GitHubReleaseCheckStatus.UpdateAvailable, result.Status);
        var asset = Assert.Single(result.LatestRelease!.ReleaseAssets);
        Assert.Equal("AdminConsoleFor1C-1.4.0-win-x64-setup.exe", asset.Name);
        Assert.Equal(12345, asset.SizeBytes);
        Assert.Equal(digest, asset.DigestSha256);
    }

    [Fact]
    public void DetectInstallKindDistinguishesPackagedInstallerPortableAndUnknown()
    {
        Assert.Equal(AppInstallKind.Packaged, GitHubAppUpdater.DetectInstallKind(appDir, () => true, () => null));
        Assert.Equal(AppInstallKind.Unknown, GitHubAppUpdater.DetectInstallKind(Path.Combine(tempDir, "missing"), () => false, () => null));
        Assert.Equal(AppInstallKind.Portable, GitHubAppUpdater.DetectInstallKind(appDir, () => false, () => @"C:\Program Files\AdminConsoleFor1C\"));
        Assert.Equal(AppInstallKind.Installer, GitHubAppUpdater.DetectInstallKind(appDir, () => false, () => appDir.ToUpperInvariant() + @"\"));

        File.WriteAllText(Path.Combine(appDir, "unins000.exe"), "");
        File.WriteAllText(Path.Combine(appDir, "unins000.dat"), "");
        Assert.Equal(AppInstallKind.Installer, GitHubAppUpdater.DetectInstallKind(appDir, () => false, () => null));
    }

    [Fact]
    public async Task UpdaterDownloadsInstallerAcrossAllowedRedirectVerifiesHashAndReusesCache()
    {
        var payload = Encoding.UTF8.GetBytes("fake-inno-setup-payload-1.4.0");
        var hash = Sha256Hex(payload);
        var packageRequests = 0;

        using var client = new HttpClient(new StubHandler(req =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.EndsWith(".sha256", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{hash}  AdminConsoleFor1C-1.4.0-win-x64-setup.exe\n") };
            if (url.StartsWith("https://github.com/", StringComparison.Ordinal))
            {
                packageRequests++;
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://release-assets.githubusercontent.com/blob/setup.exe");
                return redirect;
            }
            if (url == "https://release-assets.githubusercontent.com/blob/setup.exe")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        var release = CreateRelease("AdminConsoleFor1C-1.4.0-win-x64-setup.exe", payload.Length, hash, "AdminConsoleFor1C-1.4.0-win-x64-setup.sha256");
        var selection = AppUpdateAssetSelector.Select(release, AppInstallKind.Installer)!;
        var updater = new GitHubAppUpdater(appDir, updatesDir, client, installKindOverride: AppInstallKind.Installer);

        var stages = new List<AppUpdateStage>();
        var progress = new SyncProgress(p => stages.Add(p.Stage));
        var prepared = await updater.DownloadAndPrepareAsync(release, selection, progress);

        Assert.Equal(AppInstallKind.Installer, prepared.InstallKind);
        Assert.Equal(hash, prepared.Sha256);
        Assert.True(File.Exists(prepared.PackagePath));
        Assert.Equal(1, packageRequests);
        Assert.Contains(AppUpdateStage.Downloading, stages);
        Assert.Contains(AppUpdateStage.Verifying, stages);

        // Second call reuses verified cached installer.
        var cached = await updater.DownloadAndPrepareAsync(release, selection);
        Assert.Equal(prepared.PackagePath, cached.PackagePath);
        Assert.Equal(1, packageRequests);

        // Corrupted cache forces re-download.
        File.WriteAllText(prepared.PackagePath, "corrupted");
        await updater.DownloadAndPrepareAsync(release, selection);
        Assert.Equal(2, packageRequests);
        Assert.Equal(payload, File.ReadAllBytes(prepared.PackagePath));
    }

    [Theory]
    [InlineData("https://evil.example/setup.exe")]
    [InlineData("http://release-assets.githubusercontent.com/setup.exe")]
    [InlineData("https://github.com/evil/other-repo/releases/download/v1.4.0/setup.exe")]
    [InlineData("https://release-assets.githubusercontent.com:8443/setup.exe")]
    [InlineData("https://user:pass@release-assets.githubusercontent.com/setup.exe")]
    public async Task UpdaterBlocksUntrustedOrInsecureRedirects(string redirectTarget)
    {
        var hash = Sha256Hex("data"u8.ToArray());
        using var client = new HttpClient(new StubHandler(req =>
        {
            if (req.RequestUri!.AbsoluteUri.EndsWith(".sha256", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(hash) };
            var resp = new HttpResponseMessage(HttpStatusCode.Found);
            resp.Headers.Location = new Uri(redirectTarget);
            return resp;
        }));

        var release = CreateRelease("AdminConsoleFor1C-1.4.0-win-x64-setup.exe", 4, hash, "AdminConsoleFor1C-1.4.0-win-x64-setup.sha256");
        var selection = AppUpdateAssetSelector.Select(release, AppInstallKind.Installer)!;
        var updater = new GitHubAppUpdater(appDir, updatesDir, client, installKindOverride: AppInstallKind.Installer);

        await Assert.ThrowsAsync<InvalidOperationException>(() => updater.DownloadAndPrepareAsync(release, selection));
        Assert.Empty(Directory.GetFiles(updatesDir, "*.part"));
    }

    [Fact]
    public async Task UpdaterRejectsChecksumConflictsMismatchesMissingAndOversizedFiles()
    {
        var payload = "payload"u8.ToArray();
        var goodHash = Sha256Hex(payload);
        var otherHash = Sha256Hex("other"u8.ToArray());

        // Digest vs .sha256 conflict
        using (var client = new HttpClient(new StubHandler(req =>
            req.RequestUri!.AbsoluteUri.EndsWith(".sha256", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(otherHash) }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) })))
        {
            var rel = CreateRelease("AdminConsoleFor1C-1.4.0-win-x64-setup.exe", payload.Length, goodHash, "AdminConsoleFor1C-1.4.0-win-x64-setup.sha256");
            var updater = new GitHubAppUpdater(appDir, updatesDir, client, installKindOverride: AppInstallKind.Installer);
            await Assert.ThrowsAsync<InvalidOperationException>(() => updater.DownloadAndPrepareAsync(rel, AppUpdateAssetSelector.Select(rel, AppInstallKind.Installer)!));
        }

        // Body hash mismatch deletes .part
        using (var client = new HttpClient(new StubHandler(req =>
            req.RequestUri!.AbsoluteUri.EndsWith(".sha256", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(otherHash) }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) })))
        {
            var rel = CreateRelease("AdminConsoleFor1C-1.4.0-win-x64-setup.exe", payload.Length, null, "AdminConsoleFor1C-1.4.0-win-x64-setup.sha256");
            var updater = new GitHubAppUpdater(appDir, updatesDir, client, installKindOverride: AppInstallKind.Installer);
            await Assert.ThrowsAsync<InvalidOperationException>(() => updater.DownloadAndPrepareAsync(rel, AppUpdateAssetSelector.Select(rel, AppInstallKind.Installer)!));
            Assert.Empty(Directory.GetFiles(updatesDir, "*.part"));
        }

        // Missing checksum
        {
            var rel = CreateRelease("AdminConsoleFor1C-1.4.0-win-x64-setup.exe", payload.Length, null, null);
            var updater = new GitHubAppUpdater(appDir, updatesDir, new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK))), installKindOverride: AppInstallKind.Installer);
            await Assert.ThrowsAsync<InvalidOperationException>(() => updater.DownloadAndPrepareAsync(rel, AppUpdateAssetSelector.Select(rel, AppInstallKind.Installer)!));
        }

        // Oversized download
        using (var client = new HttpClient(new StubHandler(req =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[1024]) })))
        {
            var rel = CreateRelease("AdminConsoleFor1C-1.4.0-win-x64-setup.exe", 0, Sha256Hex(new byte[1024]), null);
            var updater = new GitHubAppUpdater(appDir, updatesDir, client, GitHubAppUpdater.DefaultAllowedDownloadUrlPrefix, null, "1.3.1", AppInstallKind.Installer, null, null, null, maxPackageSizeBytes: 128, maxExtractedTotalBytes: 1024);
            await Assert.ThrowsAsync<InvalidOperationException>(() => updater.DownloadAndPrepareAsync(rel, AppUpdateAssetSelector.Select(rel, AppInstallKind.Installer)!));
            Assert.Empty(Directory.GetFiles(updatesDir, "*.part"));
        }
    }

    [Fact]
    public async Task UpdaterExtractsValidPortableZipAndRejectsUnsafeArchives()
    {
        var goodZip = BuildZip(
            (PortableUpdateApplier.ExecutableFileName, "new-exe"),
            ("ru-RU/strings.txt", "privet"));
        var goodHash = Sha256Hex(goodZip);
        using (var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(goodZip) })))
        {
            var rel = CreateRelease("AdminConsoleFor1C-1.4.0-win-x64-portable.zip", goodZip.Length, goodHash, null);
            var updater = new GitHubAppUpdater(appDir, updatesDir, client, installKindOverride: AppInstallKind.Portable);
            var prepared = await updater.DownloadAndPrepareAsync(rel, AppUpdateAssetSelector.Select(rel, AppInstallKind.Portable)!);
            Assert.NotNull(prepared.StagingDirectory);
            Assert.Equal("new-exe", File.ReadAllText(Path.Combine(prepared.StagingDirectory!, PortableUpdateApplier.ExecutableFileName)));
            Assert.Equal("privet", File.ReadAllText(Path.Combine(prepared.StagingDirectory!, "ru-RU", "strings.txt")));
            Directory.Delete(prepared.StagingDirectory!, true);
        }

        // Zip Slip
        await AssertUnsafeZipRejected(BuildZip(("../evil.txt", "x"), (PortableUpdateApplier.ExecutableFileName, "e")));
        // Alternate data stream / drive prefix
        await AssertUnsafeZipRejected(BuildZip(("file.txt:stream", "x"), (PortableUpdateApplier.ExecutableFileName, "e")));
        // Missing main executable
        await AssertUnsafeZipRejected(BuildZip(("readme.txt", "only")));
        // Symlink entry
        var symlinkZip = BuildSymlinkZip("link.exe");
        await AssertUnsafeZipRejected(symlinkZip);
        // Zip bomb exceeding extracted limit
        var bigZip = BuildZip((PortableUpdateApplier.ExecutableFileName, new string('A', 2000)));
        var bigHash = Sha256Hex(bigZip);
        using (var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bigZip) })))
        {
            var rel = CreateRelease("AdminConsoleFor1C-1.4.1-win-x64-portable.zip", bigZip.Length, bigHash, null);
            var updater = new GitHubAppUpdater(appDir, updatesDir, client, GitHubAppUpdater.DefaultAllowedDownloadUrlPrefix, null, "1.3.1", AppInstallKind.Portable, null, null, null, maxPackageSizeBytes: 100_000, maxExtractedTotalBytes: 256);
            await Assert.ThrowsAsync<InvalidOperationException>(() => updater.DownloadAndPrepareAsync(rel, AppUpdateAssetSelector.Select(rel, AppInstallKind.Portable)!));
            Assert.Empty(Directory.GetDirectories(updatesDir, "staging-*"));
        }
    }

    [Fact]
    public void LaunchPreparedUpdateHandlesInstallerAndPortableAndTamperingAndUacCancel()
    {
        Directory.CreateDirectory(updatesDir);
        var setupPath = Path.Combine(updatesDir, "AdminConsoleFor1C-1.4.0-win-x64-setup.exe");
        var bytes = "installer"u8.ToArray();
        File.WriteAllBytes(setupPath, bytes);
        var hash = Sha256Hex(bytes);
        var release = CreateRelease("AdminConsoleFor1C-1.4.0-win-x64-setup.exe", bytes.Length, hash, null);
        var prepared = new PreparedAppUpdate(release, AppInstallKind.Installer, setupPath, hash);

        ProcessStartInfo? captured = null;
        var updater = new GitHubAppUpdater(appDir, updatesDir, null, GitHubAppUpdater.DefaultAllowedDownloadUrlPrefix, null, "1.3.1", AppInstallKind.Installer, null,
            psi => { captured = psi; return null; }, () => 4242, 1024 * 1024, 1024 * 1024);

        var ok = updater.LaunchPreparedUpdate(prepared, relaunch: true);
        Assert.Equal(AppUpdateLaunchStatus.Launched, ok.Status);
        Assert.True(captured!.UseShellExecute);
        Assert.Contains("/SILENT", captured.Arguments);
        Assert.Contains("/LAUNCHAFTERUPDATE=1", captured.Arguments);

        updater.LaunchPreparedUpdate(prepared, relaunch: false);
        Assert.DoesNotContain("/LAUNCHAFTERUPDATE=1", captured.Arguments);

        // UAC cancel
        var cancelUpdater = new GitHubAppUpdater(appDir, updatesDir, null, GitHubAppUpdater.DefaultAllowedDownloadUrlPrefix, null, "1.3.1", AppInstallKind.Installer, null,
            _ => throw new Win32Exception(1223), () => 4242, 1024 * 1024, 1024 * 1024);
        Assert.Equal(AppUpdateLaunchStatus.CancelledByUser, cancelUpdater.LaunchPreparedUpdate(prepared).Status);

        // Tampered file before launch
        File.WriteAllText(setupPath, "tampered");
        var tampered = updater.LaunchPreparedUpdate(prepared);
        Assert.Equal(AppUpdateLaunchStatus.Failed, tampered.Status);
        Assert.False(File.Exists(setupPath));

        // Portable launch
        var staging = Path.Combine(updatesDir, "staging-1.4.0");
        Directory.CreateDirectory(staging);
        File.WriteAllText(Path.Combine(staging, PortableUpdateApplier.ExecutableFileName), "new");
        var portablePrepared = new PreparedAppUpdate(release, AppInstallKind.Portable, Path.Combine(updatesDir, "p.zip"), hash, staging, appDir);
        var portableRes = updater.LaunchPreparedUpdate(portablePrepared, relaunch: true);
        Assert.Equal(AppUpdateLaunchStatus.Launched, portableRes.Status);
        Assert.False(captured.UseShellExecute);
        Assert.Contains(PortableUpdateApplier.ModeArgument, captured.ArgumentList);
        Assert.Contains("4242", captured.ArgumentList);
        Assert.Contains("--relaunch", captured.ArgumentList);

        Assert.Equal("\"C:\\My Dir\\sub\\\\\"", GitHubAppUpdater.QuoteWindowsArgument(@"C:\My Dir\sub\"));
        Assert.Throws<ArgumentException>(() => GitHubAppUpdater.QuoteWindowsArgument("bad\narg"));
    }

    [Fact]
    public async Task CleanupAndPendingErrorWorkAsExpected()
    {
        Directory.CreateDirectory(updatesDir);
        var oldExe = Path.Combine(updatesDir, "AdminConsoleFor1C-1.3.0-win-x64-setup.exe");
        var sameExe = Path.Combine(updatesDir, "AdminConsoleFor1C-1.3.1-win-x64-setup.exe");
        var newerExe = Path.Combine(updatesDir, "AdminConsoleFor1C-1.4.0-win-x64-setup.exe");
        var stalePart = Path.Combine(updatesDir, "foo.part");
        var freshPart = Path.Combine(updatesDir, "active.part");
        var staleStaging = Path.Combine(updatesDir, "staging-old");
        var obsoleteStaging = Path.Combine(updatesDir, "staging-1.3.1-abc");
        var freshNewerStaging = Path.Combine(updatesDir, "staging-1.4.0-xyz");
        var err = Path.Combine(updatesDir, "last-update-error.txt");
        var staleBackup = Path.Combine(appDir, ".update-backup-old");
        var freshBackup = Path.Combine(appDir, ".update-backup-fresh");
        var incompleteBackup = Path.Combine(appDir, ".update-backup-incomplete");
        File.WriteAllText(oldExe, "x");
        File.WriteAllText(sameExe, "x");
        File.WriteAllText(newerExe, "x");
        File.WriteAllText(stalePart, "x");
        File.SetLastWriteTimeUtc(stalePart, DateTime.UtcNow.AddMinutes(-30));
        File.WriteAllText(freshPart, "x");
        Directory.CreateDirectory(staleStaging);
        Directory.SetLastWriteTimeUtc(staleStaging, DateTime.UtcNow.AddMinutes(-30));
        Directory.CreateDirectory(obsoleteStaging);
        Directory.CreateDirectory(freshNewerStaging);
        Directory.CreateDirectory(staleBackup);
        var roFile = Path.Combine(staleBackup, "readonly.txt");
        File.WriteAllText(roFile, "x");
        File.SetAttributes(roFile, FileAttributes.ReadOnly);
        Directory.SetLastWriteTimeUtc(staleBackup, DateTime.UtcNow.AddMinutes(-30));
        Directory.CreateDirectory(freshBackup);
        Directory.CreateDirectory(incompleteBackup);
        File.WriteAllBytes(Path.Combine(incompleteBackup, PortableUpdateApplier.IncompleteRollbackMarkerFileName), []);
        Directory.SetLastWriteTimeUtc(incompleteBackup, DateTime.UtcNow.AddMinutes(-30));
        File.WriteAllText(err, "Something broke");

        var updater = new GitHubAppUpdater(appDir, updatesDir, installKindOverride: AppInstallKind.Portable);
        updater.CleanupStaleUpdates(new Version(1, 3, 1));

        Assert.False(File.Exists(oldExe));
        Assert.False(File.Exists(sameExe));
        Assert.False(File.Exists(stalePart));
        Assert.True(File.Exists(freshPart));
        Assert.False(Directory.Exists(staleStaging));
        Assert.False(Directory.Exists(obsoleteStaging));
        Assert.True(Directory.Exists(freshNewerStaging));
        Assert.False(Directory.Exists(staleBackup));
        Assert.True(Directory.Exists(freshBackup));
        Assert.True(Directory.Exists(incompleteBackup));
        Assert.True(File.Exists(newerExe));
        Assert.Equal("Something broke", updater.ConsumePendingUpdateError());
        Assert.Null(updater.ConsumePendingUpdateError());

        // Active prepared staging directory must not be removed even if older than cutoff.
        var zip = BuildZip((PortableUpdateApplier.ExecutableFileName, "new-exe"));
        var zipHash = Sha256Hex(zip);
        var rel = CreateRelease("AdminConsoleFor1C-1.4.0-win-x64-portable.zip", zip.Length, zipHash, null);
        using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) }));
        var activeUpdater = new GitHubAppUpdater(appDir, updatesDir, client, installKindOverride: AppInstallKind.Portable);
        var prepared = await activeUpdater.DownloadAndPrepareAsync(rel, AppUpdateAssetSelector.Select(rel, AppInstallKind.Portable)!);
        Directory.SetLastWriteTimeUtc(prepared.StagingDirectory!, DateTime.UtcNow.AddMinutes(-30));
        activeUpdater.CleanupStaleUpdates(new Version(1, 3, 1));
        Assert.True(Directory.Exists(prepared.StagingDirectory!));
    }

    [Fact]
    public void CleanupStaleUpdatesChecksApplicationDirectoryWhenUpdatesDirectoryIsMissing()
    {
        var missingUpdatesDir = Path.Combine(tempDir, "does-not-exist");
        var staleBackup = Path.Combine(appDir, PortableUpdateApplier.BackupDirectoryPrefix + "stale");
        var freshBackup = Path.Combine(appDir, PortableUpdateApplier.BackupDirectoryPrefix + "fresh");
        var incompleteBackup = Path.Combine(appDir, PortableUpdateApplier.BackupDirectoryPrefix + "incomplete");
        var incompleteDirMarkerBackup = Path.Combine(appDir, PortableUpdateApplier.BackupDirectoryPrefix + "incomplete-dir-marker");

        Directory.CreateDirectory(staleBackup);
        Directory.SetLastWriteTimeUtc(staleBackup, DateTime.UtcNow.AddMinutes(-30));
        Directory.CreateDirectory(freshBackup);
        Directory.CreateDirectory(incompleteBackup);
        File.WriteAllText(Path.Combine(incompleteBackup, "saved.dll"), "keep");
        File.WriteAllBytes(Path.Combine(incompleteBackup, PortableUpdateApplier.IncompleteRollbackMarkerFileName), []);
        Directory.SetLastWriteTimeUtc(incompleteBackup, DateTime.UtcNow.AddMinutes(-30));
        Directory.CreateDirectory(Path.Combine(incompleteDirMarkerBackup, PortableUpdateApplier.IncompleteRollbackMarkerFileName));
        Directory.SetLastWriteTimeUtc(incompleteDirMarkerBackup, DateTime.UtcNow.AddMinutes(-30));

        var updater = new GitHubAppUpdater(appDir, missingUpdatesDir, installKindOverride: AppInstallKind.Portable);
        updater.CleanupStaleUpdates(new Version(1, 3, 1));

        Assert.False(Directory.Exists(missingUpdatesDir));
        Assert.False(Directory.Exists(staleBackup));
        Assert.True(Directory.Exists(freshBackup));
        Assert.True(Directory.Exists(incompleteBackup));
        Assert.True(File.Exists(Path.Combine(incompleteBackup, "saved.dll")));
        Assert.True(Directory.Exists(incompleteDirMarkerBackup));
    }

    [Fact]
    public async Task PortableUpdateApplierUpdatesPrunesObsoletePreservesUserFilesAndRollsBackOnError()
    {
        var manifestDir = Path.Combine(tempDir, "manifests");
        var source1 = Path.Combine(tempDir, "src1");
        var source2 = Path.Combine(tempDir, "src2");
        Directory.CreateDirectory(Path.Combine(source1, "legacy"));
        Directory.CreateDirectory(source2);

        File.WriteAllText(Path.Combine(source1, PortableUpdateApplier.ExecutableFileName), "v1");
        File.WriteAllText(Path.Combine(source1, "legacy", "obsolete.dll"), "old-dll");
        File.WriteAllText(Path.Combine(appDir, "user-notes.txt"), "keep-me");

        PortableUpdateApplier.ApplyDirectoryUpdate(source1, appDir, manifestDir);
        Assert.Equal("v1", File.ReadAllText(Path.Combine(appDir, PortableUpdateApplier.ExecutableFileName)));
        Assert.True(File.Exists(Path.Combine(appDir, "legacy", "obsolete.dll")));
        Assert.Equal("keep-me", File.ReadAllText(Path.Combine(appDir, "user-notes.txt")));

        // Second upgrade removes obsolete.dll and prunes empty legacy folder while preserving user-notes.txt
        File.WriteAllText(Path.Combine(source2, PortableUpdateApplier.ExecutableFileName), "v2");
        File.WriteAllText(Path.Combine(source2, "new.dll"), "new");
        PortableUpdateApplier.ApplyDirectoryUpdate(source2, appDir, manifestDir);
        Assert.Equal("v2", File.ReadAllText(Path.Combine(appDir, PortableUpdateApplier.ExecutableFileName)));
        Assert.Equal("new", File.ReadAllText(Path.Combine(appDir, "new.dll")));
        Assert.False(Directory.Exists(Path.Combine(appDir, "legacy")));
        Assert.Equal("keep-me", File.ReadAllText(Path.Combine(appDir, "user-notes.txt")));

        // Rollback on failure mid-copy
        var source3 = Path.Combine(tempDir, "src3");
        Directory.CreateDirectory(Path.Combine(source3, "extra"));
        File.WriteAllText(Path.Combine(source3, PortableUpdateApplier.ExecutableFileName), "v3");
        File.WriteAllText(Path.Combine(source3, "extra", "added.dll"), "added");
        File.WriteAllText(Path.Combine(source3, "zzz-fail.dll"), "boom");

        Assert.Throws<IOException>(() => PortableUpdateApplier.ApplyDirectoryUpdate(
            source3,
            appDir,
            manifestDir,
            relative =>
            {
                if (relative.EndsWith("zzz-fail.dll", StringComparison.Ordinal))
                    throw new IOException("disk full");
            }));

        Assert.Equal("v2", File.ReadAllText(Path.Combine(appDir, PortableUpdateApplier.ExecutableFileName)));
        Assert.False(Directory.Exists(Path.Combine(appDir, "extra")));
        Assert.Empty(Directory.GetDirectories(appDir, ".update-backup-*"));

        // Safety checks
        Assert.Throws<InvalidOperationException>(() => PortableUpdateApplier.ApplyDirectoryUpdate(appDir, appDir));
        var nested = Path.Combine(appDir, "nested");
        Directory.CreateDirectory(nested);
        File.WriteAllText(Path.Combine(nested, PortableUpdateApplier.ExecutableFileName), "x");
        Assert.Throws<InvalidOperationException>(() => PortableUpdateApplier.ApplyDirectoryUpdate(nested, appDir));
        Assert.Equal(1, await PortableUpdateApplier.RunAsync(["--parent-pid", Environment.ProcessId.ToString(), "--source", source2, "--target", appDir]));
    }

    [Fact]
    public async Task CoordinatorHandlesCooldownSilentErrorsBannerDismissalAndInstallFlow()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero));
        var settingsStore = new InMemorySettingsStore(new AppSettings { AutoCheckUpdatesOnStartup = true });
        var checker = new StubReleaseChecker();
        var updater = new StubAppUpdater(appDir, updatesDir);

        using var coordinator = new AppUpdateCoordinator(
            checker, updater, settingsStore, new Version(1, 3, 1), clock, TimeSpan.FromHours(4), TimeSpan.Zero);

        Assert.True(coordinator.IsAutoCheckDue());
        settingsStore.Update(s => s with { LastUpdateCheckUtc = clock.GetUtcNow().AddHours(-1) });
        Assert.False(coordinator.IsAutoCheckDue());
        clock.Advance(TimeSpan.FromHours(4));
        Assert.True(coordinator.IsAutoCheckDue());
        settingsStore.Update(s => s with { AutoCheckUpdatesOnStartup = false });
        Assert.False(coordinator.IsAutoCheckDue());

        // Silent background error does not show banner or Error stage
        checker.NextResult = new GitHubReleaseCheckResult(GitHubReleaseCheckStatus.Error, "No internet");
        await coordinator.CheckForUpdatesAsync(isAutomatic: true);
        Assert.Equal(AppUpdateStage.Idle, coordinator.Stage);
        Assert.False(coordinator.IsBannerVisible);
        Assert.Contains("No internet", coordinator.StatusText);

        // Update available shows banner and badge; dismissing keeps badge
        var rel = CreateRelease("AdminConsoleFor1C-1.4.0-win-x64-setup.exe", 100, Sha256Hex("x"u8.ToArray()), null);
        checker.NextResult = new GitHubReleaseCheckResult(GitHubReleaseCheckStatus.UpdateAvailable, "Доступна 1.4.0", rel);
        await coordinator.CheckForUpdatesAsync(isAutomatic: true);
        Assert.Equal(AppUpdateStage.UpdateAvailable, coordinator.Stage);
        Assert.True(coordinator.IsBannerVisible);
        Assert.True(coordinator.HasUpdateBadge);
        Assert.DoesNotContain(")(", coordinator.StatusText, StringComparison.Ordinal);
        Assert.DoesNotContain(") (", coordinator.StatusText, StringComparison.Ordinal);
        Assert.Contains("Установлена 1.3.1", coordinator.BannerMessage, StringComparison.Ordinal);

        coordinator.DismissBanner();
        Assert.False(coordinator.IsBannerVisible);
        Assert.True(coordinator.HasUpdateBadge);

        // Auto-check of same version keeps banner dismissed
        await coordinator.CheckForUpdatesAsync(isAutomatic: true);
        Assert.False(coordinator.IsBannerVisible);

        // Download and prepare fires event
        PreparedAppUpdate? prompted = null;
        coordinator.ReadyToInstallFromUserAction += (_, p) => prompted = p;
        await coordinator.DownloadAndPrepareAsync();
        Assert.Equal(AppUpdateStage.ReadyToInstall, coordinator.Stage);
        Assert.NotNull(prompted);
        Assert.True(coordinator.IsBannerVisible);

        // UAC cancel stays ReadyToInstall
        updater.NextLaunchResult = new AppUpdateLaunchResult(AppUpdateLaunchStatus.CancelledByUser, "cancelled");
        var cancelRes = await coordinator.LaunchPreparedUpdateAsync();
        Assert.Equal(AppUpdateLaunchStatus.CancelledByUser, cancelRes.Status);
        Assert.Equal(AppUpdateStage.ReadyToInstall, coordinator.Stage);

        // Launch failure clears PreparedUpdate and allows retry
        updater.NextLaunchResult = new AppUpdateLaunchResult(AppUpdateLaunchStatus.Failed, "boom");
        var failRes = await coordinator.LaunchPreparedUpdateAsync();
        Assert.Equal(AppUpdateLaunchStatus.Failed, failRes.Status);
        Assert.Equal(AppUpdateStage.Error, coordinator.Stage);
        Assert.True(coordinator.IsBannerVisible);
        Assert.True(coordinator.CanRetryDownload);

        // Retry and succeed
        await coordinator.DownloadAndPrepareAsync();
        updater.NextLaunchResult = new AppUpdateLaunchResult(AppUpdateLaunchStatus.Launched);
        var okRes = await coordinator.LaunchPreparedUpdateAsync();
        Assert.Equal(AppUpdateLaunchStatus.Launched, okRes.Status);
        Assert.Equal(AppUpdateStage.Launching, coordinator.Stage);
        Assert.True(coordinator.IsBannerVisible);
        Assert.False(coordinator.CanDismissBanner);
    }

    [Fact]
    public async Task CoordinatorReShowsBannerForNewerVersionAndCancelsInFlightDownload()
    {
        var settingsStore = new InMemorySettingsStore(new AppSettings { AutoCheckUpdatesOnStartup = true });
        var checker = new StubReleaseChecker();
        var downloadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var updater = new StubAppUpdater(appDir, updatesDir)
        {
            OnDownload = async ct =>
            {
                downloadStarted.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
        };

        using var coordinator = new AppUpdateCoordinator(checker, updater, settingsStore, new Version(1, 3, 1));
        var rel140 = CreateRelease("AdminConsoleFor1C-1.4.0-win-x64-setup.exe", 100, Sha256Hex("a"u8.ToArray()), null);
        checker.NextResult = new GitHubReleaseCheckResult(GitHubReleaseCheckStatus.UpdateAvailable, "1.4.0", rel140);
        await coordinator.CheckForUpdatesAsync(isAutomatic: true);
        coordinator.DismissBanner();
        Assert.False(coordinator.IsBannerVisible);

        var rel141 = new GitHubReleaseInfo(
            "v1.4.1", new Version(1, 4, 1, 0),
            "https://github.com/PlotnikovDL/AdminConsoleFor1C/releases/tag/v1.4.1", "1.4.1", DateTimeOffset.UtcNow,
            [new GitHubReleaseAsset("AdminConsoleFor1C-1.4.1-win-x64-setup.exe", "https://github.com/PlotnikovDL/AdminConsoleFor1C/releases/download/v1.4.1/AdminConsoleFor1C-1.4.1-win-x64-setup.exe", 100, Sha256Hex("b"u8.ToArray()))]);
        checker.NextResult = new GitHubReleaseCheckResult(GitHubReleaseCheckStatus.UpdateAvailable, "1.4.1", rel141);
        await coordinator.CheckForUpdatesAsync(isAutomatic: true);
        Assert.True(coordinator.IsBannerVisible);

        var downloadTask = coordinator.DownloadAndPrepareAsync();
        await downloadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(AppUpdateStage.Downloading, coordinator.Stage);
        Assert.True(coordinator.CancelActiveOperation());
        await downloadTask;
        Assert.Equal(AppUpdateStage.UpdateAvailable, coordinator.Stage);
    }

    [Fact]
    public void CoordinatorSurfacesPendingErrorOnStartup()
    {
        var settingsStore = new InMemorySettingsStore(new AppSettings { AutoCheckUpdatesOnStartup = false });
        var updater = new StubAppUpdater(appDir, updatesDir) { PendingError = "Откат обновления выполнен." };
        using var coordinator = new AppUpdateCoordinator(new StubReleaseChecker(), updater, settingsStore, new Version(1, 3, 1));

        coordinator.InitializeOnStartup();
        Assert.Equal(AppUpdateStage.Error, coordinator.Stage);
        Assert.True(coordinator.IsBannerVisible);
        Assert.Contains("Откат обновления", coordinator.StatusText);
    }

    [Fact]
    public async Task UpdaterAcceptsBomChecksumFilesAndThrowsTimeoutInsteadOfCancel()
    {
        var payload = "payload-bom"u8.ToArray();
        var hash = Sha256Hex(payload);
        var bomLine = $"{hash}  AdminConsoleFor1C-1.4.0-win-x64-setup.exe\r\n";

        foreach (var encoding in new Encoding[] { new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), new UnicodeEncoding(false, true) })
        {
            var bomBytes = encoding.GetPreamble().Concat(encoding.GetBytes(bomLine)).ToArray();
            using var client = new HttpClient(new StubHandler(req =>
                req.RequestUri!.AbsoluteUri.EndsWith(".sha256", StringComparison.Ordinal)
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bomBytes) }
                    : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) }));
            var rel = CreateRelease("AdminConsoleFor1C-1.4.0-win-x64-setup.exe", payload.Length, null, "AdminConsoleFor1C-1.4.0-win-x64-setup.sha256");
            var dir = Path.Combine(tempDir, "bom-" + Guid.NewGuid().ToString("N"));
            var updater = new GitHubAppUpdater(appDir, dir, client, installKindOverride: AppInstallKind.Installer);
            var prepared = await updater.DownloadAndPrepareAsync(rel, AppUpdateAssetSelector.Select(rel, AppInstallKind.Installer)!);
            Assert.Equal(hash, prepared.Sha256);
        }

        // Checksum timeout must throw TimeoutException, not OperationCanceledException
        using (var slowClient = new HttpClient(new AsyncStubHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        })))
        {
            var rel = CreateRelease("AdminConsoleFor1C-1.4.0-win-x64-setup.exe", payload.Length, null, "AdminConsoleFor1C-1.4.0-win-x64-setup.sha256");
            var updater = new GitHubAppUpdater(
                appDir, updatesDir, slowClient, GitHubAppUpdater.DefaultAllowedDownloadUrlPrefix, null, "1.3.1",
                AppInstallKind.Installer, null, null, null, 1024 * 1024, 1024 * 1024,
                checksumTimeout: TimeSpan.FromMilliseconds(50),
                downloadTimeout: TimeSpan.FromMilliseconds(50));
            await Assert.ThrowsAsync<TimeoutException>(() => updater.DownloadAndPrepareAsync(rel, AppUpdateAssetSelector.Select(rel, AppInstallKind.Installer)!));

            // Coordinator treats TimeoutException as Error with retry, not cancelled
            var settingsStore = new InMemorySettingsStore(new AppSettings());
            var checker = new StubReleaseChecker
            {
                NextResult = new GitHubReleaseCheckResult(GitHubReleaseCheckStatus.UpdateAvailable, "1.4.0", rel)
            };
            using var coordinator = new AppUpdateCoordinator(checker, updater, settingsStore, new Version(1, 3, 1));
            await coordinator.CheckForUpdatesAsync(isAutomatic: false);
            await coordinator.DownloadAndPrepareAsync();
            Assert.Equal(AppUpdateStage.Error, coordinator.Stage);
            Assert.True(coordinator.IsBannerVisible);
            Assert.True(coordinator.CanRetryDownload);
            Assert.DoesNotContain("отменена", coordinator.StatusText, StringComparison.OrdinalIgnoreCase);
        }

        // Download timeout must also throw TimeoutException and delete .part
        using (var slowDownloadClient = new HttpClient(new AsyncStubHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        })))
        {
            var rel = CreateRelease("AdminConsoleFor1C-1.4.2-win-x64-setup.exe", payload.Length, hash, null);
            var dir = Path.Combine(tempDir, "dl-timeout");
            var updater = new GitHubAppUpdater(
                appDir, dir, slowDownloadClient, GitHubAppUpdater.DefaultAllowedDownloadUrlPrefix, null, "1.3.1",
                AppInstallKind.Installer, null, null, null, 1024 * 1024, 1024 * 1024,
                checksumTimeout: TimeSpan.FromSeconds(5),
                downloadTimeout: TimeSpan.FromMilliseconds(50));
            await Assert.ThrowsAsync<TimeoutException>(() => updater.DownloadAndPrepareAsync(rel, AppUpdateAssetSelector.Select(rel, AppInstallKind.Installer)!));
            Assert.Empty(Directory.GetFiles(dir, "*.part"));
        }
    }

    [Fact]
    public async Task LaunchPortableRejectsModifiedMissingOrExtraStagedFiles()
    {
        var zip = BuildZip(
            (PortableUpdateApplier.ExecutableFileName, "new-exe"),
            ("lib/core.dll", "core-bytes"));
        var hash = Sha256Hex(zip);
        var rel = CreateRelease("AdminConsoleFor1C-1.4.0-win-x64-portable.zip", zip.Length, hash, null);
        var selection = AppUpdateAssetSelector.Select(rel, AppInstallKind.Portable)!;

        foreach (var tamper in new Action<string>[]
        {
            dir => File.WriteAllText(Path.Combine(dir, "lib", "core.dll"), "evil-bytes"),
            dir => File.Delete(Path.Combine(dir, "lib", "core.dll")),
            dir => File.WriteAllText(Path.Combine(dir, "injected.dll"), "hijack")
        })
        {
            var dir = Path.Combine(tempDir, "tamper-" + Guid.NewGuid().ToString("N"));
            using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) }));
            var launched = false;
            var updater = new GitHubAppUpdater(
                appDir, dir, client, GitHubAppUpdater.DefaultAllowedDownloadUrlPrefix, null, "1.3.1",
                AppInstallKind.Portable, null, _ => { launched = true; return null; }, () => 123, 1024 * 1024, 1024 * 1024);

            var prepared = await updater.DownloadAndPrepareAsync(rel, selection);
            Assert.NotNull(prepared.StagingFileHashes);
            Assert.Equal(2, prepared.StagingFileHashes!.Count);

            tamper(prepared.StagingDirectory!);
            var result = updater.LaunchPreparedUpdate(prepared);
            Assert.Equal(AppUpdateLaunchStatus.Failed, result.Status);
            Assert.False(launched);
            Assert.False(Directory.Exists(prepared.StagingDirectory!));
        }
    }

    [Fact]
    public void PortableRollbackPreservesBackupWhenRestoreFails()
    {
        var target = Path.Combine(tempDir, "rb-target");
        var source = Path.Combine(tempDir, "rb-source");
        Directory.CreateDirectory(target);
        Directory.CreateDirectory(source);

        var targetExe = Path.Combine(target, PortableUpdateApplier.ExecutableFileName);
        var targetOther = Path.Combine(target, "keep.dll");
        File.WriteAllText(targetExe, "original-exe");
        File.WriteAllText(targetOther, "original-dll");
        File.WriteAllText(Path.Combine(source, PortableUpdateApplier.ExecutableFileName), "new-exe");
        File.WriteAllText(Path.Combine(source, "keep.dll"), "new-dll");
        File.WriteAllText(Path.Combine(source, "zzz-boom.dll"), "boom");

        IOException ex;
        FileStream? lockStream = null;
        try
        {
            ex = Assert.Throws<IOException>(() => PortableUpdateApplier.ApplyDirectoryUpdate(
                source,
                target,
                beforeReplaceFile: relative =>
                {
                    if (relative == "zzz-boom.dll")
                    {
                        lockStream = new FileStream(targetExe, FileMode.Open, FileAccess.Read, FileShare.None);
                        throw new IOException("simulated failure");
                    }
                }));
        }
        finally
        {
            lockStream?.Dispose();
        }

        // Un-locked file must be restored; backup dir must be preserved with marker and named in the error message.
        Assert.Equal("original-dll", File.ReadAllText(targetOther));
        var backupDir = Assert.Single(Directory.GetDirectories(target, ".update-backup-*"));
        var backupName = Path.GetFileName(backupDir);
        Assert.Equal("original-exe", File.ReadAllText(Path.Combine(backupDir, PortableUpdateApplier.ExecutableFileName)));
        Assert.True(File.Exists(Path.Combine(backupDir, PortableUpdateApplier.IncompleteRollbackMarkerFileName)));
        Assert.Contains("simulated failure", ex.Message, StringComparison.Ordinal);
        Assert.Contains(backupName, ex.Message, StringComparison.Ordinal);
        Assert.NotNull(ex.InnerException);

        // Even after aging past stale cutoff and without UpdatesDirectory, cleanup must not remove the marked backup.
        Directory.SetLastWriteTimeUtc(backupDir, DateTime.UtcNow.AddMinutes(-30));
        var updater = new GitHubAppUpdater(target, Path.Combine(tempDir, "missing-updates"), installKindOverride: AppInstallKind.Portable);
        updater.CleanupStaleUpdates(new Version(1, 3, 1));
        Assert.True(Directory.Exists(backupDir));
        Assert.Equal("original-exe", File.ReadAllText(Path.Combine(backupDir, PortableUpdateApplier.ExecutableFileName)));
    }

    [Fact]
    public void PortableRollbackMarksIncompleteWhenBackupFileIsMissingOrBackupDirRemoved()
    {
        // Case 1: One moved backup file disappears before rollback runs.
        var target1 = Path.Combine(tempDir, "rb-missing-file-target");
        var source1 = Path.Combine(tempDir, "rb-missing-file-source");
        Directory.CreateDirectory(target1);
        Directory.CreateDirectory(source1);
        File.WriteAllText(Path.Combine(target1, PortableUpdateApplier.ExecutableFileName), "orig-exe");
        File.WriteAllText(Path.Combine(target1, "keep.dll"), "orig-dll");
        File.WriteAllText(Path.Combine(source1, PortableUpdateApplier.ExecutableFileName), "new-exe");
        File.WriteAllText(Path.Combine(source1, "keep.dll"), "new-dll");
        File.WriteAllText(Path.Combine(source1, "zzz-boom.dll"), "boom");

        var ex1 = Assert.Throws<IOException>(() => PortableUpdateApplier.ApplyDirectoryUpdate(
            source1,
            target1,
            beforeReplaceFile: relative =>
            {
                if (relative == "zzz-boom.dll")
                {
                    var backup = Assert.Single(Directory.GetDirectories(target1, ".update-backup-*"));
                    File.Delete(Path.Combine(backup, "keep.dll"));
                    throw new IOException("disk error.");
                }
            }));

        Assert.Equal("orig-exe", File.ReadAllText(Path.Combine(target1, PortableUpdateApplier.ExecutableFileName)));
        Assert.Equal("new-dll", File.ReadAllText(Path.Combine(target1, "keep.dll")));
        var backup1 = Assert.Single(Directory.GetDirectories(target1, ".update-backup-*"));
        Assert.True(File.Exists(Path.Combine(backup1, PortableUpdateApplier.IncompleteRollbackMarkerFileName)));
        Assert.Contains(Path.GetFileName(backup1), ex1.Message, StringComparison.Ordinal);
        Assert.Contains("не полностью", ex1.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("..", ex1.Message, StringComparison.Ordinal);

        // Case 2: Entire backup directory vanishes before rollback; error must not falsely say backup is saved.
        var target2 = Path.Combine(tempDir, "rb-missing-dir-target");
        var source2 = Path.Combine(tempDir, "rb-missing-dir-source");
        Directory.CreateDirectory(target2);
        Directory.CreateDirectory(source2);
        File.WriteAllText(Path.Combine(target2, PortableUpdateApplier.ExecutableFileName), "orig-exe");
        File.WriteAllText(Path.Combine(source2, PortableUpdateApplier.ExecutableFileName), "new-exe");
        File.WriteAllText(Path.Combine(source2, "zzz-boom.dll"), "boom");

        string? removedBackupName = null;
        var ex2 = Assert.Throws<IOException>(() => PortableUpdateApplier.ApplyDirectoryUpdate(
            source2,
            target2,
            beforeReplaceFile: relative =>
            {
                if (relative == "zzz-boom.dll")
                {
                    var backup = Assert.Single(Directory.GetDirectories(target2, ".update-backup-*"));
                    removedBackupName = Path.GetFileName(backup);
                    Directory.Delete(backup, recursive: true);
                    throw new IOException("disk removed");
                }
            }));

        Assert.NotNull(removedBackupName);
        Assert.Contains(removedBackupName!, ex2.Message, StringComparison.Ordinal);
        Assert.Contains("недоступен", ex2.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("сохранена", ex2.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PortableRollbackWrapsNonIoExceptionPreservesDirectoryMarkerAndAvoidsDoublePunctuation()
    {
        var target = Path.Combine(tempDir, "rb-nonio-target");
        var source = Path.Combine(tempDir, "rb-nonio-source");
        Directory.CreateDirectory(target);
        Directory.CreateDirectory(source);
        var targetExe = Path.Combine(target, PortableUpdateApplier.ExecutableFileName);
        File.WriteAllText(targetExe, "orig-exe");
        File.WriteAllText(Path.Combine(source, PortableUpdateApplier.ExecutableFileName), "new-exe");
        File.WriteAllText(Path.Combine(source, "zzz-boom.dll"), "boom");

        IOException ex;
        FileStream? lockStream = null;
        try
        {
            ex = Assert.Throws<IOException>(() => PortableUpdateApplier.ApplyDirectoryUpdate(
                source,
                target,
                beforeReplaceFile: relative =>
                {
                    if (relative == "zzz-boom.dll")
                    {
                        var backup = Assert.Single(Directory.GetDirectories(target, ".update-backup-*"));
                        Directory.CreateDirectory(Path.Combine(backup, PortableUpdateApplier.IncompleteRollbackMarkerFileName));
                        lockStream = new FileStream(targetExe, FileMode.Open, FileAccess.Read, FileShare.None);
                        throw new UnauthorizedAccessException("access denied!");
                    }
                }));
        }
        finally
        {
            lockStream?.Dispose();
        }

        Assert.IsType<UnauthorizedAccessException>(ex.InnerException);
        Assert.Contains("access denied! Автоматический откат", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("!.", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("не удалось создать маркер", ex.Message, StringComparison.Ordinal);

        var backupDir = Assert.Single(Directory.GetDirectories(target, ".update-backup-*"));
        Directory.SetLastWriteTimeUtc(backupDir, DateTime.UtcNow.AddMinutes(-30));
        var updater = new GitHubAppUpdater(target, Path.Combine(tempDir, "no-updates"), installKindOverride: AppInstallKind.Portable);
        updater.CleanupStaleUpdates(new Version(1, 3, 1));
        Assert.True(Directory.Exists(backupDir));
    }

    [Fact]
    public async Task PortableUpdateApplierRunAsyncWritesPendingErrorSurfacedByCoordinator()
    {
        var runUpdatesDir = Path.Combine(tempDir, "run-updates");
        var errorFile = Path.Combine(runUpdatesDir, "last-update-error.txt");
        var missingSource = Path.Combine(tempDir, "run-missing-source");

        var exitCode = await PortableUpdateApplier.RunAsync([
            "--parent-pid", int.MaxValue.ToString(CultureInfo.InvariantCulture),
            "--source", missingSource,
            "--target", appDir,
            "--error-file", errorFile
        ]);

        Assert.Equal(1, exitCode);
        Assert.True(File.Exists(errorFile));

        var updater = new GitHubAppUpdater(appDir, runUpdatesDir, installKindOverride: AppInstallKind.Portable);
        var settingsStore = new InMemorySettingsStore(new AppSettings { AutoCheckUpdatesOnStartup = false });
        using var coordinator = new AppUpdateCoordinator(new StubReleaseChecker(), updater, settingsStore, new Version(1, 3, 1));
        coordinator.InitializeOnStartup();

        Assert.Equal(AppUpdateStage.Error, coordinator.Stage);
        Assert.True(coordinator.IsBannerVisible);
        Assert.Contains("Не удалось применить портативное обновление", coordinator.StatusText, StringComparison.Ordinal);
        Assert.Equal(coordinator.StatusText, coordinator.BannerMessage);
        Assert.False(File.Exists(errorFile));
    }

    [Fact]
    public async Task CoordinatorFormatsSizesWithCurrentCultureAndNonBreakingSpace()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");
            var settingsStore = new InMemorySettingsStore(new AppSettings());
            var checker = new StubReleaseChecker();
            var hash = Sha256Hex("x"u8.ToArray());
            const long totalBytes = 54_945_382; // 52.4 MB
            const long receivedBytes = 25_794_970; // 24.6 MB

            string? initialProgressStatus = null;
            string? progressStatus = null;
            string? unknownTotalStatus = null;
            var updater = new StubAppUpdater(appDir, updatesDir);
            using var coordinator = new AppUpdateCoordinator(checker, updater, settingsStore, new Version(1, 3, 1));
            updater.OnDownloadWithProgress = (progress, _) =>
            {
                progress?.Report(new AppUpdateDownloadProgress(AppUpdateStage.Downloading, 0, totalBytes));
                initialProgressStatus = coordinator.StatusText;
                progress?.Report(new AppUpdateDownloadProgress(AppUpdateStage.Downloading, receivedBytes, totalBytes));
                progressStatus = coordinator.StatusText;
                progress?.Report(new AppUpdateDownloadProgress(AppUpdateStage.Downloading, 512 * 1024, null));
                unknownTotalStatus = coordinator.StatusText;
                return Task.CompletedTask;
            };

            checker.NextResult = new GitHubReleaseCheckResult(
                GitHubReleaseCheckStatus.UpdateAvailable,
                "Доступна 1.4.0.",
                CreateRelease("AdminConsoleFor1C-1.4.0-win-x64-setup.exe", totalBytes, hash, null));
            await coordinator.CheckForUpdatesAsync(isAutomatic: false);

            Assert.Contains("52,4\u00A0МБ", coordinator.StatusText, StringComparison.Ordinal);
            Assert.Contains("52,4\u00A0МБ", coordinator.BannerMessage, StringComparison.Ordinal);
            Assert.DoesNotContain("52.4", coordinator.StatusText, StringComparison.Ordinal);
            Assert.DoesNotContain("52,4 МБ", coordinator.StatusText, StringComparison.Ordinal);

            await coordinator.DownloadAndPrepareAsync();
            Assert.NotNull(initialProgressStatus);
            Assert.Contains("0\u00A0КБ из 52,4\u00A0МБ (0%)", initialProgressStatus, StringComparison.Ordinal);
            Assert.NotNull(progressStatus);
            Assert.Contains("24,6\u00A0МБ из 52,4\u00A0МБ", progressStatus, StringComparison.Ordinal);
            Assert.NotNull(unknownTotalStatus);
            Assert.Contains("512\u00A0КБ", unknownTotalStatus, StringComparison.Ordinal);

            // Kilobyte and boundary sizes in ru-RU
            foreach (var (bytes, expected) in new (long, string)[]
            {
                (100, "1\u00A0КБ"),
                (512 * 1024, "512\u00A0КБ"),
                (1024 * 1024 - 1, "1023\u00A0КБ"),
                (1024 * 1024, "1,0\u00A0МБ")
            })
            {
                using var sizeCoordinator = new AppUpdateCoordinator(checker, new StubAppUpdater(appDir, updatesDir), settingsStore, new Version(1, 3, 1));
                checker.NextResult = new GitHubReleaseCheckResult(
                    GitHubReleaseCheckStatus.UpdateAvailable,
                    "Доступна 1.4.0.",
                    CreateRelease("AdminConsoleFor1C-1.4.0-win-x64-setup.exe", bytes, hash, null));
                await sizeCoordinator.CheckForUpdatesAsync(isAutomatic: false);
                Assert.Contains(expected, sizeCoordinator.StatusText, StringComparison.Ordinal);
                Assert.Contains(expected, sizeCoordinator.BannerMessage, StringComparison.Ordinal);
            }

            // en-US culture uses dot decimal separator while keeping non-breaking space
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            using var enCoordinator = new AppUpdateCoordinator(checker, new StubAppUpdater(appDir, updatesDir), settingsStore, new Version(1, 3, 1));
            checker.NextResult = new GitHubReleaseCheckResult(
                GitHubReleaseCheckStatus.UpdateAvailable,
                "Доступна 1.4.0.",
                CreateRelease("AdminConsoleFor1C-1.4.0-win-x64-setup.exe", totalBytes, hash, null));
            await enCoordinator.CheckForUpdatesAsync(isAutomatic: false);
            Assert.Contains("52.4\u00A0МБ", enCoordinator.StatusText, StringComparison.Ordinal);
            Assert.Contains("52.4\u00A0МБ", enCoordinator.BannerMessage, StringComparison.Ordinal);
            Assert.DoesNotContain("52.4 МБ", enCoordinator.StatusText, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Theory]
    [InlineData(AppInstallKind.Installer, "AdminConsoleFor1C-1.4.0-win-x64-setup.exe", "Проверка файла и запуск установщика…")]
    [InlineData(AppInstallKind.Portable, "AdminConsoleFor1C-1.4.0-win-x64-portable.zip", "Проверка файлов и запуск обновления…")]
    public async Task CoordinatorUsesInformativeLaunchingMessageForInstallerAndPortable(
        AppInstallKind installKind,
        string packageName,
        string expectedMessage)
    {
        var settingsStore = new InMemorySettingsStore(new AppSettings());
        var checker = new StubReleaseChecker
        {
            NextResult = new GitHubReleaseCheckResult(
                GitHubReleaseCheckStatus.UpdateAvailable,
                "Доступна 1.4.0.",
                CreateRelease(packageName, 1024, Sha256Hex("x"u8.ToArray()), null))
        };
        var launchEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowLaunchFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var updater = new StubAppUpdater(appDir, updatesDir, installKind)
        {
            OnLaunch = _ =>
            {
                launchEntered.TrySetResult();
                allowLaunchFinish.Task.GetAwaiter().GetResult();
                return new AppUpdateLaunchResult(AppUpdateLaunchStatus.Launched);
            }
        };

        using var coordinator = new AppUpdateCoordinator(checker, updater, settingsStore, new Version(1, 3, 1));
        await coordinator.CheckForUpdatesAsync(isAutomatic: false);
        await coordinator.DownloadAndPrepareAsync();

        var bannerMessageNotifications = 0;
        coordinator.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppUpdateCoordinator.BannerMessage))
                bannerMessageNotifications++;
        };
        var notificationsBeforeFinish = 0;

        var launchTask = coordinator.LaunchPreparedUpdateAsync();
        try
        {
            await launchEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(AppUpdateStage.Launching, coordinator.Stage);
            Assert.Equal("Запуск установки", coordinator.BannerTitle);
            Assert.Equal(expectedMessage, coordinator.StatusText);
            Assert.Equal(expectedMessage, coordinator.BannerMessage);
            Assert.DoesNotContain(coordinator.BannerTitle, coordinator.BannerMessage, StringComparison.OrdinalIgnoreCase);
            notificationsBeforeFinish = bannerMessageNotifications;
        }
        finally
        {
            allowLaunchFinish.TrySetResult();
        }

        var result = await launchTask;
        Assert.Equal(AppUpdateLaunchStatus.Launched, result.Status);
        Assert.Equal("Установка запущена. Приложение закрывается…", coordinator.StatusText);
        Assert.Equal("Установка запущена. Приложение закрывается…", coordinator.BannerMessage);
        Assert.True(bannerMessageNotifications > notificationsBeforeFinish);
    }

    [Fact]
    public async Task CoordinatorGuardsAgainstSupersededCheckLateProgressAndErrorButtonStates()
    {
        var settingsStore = new InMemorySettingsStore(new AppSettings { AutoCheckUpdatesOnStartup = true });
        var firstCheckStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstCheckRelease = new TaskCompletionSource<GitHubReleaseCheckResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondCheckRelease = new TaskCompletionSource<GitHubReleaseCheckResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var checkCount = 0;

        var checker = new AsyncReleaseChecker(async ct =>
        {
            var n = Interlocked.Increment(ref checkCount);
            if (n == 1)
            {
                firstCheckStarted.TrySetResult();
                try { await Task.Delay(Timeout.InfiniteTimeSpan, ct); }
                catch (OperationCanceledException)
                {
                    await firstCheckRelease.Task;
                    throw;
                }
            }
            return await secondCheckRelease.Task;
        });

        var queuedUi = new List<Action>();
        var rel = CreateRelease("AdminConsoleFor1C-1.4.0-win-x64-setup.exe", 100, Sha256Hex("x"u8.ToArray()), null);
        var updater = new StubAppUpdater(appDir, updatesDir)
        {
            OnDownloadWithProgress = (progress, _) =>
            {
                progress?.Report(new AppUpdateDownloadProgress(AppUpdateStage.Downloading, 50, 100));
                progress?.Report(new AppUpdateDownloadProgress(AppUpdateStage.Preparing, 100, 100));
                return Task.CompletedTask;
            }
        };

        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero));
        using var coordinator = new AppUpdateCoordinator(checker, updater, settingsStore, new Version(1, 3, 1), clock, TimeSpan.FromHours(4), TimeSpan.FromMilliseconds(50));
        coordinator.InitializeOnStartup(action => queuedUi.Add(action));

        // Start automatic check (1), then supersede with manual check (2)
        var autoTask = coordinator.CheckForUpdatesAsync(isAutomatic: true);
        await firstCheckStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var manualTask = coordinator.CheckForUpdatesAsync(isAutomatic: false);
        Assert.Equal(AppUpdateStage.Checking, coordinator.Stage);

        // Let cancelled check (1) finish unwinding while check (2) is still pending
        firstCheckRelease.TrySetResult(new GitHubReleaseCheckResult(GitHubReleaseCheckStatus.UpToDate, "ignored"));
        await autoTask;
        Assert.Equal(AppUpdateStage.Checking, coordinator.Stage);
        Assert.DoesNotContain("отменена", coordinator.StatusText, StringComparison.OrdinalIgnoreCase);

        // Waiting past startup delay must not trigger a 3rd check because manual check cancelled startup timer
        await Task.Delay(150);
        foreach (var act in queuedUi.ToArray()) act();
        queuedUi.Clear();
        Assert.Equal(2, checkCount);

        // Complete manual check (2)
        secondCheckRelease.TrySetResult(new GitHubReleaseCheckResult(GitHubReleaseCheckStatus.UpdateAvailable, "1.4.0", rel));
        await manualTask;
        Assert.Equal(AppUpdateStage.UpdateAvailable, coordinator.Stage);

        // Manual check error while UpdateAvailable keeps CanDownloadAndInstall (not CanRetryDownload)
        checker.NextFactory = _ => Task.FromResult(new GitHubReleaseCheckResult(GitHubReleaseCheckStatus.Error, "offline"));
        await coordinator.CheckForUpdatesAsync(isAutomatic: false);
        Assert.Equal(AppUpdateStage.Error, coordinator.Stage);
        Assert.False(coordinator.IsBannerVisible);
        Assert.True(coordinator.CanDownloadAndInstall);
        Assert.False(coordinator.CanRetryDownload);

        // Download finishes BEFORE queued UI progress callbacks execute; flushing them must not revert Stage
        queuedUi.Clear();
        await coordinator.DownloadAndPrepareAsync();
        Assert.Equal(AppUpdateStage.ReadyToInstall, coordinator.Stage);
        Assert.NotEmpty(queuedUi);
        foreach (var act in queuedUi.ToArray()) act();
        Assert.Equal(AppUpdateStage.ReadyToInstall, coordinator.Stage);

        // Automatic check error while ReadyToInstall preserves ReadyToInstall
        await coordinator.CheckForUpdatesAsync(isAutomatic: true);
        Assert.Equal(AppUpdateStage.ReadyToInstall, coordinator.Stage);

        // Manual check error while ReadyToInstall keeps CanInstallPreparedUpdate
        await coordinator.CheckForUpdatesAsync(isAutomatic: false);
        Assert.Equal(AppUpdateStage.Error, coordinator.Stage);
        Assert.True(coordinator.CanInstallPreparedUpdate);
    }

    private async Task AssertUnsafeZipRejected(byte[] zipBytes)
    {
        var hash = Sha256Hex(zipBytes);
        var name = $"AdminConsoleFor1C-1.4.0-win-x64-portable.zip";
        var cached = Path.Combine(updatesDir, name);
        if (File.Exists(cached)) File.Delete(cached);

        using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) }));
        var rel = CreateRelease(name, zipBytes.Length, hash, null);
        var updater = new GitHubAppUpdater(appDir, updatesDir, client, installKindOverride: AppInstallKind.Portable);
        await Assert.ThrowsAsync<InvalidOperationException>(() => updater.DownloadAndPrepareAsync(rel, AppUpdateAssetSelector.Select(rel, AppInstallKind.Portable)!));
        Assert.Empty(Directory.GetDirectories(updatesDir, "staging-*"));
    }

    private static GitHubReleaseInfo CreateRelease(string packageName, long size, string? digest, string? checksumName)
    {
        var assets = new List<GitHubReleaseAsset>
        {
            new(packageName, $"https://github.com/PlotnikovDL/AdminConsoleFor1C/releases/download/v1.4.0/{packageName}", size, digest)
        };
        if (checksumName is not null)
        {
            assets.Add(new GitHubReleaseAsset(checksumName, $"https://github.com/PlotnikovDL/AdminConsoleFor1C/releases/download/v1.4.0/{checksumName}", 110));
        }

        return new GitHubReleaseInfo(
            "v1.4.0",
            new Version(1, 4, 0, 0),
            "https://github.com/PlotnikovDL/AdminConsoleFor1C/releases/tag/v1.4.0",
            "1.4.0",
            DateTimeOffset.UtcNow,
            assets);
    }

    private static byte[] BuildZip(params (string Name, string Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = zip.CreateEntry(name);
                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                writer.Write(content);
            }
        }
        return ms.ToArray();
    }

    private static byte[] BuildSymlinkZip(string name)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry(name);
            entry.ExternalAttributes = 0xA1FF << 16;
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write("/etc/passwd");
        }
        return ms.ToArray();
    }

    private static string Sha256Hex(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private sealed class SyncProgress(Action<AppUpdateDownloadProgress> handler) : IProgress<AppUpdateDownloadProgress>
    {
        public void Report(AppUpdateDownloadProgress value) => handler(value);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(responder(request));
        }
    }

    private sealed class AsyncStubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => responder(request, cancellationToken);
    }

    private sealed class AsyncReleaseChecker(Func<CancellationToken, Task<GitHubReleaseCheckResult>> factory) : IGitHubReleaseChecker
    {
        public Func<CancellationToken, Task<GitHubReleaseCheckResult>> NextFactory { get; set; } = factory;
        public Task<GitHubReleaseCheckResult> CheckLatestAsync(Version? currentVersion, CancellationToken cancellationToken = default)
            => NextFactory(cancellationToken);
    }

    private sealed class StubReleaseChecker : IGitHubReleaseChecker
    {
        public GitHubReleaseCheckResult NextResult { get; set; } = new(GitHubReleaseCheckStatus.UpToDate, "ok");
        public Task<GitHubReleaseCheckResult> CheckLatestAsync(Version? currentVersion, CancellationToken cancellationToken = default)
            => Task.FromResult(NextResult);
    }

    private sealed class StubAppUpdater(string appDir, string updatesDir, AppInstallKind installKind = AppInstallKind.Installer) : IAppUpdater
    {
        public AppInstallKind InstallKind => installKind;
        public string ApplicationDirectory => appDir;
        public string UpdatesDirectory => updatesDir;
        public string? PendingError { get; set; }
        public Func<CancellationToken, Task>? OnDownload { get; set; }
        public Func<IProgress<AppUpdateDownloadProgress>?, CancellationToken, Task>? OnDownloadWithProgress { get; set; }
        public Func<PreparedAppUpdate, AppUpdateLaunchResult>? OnLaunch { get; set; }
        public AppUpdateLaunchResult NextLaunchResult { get; set; } = new(AppUpdateLaunchStatus.Launched);

        public void CleanupStaleUpdates(Version? currentVersion) { }
        public string? ConsumePendingUpdateError()
        {
            var e = PendingError;
            PendingError = null;
            return e;
        }

        public async Task<PreparedAppUpdate> DownloadAndPrepareAsync(
            GitHubReleaseInfo release,
            AppUpdateAssetSelection selection,
            IProgress<AppUpdateDownloadProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            if (OnDownload is not null)
                await OnDownload(cancellationToken);
            if (OnDownloadWithProgress is not null)
                await OnDownloadWithProgress(progress, cancellationToken);
            Directory.CreateDirectory(updatesDir);
            var pkg = Path.Combine(updatesDir, selection.PackageAsset.Name);
            File.WriteAllText(pkg, "ok");
            return new PreparedAppUpdate(release, InstallKind, pkg, selection.ExpectedDigestSha256 ?? new string('a', 64));
        }

        public AppUpdateLaunchResult LaunchPreparedUpdate(PreparedAppUpdate update, bool relaunch = true)
            => OnLaunch is not null ? OnLaunch(update) : NextLaunchResult;
    }

    private sealed class InMemorySettingsStore(AppSettings initial) : IAppSettingsStore
    {
        public string SettingsFilePath => "memory";
        public AppSettings Current { get; private set; } = initial;
        public string? LastLoadWarning => null;
        public event EventHandler<AppSettings>? SettingsChanged;
        public void ClearLoadWarning() { }
        public AppSettings Load() => Current;
        public void Save(AppSettings settings) { Current = settings.Normalize(); SettingsChanged?.Invoke(this, Current); }
        public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default) { Save(settings); return Task.CompletedTask; }
        public AppSettings Update(Func<AppSettings, AppSettings> updater) { Save(updater(Current)); return Current; }
    }

    private sealed class FakeTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset now = start;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan delta) => now += delta;
    }
}
