using AdminConsoleFor1C.Core.Administration;

namespace AdminConsoleFor1C.Core.Tests.Administration;

public sealed class AvailableLicensesTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void SoftwareLicenseParserReadsRussianDeveloperLicWithBase64AndIgnoresSecrets()
    {
        var content = """
            QUJDREVGR0hJSktMTU5PUFFSU1RVVldYWVowMTIzNDU2Nzg5+/==
            c2lnbmF0dXJlLWJsb2NrLW11c3QtbmV2ZXItYmUtc3RvcmVk
            :

            Регистрационный номер: 9000123456
            Тип лицензии: для разработчиков
            Номер продукта: 4601546099999
            Наименование продукта: 1С:Предприятие 8.3. Версия для разработчиков
            Дата производства: 15.05.2026 0:00:00
            Срок действия: 15.05.2027 0:00:00 (UTC)
            Количество пользователей: 1
            Количество пинкодов в группе: 1
            Пинкод: 11111-22222-33333
            PIN: 99999-88888-77777
            Привязка: DEMO-WS, Synthetic CPU, 16384Mb RAM, Windows 11 Pro
            """;

        var ok = OneCSoftwareLicenseParser.TryParse(@"C:\ProgramData\1C\licenses\demo-dev.lic", content, out var info);

        Assert.True(ok);
        Assert.NotNull(info);
        Assert.Equal("demo-dev.lic", info.FileName);
        Assert.Equal("demo-dev.lic", info.NormalizedFileName);
        Assert.Equal("9000123456", info.RegistrationNumber);
        Assert.Equal("для разработчиков", info.LicenseType);
        Assert.Equal("4601546099999", info.ProductNumber);
        Assert.Equal("1С:Предприятие 8.3. Версия для разработчиков", info.ProductName);
        Assert.NotNull(info.ManufactureDate);
        Assert.Equal(new DateTimeOffset(2027, 5, 15, 0, 0, 0, TimeSpan.Zero), info.ExpiresAt);
        Assert.False(info.IsPerpetual);
        Assert.Equal(1, info.UsersCount);
        Assert.Equal(1, info.PinCodesInGroup);
        Assert.Equal("DEMO-WS, Synthetic CPU, 16384Mb RAM, Windows 11 Pro", info.Binding);
        Assert.Equal(OneCLicensePoolCategory.Combined, info.Category);
        Assert.True(info.IsDeveloperLicense);

        var serialized = info.ToString();
        Assert.DoesNotContain("11111-22222-33333", serialized);
        Assert.DoesNotContain("99999-88888-77777", serialized);
        Assert.DoesNotContain("QUJDREVGR0hJSktMTU5PUFFSU1RVVldYWVowMTIzNDU2Nzg5", serialized);
    }

    [Fact]
    public void SoftwareLicenseParserReadsEnglishKeysBomAndPerpetual()
    {
        var content = "\uFEFFRegistration number: ENG-1001\r\n"
            + "License type: client\r\n"
            + "Product name: 1C:Enterprise 8 Client License (10)\r\n"
            + "Number of users: 10\r\n"
            + "Expiration date: Perpetual\r\n";

        Assert.True(OneCSoftwareLicenseParser.TryParse(@"D:\1cv8\conf\DEMO-ENG.LIC", content, out var info));
        Assert.Equal("demo-eng.lic", info!.NormalizedFileName);
        Assert.Equal("ENG-1001", info.RegistrationNumber);
        Assert.Equal(10, info.UsersCount);
        Assert.True(info.IsPerpetual);
        Assert.Null(info.ExpiresAt);
        Assert.Equal(OneCLicensePoolCategory.Client, info.Category);
        Assert.False(info.IsDeveloperLicense);
    }

    [Fact]
    public void SoftwareLicenseParserRejectsEmptyAndUnrecognizedFiles()
    {
        Assert.False(OneCSoftwareLicenseParser.TryParse(@"C:\a.lic", "", out _));
        Assert.False(OneCSoftwareLicenseParser.TryParse(@"C:\a.lic", "   \r\n", out _));
        Assert.False(OneCSoftwareLicenseParser.TryParse(@"C:\a.lic", "QUJDREVGR0g=\n:\nПинкод: 12345", out _));
        Assert.False(OneCSoftwareLicenseParser.TryParse("", "Регистрационный номер: 1", out _));
    }

    [Theory]
    [InlineData("file://C:/ProgramData/1C/licenses/DEMO-01.LIC", "demo-01.lic")]
    [InlineData("\"file:///var/1C/licenses/my%20key.lic\"", "my key.lic")]
    [InlineData(@"C:\Program Files\1cv8\conf\Server.Lic", "server.lic")]
    [InlineData("simple.lic", "simple.lic")]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void NormalizeLicenseFileNameHandlesUrisAndPaths(string? input, string? expected)
    {
        Assert.Equal(expected, OneCSoftwareLicenseParser.NormalizeLicenseFileName(input));
    }

    [Fact]
    public void SentinelParserStripsCommentsFiltersDemoAndPreservesCommentTokensInStrings()
    {
        var devRaw = """
            /*JSON:devices*/

            {
            "ndx":"1",
            "ven":"DEMOMA - evaluation",
            "vid":"37515",
            "haspid":"100000001",
            "typ":"placeholder",
            "isloc":"1",
            "loc":"Local"
            },
            {
            "ndx":"2",
            "ven":"71393",
            "vid":"71393",
            "haspid":"200000002",
            "haspname":"200000002",
            "typ":"Sentinel HL Pro",
            "configuration":"hasphl,sentinelhl",
            "isloc":"1",
            "loc":"Local",
            "fw":"4.34",
            "hw_version":"7.2",
            "logl":"0",
            "sesc":"0",
            "dis":"0",
            "key_disabled":"0",
            "cloned":"0",
            "alarm":""
            },
            {
            "ndx":"3",
            "ven":"OtherVendor",
            "vid":"99999",
            "haspid":"300000003",
            "typ":"Sentinel HL /*keep*/ Net",
            "isloc":"0",
            "loc":"license-host.example"
            },
            {
            "fhaspid":"0",
            "ffea":"0",
            "cnt":"3"
            }
            /*
             <admin_status>
              <code>0</code>
              <text>SNTL_ADMIN_STATUS_OK</text>
             </admin_status>
            */
            """;

        Assert.True(SentinelLdkJsonParser.TryParseDevices(devRaw, out var devices));
        Assert.Equal(2, devices.Count);

        var oneC = devices[0];
        Assert.Equal("200000002", oneC.HaspId);
        Assert.Equal("71393", oneC.VendorId);
        Assert.Equal("Sentinel HL Pro", oneC.Model);
        Assert.True(oneC.IsLocal);
        Assert.Equal("4.34", oneC.FirmwareVersion);
        Assert.Equal("1С (71393)", SentinelLdkJsonParser.FormatVendor(oneC.VendorId, oneC.VendorName));

        var other = devices[1];
        Assert.Equal("Sentinel HL /*keep*/ Net", other.Model);
        Assert.False(other.IsLocal);
        Assert.Equal("license-host.example", other.Location);
        Assert.Equal("Вендор 99999", SentinelLdkJsonParser.FormatVendor(other.VendorId, other.VendorName));
    }

    [Fact]
    public void SentinelParserParsesFeaturesAndRejectsMalformedPayload()
    {
        var featRaw = """
            /*JSON:features*/
            {
            "vid":"71393",
            "haspid":"200000002",
            "fid":"0",
            "acc":"Loc",
            "cnt":"Station",
            "logc":"0",
            "logl":"-1",
            "lic":"Perpetual",
            "sesc":"0",
            "typ":"Sentinel HL Pro",
            "locked":"1",
            "dis":"0",
            "ex":"0",
            "unusable":"0"
            },
            {
            "vid":"71393",
            "haspid":"400000004",
            "fid":"1",
            "acc":"Net",
            "cnt":"Station",
            "logc":3,
            "logl":10,
            "lic":"Perpetual",
            "isloc":"1",
            "typ":"Sentinel HL Net"
            },
            {
            "fhaspid":"0",
            "ffea":"0",
            "cnt":"2"
            }
            /* ok */
            """;

        Assert.True(SentinelLdkJsonParser.TryParseFeatures(featRaw, out var features));
        Assert.Equal(2, features.Count);
        Assert.Equal(-1, features[0].LoginLimit);
        Assert.Equal("Station", features[0].CountMode);
        Assert.True(features[0].IsPerpetual);
        Assert.Equal(3, features[1].LoginCount);
        Assert.Equal(10, features[1].LoginLimit);

        Assert.False(SentinelLdkJsonParser.TryParseDevices("<html><body>error</body></html>", out _));
        Assert.True(SentinelLdkJsonParser.TryParseDevices("/*JSON:devices*/\n{\"fhaspid\":\"0\",\"cnt\":\"0\"}", out var empty));
        Assert.Empty(empty);
    }

    [Fact]
    public void CollapsePnpDevicesDeduplicatesStackedEntriesAndIgnoresNonOk()
    {
        var raw = new[]
        {
            new OneCHaspPnpDeviceInfo { Name = "Sentinel USB Key", Status = "OK", Service = "aksusb", Manufacturer = "Gemalto", InstanceKey = @"USB\VID_0529&PID_0001\INST1" },
            new OneCHaspPnpDeviceInfo { Name = "Sentinel HASP Key", Status = "OK", Service = "akshasp", Manufacturer = "Gemalto", InstanceKey = @"USB\HASP\INST1" },
            new OneCHaspPnpDeviceInfo { Name = "Sentinel HL Key", Status = "OK", Service = "akshhl", Manufacturer = "Gemalto", InstanceKey = @"ALADDIN\VID0529&PID0001&HASPHL\INST1" },
            new OneCHaspPnpDeviceInfo { Name = "Sentinel HL Key", Status = "Unknown", Service = "akshhl", Manufacturer = "Gemalto", InstanceKey = @"ALADDIN\VID0529&PID0001&HASPHL\OLD" },
            new OneCHaspPnpDeviceInfo { Name = "Sentinel USB Key", Status = "Error", Service = "aksusb", InstanceKey = @"USB\VID_0529&PID_0001\BAD" }
        };

        var collapsed = SentinelLdkJsonParser.CollapsePnpDevices(raw);
        var single = Assert.Single(collapsed);
        Assert.Equal("Sentinel HL Key", single.Name);
        Assert.Equal("OK", single.Status);
        Assert.Contains("akshhl", single.Service);
        Assert.Contains("aksusb", single.Service);
    }

    [Fact]
    public void PoolBuilderCountsDeveloperLicenseWithoutSubtractingServerFromClientSeats()
    {
        Assert.True(OneCSoftwareLicenseParser.TryParse(
            @"C:\ProgramData\1C\licenses\dev-key.lic",
            """
            Регистрационный номер: DEV-777
            Тип лицензии: для разработчиков
            Наименование продукта: 1С:Предприятие 8.3. Версия для разработчиков
            Срок действия: 10.06.2026 12:00:00 (UTC)
            Количество пользователей: 2
            """,
            out var devLic));

        var localServerId = Guid.NewGuid();
        var remoteServerId = Guid.NewGuid();
        var local = OneCLocalLicenseInventorySnapshot.Empty with { SoftwareLicenses = [devLic!] };

        var occupied = new[]
        {
            new OneCOccupiedLicenseRecord("k1", localServerId, "local:1540", true, "Main", new OneCOccupiedLicenseInfo
            {
                OwnerKind = OneCLicenseOwnerKind.Session,
                LicenseType = "soft",
                LicenseFile = "file://C:/ProgramData/1C/licenses/DEV-KEY.LIC",
                UserName = "dev1"
            }),
            new OneCOccupiedLicenseRecord("k2", localServerId, "local:1540", true, "Main", new OneCOccupiedLicenseInfo
            {
                OwnerKind = OneCLicenseOwnerKind.Process,
                LicenseType = "soft",
                FullName = @"C:\ProgramData\1C\licenses\dev-key.lic",
                Pid = 1234
            }),
            // Same filename on a remote server must NOT be merged into the local .lic pool.
            new OneCOccupiedLicenseRecord("k3", remoteServerId, "linux-srv:1545", false, "Prod", new OneCOccupiedLicenseInfo
            {
                OwnerKind = OneCLicenseOwnerKind.Session,
                LicenseType = "soft",
                FullName = "file:///var/1C/licenses/dev-key.lic",
                MaxUsersAll = 25,
                ShortPresentation = "Клиентская, 25"
            })
        };

        var pools = OneCLicensePoolBuilder.Build(local, occupied);
        Assert.Equal(2, pools.Count);

        var localPool = Assert.Single(pools, p => p.SourceKind == OneCAvailableLicenseSourceKind.LocalSoftware);
        Assert.Equal(2, localPool.TotalCount);
        Assert.Equal(1, localPool.ClientOccupiedCount);
        Assert.Equal(1, localPool.ServerOccupiedCount);
        Assert.Equal(1, localPool.EffectiveOccupiedCount);
        Assert.Equal(1, localPool.RemainingCount);
        Assert.Equal(2, localPool.MatchedOccupiedKeys.Count);

        var exp = OneCLicensePoolBuilder.EvaluateExpiration(localPool, FixedNow);
        Assert.Equal(OneCLicenseExpirationState.ExpiringSoon, exp.State);
        Assert.Equal("Истекает через 9 дн.", exp.Text);

        var remotePool = Assert.Single(pools, p => p.SourceKind == OneCAvailableLicenseSourceKind.RemoteRac);
        Assert.Equal(25, remotePool.TotalCount);
        Assert.Equal(1, remotePool.ClientOccupiedCount);
        Assert.Equal(24, remotePool.RemainingCount);
        Assert.Equal("linux-srv:1545", remotePool.SourceLabel);
    }

    [Fact]
    public void PoolBuilderHandlesNetworkAndStationHaspAndDoesNotMixStationWithRemoteNet()
    {
        var localServerId = Guid.NewGuid();
        var stationDev = new OneCHaspDeviceInfo { HaspId = "5001", VendorId = "71393", Model = "Sentinel HL Pro", IsLocal = true };
        var stationFeat = new OneCHaspFeatureInfo { HaspId = "5001", FeatureId = "0", VendorId = "71393", CountMode = "Station", LoginLimit = -1, LoginCount = 0, IsPerpetual = true, IsLocal = true };

        var netDev = new OneCHaspDeviceInfo { HaspId = "6002", VendorId = "71393", Model = "Sentinel HL Net", IsLocal = true };
        var netFeat = new OneCHaspFeatureInfo { HaspId = "6002", FeatureId = "0", VendorId = "71393", CountMode = "Station", LoginLimit = 10, LoginCount = 4, IsPerpetual = true, IsLocal = true };

        var local = OneCLocalLicenseInventorySnapshot.Empty with
        {
            HaspServiceState = OneCHaspServiceState.Running,
            HaspAccReachable = true,
            HaspDevices = [stationDev, netDev],
            HaspFeatures = [stationFeat, netFeat],
            // PnP entry must be suppressed because ACC returned local devices.
            HaspPnpDevices = [new OneCHaspPnpDeviceInfo { Name = "Sentinel HL Key", Status = "OK", Service = "akshhl", InstanceKey = "I1" }]
        };

        var occupied = new[]
        {
            new OneCOccupiedLicenseRecord("h1", localServerId, "local:1540", true, "C1", new OneCOccupiedLicenseInfo
            {
                OwnerKind = OneCLicenseOwnerKind.Session,
                LicenseType = "HASP",
                Net = false,
                Series = "ORGL8"
            }),
            new OneCOccupiedLicenseRecord("h2", localServerId, "local:1540", true, "C1", new OneCOccupiedLicenseInfo
            {
                OwnerKind = OneCLicenseOwnerKind.Session,
                LicenseType = "HASP",
                Net = true,
                MaxUsersAll = 10,
                Series = "ORG8A"
            })
        };

        var pools = OneCLicensePoolBuilder.Build(local, occupied);
        Assert.Equal(2, pools.Count);

        var station = Assert.Single(pools, p => p.HaspDevice?.HaspId == "5001");
        Assert.True(station.IsStationLicense);
        Assert.Null(station.TotalCount);
        Assert.Equal(1, station.EffectiveOccupiedCount);
        Assert.Equal(0, station.RemainingCount);

        var net = Assert.Single(pools, p => p.HaspDevice?.HaspId == "6002");
        Assert.False(net.IsStationLicense);
        Assert.Equal(10, net.TotalCount);
        Assert.Equal(4, net.EffectiveOccupiedCount); // max(logc=4, rac=1)
        Assert.Equal(6, net.RemainingCount);

        // Now test station key alone when rac holds a remote net-50 key: must stay separate.
        var stationOnlyLocal = local with { HaspDevices = [stationDev], HaspFeatures = [stationFeat] };
        var remoteNetOccupied = new[]
        {
            new OneCOccupiedLicenseRecord("h3", localServerId, "local:1540", true, "C1", new OneCOccupiedLicenseInfo
            {
                OwnerKind = OneCLicenseOwnerKind.Session,
                LicenseType = "HASP",
                Net = true,
                MaxUsersAll = 50,
                Series = "ORG50"
            })
        };
        var split = OneCLicensePoolBuilder.Build(stationOnlyLocal, remoteNetOccupied);
        Assert.Equal(2, split.Count);
        var freeStation = Assert.Single(split, p => p.SourceKind == OneCAvailableLicenseSourceKind.LocalHaspAcc);
        Assert.Equal(0, freeStation.EffectiveOccupiedCount);
        Assert.Equal(1, freeStation.RemainingCount);
        var net50 = Assert.Single(split, p => p.SourceKind == OneCAvailableLicenseSourceKind.RemoteRac);
        Assert.Equal(50, net50.TotalCount);
        Assert.Equal(49, net50.RemainingCount);
    }

    [Fact]
    public void PoolBuilderEvaluatesExpirationBoundariesAndPnpFallback()
    {
        OneCAvailableLicensePool MakeSoft(DateTimeOffset? expiresAt, bool perpetual = false) => new()
        {
            PoolKey = "p",
            SourceKind = OneCAvailableLicenseSourceKind.LocalSoftware,
            LicenseKind = OneCLicenseKind.Soft,
            Category = OneCLicensePoolCategory.Client,
            SourceLabel = "Этот ПК",
            IsLocalSource = true,
            Title = "Demo",
            ExpiresAt = expiresAt,
            IsPerpetual = perpetual
        };

        Assert.Equal(OneCLicenseExpirationState.Expired, OneCLicensePoolBuilder.EvaluateExpiration(MakeSoft(FixedNow), FixedNow).State);
        Assert.Equal("Истекла", OneCLicensePoolBuilder.EvaluateExpiration(MakeSoft(FixedNow.AddDays(-1)), FixedNow).Text);

        var in14 = OneCLicensePoolBuilder.EvaluateExpiration(MakeSoft(FixedNow.AddDays(14)), FixedNow);
        Assert.Equal(OneCLicenseExpirationState.ExpiringSoon, in14.State);
        Assert.Equal("Истекает через 14 дн.", in14.Text);

        var in15 = OneCLicensePoolBuilder.EvaluateExpiration(MakeSoft(FixedNow.AddDays(15)), FixedNow);
        Assert.Equal(OneCLicenseExpirationState.Valid, in15.State);

        var perp = OneCLicensePoolBuilder.EvaluateExpiration(MakeSoft(null, perpetual: true), FixedNow);
        Assert.Equal(OneCLicenseExpirationState.Perpetual, perp.State);
        Assert.Equal("Бессрочная", perp.Text);

        var pnpLocal = OneCLocalLicenseInventorySnapshot.Empty with
        {
            HaspServiceState = OneCHaspServiceState.Disabled,
            HaspPnpDevices = [new OneCHaspPnpDeviceInfo { Name = "Sentinel HL Key", Status = "OK", Service = "akshhl", InstanceKey = "P1" }]
        };
        var pnpPools = OneCLicensePoolBuilder.Build(pnpLocal, []);
        var pnp = Assert.Single(pnpPools);
        Assert.Equal(OneCAvailableLicenseSourceKind.LocalHaspPnp, pnp.SourceKind);
        Assert.Contains("отключена", pnp.StatusOverride, StringComparison.OrdinalIgnoreCase);

        var summary = OneCAvailableLicenseSummary.Compute(
        [
            MakeSoft(FixedNow.AddDays(-2)) with { TotalCount = 4, RemainingCount = 3, ClientOccupiedCount = 1, EffectiveOccupiedCount = 1 },
            new OneCAvailableLicensePool
            {
                PoolKey = "h",
                SourceKind = OneCAvailableLicenseSourceKind.LocalHaspAcc,
                LicenseKind = OneCLicenseKind.Hasp,
                Category = OneCLicensePoolCategory.Unknown,
                SourceLabel = "Этот ПК",
                IsLocalSource = true,
                Title = "HASP",
                IsStationLicense = true,
                RemainingCount = 1,
                IsPerpetual = true
            }
        ], FixedNow);

        Assert.Equal("4 (+1 ПК)", summary.TotalSeatsText);
        Assert.Equal("3 (+1 ПК)", summary.RemainingSeatsText);
        Assert.Equal(1, summary.OccupiedTotalCount);
        Assert.Equal(1, summary.ExpiredCount);
        Assert.Equal(OneCLicenseExpirationState.Expired, summary.AttentionState);
    }

    [Fact]
    public void PoolBuilderHandlesServerLicNetworkHaspRacHigherThanLogcAndUnknownCapacity()
    {
        Assert.True(OneCSoftwareLicenseParser.TryParse(
            @"C:\Program Files\1cv8\conf\srv-demo.lic",
            """
            Регистрационный номер: SRV-900
            Тип лицензии: серверная
            Наименование продукта: 1С:Предприятие 8.3. Лицензия на сервер (x86-64)
            Количество пользователей: 1
            """,
            out var srvLic));

        var localServerId = Guid.NewGuid();
        var netDev = new OneCHaspDeviceInfo { HaspId = "7100", VendorId = "71393", Model = "Sentinel HL Net", IsLocal = true };
        var netFeat = new OneCHaspFeatureInfo { HaspId = "7100", FeatureId = "0", VendorId = "71393", CountMode = "Station", LoginLimit = 10, LoginCount = 1, IsPerpetual = true, IsLocal = true };
        var unknownDev = new OneCHaspDeviceInfo { HaspId = "7200", VendorId = "99999", Model = "Sentinel HL", IsLocal = true, IsDisabled = true };
        var unknownFeat = new OneCHaspFeatureInfo { HaspId = "7200", FeatureId = "0", VendorId = "99999", LoginLimit = 0, LoginCount = 0, IsLocal = true };

        var local = OneCLocalLicenseInventorySnapshot.Empty with
        {
            SoftwareLicenses = [srvLic!],
            HaspServiceState = OneCHaspServiceState.Running,
            HaspAccReachable = true,
            HaspDevices = [netDev, unknownDev],
            HaspFeatures = [netFeat, unknownFeat]
        };

        var occupied = new[]
        {
            new OneCOccupiedLicenseRecord("s1", localServerId, "local:1540", true, "C1", new OneCOccupiedLicenseInfo
            {
                OwnerKind = OneCLicenseOwnerKind.Process,
                LicenseType = "soft",
                LicenseFile = "file://C:/Program%20Files/1cv8/conf/srv-demo.lic"
            }),
            new OneCOccupiedLicenseRecord("n1", localServerId, "local:1540", true, "C1", new OneCOccupiedLicenseInfo
            {
                OwnerKind = OneCLicenseOwnerKind.Session,
                LicenseType = "HASP",
                Net = true,
                MaxUsersAll = 10
            }),
            new OneCOccupiedLicenseRecord("n2", localServerId, "local:1540", true, "C1", new OneCOccupiedLicenseInfo
            {
                OwnerKind = OneCLicenseOwnerKind.Session,
                LicenseType = "HASP",
                Net = true,
                MaxUsersAll = 10
            }),
            new OneCOccupiedLicenseRecord("n3", localServerId, "local:1540", true, "C1", new OneCOccupiedLicenseInfo
            {
                OwnerKind = OneCLicenseOwnerKind.Session,
                LicenseType = "HASP",
                Net = true,
                MaxUsersAll = 10
            })
        };

        var pools = OneCLicensePoolBuilder.Build(local, occupied);
        var srv = Assert.Single(pools, p => p.Series == "SRV-900");
        Assert.Equal(OneCLicensePoolCategory.Server, srv.Category);
        Assert.Equal(1, srv.TotalCount);
        Assert.Equal(1, srv.ServerOccupiedCount);
        Assert.Equal(0, srv.RemainingCount);

        var net = Assert.Single(pools, p => p.Series == "7100");
        Assert.Equal(10, net.TotalCount);
        Assert.Equal(3, net.EffectiveOccupiedCount); // max(logc=1, rac=3)
        Assert.Equal(7, net.RemainingCount);

        var unk = Assert.Single(pools, p => p.Series == "7200");
        Assert.Null(unk.TotalCount);
        Assert.Null(unk.RemainingCount);
        Assert.False(unk.IsStationLicense);
        var unkStatus = OneCLicensePoolBuilder.EvaluateExpiration(unk, FixedNow);
        Assert.Equal(OneCLicenseExpirationState.Expired, unkStatus.State);
        Assert.Equal("Отключён", unkStatus.Text);
    }

    [Fact]
    public void CollapsePnpDevicesIsIdempotentAcrossMixedPhysicalKeys()
    {
        var raw = new[]
        {
            // Physical key 1: Sentinel HL (3 stacked PnP entries)
            new OneCHaspPnpDeviceInfo { Name = "Sentinel USB Key", Status = "OK", Service = "aksusb", InstanceKey = @"USB\VID_0529&PID_0001\A" },
            new OneCHaspPnpDeviceInfo { Name = "Sentinel HASP Key", Status = "OK", Service = "akshasp", InstanceKey = @"USB\HASP\A" },
            new OneCHaspPnpDeviceInfo { Name = "Sentinel HL Key", Status = "OK", Service = "akshhl", InstanceKey = @"ALADDIN\VID0529&PID0001&HASPHL\A" },
            // Physical key 2: older Sentinel HASP (2 stacked PnP entries, no akshhl)
            new OneCHaspPnpDeviceInfo { Name = "Sentinel USB Key", Status = "OK", Service = "aksusb", InstanceKey = @"USB\VID_0529&PID_0001\B" },
            new OneCHaspPnpDeviceInfo { Name = "Sentinel HASP Key", Status = "OK", Service = "akshasp", InstanceKey = @"USB\HASP\B" }
        };

        var firstPass = SentinelLdkJsonParser.CollapsePnpDevices(raw);
        Assert.Equal(2, firstPass.Count);

        var secondPass = SentinelLdkJsonParser.CollapsePnpDevices(firstPass);
        Assert.Equal(2, secondPass.Count);

        var snapshot = OneCLocalLicenseInventorySnapshot.Empty with
        {
            HaspServiceState = OneCHaspServiceState.Stopped,
            HaspPnpDevices = firstPass
        };
        var pools = OneCLicensePoolBuilder.Build(snapshot, []);
        Assert.Equal(2, pools.Count);
    }

    [Fact]
    public void PoolBuilderDoesNotMergeConflictingNetworkHaspLimitAndChecksRemoteUnlimitedNet()
    {
        var localServerId = Guid.NewGuid();
        var net10Dev = new OneCHaspDeviceInfo { HaspId = "8100", VendorId = "71393", Model = "Sentinel HL Net", IsLocal = true };
        var net10Feat = new OneCHaspFeatureInfo { HaspId = "8100", FeatureId = "0", VendorId = "71393", AccessMode = "Net", CountMode = "Station", LoginLimit = 10, LoginCount = 0, IsPerpetual = true, IsLocal = true };

        var remoteUnlimDev = new OneCHaspDeviceInfo { HaspId = "8200", VendorId = "71393", Model = "Sentinel SL", IsLocal = false, Location = "lic-srv.example" };
        var remoteUnlimFeat = new OneCHaspFeatureInfo { HaspId = "8200", FeatureId = "0", VendorId = "71393", AccessMode = "Net", CountMode = "Station", LoginLimit = -1, LoginCount = 0, IsPerpetual = true, IsLocal = false };

        var local = OneCLocalLicenseInventorySnapshot.Empty with
        {
            HaspServiceState = OneCHaspServiceState.Running,
            HaspAccReachable = true,
            HaspDevices = [net10Dev, remoteUnlimDev],
            HaspFeatures = [net10Feat, remoteUnlimFeat]
        };

        var occupied = new[]
        {
            // Conflicting 50-user network HASP must NOT merge into the 10-user local key.
            new OneCOccupiedLicenseRecord("r50", localServerId, "local:1540", true, "C1", new OneCOccupiedLicenseInfo
            {
                OwnerKind = OneCLicenseOwnerKind.Session,
                LicenseType = "HASP",
                Net = true,
                MaxUsersAll = 50,
                Series = "ORG50"
            }),
            // Stacked key with MaxUsersCurrent == 10 matches the 10-user key.
            new OneCOccupiedLicenseRecord("r10", localServerId, "local:1540", true, "C1", new OneCOccupiedLicenseInfo
            {
                OwnerKind = OneCLicenseOwnerKind.Session,
                LicenseType = "HASP",
                Net = true,
                MaxUsersAll = 30,
                MaxUsersCurrent = 10,
                Series = "ORG8A"
            })
        };

        var pools = OneCLicensePoolBuilder.Build(local, occupied);
        Assert.Equal(3, pools.Count);

        var net10 = Assert.Single(pools, p => p.HaspDevice?.HaspId == "8100");
        Assert.Equal(1, net10.EffectiveOccupiedCount);
        Assert.Equal(9, net10.RemainingCount);

        var remoteUnlim = Assert.Single(pools, p => p.HaspDevice?.HaspId == "8200");
        Assert.False(remoteUnlim.IsStationLicense);
        Assert.Null(remoteUnlim.TotalCount);

        var sep50 = Assert.Single(pools, p => p.SourceKind == OneCAvailableLicenseSourceKind.RemoteRac);
        Assert.Equal(50, sep50.TotalCount);
        Assert.Equal(1, sep50.EffectiveOccupiedCount);
        Assert.Equal(49, sep50.RemainingCount);
    }

    [Fact]
    public void SoftwareParserHandlesSingleUserLocalhostUriLiteralPercentAndDuplicateNameDisambiguation()
    {
        Assert.Equal(@"c:\programdata\1c\licenses\demo.lic",
            OneCSoftwareLicenseParser.NormalizeCanonicalPath("file://localhost/C:/ProgramData/1C/licenses/demo.lic"));
        Assert.Equal("key%20literal.lic",
            OneCSoftwareLicenseParser.NormalizeLicenseFileName(@"C:\ProgramData\1C\licenses\key%20literal.lic"));
        Assert.False(SentinelLdkJsonParser.TryParseDevices("", out _));
        Assert.False(SentinelLdkJsonParser.TryParseDevices("   \r\n  ", out _));

        Assert.True(OneCSoftwareLicenseParser.TryParse(
            @"C:\ProgramData\1C\licenses\shared.lic",
            "Регистрационный номер: REG-1\nТип лицензии: однопользовательская\nНаименование продукта: 1С:Бухгалтерия 8 ПРОФ\nКоличество пользователей: 1\n",
            out var lic1));
        Assert.Equal(OneCLicensePoolCategory.Client, lic1!.Category);

        Assert.True(OneCSoftwareLicenseParser.TryParse(
            @"C:\Program Files\1cv8\conf\shared.lic",
            "Регистрационный номер: REG-2\nТип лицензии: многопользовательская\nНаименование продукта: 1С:Бухгалтерия 8 ПРОФ\nКоличество пользователей: 5\n",
            out var lic2));
        Assert.Equal(OneCLicensePoolCategory.Client, lic2!.Category);

        var local = OneCLocalLicenseInventorySnapshot.Empty with { SoftwareLicenses = [lic1, lic2] };
        var occupied = new[]
        {
            new OneCOccupiedLicenseRecord("u1", Guid.NewGuid(), "local:1540", true, "C1", new OneCOccupiedLicenseInfo
            {
                OwnerKind = OneCLicenseOwnerKind.Session,
                LicenseType = "soft",
                LicenseFile = "shared.lic",
                Series = "REG-2"
            })
        };

        var pools = OneCLicensePoolBuilder.Build(local, occupied);
        Assert.Equal(0, Assert.Single(pools, p => p.Series == "REG-1").ClientOccupiedCount);
        Assert.Equal(1, Assert.Single(pools, p => p.Series == "REG-2").ClientOccupiedCount);
    }
}
