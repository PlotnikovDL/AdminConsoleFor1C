namespace AdminConsoleFor1C.Core.Administration;

public enum OneCHaspServiceState
{
    NotInstalled = 0,
    Disabled = 1,
    Stopped = 2,
    Running = 3,
    Unknown = 4
}

public enum OneCLicensePoolCategory
{
    Unknown = 0,
    Client = 1,
    Server = 2,
    Combined = 3
}

public enum OneCLicenseExpirationState
{
    None = 0,
    Perpetual = 1,
    Valid = 2,
    ExpiringSoon = 3,
    Expired = 4
}

public enum OneCAvailableLicenseSourceKind
{
    LocalSoftware = 0,
    LocalHaspAcc = 1,
    LocalHaspPnp = 2,
    RemoteRac = 3
}

// Metadata extracted strictly from the human-readable section of a 1C .lic file.
// Raw file content, PIN codes and digital signature blocks are never stored here.
public sealed record OneCLocalSoftwareLicenseInfo
{
    public required string FilePath { get; init; }

    public required string FileName { get; init; }

    public required string NormalizedFileName { get; init; }

    public string? RegistrationNumber { get; init; }

    public string? LicenseType { get; init; }

    public string? ProductNumber { get; init; }

    public string? ProductName { get; init; }

    public DateTimeOffset? ManufactureDate { get; init; }

    public string? ManufactureDateRaw { get; init; }

    public DateTimeOffset? ExpiresAt { get; init; }

    public string? ExpiresAtRaw { get; init; }

    public bool IsPerpetual { get; init; }

    public int? UsersCount { get; init; }

    public int? PinCodesInGroup { get; init; }

    public string? Binding { get; init; }

    public OneCLicensePoolCategory Category { get; init; }

    public bool IsDeveloperLicense { get; init; }
}

public sealed record OneCHaspDeviceInfo
{
    public required string HaspId { get; init; }

    public string? HaspName { get; init; }

    public string? VendorId { get; init; }

    public string? VendorName { get; init; }

    public string? Model { get; init; }

    public string? Configuration { get; init; }

    public string? Location { get; init; }

    public bool IsLocal { get; init; }

    public string? FirmwareVersion { get; init; }

    public string? HardwareVersion { get; init; }

    public int? LoginLimit { get; init; }

    public int? SessionCount { get; init; }

    public bool IsDisabled { get; init; }

    public bool IsCloned { get; init; }

    public bool IsOld { get; init; }

    public bool IsLocked { get; init; }

    public string? Alarm { get; init; }
}

public sealed record OneCHaspFeatureInfo
{
    public required string HaspId { get; init; }

    public required string FeatureId { get; init; }

    public string? VendorId { get; init; }

    public string? VendorName { get; init; }

    public string? Model { get; init; }

    public string? AccessMode { get; init; }

    public string? CountMode { get; init; }

    public int? LoginCount { get; init; }

    public int? LoginLimit { get; init; }

    public int? SessionCount { get; init; }

    public string? LicenseText { get; init; }

    public DateTimeOffset? ExpiresAt { get; init; }

    public bool IsPerpetual { get; init; }

    public string? ProductName { get; init; }

    public string? Location { get; init; }

    public bool IsLocal { get; init; }

    public bool IsLocked { get; init; }

    public bool IsDisabled { get; init; }

    public bool IsExpired { get; init; }

    public bool IsUnusable { get; init; }
}

public sealed record OneCHaspPnpDeviceInfo
{
    public required string Name { get; init; }

    public string? Service { get; init; }

    public string? Status { get; init; }

    public string? Manufacturer { get; init; }

    public string? InstanceKey { get; init; }

    public bool IsCollapsed { get; init; }
}

public sealed record OneCLocalLicenseInventorySnapshot(
    IReadOnlyList<OneCLocalSoftwareLicenseInfo> SoftwareLicenses,
    OneCHaspServiceState HaspServiceState,
    bool HaspAccReachable,
    string? HaspAccError,
    IReadOnlyList<OneCHaspDeviceInfo> HaspDevices,
    IReadOnlyList<OneCHaspFeatureInfo> HaspFeatures,
    IReadOnlyList<OneCHaspPnpDeviceInfo> HaspPnpDevices,
    IReadOnlyList<string> Warnings,
    DateTimeOffset UpdatedAt)
{
    public static OneCLocalLicenseInventorySnapshot Empty { get; } = new(
        [],
        OneCHaspServiceState.NotInstalled,
        false,
        null,
        [],
        [],
        [],
        [],
        DateTimeOffset.MinValue);
}
