using System.Collections.ObjectModel;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Services;
using AdminConsoleFor1C.Infrastructure.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;

namespace AdminConsoleFor1C.App.ViewModels;

public sealed partial class ServiceRegistrationViewModel : ObservableObject
{
    private readonly IReadOnlyList<OneCServiceInfo> existingServices;
    private readonly IWindowsUserAccountInventory accountInventory;
    private readonly IReadOnlyList<string> ragentPaths;
    private readonly IReadOnlyList<string> rasPaths;
    private readonly OneCServiceInfo? editingService;
    private readonly bool willPromptForElevation;

    public ServiceRegistrationViewModel(
        IReadOnlyList<OneCServiceInfo> existingServices,
        IEnumerable<string> ragentExecutablePaths,
        IEnumerable<string> rasExecutablePaths,
        string? selectedPath,
        IWindowsUserAccountInventory accountInventory,
        OneCServiceInfo? editingService = null,
        bool willPromptForElevation = true)
    {
        this.existingServices = existingServices;
        this.accountInventory = accountInventory;
        this.editingService = editingService;
        this.willPromptForElevation = willPromptForElevation;

        ragentPaths = ragentExecutablePaths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        rasPaths = rasExecutablePaths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        CurrentUserName = accountInventory.CurrentUserName;
        UserNames.Add(CurrentUserName);
        UserName = CurrentUserName;

        if (editingService is not null)
        {
            ServiceKindIndex = editingService.Kind == OneCServiceKind.AdministrationServer ? 1 : 0;
            ExecutablePath = editingService.ExecutablePath ?? string.Empty;
            DisplayName = editingService.DisplayNameText == "-" ? editingService.Name : editingService.DisplayNameText;
            StartModeIndex = editingService.StartMode switch
            {
                "Manual" => 1,
                "Disabled" => 2,
                _ => 0
            };
            var (accountIndex, accountUser) = MapExistingAccount(editingService.Account);
            AccountIndex = accountIndex;
            if (!string.IsNullOrWhiteSpace(accountUser))
                UserName = accountUser;
            ChangeAccount = false;

            if (editingService.Kind == OneCServiceKind.AdministrationServer)
            {
                RasPort = editingService.AdministrationServerPort ?? 1545;
                var (host, port) = OneCServiceCommandLineParser.ParseHostPort(editingService.TargetAgentAddress);
                RasAgentHost = host;
                RasAgentPort = port;
            }
            else
            {
                AgentPort = editingService.EffectiveAgentPort ?? 1540;
                ClusterPort = editingService.RegPort ?? 1541;
                var (rangeStart, rangeEnd) = ParseRange(editingService.PortRange);
                ProcessPortStart = rangeStart;
                ProcessPortEnd = rangeEnd;
                EnableDebug = editingService.DebugServerPort is not null;
                DebugPort = editingService.DebugServerPort ?? 1550;
                DataDirectory = editingService.DataDirectory ?? string.Empty;
            }
        }
        else
        {
            ServiceKindIndex = !string.IsNullOrWhiteSpace(selectedPath)
                && selectedPath.EndsWith("\\ras.exe", StringComparison.OrdinalIgnoreCase)
                ? 1 : 0;
            ExecutablePath = selectedPath ?? (ExecutablePaths.Count > 0 ? ExecutablePaths[0] : string.Empty);
            ChangeAccount = true;
            InitializeFreePorts();
        }

        RefreshConflictWarning();
    }

    private void InitializeFreePorts()
    {
        var port = 1540;
        while (port < 64000 && existingServices.Any(service => new OneCServiceRegistrationRequest
        {
            ServiceKind = OneCServiceKind.ServerAgent,
            AgentPort = port, ClusterPort = port + 1, ProcessPortStart = port + 20, ProcessPortEnd = port + 51,
            DebugPort = port + 10
        }.ConflictsWithPorts(service)))
            port += 1000;

        AgentPort = port;
        ClusterPort = port + 1;
        ProcessPortStart = port + 20;
        ProcessPortEnd = port + 51;
        DebugPort = port + 10;
        DataDirectory = BuildDataDirectory(port);

        var rasPort = 1545;
        while (rasPort < 64000 && existingServices.Any(service => new OneCServiceRegistrationRequest
        {
            ServiceKind = OneCServiceKind.AdministrationServer,
            RasPort = rasPort
        }.ConflictsWithPorts(service)))
            rasPort += 1000;

        RasPort = rasPort;
        RasAgentHost = "localhost";
        RasAgentPort = existingServices
            .Where(static s => s.Kind == OneCServiceKind.ServerAgent && s.EffectiveAgentPort is not null)
            .Select(static s => s.EffectiveAgentPort!.Value)
            .DefaultIfEmpty(1540)
            .First();
    }

    public bool IsEditMode => editingService is not null;
    public bool IsCreateMode => editingService is null;
    public string DialogTitle => IsEditMode ? "Изменение службы" : "Регистрация службы";
    public string PrimaryButtonText => IsEditMode ? "Сохранить" : "Зарегистрировать";
    public string SubtitleText => IsEditMode
        ? $"Редактирование службы Windows «{editingService!.Name}»"
        : "Новая служба 1С на этом компьютере";
    public string ElevationFooterText => !willPromptForElevation
        ? (IsEditMode ? "Повторный запрос UAC не требуется." : "Повторный запрос UAC не требуется. Служба будет создана без запуска.")
        : (IsEditMode ? "Windows запросит права администратора. Для работающей службы потребуется перезапуск." : "Windows запросит права администратора. Служба будет создана без запуска.");

    public IReadOnlyList<string> ServiceKinds { get; } =
        ["Агент сервера 1С (ragent.exe)", "Сервер администрирования (ras.exe)"];
    public IReadOnlyList<string> StartModes { get; } =
        ["Автоматически при запуске Windows", "Вручную", "Отключена"];
    public IReadOnlyList<string> Accounts { get; } =
    [
        "Сетевая служба (NetworkService)",
        "Локальная система (LocalSystem)",
        "Пользователь Windows",
        "Локальная служба (LocalService)",
        "Учётная запись gMSA (ДОМЕН\\имя$)"
    ];
    public ObservableCollection<string> UserNames { get; } = [];
    public string CurrentUserName { get; }

    public IReadOnlyList<string> ExecutablePaths => IsRasKind ? rasPaths : ragentPaths;
    public string ExecutableHeader => IsRasKind ? "Сервер администрирования · ras.exe" : "Сервер 1С · ragent.exe";
    public bool IsRasKind => ServiceKindIndex == 1;
    public Visibility AgentFieldsVisibility => IsRasKind ? Visibility.Collapsed : Visibility.Visible;
    public Visibility RasFieldsVisibility => IsRasKind ? Visibility.Visible : Visibility.Collapsed;
    public Visibility EditOnlyVisibility => IsEditMode ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CreateOnlyVisibility => IsEditMode ? Visibility.Collapsed : Visibility.Visible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRasKind))]
    [NotifyPropertyChangedFor(nameof(ExecutablePaths))]
    [NotifyPropertyChangedFor(nameof(ExecutableHeader))]
    [NotifyPropertyChangedFor(nameof(AgentFieldsVisibility))]
    [NotifyPropertyChangedFor(nameof(RasFieldsVisibility))]
    [NotifyPropertyChangedFor(nameof(ServiceName))]
    [NotifyPropertyChangedFor(nameof(CommandLinePreview))]
    public partial int ServiceKindIndex { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CommandLinePreview))]
    public partial string ExecutablePath { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DisplayName { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ServiceName))]
    public partial string? PlatformVersion { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CommandLinePreview))]
    public partial string DataDirectory { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ServiceName))]
    [NotifyPropertyChangedFor(nameof(CommandLinePreview))]
    public partial double AgentPort { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CommandLinePreview))] public partial double ClusterPort { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CommandLinePreview))] public partial double ProcessPortStart { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CommandLinePreview))] public partial double ProcessPortEnd { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CommandLinePreview))] public partial double DebugPort { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CommandLinePreview))] public partial bool EnableDebug { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ServiceName))]
    [NotifyPropertyChangedFor(nameof(CommandLinePreview))]
    public partial double RasPort { get; set; } = 1545;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CommandLinePreview))] public partial string RasAgentHost { get; set; } = "localhost";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CommandLinePreview))] public partial double RasAgentPort { get; set; } = 1540;

    [ObservableProperty] public partial int StartModeIndex { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccountEditorVisibility))]
    public partial bool ChangeAccount { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UserAccountVisibility))]
    [NotifyPropertyChangedFor(nameof(PasswordFieldsVisibility))]
    [NotifyPropertyChangedFor(nameof(GmsaHintVisibility))]
    [NotifyPropertyChangedFor(nameof(UserNamePlaceholder))]
    public partial int AccountIndex { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PasswordFieldsVisibility))]
    [NotifyPropertyChangedFor(nameof(GmsaHintVisibility))]
    public partial string UserName { get; set; } = string.Empty;

    [ObservableProperty] public partial string? AccountDiscoveryMessage { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReuseWarning))]
    [NotifyPropertyChangedFor(nameof(ReuseWarningVisibility))]
    public partial string? ReuseWarningMessage { get; set; }

    [ObservableProperty]
    public partial bool ConfirmReuseExisting { get; set; }

    public bool IsGmsaSelected => AccountIndex == (int)OneCServiceAccount.GroupManagedServiceAccount
        || (AccountIndex == (int)OneCServiceAccount.WindowsUser && UserName.Trim().EndsWith('$'));

    public Visibility AccountEditorVisibility => ChangeAccount ? Visibility.Visible : Visibility.Collapsed;
    public Visibility UserAccountVisibility => AccountIndex is (int)OneCServiceAccount.WindowsUser or (int)OneCServiceAccount.GroupManagedServiceAccount
        ? Visibility.Visible : Visibility.Collapsed;
    public Visibility PasswordFieldsVisibility => AccountIndex == (int)OneCServiceAccount.WindowsUser && !IsGmsaSelected
        ? Visibility.Visible : Visibility.Collapsed;
    public Visibility GmsaHintVisibility => IsGmsaSelected ? Visibility.Visible : Visibility.Collapsed;
    public string UserNamePlaceholder => AccountIndex == (int)OneCServiceAccount.GroupManagedServiceAccount
        ? @"Введите ДОМЕН\имя$ (gMSA)"
        : @"Выберите пользователя или введите ДОМЕН\пользователь";
    public bool HasReuseWarning => !string.IsNullOrWhiteSpace(ReuseWarningMessage);
    public Visibility ReuseWarningVisibility => HasReuseWarning ? Visibility.Visible : Visibility.Collapsed;

    public async Task LoadAccountsAsync()
    {
        try
        {
            var accounts = await accountInventory.GetUserNamesAsync();
            foreach (var account in accounts.Where(name => !UserNames.Contains(name, StringComparer.OrdinalIgnoreCase)))
                UserNames.Add(account);
        }
        catch (Exception)
        {
            AccountDiscoveryMessage = "Список локальных пользователей недоступен. Можно указать имя вручную.";
        }
    }

    [RelayCommand]
    private void UseCurrentUser() => UserName = CurrentUserName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    [NotifyPropertyChangedFor(nameof(BusyVisibility))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorMessage { get; set; }

    public bool CanEdit => !IsBusy;
    public Visibility BusyVisibility => IsBusy ? Visibility.Visible : Visibility.Collapsed;
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public string ServiceName
    {
        get
        {
            if (editingService is not null) return editingService.Name;
            if (PlatformVersion is null) return string.Empty;
            if (IsRasKind)
            {
                return IsValidPort(RasPort)
                    ? OneCServiceNaming.BuildAdministrationServerName(PlatformVersion, (int)RasPort)
                    : string.Empty;
            }
            return IsValidPort(AgentPort)
                ? OneCServiceNaming.BuildServerAgentName(PlatformVersion, (int)AgentPort)
                : string.Empty;
        }
    }

    partial void OnServiceKindIndexChanged(int value)
    {
        if (IsEditMode) return;
        var expectedFile = IsRasKind ? "\\ras.exe" : "\\ragent.exe";
        if (string.IsNullOrWhiteSpace(ExecutablePath) || !ExecutablePath.EndsWith(expectedFile, StringComparison.OrdinalIgnoreCase))
        {
            ExecutablePath = ExecutablePaths.FirstOrDefault() ?? string.Empty;
        }
        RefreshConflictWarning();
    }

    partial void OnExecutablePathChanged(string value)
    {
        PlatformVersion = OneCPlatformVersionResolver.ResolveExecutableVersion(value);
        RefreshConflictWarning();
    }

    partial void OnAgentPortChanged(double oldValue, double newValue)
    {
        if (!IsEditMode && IsValidPort(newValue))
        {
            if (string.IsNullOrEmpty(DataDirectory) || DataDirectory == BuildDataDirectory(oldValue))
                DataDirectory = BuildDataDirectory(newValue);

            if (ClusterPort == oldValue + 1 && newValue + 1 <= 65535)
                ClusterPort = newValue + 1;
            if (ProcessPortStart == oldValue + 20 && ProcessPortEnd == oldValue + 51 && newValue + 51 <= 65535)
            {
                ProcessPortStart = newValue + 20;
                ProcessPortEnd = newValue + 51;
            }
            if (DebugPort == oldValue + 10 && newValue + 10 <= 65535)
                DebugPort = newValue + 10;
        }
        RefreshConflictWarning();
    }

    partial void OnClusterPortChanged(double value) => RefreshConflictWarning();
    partial void OnProcessPortStartChanged(double value) => RefreshConflictWarning();
    partial void OnProcessPortEndChanged(double value) => RefreshConflictWarning();
    partial void OnDebugPortChanged(double value) => RefreshConflictWarning();
    partial void OnEnableDebugChanged(bool value) => RefreshConflictWarning();
    partial void OnRasPortChanged(double value) => RefreshConflictWarning();
    partial void OnDataDirectoryChanged(string value) => RefreshConflictWarning();

    private void RefreshConflictWarning()
    {
        if (!PortsAreValid())
        {
            ReuseWarningMessage = null;
            return;
        }

        var probe = CreateRequest(allowReuse: true);
        var warnings = probe.GetStoppedServiceConflicts(existingServices, editingService?.Name).ToList();
        if (!IsRasKind && !string.IsNullOrWhiteSpace(probe.DataDirectory))
        {
            var keepingOwnDir = editingService?.DataDirectory is { Length: > 0 } own
                && string.Equals(own.TrimEnd('\\'), probe.DataDirectory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            if (!keepingOwnDir && Directory.Exists(probe.DataDirectory)
                && !warnings.Any(static w => w.StartsWith("Каталог данных", StringComparison.Ordinal)))
            {
                warnings.Add($"Каталог «{probe.DataDirectory}» уже существует на диске.");
            }
        }

        var text = warnings.Count == 0 ? null : string.Join(Environment.NewLine, warnings);
        if (!string.Equals(ReuseWarningMessage, text, StringComparison.Ordinal))
        {
            ReuseWarningMessage = text;
            ConfirmReuseExisting = false;
        }
    }

    private static string BuildDataDirectory(double port) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "1cv8", "srvinfo", port.ToString("0"));

    public string CommandLinePreview
    {
        get
        {
            if (!PortsAreValid())
                return "Для предпросмотра укажите корректные порты.";
            try
            {
                var probe = CreateRequest(allowReuse: true) with { Account = OneCServiceAccount.NetworkService, UserName = null };
                if (string.IsNullOrWhiteSpace(probe.ServiceName))
                    probe = probe with { ServiceName = "preview" };
                return probe.BuildCommandLine();
            }
            catch (ArgumentException)
            {
                return IsRasKind
                    ? "Для предпросмотра укажите ras.exe, порт RAS и адрес агента кластера."
                    : "Для предпросмотра укажите сервер, каталог данных и непересекающиеся порты.";
            }
        }
    }

    private static bool IsValidPort(double port)
        => double.IsFinite(port) && port == Math.Truncate(port) && port is >= 1 and <= 65535;

    private bool PortsAreValid() => IsRasKind
        ? IsValidPort(RasPort) && IsValidPort(RasAgentPort)
        : new[] { AgentPort, ClusterPort, ProcessPortStart, ProcessPortEnd }
            .Concat(EnableDebug ? [DebugPort] : Array.Empty<double>())
            .All(IsValidPort);

    private OneCServiceStartMode SelectedStartMode => StartModeIndex switch
    {
        1 => OneCServiceStartMode.Manual,
        2 => OneCServiceStartMode.Disabled,
        _ => OneCServiceStartMode.Automatic
    };

    private OneCServiceRegistrationRequest CreateRequest(bool allowReuse) => new()
    {
        ServiceKind = IsRasKind ? OneCServiceKind.AdministrationServer : OneCServiceKind.ServerAgent,
        ServiceName = ServiceName,
        ExecutablePath = ExecutablePath.Trim(),
        DataDirectory = DataDirectory.Trim(),
        AgentPort = IsValidPort(AgentPort) ? (int)AgentPort : 1540,
        ClusterPort = IsValidPort(ClusterPort) ? (int)ClusterPort : 1541,
        ProcessPortStart = IsValidPort(ProcessPortStart) ? (int)ProcessPortStart : 1560,
        ProcessPortEnd = IsValidPort(ProcessPortEnd) ? (int)ProcessPortEnd : 1591,
        DebugPort = EnableDebug && IsValidPort(DebugPort) ? (int)DebugPort : null,
        RasPort = IsValidPort(RasPort) ? (int)RasPort : 1545,
        RasAgentHost = RasAgentHost.Trim(),
        RasAgentPort = IsValidPort(RasAgentPort) ? (int)RasAgentPort : 1540,
        AutomaticStart = SelectedStartMode == OneCServiceStartMode.Automatic,
        StartMode = SelectedStartMode,
        Account = (OneCServiceAccount)AccountIndex,
        UserName = AccountIndex is (int)OneCServiceAccount.WindowsUser or (int)OneCServiceAccount.GroupManagedServiceAccount
            ? UserName.Trim() : null,
        AllowExistingDataDirectory = allowReuse,
        AllowStoppedServicePortConflict = allowReuse
    };

    public OneCServiceRegistrationRequest? Validate(string password, string confirmation)
    {
        if (PlatformVersion is null)
        {
            ErrorMessage = IsRasKind
                ? "Не удалось определить версию платформы для имени службы. Выберите установленный ras.exe."
                : "Не удалось определить версию сервера для имени службы. Выберите установленный ragent.exe.";
            return null;
        }
        if (!PortsAreValid())
        {
            ErrorMessage = "Заполните порты целыми числами от 1 до 65535.";
            return null;
        }

        RefreshConflictWarning();
        var request = CreateRequest(allowReuse: ConfirmReuseExisting);
        var errors = request.Validate(existingServices).ToList();
        ValidatePasswordIfNeeded(request, password, confirmation, errors);
        if (errors.Count == 0 && !File.Exists(request.ExecutablePath))
            errors.Add(IsRasKind ? "Файл ras.exe не найден." : "Файл ragent.exe не найден. Выберите установленный сервер 1С или укажите путь вручную.");
        if (!IsRasKind)
        {
            if (File.Exists(request.DataDirectory))
                errors.Add("Указанный путь каталога данных является файлом.");
            else if (Directory.Exists(request.DataDirectory) && !ConfirmReuseExisting)
                errors.Add("Каталог данных уже существует. Подтвердите его повторное использование флажком выше или укажите новый каталог.");
        }
        ErrorMessage = errors.Count == 0 ? null : string.Join(Environment.NewLine, errors);
        return HasError ? null : request;
    }

    public OneCServiceUpdateRequest? ValidateUpdate(string password, string confirmation)
    {
        if (editingService is null)
            return null;
        if (!PortsAreValid())
        {
            ErrorMessage = "Заполните порты целыми числами от 1 до 65535.";
            return null;
        }

        RefreshConflictWarning();
        var config = CreateRequest(allowReuse: ConfirmReuseExisting);
        var update = new OneCServiceUpdateRequest
        {
            OriginalServiceName = editingService.Name,
            DisplayName = DisplayName.Trim(),
            Configuration = config,
            ExpectedCommandLine = editingService.RawCommandLine ?? string.Empty,
            ChangeAccount = ChangeAccount
        };
        var errors = update.Validate(existingServices).ToList();
        if (ChangeAccount)
            ValidatePasswordIfNeeded(config, password, confirmation, errors);
        if (errors.Count == 0 && !File.Exists(config.ExecutablePath))
            errors.Add(IsRasKind ? "Файл ras.exe не найден." : "Файл ragent.exe не найден.");
        if (!IsRasKind && File.Exists(config.DataDirectory))
            errors.Add("Указанный путь каталога данных является файлом.");
        else if (!IsRasKind)
        {
            var keepingOwnDir = editingService.DataDirectory is { Length: > 0 } own
                && string.Equals(own.TrimEnd('\\'), config.DataDirectory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            if (!keepingOwnDir && Directory.Exists(config.DataDirectory) && !ConfirmReuseExisting)
                errors.Add("Новый каталог данных уже существует. Подтвердите его повторное использование флажком выше или выберите другой каталог.");
        }

        ErrorMessage = errors.Count == 0 ? null : string.Join(Environment.NewLine, errors);
        return HasError ? null : update;
    }

    private static void ValidatePasswordIfNeeded(OneCServiceRegistrationRequest request, string password, string confirmation, List<string> errors)
    {
        if (!request.RequiresPassword) return;
        if (string.IsNullOrEmpty(password)) errors.Add("Введите пароль учетной записи Windows (не PIN-код входа).");
        else if (password != confirmation) errors.Add("Пароль и подтверждение не совпадают.");
    }

    private static (int Start, int End) ParseRange(string? range)
    {
        if (!string.IsNullOrWhiteSpace(range))
        {
            var first = range.Split(',')[0].Trim();
            var parts = first.Split(':');
            if (int.TryParse(parts[0], out var start) && int.TryParse(parts[^1], out var end)
                && start is >= 1 and <= 65535 && end is >= 1 and <= 65535 && start <= end)
                return (start, end);
        }
        return (1560, 1591);
    }

    private static (int AccountIndex, string? UserName) MapExistingAccount(string? account)
    {
        if (string.IsNullOrWhiteSpace(account) || account.Equals("LocalSystem", StringComparison.OrdinalIgnoreCase))
            return ((int)OneCServiceAccount.LocalSystem, null);
        if (account.Equals(@"NT AUTHORITY\NetworkService", StringComparison.OrdinalIgnoreCase))
            return ((int)OneCServiceAccount.NetworkService, null);
        if (account.Equals(@"NT AUTHORITY\LocalService", StringComparison.OrdinalIgnoreCase))
            return ((int)OneCServiceAccount.LocalService, null);
        if (account.Trim().EndsWith('$'))
            return ((int)OneCServiceAccount.GroupManagedServiceAccount, account.Trim());
        return ((int)OneCServiceAccount.WindowsUser, account.Trim());
    }
}
