using System.Collections.ObjectModel;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Diagnostics;
using AdminConsoleFor1C.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Controls;

namespace AdminConsoleFor1C.App.ViewModels;

public sealed partial class ServerConnectionEditorViewModel : ObservableObject
{
    private readonly Guid id;
    private readonly IOneCServiceInventory services;
    private readonly IOneCAdministrationToolInventory tools;
    private readonly IOneCServerConnectionTester connectionTester;
    private readonly Func<string, bool, string> resolvePlatformVersion;
    private readonly List<AdministrationPlatformChoice> allPlatforms = [];
    private string suggestedName = string.Empty;
    private int savedAgentPort;
    private int savedRasPort;
    private bool updatingPlatformSelection;
    private bool updatingPort;

    public ServerConnectionEditorViewModel(
        OneCServerConnectionProfile? profile,
        IOneCServiceInventory services,
        IOneCAdministrationToolInventory tools,
        IOneCServerConnectionTester connectionTester,
        Func<string, bool, string> resolvePlatformVersion)
    {
        this.services = services ?? throw new ArgumentNullException(nameof(services));
        this.tools = tools ?? throw new ArgumentNullException(nameof(tools));
        this.connectionTester = connectionTester ?? throw new ArgumentNullException(nameof(connectionTester));
        this.resolvePlatformVersion = resolvePlatformVersion ?? throw new ArgumentNullException(nameof(resolvePlatformVersion));

        id = profile?.Id ?? Guid.NewGuid();
        RasModes =
        [
            new(OneCRasConnectionMode.LocalManaged, "Локальный RAS (через агента)"),
            new(OneCRasConnectionMode.RemoteServer, "Удалённый RAS")
        ];
        savedAgentPort = profile is { AgentPort: >= 1 and <= 65535 }
            ? profile.AgentPort
            : OneCServerConnectionProfile.DefaultAgentPort;
        savedRasPort = profile is { RasPort: >= 1 and <= 65535 }
            ? profile.RasPort
            : OneCServerConnectionProfile.DefaultRasPort;
        var mode = profile?.RasMode ?? OneCRasConnectionMode.LocalManaged;
        SelectedRasMode = RasModes.First(m => m.Mode == mode);

        updatingPort = true;
        Port = mode == OneCRasConnectionMode.RemoteServer ? savedRasPort : savedAgentPort;
        updatingPort = false;

        Host = profile?.Host ?? string.Empty;
        Name = profile is null ? string.Empty : ServerConnectionPresentation.DisplayName(profile, Environment.MachineName);
        PlatformDirectory = profile?.PlatformDirectory ?? string.Empty;
        ClusterUser = profile?.ClusterUser ?? string.Empty;
        InfobaseUser = profile?.InfobaseUser ?? string.Empty;
        suggestedName = SuggestedName();
    }

    public IReadOnlyList<RasConnectionModeChoice> RasModes { get; }
    public ObservableCollection<AdministrationPlatformChoice> Platforms { get; } = [];
    public ObservableCollection<LocalAgentChoice> LocalAgents { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRemoteRas))]
    [NotifyPropertyChangedFor(nameof(PortHeader))]
    [NotifyPropertyChangedFor(nameof(ModeDescription))]
    [NotifyPropertyChangedFor(nameof(PlatformDirectoryHint))]
    public partial RasConnectionModeChoice SelectedRasMode { get; set; }

    [ObservableProperty] public partial AdministrationPlatformChoice? SelectedPlatform { get; set; }
    [ObservableProperty] public partial LocalAgentChoice? LocalAgent { get; set; }
    [ObservableProperty] public partial string Name { get; set; }
    [ObservableProperty] public partial string Host { get; set; }
    [ObservableProperty] public partial double Port { get; set; }
    [ObservableProperty] public partial string PlatformDirectory { get; set; }
    [ObservableProperty] public partial string ClusterUser { get; set; }
    [ObservableProperty] public partial bool RememberClusterPassword { get; set; }
    [ObservableProperty] public partial string InfobaseUser { get; set; }
    [ObservableProperty] public partial bool RememberInfobasePassword { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasDiscoveryMessage))] public partial string? DiscoveryMessage { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasError))] public partial string? Error { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanTest))] public partial bool IsTesting { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanTest))] public partial bool IsSaving { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasTestResult))] public partial string? TestResultMessage { get; set; }
    [ObservableProperty] public partial InfoBarSeverity TestResultSeverity { get; set; } = InfoBarSeverity.Informational;

    public bool IsRemoteRas => SelectedRasMode.Mode == OneCRasConnectionMode.RemoteServer;
    public string PortHeader => IsRemoteRas ? "Порт RAS" : "Порт агента";
    public string ModeDescription => IsRemoteRas
        ? "Прямое подключение к уже запущенному серверу администрирования ras (обычно порт 1545). Подходит для Linux-серверов, VPN и закрытых портов агента."
        : "Запускает и переиспользует локальный ras.exe для подключения к агенту кластера (обычно порт 1540).";
    public string PlatformDirectoryHint => IsRemoteRas
        ? "Каталог bin на этом компьютере с утилитой rac.exe той же сборки, что на сервере. Локальный ras.exe не требуется."
        : "Каталог bin на этом компьютере с утилитами rac.exe и ras.exe той же сборки, что на сервере.";
    public bool HasDiscoveryMessage => !string.IsNullOrWhiteSpace(DiscoveryMessage);
    public bool HasError => !string.IsNullOrWhiteSpace(Error);
    public bool HasTestResult => !string.IsNullOrWhiteSpace(TestResultMessage);
    public bool CanTest => !IsTesting && !IsSaving;

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<OneCServiceInfo> local = [];
        try { local = await services.GetServicesAsync(cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return; }
        catch (Exception) { DiscoveryMessage = "Локальные службы недоступны. Укажите сервер и порт вручную."; }

        try
        {
            var knownPaths = local.Select(s => s.ExecutablePath).OfType<string>().ToArray();
            var inventory = await tools.GetToolsAsync(knownPaths, cancellationToken);

            allPlatforms.Clear();
            var grouped = inventory
                .Select(tool => (Tool: tool, Directory: NormalizeDirectory(Path.GetDirectoryName(tool.FilePath))))
                .Where(item => !string.IsNullOrEmpty(item.Directory))
                .GroupBy(item => item.Directory, StringComparer.OrdinalIgnoreCase);

            foreach (var group in grouped)
            {
                var rac = group.FirstOrDefault(x => x.Tool.Kind == OneCAdministrationToolKind.Rac).Tool;
                if (rac is null || string.IsNullOrWhiteSpace(rac.Version)) continue;
                var ras = group.FirstOrDefault(x => x.Tool.Kind == OneCAdministrationToolKind.Ras).Tool;
                var hasMatchingRas = ras is not null
                    && string.Equals(rac.Version, ras.Version, StringComparison.Ordinal);
                allPlatforms.Add(new(rac.Version, group.Key, hasMatchingRas));
            }

            allPlatforms.Sort(static (left, right) =>
            {
                var versionCompare = OneCPlatformVersionComparer.Instance.Compare(right.Version, left.Version);
                return versionCompare != 0
                    ? versionCompare
                    : StringComparer.OrdinalIgnoreCase.Compare(left.Directory, right.Directory);
            });

            LocalAgents.Clear();
            foreach (var service in local.Where(s => s.Kind == OneCServiceKind.ServerAgent && s.ExecutablePath is not null && s.EffectiveAgentPort is not null))
            {
                var dir = NormalizeDirectory(Path.GetDirectoryName(service.ExecutablePath));
                LocalAgents.Add(new(service.DisplayName, service.EffectiveAgentPort!.Value, dir, service.Version ?? "-"));
            }

            RefreshVisiblePlatforms(selectFirstIfEmpty: true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) { DiscoveryMessage = "Не удалось найти платформы: " + ex.Message; }
    }

    public async Task<OneCServerConnectionProfile?> ValidateAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var isRemote = IsRemoteRas;
            var portLabel = isRemote ? "RAS" : "агента";
            if (!double.IsFinite(Port) || Port != Math.Truncate(Port) || Port is < 1 or > 65535)
                throw new ArgumentException($"Укажите целый порт {portLabel} от 1 до 65535.");

            var portInt = (int)Port;
            var directory = NormalizeDirectory(PlatformDirectory);
            var requireRas = !isRemote;
            var platformVersion = await Task.Run(() => resolvePlatformVersion(directory, requireRas), cancellationToken);

            var profile = new OneCServerConnectionProfile
            {
                Id = id,
                Name = Name.Trim(),
                Host = Host.Trim(),
                RasMode = SelectedRasMode.Mode,
                AgentPort = isRemote ? savedAgentPort : portInt,
                RasPort = isRemote ? portInt : savedRasPort,
                PlatformDirectory = directory,
                PlatformVersion = platformVersion,
                ClusterUser = ClusterUser.Trim(),
                InfobaseUser = InfobaseUser.Trim()
            };
            profile.Validate();
            Error = null;
            return profile;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            return null;
        }
    }

    public async Task TestConnectionAsync(string? clusterPassword, CancellationToken cancellationToken)
    {
        if (!CanTest) return;
        IsTesting = true;
        TestResultMessage = null;
        Error = null;
        try
        {
            var profile = await ValidateAsync(cancellationToken);
            if (profile is null) return;

            var result = await connectionTester.TestAsync(profile, clusterPassword, cancellationToken);
            if (result.Success)
            {
                if (!string.IsNullOrWhiteSpace(result.Warning))
                {
                    TestResultSeverity = InfoBarSeverity.Warning;
                    TestResultMessage = $"{result.Message}\n{result.Warning}";
                }
                else
                {
                    TestResultSeverity = InfoBarSeverity.Success;
                    TestResultMessage = result.Message;
                }
            }
            else
            {
                TestResultSeverity = InfoBarSeverity.Error;
                TestResultMessage = string.IsNullOrWhiteSpace(result.Warning)
                    ? result.Message
                    : $"{result.Message}\n{result.Warning}";
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            TestResultSeverity = InfoBarSeverity.Informational;
            TestResultMessage = "Проверка подключения отменена.";
        }
        catch (Exception ex)
        {
            TestResultSeverity = InfoBarSeverity.Error;
            TestResultMessage = SecretRedactor.Redact(ex.Message, clusterPassword);
        }
        finally
        {
            IsTesting = false;
        }
    }

    private void RefreshVisiblePlatforms(bool selectFirstIfEmpty)
    {
        var requireRas = !IsRemoteRas;
        updatingPlatformSelection = true;
        try
        {
            Platforms.Clear();
            foreach (var choice in allPlatforms)
            {
                if (!requireRas || choice.HasMatchingRas)
                    Platforms.Add(choice);
            }

            if (selectFirstIfEmpty && string.IsNullOrWhiteSpace(PlatformDirectory) && Platforms.Count > 0)
            {
                PlatformDirectory = Platforms[0].Directory;
            }

            var normalized = NormalizeDirectory(PlatformDirectory);
            SelectedPlatform = Platforms.FirstOrDefault(p =>
                string.Equals(p.Directory, normalized, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            updatingPlatformSelection = false;
        }
    }

    partial void OnSelectedRasModeChanged(RasConnectionModeChoice oldValue, RasConnectionModeChoice newValue)
    {
        if (newValue is null) return;
        if (double.IsFinite(Port) && Port == Math.Truncate(Port) && Port is >= 1 and <= 65535)
        {
            if (oldValue?.Mode == OneCRasConnectionMode.RemoteServer)
                savedRasPort = (int)Port;
            else if (oldValue?.Mode == OneCRasConnectionMode.LocalManaged)
                savedAgentPort = (int)Port;
        }

        updatingPort = true;
        Port = newValue.Mode == OneCRasConnectionMode.RemoteServer ? savedRasPort : savedAgentPort;
        updatingPort = false;

        UpdateSuggestedName();
        RefreshVisiblePlatforms(selectFirstIfEmpty: false);
        TestResultMessage = null;
    }

    partial void OnHostChanged(string value)
    {
        UpdateSuggestedName();
        TestResultMessage = null;
    }

    partial void OnPortChanged(double value)
    {
        if (updatingPort) return;
        if (double.IsFinite(value) && value == Math.Truncate(value) && value is >= 1 and <= 65535)
        {
            if (IsRemoteRas) savedRasPort = (int)value;
            else savedAgentPort = (int)value;
        }
        UpdateSuggestedName();
        TestResultMessage = null;
    }

    partial void OnSelectedPlatformChanged(AdministrationPlatformChoice? value)
    {
        if (updatingPlatformSelection || value is null) return;
        updatingPlatformSelection = true;
        try { PlatformDirectory = value.Directory; }
        finally { updatingPlatformSelection = false; }
        TestResultMessage = null;
    }

    partial void OnPlatformDirectoryChanged(string value)
    {
        if (updatingPlatformSelection) return;
        updatingPlatformSelection = true;
        try
        {
            var normalized = NormalizeDirectory(value);
            SelectedPlatform = Platforms.FirstOrDefault(p =>
                string.Equals(p.Directory, normalized, StringComparison.OrdinalIgnoreCase));
        }
        finally { updatingPlatformSelection = false; }
        TestResultMessage = null;
    }

    partial void OnLocalAgentChanged(LocalAgentChoice? value)
    {
        if (value is null) return;
        SelectedRasMode = RasModes.First(m => m.Mode == OneCRasConnectionMode.LocalManaged);
        Host = "localhost";
        Port = value.Port;
        PlatformDirectory = value.PlatformDirectory;
    }

    private string SuggestedName()
    {
        if (string.IsNullOrWhiteSpace(Host)) return string.Empty;
        return double.IsFinite(Port) && Port is >= 1 and <= 65535
            ? ServerConnectionPresentation.SuggestedName(Host, (int)Port, Environment.MachineName)
            : string.Empty;
    }

    private void UpdateSuggestedName()
    {
        var next = SuggestedName();
        if (string.IsNullOrWhiteSpace(Name) || Name == suggestedName) Name = next;
        suggestedName = next;
    }

    private static string NormalizeDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) return string.Empty;
        var trimmed = directory.Trim().Trim('"');
        if (trimmed.Length == 0) return string.Empty;
        if (!Path.IsPathFullyQualified(trimmed))
            return trimmed.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        try
        {
            var full = Path.GetFullPath(trimmed);
            var root = Path.GetPathRoot(full);
            return string.Equals(full, root, StringComparison.OrdinalIgnoreCase)
                ? full
                : full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception)
        {
            return trimmed.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }
}

public sealed record RasConnectionModeChoice(OneCRasConnectionMode Mode, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed record LocalAgentChoice(string Name, int Port, string PlatformDirectory, string Version)
{
    public string Details => $"Платформа: {Version} · Агент: {Port}";
    public override string ToString() => $"{Name} · {Details}";
}

public sealed record AdministrationPlatformChoice(string Version, string Directory, bool HasMatchingRas = true)
{
    public override string ToString() => HasMatchingRas ? Version : $"{Version} (только rac.exe)";
}
