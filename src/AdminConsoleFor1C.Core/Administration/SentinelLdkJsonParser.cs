using System.Globalization;
using System.Text;
using System.Text.Json;

namespace AdminConsoleFor1C.Core.Administration;

public static class SentinelLdkJsonParser
{
    public const string OneCVendorId = "71393";
    public const string DemoVendorId = "37515";

    public static bool TryParseDevices(string? raw, out IReadOnlyList<OneCHaspDeviceInfo> devices)
    {
        devices = [];
        if (!TryParseObjectArray(raw, out var objects))
            return false;

        var result = new List<OneCHaspDeviceInfo>(objects.Count);
        foreach (var obj in objects)
        {
            var haspId = GetString(obj, "haspid");
            if (string.IsNullOrWhiteSpace(haspId))
                continue;

            var model = GetString(obj, "typ");
            var vendorId = GetString(obj, "vid");
            var vendorName = GetString(obj, "ven");
            if (IsPlaceholderOrDemo(model, vendorId, vendorName))
                continue;

            var location = GetString(obj, "loc");
            var isLocalFlag = GetFlag(obj, "isloc");
            var isLocal = isLocalFlag ?? string.Equals(location, "Local", StringComparison.OrdinalIgnoreCase);

            result.Add(new OneCHaspDeviceInfo
            {
                HaspId = haspId,
                HaspName = GetString(obj, "haspname"),
                VendorId = vendorId,
                VendorName = vendorName,
                Model = model,
                Configuration = GetString(obj, "configuration"),
                Location = location,
                IsLocal = isLocal,
                FirmwareVersion = GetString(obj, "fw"),
                HardwareVersion = GetString(obj, "hw_version"),
                LoginLimit = GetInt(obj, "logl"),
                SessionCount = GetInt(obj, "sesc"),
                IsDisabled = GetFlag(obj, "dis") == true || GetFlag(obj, "key_disabled") == true,
                IsCloned = GetFlag(obj, "cloned") == true,
                IsOld = GetFlag(obj, "old") == true,
                IsLocked = GetFlag(obj, "locked") == true,
                Alarm = GetString(obj, "alarm")
            });
        }

        devices = result;
        return true;
    }

    public static bool TryParseFeatures(string? raw, out IReadOnlyList<OneCHaspFeatureInfo> features)
    {
        features = [];
        if (!TryParseObjectArray(raw, out var objects))
            return false;

        var result = new List<OneCHaspFeatureInfo>(objects.Count);
        foreach (var obj in objects)
        {
            var haspId = GetString(obj, "haspid");
            if (string.IsNullOrWhiteSpace(haspId))
                continue;

            var model = GetString(obj, "typ");
            var vendorId = GetString(obj, "vid");
            var vendorName = GetString(obj, "ven");
            if (IsPlaceholderOrDemo(model, vendorId, vendorName))
                continue;

            var location = GetString(obj, "loc");
            var isLocalFlag = GetFlag(obj, "isloc");
            var isLocal = isLocalFlag ?? string.Equals(location, "Local", StringComparison.OrdinalIgnoreCase);
            var licenseText = GetString(obj, "lic");
            var isPerpetual = string.Equals(licenseText, "Perpetual", StringComparison.OrdinalIgnoreCase);
            var expiresAt = isPerpetual ? null : TryParseFeatureExpiration(licenseText);

            result.Add(new OneCHaspFeatureInfo
            {
                HaspId = haspId,
                FeatureId = GetString(obj, "fid") ?? "0",
                VendorId = vendorId,
                VendorName = vendorName,
                Model = model,
                AccessMode = GetString(obj, "acc"),
                CountMode = GetString(obj, "cnt"),
                LoginCount = GetInt(obj, "logc"),
                LoginLimit = GetInt(obj, "logl"),
                SessionCount = GetInt(obj, "sesc"),
                LicenseText = licenseText,
                ExpiresAt = expiresAt,
                IsPerpetual = isPerpetual,
                ProductName = GetString(obj, "prname"),
                Location = location,
                IsLocal = isLocal,
                IsLocked = GetFlag(obj, "locked") == true,
                IsDisabled = GetFlag(obj, "dis") == true,
                IsExpired = GetFlag(obj, "ex") == true,
                IsUnusable = GetFlag(obj, "unusable") == true
            });
        }

        features = result;
        return true;
    }

    public static bool IsPlaceholderOrDemo(string? type, string? vendorId, string? vendorName)
    {
        if (!string.IsNullOrWhiteSpace(type) && type.Equals("placeholder", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!string.IsNullOrWhiteSpace(vendorId) && vendorId.Trim().Equals(DemoVendorId, StringComparison.OrdinalIgnoreCase))
            return true;
        if (!string.IsNullOrWhiteSpace(vendorName) && vendorName.Contains("DEMOMA", StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    public static string FormatVendor(string? vendorId, string? vendorName = null)
    {
        var vid = vendorId?.Trim();
        if (!string.IsNullOrWhiteSpace(vid))
        {
            if (vid.Equals(OneCVendorId, StringComparison.OrdinalIgnoreCase))
                return $"1С ({OneCVendorId})";
            return $"Вендор {vid}";
        }

        return string.IsNullOrWhiteSpace(vendorName) ? "Неизвестный вендор" : vendorName.Trim();
    }

    public static bool IsOneCVendor(string? vendorId)
        => !string.IsNullOrWhiteSpace(vendorId) && vendorId.Trim().Equals(OneCVendorId, StringComparison.OrdinalIgnoreCase);

    // A single physical Sentinel USB dongle normally enumerates up to three stacked PnP entries
    // (Sentinel USB Key / aksusb, Sentinel HASP Key / akshasp, Sentinel HL Key / akshhl).
    public static IReadOnlyList<OneCHaspPnpDeviceInfo> CollapsePnpDevices(IEnumerable<OneCHaspPnpDeviceInfo> rawDevices)
    {
        ArgumentNullException.ThrowIfNull(rawDevices);

        var seenInstances = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var usbParents = new List<OneCHaspPnpDeviceInfo>();
        var hlKeys = new List<OneCHaspPnpDeviceInfo>();
        var haspKeys = new List<OneCHaspPnpDeviceInfo>();
        var others = new List<OneCHaspPnpDeviceInfo>();

        foreach (var device in rawDevices)
        {
            if (!string.Equals(device.Status, "OK", StringComparison.OrdinalIgnoreCase))
                continue;
            if (string.IsNullOrWhiteSpace(device.Name))
                continue;
            if (!IsSentinelKeyDevice(device))
                continue;
            if (!string.IsNullOrWhiteSpace(device.InstanceKey) && !seenInstances.Add(device.InstanceKey.Trim()))
                continue;

            // Preserve already-collapsed physical entries so CollapsePnpDevices stays idempotent
            // when a snapshot produced by the inventory is re-evaluated by OneCLicensePoolBuilder.
            if (device.IsCollapsed)
            {
                others.Add(device);
                continue;
            }

            var service = device.Service?.Trim() ?? string.Empty;
            var name = device.Name.Trim();
            if (service.Equals("aksusb", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Sentinel USB Key", StringComparison.OrdinalIgnoreCase)
                || (device.InstanceKey?.StartsWith(@"USB\VID_0529&", StringComparison.OrdinalIgnoreCase) == true))
            {
                usbParents.Add(device);
            }
            else if (service.Equals("akshhl", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Sentinel HL Key", StringComparison.OrdinalIgnoreCase))
            {
                hlKeys.Add(device);
            }
            else if (service.Equals("akshasp", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Sentinel HASP Key", StringComparison.OrdinalIgnoreCase))
            {
                haspKeys.Add(device);
            }
            else
            {
                others.Add(device);
            }
        }

        var physicalCount = Math.Max(usbParents.Count, Math.Max(hlKeys.Count, haspKeys.Count));
        var collapsed = new List<OneCHaspPnpDeviceInfo>(physicalCount + others.Count);
        for (var i = 0; i < physicalCount; i++)
        {
            var hl = i < hlKeys.Count ? hlKeys[i] : null;
            var hasp = i < haspKeys.Count ? haspKeys[i] : null;
            var usb = i < usbParents.Count ? usbParents[i] : null;
            var primary = hl ?? hasp ?? usb!;
            var services = new[] { hl?.Service, hasp?.Service, usb?.Service }
                .Where(static s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var manufacturer = primary.Manufacturer ?? usb?.Manufacturer ?? hasp?.Manufacturer ?? hl?.Manufacturer;

            collapsed.Add(new OneCHaspPnpDeviceInfo
            {
                Name = primary.Name.Trim(),
                Service = services.Length > 0 ? string.Join(", ", services) : primary.Service,
                Status = "OK",
                Manufacturer = string.IsNullOrWhiteSpace(manufacturer) ? null : manufacturer.Trim(),
                InstanceKey = primary.InstanceKey ?? usb?.InstanceKey ?? hasp?.InstanceKey,
                IsCollapsed = true
            });
        }

        collapsed.AddRange(others);
        return collapsed;
    }

    private static bool IsSentinelKeyDevice(OneCHaspPnpDeviceInfo device)
    {
        var service = device.Service?.Trim() ?? string.Empty;
        if (service.Equals("aksusb", StringComparison.OrdinalIgnoreCase)
            || service.Equals("akshasp", StringComparison.OrdinalIgnoreCase)
            || service.Equals("akshhl", StringComparison.OrdinalIgnoreCase)
            || service.Equals("hardlock", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var name = device.Name;
        var hasBrand = name.Contains("Sentinel", StringComparison.OrdinalIgnoreCase)
            || name.Contains("HASP", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Aladdin", StringComparison.OrdinalIgnoreCase);
        if (!hasBrand)
            return false;

        return name.Contains("Key", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Dongle", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Token", StringComparison.OrdinalIgnoreCase)
            || name.Contains("HASP", StringComparison.OrdinalIgnoreCase);
    }

    public static string StripBlockComments(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        var inString = false;
        var escaped = false;
        var inComment = false;

        for (var i = 0; i < raw.Length; i++)
        {
            var ch = raw[i];
            if (inComment)
            {
                if (ch == '*' && i + 1 < raw.Length && raw[i + 1] == '/')
                {
                    inComment = false;
                    i++;
                }
                continue;
            }

            if (inString)
            {
                sb.Append(ch);
                if (escaped)
                {
                    escaped = false;
                }
                else if (ch == '\\')
                {
                    escaped = true;
                }
                else if (ch == '"')
                {
                    inString = false;
                }
                continue;
            }

            if (ch == '"')
            {
                inString = true;
                sb.Append(ch);
            }
            else if (ch == '/' && i + 1 < raw.Length && raw[i + 1] == '*')
            {
                inComment = true;
                i++;
            }
            else
            {
                sb.Append(ch);
            }
        }

        return sb.ToString();
    }

    private static bool TryParseObjectArray(string? raw, out List<Dictionary<string, string?>> objects)
    {
        objects = [];
        if (raw is null)
            return false;

        var stripped = StripBlockComments(raw).Trim();
        if (stripped.Length == 0)
            return raw.Contains("/*JSON:", StringComparison.OrdinalIgnoreCase);

        stripped = stripped.TrimEnd(',');
        if (stripped.Length == 0)
            return false;

        var payload = stripped.StartsWith('[') ? stripped : $"[{stripped}]";

        try
        {
            using var document = JsonDocument.Parse(payload, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                return false;

            foreach (var element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object)
                    return false;

                var dict = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                foreach (var prop in element.EnumerateObject())
                {
                    dict[prop.Name] = prop.Value.ValueKind switch
                    {
                        JsonValueKind.String => prop.Value.GetString(),
                        JsonValueKind.Number => prop.Value.GetRawText(),
                        JsonValueKind.True => "1",
                        JsonValueKind.False => "0",
                        JsonValueKind.Null => null,
                        _ => prop.Value.GetRawText()
                    };
                }
                objects.Add(dict);
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string? GetString(IReadOnlyDictionary<string, string?> obj, string key)
    {
        if (!obj.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value))
            return null;
        return value.Trim();
    }

    private static int? GetInt(IReadOnlyDictionary<string, string?> obj, string key)
    {
        var text = GetString(obj, key);
        if (text is null)
            return null;
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    private static bool? GetFlag(IReadOnlyDictionary<string, string?> obj, string key)
    {
        var text = GetString(obj, key);
        if (text is null)
            return null;
        if (text is "1" || text.Equals("true", StringComparison.OrdinalIgnoreCase) || text.Equals("yes", StringComparison.OrdinalIgnoreCase))
            return true;
        if (text is "0" || text.Equals("false", StringComparison.OrdinalIgnoreCase) || text.Equals("no", StringComparison.OrdinalIgnoreCase))
            return false;
        return null;
    }

    private static DateTimeOffset? TryParseFeatureExpiration(string? licenseText)
    {
        if (string.IsNullOrWhiteSpace(licenseText))
            return null;

        var candidate = licenseText.Trim();
        foreach (var prefix in new[] { "Expiration:", "Expiration ", "Exp:", "Exp ", "Until " })
        {
            if (candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                candidate = candidate[prefix.Length..].Trim();
                break;
            }
        }

        return OneCSoftwareLicenseParser.TryParseLicenseDate(candidate, out var parsed) ? parsed : null;
    }
}
