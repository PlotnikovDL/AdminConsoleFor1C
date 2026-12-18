using System.Net;
using System.Text;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Infrastructure.Services;

namespace AdminConsoleFor1C.Application.Tests;

public sealed class WindowsLocalLicenseInventoryTests : IDisposable
{
    private readonly string tempRoot = Path.Combine(Path.GetTempPath(), "AdminConsoleFor1C-LicTests-" + Guid.NewGuid().ToString("N"));

    public WindowsLocalLicenseInventoryTests()
    {
        Directory.CreateDirectory(tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task ReadAsyncScansDeduplicatedLicFilesAndSkipsCorruptWithoutLeakingContent()
    {
        var dirA = Path.Combine(tempRoot, "licenses");
        var dirB = Path.Combine(tempRoot, "conf");
        Directory.CreateDirectory(dirA);
        Directory.CreateDirectory(dirB);

        await File.WriteAllTextAsync(
            Path.Combine(dirA, "valid-demo.lic"),
            """
            Регистрационный номер: DEMO-555
            Тип лицензии: клиентская
            Наименование продукта: 1С:Предприятие 8. Клиентская лицензия
            Количество пользователей: 5
            Пинкод: SECRET-PIN-00000
            """,
            new UTF8Encoding(false));

        // Corrupt UTF-8 / binary file
        await File.WriteAllBytesAsync(Path.Combine(dirA, "broken.lic"), [0x00, 0xFF, 0xFE, 0x80, 0x01]);
        // Unrecognized text file with fake secret token
        await File.WriteAllTextAsync(Path.Combine(dirB, "unrecognized.lic"), "Пинкод: DO-NOT-LOG-THIS-TOKEN", new UTF8Encoding(false));
        // Empty file
        await File.WriteAllTextAsync(Path.Combine(dirB, "empty.lic"), "", new UTF8Encoding(false));

        var logs = new List<string>();
        var inventory = new WindowsLocalLicenseInventory(
            additionalDirectoriesProvider: null,
            licenseDirectoriesOverride: () => [dirA, dirA + Path.DirectorySeparatorChar, Path.Combine(dirA, ".", ""), dirB, Path.Combine(tempRoot, "missing")],
            serviceStateProvider: static () => OneCHaspServiceState.NotInstalled,
            pnpDevicesProvider: static () => [],
            warningLogger: logs.Add);

        var snapshot = await inventory.ReadAsync();

        var license = Assert.Single(snapshot.SoftwareLicenses);
        Assert.Equal("DEMO-555", license.RegistrationNumber);
        Assert.Equal(5, license.UsersCount);
        Assert.Single(snapshot.Warnings);
        Assert.Contains("3", snapshot.Warnings[0]);
        Assert.Equal(3, logs.Count);
        Assert.All(logs, line =>
        {
            Assert.DoesNotContain("SECRET-PIN-00000", line);
            Assert.DoesNotContain("DO-NOT-LOG-THIS-TOKEN", line);
            Assert.DoesNotContain("broken.lic", line);
            Assert.DoesNotContain("unrecognized.lic", line);
        });
    }

    [Fact]
    public void GetCandidateLicenseDirectoriesIncludesConfSubfoldersAndDeduplicates()
    {
        var extraRoot = Path.Combine(tempRoot, "custom-1cv8");
        var versionDir = Path.Combine(extraRoot, "8.3.25.1000");
        Directory.CreateDirectory(versionDir);

        var candidates = WindowsLocalLicenseInventory.GetCandidateLicenseDirectories(
            [extraRoot, extraRoot + @"\", Path.Combine(extraRoot, "conf")]);

        Assert.Contains(candidates, d => d.Equals(Path.Combine(extraRoot, "conf"), StringComparison.OrdinalIgnoreCase));
        Assert.Contains(candidates, d => d.Equals(Path.Combine(versionDir, "conf"), StringComparison.OrdinalIgnoreCase));
        Assert.Equal(candidates.Count, candidates.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Theory]
    [InlineData(OneCHaspServiceState.Disabled, "отключена")]
    [InlineData(OneCHaspServiceState.Stopped, "остановлена")]
    [InlineData(OneCHaspServiceState.NotInstalled, "не установлена")]
    public async Task ReadAsyncWarnsWhenUsbKeyPresentAndHasplmsNotRunning(OneCHaspServiceState state, string expectedWord)
    {
        var inventory = new WindowsLocalLicenseInventory(
            additionalDirectoriesProvider: null,
            licenseDirectoriesOverride: static () => [],
            serviceStateProvider: () => state,
            pnpDevicesProvider: static () =>
            [
                new OneCHaspPnpDeviceInfo { Name = "Sentinel USB Key", Status = "OK", Service = "aksusb", InstanceKey = "U1" },
                new OneCHaspPnpDeviceInfo { Name = "Sentinel HL Key", Status = "OK", Service = "akshhl", InstanceKey = "H1" }
            ]);

        var snapshot = await inventory.ReadAsync();
        Assert.Equal(state, snapshot.HaspServiceState);
        Assert.False(snapshot.HaspAccReachable);
        Assert.Single(snapshot.HaspPnpDevices);
        var warning = Assert.Single(snapshot.Warnings);
        Assert.Contains(expectedWord, warning, StringComparison.OrdinalIgnoreCase);

        // No warning when no USB key is connected.
        var emptyInventory = new WindowsLocalLicenseInventory(
            additionalDirectoriesProvider: null,
            licenseDirectoriesOverride: static () => [],
            serviceStateProvider: () => state,
            pnpDevicesProvider: static () => []);
        var emptySnapshot = await emptyInventory.ReadAsync();
        Assert.Empty(emptySnapshot.Warnings);
    }

    [Fact]
    public async Task ReadAsyncReadsSentinelAccAndFallsBackOnError()
    {
        using var okClient = new HttpClient(new StubHttpHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("tab_dev.html", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                        /*JSON:devices*/
                        {"vid":"37515","haspid":"1","typ":"placeholder","ven":"DEMOMA"},
                        {"vid":"71393","haspid":"7007","typ":"Sentinel HL Pro","isloc":"1","loc":"Local","fw":"4.34"},
                        {"fhaspid":"0","cnt":"2"}
                        """)
                };
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    /*JSON:features*/
                    {"vid":"71393","haspid":"7007","fid":"0","cnt":"Station","logl":"-1","logc":"0","lic":"Perpetual"},
                    {"fhaspid":"0","cnt":"1"}
                    """)
            };
        }));

        var okInventory = new WindowsLocalLicenseInventory(
            additionalDirectoriesProvider: null,
            licenseDirectoriesOverride: static () => [],
            serviceStateProvider: static () => OneCHaspServiceState.Running,
            pnpDevicesProvider: static () => [new OneCHaspPnpDeviceInfo { Name = "Sentinel HL Key", Status = "OK", Service = "akshhl", InstanceKey = "H1" }],
            httpClient: okClient);

        var okSnapshot = await okInventory.ReadAsync();
        Assert.True(okSnapshot.HaspAccReachable);
        Assert.Single(okSnapshot.HaspDevices);
        Assert.Single(okSnapshot.HaspFeatures);
        Assert.Empty(okSnapshot.Warnings);

        using var failClient = new HttpClient(new StubHttpHandler(_ => throw new HttpRequestException("Connection refused")));
        var failInventory = new WindowsLocalLicenseInventory(
            additionalDirectoriesProvider: null,
            licenseDirectoriesOverride: static () => [],
            serviceStateProvider: static () => OneCHaspServiceState.Running,
            pnpDevicesProvider: static () => [new OneCHaspPnpDeviceInfo { Name = "Sentinel HL Key", Status = "OK", Service = "akshhl", InstanceKey = "H1" }],
            httpClient: failClient);

        var failSnapshot = await failInventory.ReadAsync();
        Assert.False(failSnapshot.HaspAccReachable);
        Assert.Single(failSnapshot.HaspPnpDevices);
        var warning = Assert.Single(failSnapshot.Warnings);
        Assert.Contains("127.0.0.1:1947", warning);
    }

    [Fact]
    public async Task ReadAsyncHandlesLockedLicWithoutLeakingNameAccIoExceptionAndFeaturesFailure()
    {
        var dir = Path.Combine(tempRoot, "io-test");
        Directory.CreateDirectory(dir);
        var validPath = Path.Combine(dir, "keep-me.lic");
        await File.WriteAllTextAsync(validPath, "Регистрационный номер: OK-1\nТип лицензии: клиентская\nКоличество пользователей: 2\n", new UTF8Encoding(false));
        var lockedPath = Path.Combine(dir, "secret-locked-name.lic");
        await File.WriteAllTextAsync(lockedPath, "Регистрационный номер: LOCKED\n", new UTF8Encoding(false));

        var logs = new List<string>();
        using (new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            using var ioClient = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ThrowingStreamContent()
            }));

            var ioInventory = new WindowsLocalLicenseInventory(
                additionalDirectoriesProvider: null,
                licenseDirectoriesOverride: () => [dir],
                serviceStateProvider: static () => OneCHaspServiceState.Running,
                pnpDevicesProvider: static () => [new OneCHaspPnpDeviceInfo { Name = "Sentinel HL Key", Status = "OK", Service = "akshhl", InstanceKey = "H1" }],
                httpClient: ioClient,
                warningLogger: logs.Add);

            var ioSnapshot = await ioInventory.ReadAsync();
            Assert.False(ioSnapshot.HaspAccReachable);
            Assert.Single(ioSnapshot.SoftwareLicenses);
            Assert.Single(ioSnapshot.HaspPnpDevices);
            Assert.Contains(ioSnapshot.Warnings, w => w.Contains("127.0.0.1:1947"));
            Assert.Contains(ioSnapshot.Warnings, w => w.Contains("1"));
            Assert.All(logs, line => Assert.DoesNotContain("secret-locked-name.lic", line, StringComparison.OrdinalIgnoreCase));
        }

        using var partialClient = new HttpClient(new StubHttpHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("tab_dev.html", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""/*JSON:devices*/{"vid":"71393","haspid":"9001","typ":"Sentinel HL Pro","isloc":"1","loc":"Local"},{"fhaspid":"0","cnt":"1"}""")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        }));

        var partialInventory = new WindowsLocalLicenseInventory(
            additionalDirectoriesProvider: null,
            licenseDirectoriesOverride: static () => [],
            serviceStateProvider: static () => OneCHaspServiceState.Running,
            pnpDevicesProvider: static () => [],
            httpClient: partialClient);

        var partialSnapshot = await partialInventory.ReadAsync();
        Assert.True(partialSnapshot.HaspAccReachable);
        Assert.Single(partialSnapshot.HaspDevices);
        Assert.Empty(partialSnapshot.HaspFeatures);
        var featWarning = Assert.Single(partialSnapshot.Warnings);
        Assert.Contains("tab_feat.html", featWarning, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(handler(request));
    }

    private sealed class ThrowingStreamContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => Task.FromException(new IOException("Simulated connection reset"));

        protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken)
            => Task.FromResult<Stream>(new ThrowingStream());

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class ThrowingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("Simulated reset");
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => ValueTask.FromException<int>(new IOException("Simulated reset"));
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
