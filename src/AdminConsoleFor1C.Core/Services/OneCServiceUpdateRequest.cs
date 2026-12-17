namespace AdminConsoleFor1C.Core.Services;

public sealed record OneCServiceUpdateRequest
{
    public required string OriginalServiceName { get; init; }
    public required string DisplayName { get; init; }
    public required OneCServiceRegistrationRequest Configuration { get; init; }
    public required string ExpectedCommandLine { get; init; }
    public bool ChangeAccount { get; init; }

    public IReadOnlyList<string> Validate(IEnumerable<OneCServiceInfo>? existingServices = null)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(OriginalServiceName))
            errors.Add("Не указано системное имя изменяемой службы.");
        if (string.IsNullOrWhiteSpace(DisplayName) || DisplayName.Length > 256
            || DisplayName.Any(c => char.IsControl(c) || c == '"')
            || DisplayName != DisplayName.Trim())
            errors.Add("Укажите отображаемое имя службы: до 256 символов, без кавычек и пробелов по краям.");
        if (string.IsNullOrWhiteSpace(ExpectedCommandLine))
            errors.Add("Отсутствует исходная командная строка службы для проверки изменений.");

        if (Configuration is null)
        {
            errors.Add("Не указаны новые параметры службы.");
            return errors;
        }

        if (!string.Equals(Configuration.ServiceName, OriginalServiceName, StringComparison.OrdinalIgnoreCase))
            errors.Add("Системное имя службы нельзя изменить при редактировании.");

        var configToValidate = ChangeAccount
            ? Configuration
            : Configuration with { Account = OneCServiceAccount.NetworkService, UserName = null };
        errors.AddRange(configToValidate.Validate(existingServices, ignoredServiceName: OriginalServiceName));

        foreach (var service in existingServices ?? [])
        {
            if (string.Equals(service.Name, OriginalServiceName, StringComparison.OrdinalIgnoreCase))
                continue;
            if (string.Equals(DisplayName, service.DisplayName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(DisplayName, service.Name, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"Отображаемое имя уже занято службой «{service.DisplayName}» ({service.Name}).");
            }
        }

        return errors.Distinct(StringComparer.Ordinal).ToArray();
    }
}
