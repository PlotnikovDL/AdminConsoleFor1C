using System.Security.Principal;
using AdminConsoleFor1C.App.ViewModels;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Backups;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace AdminConsoleFor1C.App.Dialogs;

// Internal class (not public record) to avoid WinUI XamlTypeInfo CS9035 and prevent secret printing in ToString().
internal sealed class BackupJobEditorResult
{
    public required BackupJobProfile Job { get; init; }
    public string? DbPasswordToSave { get; set; }
    public bool SaveDbPassword { get; init; }
    public string? IbAdminPasswordToSave { get; set; }
    public bool SaveIbAdminPassword { get; init; }
    public string? WindowsTaskPassword { get; set; }
    public string? PreviousTaskName { get; init; }
    public bool SkipTaskRegistrationIfUnchanged { get; init; }
}

public sealed partial class BackupJobEditorDialog : ContentDialog
{
    private readonly BackupsPageViewModel backupsVm;
    private readonly BackupJobProfile? existingJob;
    private readonly List<TargetChoice> targetChoices = [];
    private readonly Guid jobId;
    private readonly string currentWindowsUser;
    private OneCInfobaseSummaryInfo? activeDetails;
    private BackupDbmsKind activeDbmsKind;
    private string? savedDbPassword;
    private string? savedIbPassword;
    private bool isBusy;
    private bool isInitialized;
    private bool suppressFormEvents;
    private bool userEditedName;
    private bool userEditedSqlFolder;
    private bool isMsSqlExpress;
    private string? currentFallbackSource;

    internal BackupJobEditorResult? Result { get; private set; }

    public BackupJobEditorDialog(
        BackupsPageViewModel backupsVm,
        IReadOnlyList<ServerInfobaseRow> discoveredBases,
        ServerInfobaseRow? initialBase,
        BackupJobProfile? existingJob,
        XamlRoot root)
    {
        this.backupsVm = backupsVm ?? throw new ArgumentNullException(nameof(backupsVm));
        this.existingJob = existingJob;
        jobId = existingJob?.Id ?? Guid.NewGuid();
        currentWindowsUser = ResolveCurrentWindowsUser();

        InitializeComponent();
        XamlRoot = root;
        AdminDialogHelpers.ApplyTheme(this, root);
        DialogRoot.Width = Math.Max(360, Math.Min(660, root.Size.Width - 96));
        Title = existingJob is null
            ? "Новое задание резервного копирования"
            : $"Изменить задание · {existingJob.Name}";
        PrimaryButtonText = existingJob is null ? "Создать задание" : "Сохранить изменения";
        WindowsAccountText.Text = $"Учётная запись Windows: {currentWindowsUser}";

        PopulateTargetChoices(discoveredBases, initialBase, existingJob);
        InitializeFormValues();
        isInitialized = true;
        UpdateVisibilityAndPreview();

        Closed += (_, _) =>
        {
            DbPasswordBox.Password = string.Empty;
            IbPasswordBox.Password = string.Empty;
            WindowsPasswordBox.Password = string.Empty;
        };
    }

    private void PopulateTargetChoices(
        IReadOnlyList<ServerInfobaseRow> discoveredBases,
        ServerInfobaseRow? initialBase,
        BackupJobProfile? job)
    {
        targetChoices.Clear();
        foreach (var row in discoveredBases)
        {
            targetChoices.Add(new TargetChoice(
                row,
                BackupJobTargetSnapshot.FromLive(row.Profile, row.Cluster, row.KnownDetails ?? row.Infobase),
                $"{row.NameText} · {row.ServerText} ({row.PlatformText})"));
        }

        int selectedIndex = -1;
        if (job is not null)
        {
            selectedIndex = targetChoices.FindIndex(c =>
                string.Equals(c.Snapshot.InfobaseKey, job.Target.InfobaseKey, StringComparison.OrdinalIgnoreCase));
            if (selectedIndex < 0)
            {
                selectedIndex = targetChoices.FindIndex(c =>
                    string.Equals(c.Snapshot.InfobaseName, job.Target.InfobaseName, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(c.Snapshot.Host, job.Target.Host, StringComparison.OrdinalIgnoreCase));
            }

            if (selectedIndex < 0)
            {
                targetChoices.Insert(0, new TargetChoice(
                    null,
                    job.Target,
                    $"{job.Target.InfobaseName} · {job.Target.ServerName} (из профиля)"));
                selectedIndex = 0;
            }
        }
        else if (initialBase is not null)
        {
            selectedIndex = targetChoices.FindIndex(c =>
                c.LiveRow is not null && string.Equals(c.LiveRow.InfobaseKey, initialBase.InfobaseKey, StringComparison.OrdinalIgnoreCase));
        }

        TargetBaseComboBox.ItemsSource = targetChoices.Select(static c => c.Label).ToArray();
        TargetBaseComboBox.SelectedIndex = selectedIndex >= 0 ? selectedIndex : (targetChoices.Count > 0 ? 0 : -1);
    }

    private TargetChoice? CurrentTarget =>
        TargetBaseComboBox.SelectedIndex >= 0 && TargetBaseComboBox.SelectedIndex < targetChoices.Count
            ? targetChoices[TargetBaseComboBox.SelectedIndex]
            : null;

    private void InitializeFormValues()
    {
        var settings = backupsVm.SettingsStore.Current;
        ApplySelectedTargetMetadata(preserveExistingPaths: existingJob is not null);

        if (existingJob is { } job)
        {
            userEditedName = true;
            JobNameBox.Text = job.Name;
            JobEnabledSwitch.IsOn = job.Enabled;

            ModeComboBox.SelectedIndex = job.Mode switch
            {
                BackupMode.DtOnly => 1,
                BackupMode.SqlAndDt => 2,
                _ => 0
            };

            var sched = job.Schedule.Normalize();
            ScheduleKindComboBox.SelectedIndex = sched.Kind switch
            {
                BackupScheduleKind.Daily => 1,
                BackupScheduleKind.Weekly => 2,
                BackupScheduleKind.Monthly => 3,
                _ => 0
            };
            ScheduleTimePicker.Time = new TimeSpan(sched.Hour, sched.Minute, 0);
            SetDayToggles(sched.DaysOfWeek);
            MonthlyDayNumberBox.Value = sched.DayOfMonth;
            LogonModeComboBox.SelectedIndex = sched.LogonMode == BackupSchedulerLogonMode.InteractiveToken ? 1 : 0;
            StartWhenAvailableCheck.IsChecked = sched.StartWhenAvailable;
            WakeToRunCheck.IsChecked = sched.WakeToRun;

            var ret = job.Retention.Normalize();
            RetentionKindComboBox.SelectedIndex = ret.Kind switch
            {
                BackupRetentionKind.KeepLastCount => 1,
                BackupRetentionKind.KeepDays => 2,
                _ => 0
            };
            RetentionValueNumberBox.Value = ret.Kind == BackupRetentionKind.KeepDays ? ret.KeepDays : ret.KeepCount;

            EventLogModeComboBox.SelectedIndex = job.WriteEventLog switch
            {
                true => 1,
                false => 2,
                _ => 0
            };

            if (!string.IsNullOrWhiteSpace(job.SqlDestinationDirectory))
                SqlFolderBox.Text = job.SqlDestinationDirectory;
            if (!string.IsNullOrWhiteSpace(job.DtDestinationDirectory))
                DtFolderBox.Text = job.DtDestinationDirectory;

            CopyOnlyCheck.IsChecked = job.CopyOnly;
            CompressionCheck.IsChecked = job.Compression;
            ChecksumCheck.IsChecked = job.Checksum;
            VerifyAfterCheck.IsChecked = job.VerifyAfter;
            LockBeforeDtCheck.IsChecked = job.LockInfobaseBeforeDt;
            TerminateSessionsCheck.IsChecked = job.TerminateSessionsBeforeDt;
            WindowsAuthCheck.IsChecked = job.UseWindowsAuthentication;
            DbUserBox.Text = job.EffectiveDbUser;
            TrustCertCheck.IsChecked = job.TrustServerCertificate;
            IbUserBox.Text = job.InfobaseAdminUserName ?? string.Empty;
        }
        else
        {
            JobEnabledSwitch.IsOn = true;
            ModeComboBox.SelectedIndex = activeDbmsKind == BackupDbmsKind.Unknown ? 1 : 0;
            ScheduleKindComboBox.SelectedIndex = 1; // Daily by default
            ScheduleTimePicker.Time = new TimeSpan(3, 0, 0);
            SetDayToggles(BackupScheduleDaysOfWeek.Sunday);
            MonthlyDayNumberBox.Value = 1;
            LogonModeComboBox.SelectedIndex = settings.BackupDefaultSchedulerLogonMode == BackupSchedulerLogonMode.InteractiveToken ? 1 : 0;
            StartWhenAvailableCheck.IsChecked = true;
            WakeToRunCheck.IsChecked = false;

            RetentionKindComboBox.SelectedIndex = settings.BackupDefaultRetentionKind switch
            {
                BackupRetentionKind.KeepLastCount => 1,
                BackupRetentionKind.KeepDays => 2,
                _ => 0
            };
            RetentionValueNumberBox.Value = settings.BackupDefaultRetentionKind == BackupRetentionKind.KeepDays
                ? settings.BackupDefaultRetentionDays
                : settings.BackupDefaultRetentionCount;

            EventLogModeComboBox.SelectedIndex = 0; // Inherit
            CopyOnlyCheck.IsChecked = settings.BackupDefaultCopyOnly;
            CompressionCheck.IsChecked = settings.BackupDefaultCompression;
            ChecksumCheck.IsChecked = settings.BackupDefaultChecksum;
            VerifyAfterCheck.IsChecked = settings.BackupDefaultVerifyAfter;
            TrustCertCheck.IsChecked = settings.BackupDefaultTrustServerCertificate;
            LockBeforeDtCheck.IsChecked = settings.BackupDefaultUnlockInFinally;
            TerminateSessionsCheck.IsChecked = false;
        }

        LoadSavedCredentialHints();
        SyncDbmsExpanderState();
        _ = EnsureTargetDetailsLoadedAsync();
    }

    private void SyncDbmsExpanderState()
    {
        var needsDbTarget = string.IsNullOrWhiteSpace(DbServerBox.Text) || string.IsNullOrWhiteSpace(DbNameBox.Text);
        var needsSqlPwd = WindowsAuthCheck.IsChecked != true
            && string.IsNullOrWhiteSpace(savedDbPassword)
            && string.IsNullOrEmpty(DbPasswordBox.Password);
        DbmsAuthExpander.IsExpanded = needsDbTarget || needsSqlPwd;
    }

    private void ApplySelectedTargetMetadata(bool preserveExistingPaths)
    {
        suppressFormEvents = true;
        try
        {
            currentFallbackSource = null;
            if (!preserveExistingPaths)
                userEditedSqlFolder = false;

            var choice = CurrentTarget;
            if (choice is null)
            {
                TargetSubtitle.Text = "Нет доступных информационных баз. Подключите сервер 1С в разделе «Информационные базы».";
                activeDetails = null;
                activeDbmsKind = BackupDbmsKind.Unknown;
                return;
            }

            var snapshot = choice.Snapshot;
            OneCInfobaseSummaryInfo details;
            if (existingJob is not null && preserveExistingPaths)
            {
                details = snapshot.ToFallbackInfobase();
            }
            else if (choice.LiveRow is { } liveRow)
            {
                (details, currentFallbackSource) = backupsVm.ResolveBestKnownInfobaseDetails(liveRow);
            }
            else
            {
                details = snapshot.ToFallbackInfobase();
            }

            activeDetails = details;
            var parsedKind = BackupCommandBuilder.ParseDbmsKind(details.Dbms);
            if (parsedKind == BackupDbmsKind.Unknown && string.IsNullOrWhiteSpace(details.Dbms))
                parsedKind = snapshot.DbmsKind;

            var hasExplicitUnsupportedDbms = !string.IsNullOrWhiteSpace(details.Dbms) && parsedKind == BackupDbmsKind.Unknown;
            DbNameBox.PlaceholderText = $"Например, {snapshot.InfobaseName}";

            if (hasExplicitUnsupportedDbms)
            {
                OtherDbmsComboItem.Content = $"Другая ({details.Dbms}) - только .dt";
                OtherDbmsComboItem.Visibility = Visibility.Visible;
                DbmsKindComboBox.SelectedIndex = 2;
                activeDbmsKind = BackupDbmsKind.Unknown;
                DbServerBox.Text = details.DbServer ?? string.Empty;
                DbNameBox.Text = details.DbName ?? string.Empty;
                if (!preserveExistingPaths)
                    DbUserBox.Text = details.DbUser ?? snapshot.DbUser ?? string.Empty;
            }
            else if (parsedKind is BackupDbmsKind.MsSqlServer or BackupDbmsKind.PostgreSql)
            {
                OtherDbmsComboItem.Visibility = Visibility.Collapsed;
                DbmsKindComboBox.SelectedIndex = parsedKind == BackupDbmsKind.PostgreSql ? 1 : 0;
                activeDbmsKind = parsedKind;
                DbServerBox.Text = details.DbServer ?? string.Empty;
                DbNameBox.Text = details.DbName ?? string.Empty;
                if (!preserveExistingPaths)
                    DbUserBox.Text = details.DbUser ?? snapshot.DbUser ?? string.Empty;
            }
            else
            {
                var suggested = backupsVm.SuggestServerDbDefaults(snapshot.ToFallbackProfile(), snapshot.ServerName);
                OtherDbmsComboItem.Visibility = Visibility.Collapsed;
                DbmsKindComboBox.SelectedIndex = suggested.DbmsKind == BackupDbmsKind.PostgreSql ? 1 : 0;
                activeDbmsKind = suggested.DbmsKind;
                DbServerBox.Text = !string.IsNullOrWhiteSpace(details.DbServer) ? details.DbServer : suggested.DbServer;
                DbNameBox.Text = details.DbName ?? string.Empty;
                if (!preserveExistingPaths)
                    DbUserBox.Text = details.DbUser ?? snapshot.DbUser ?? suggested.DbUser ?? string.Empty;
            }

            if (!userEditedName && existingJob is null)
                JobNameBox.Text = $"{snapshot.InfobaseName} - ночной бэкап";

            ApplyDbmsUiAppearance(updateDefaultSqlPath: !preserveExistingPaths && !userEditedSqlFolder);

            if (!preserveExistingPaths)
            {
                var settings = backupsVm.SettingsStore.Current;
                var localRoot = settings.BackupDefaultRootDirectory ?? BackupCommandBuilder.DefaultLocalBackupRoot;
                DtFolderBox.Text = BackupCommandBuilder.BuildDefaultSubdirectory(localRoot, "dt", snapshot.InfobaseName);
                WindowsAuthCheck.IsChecked = activeDbmsKind == BackupDbmsKind.MsSqlServer && string.IsNullOrWhiteSpace(DbUserBox.Text);
            }

            DtSectionHeader.Text = $"Параметры выгрузки .dt (ibcmd · платформа {snapshot.PlatformVersion})";
            UpdateTargetSubtitle();
        }
        finally
        {
            suppressFormEvents = false;
        }
    }

    private void ApplyDbmsUiAppearance(bool updateDefaultSqlPath)
    {
        var choice = CurrentTarget;
        if (choice is null) return;

        var snapshot = choice.Snapshot;
        var settings = backupsVm.SettingsStore.Current;
        var localRoot = settings.BackupDefaultRootDirectory ?? BackupCommandBuilder.DefaultLocalBackupRoot;
        var dbServerDisplay = string.IsNullOrWhiteSpace(DbServerBox.Text) ? "-" : DbServerBox.Text.Trim();

        if (activeDbmsKind == BackupDbmsKind.MsSqlServer)
        {
            if (updateDefaultSqlPath)
            {
                SqlFolderBox.Text = !string.IsNullOrWhiteSpace(settings.BackupDefaultSqlDirectory)
                    ? Path.Combine(settings.BackupDefaultSqlDirectory, BackupCommandBuilder.SanitizeFileNamePart(snapshot.InfobaseName))
                    : BackupCommandBuilder.BuildDefaultSubdirectory(localRoot, "sql", snapshot.InfobaseName);
            }
            SqlSectionHeader.Text = "Параметры SQL-бэкапа (MS SQL Server)";
            SqlPathHintText.Text = $"Путь указывается относительно сервера MS SQL ({dbServerDisplay}) или как UNC-шара, доступная службе MSSQLSERVER.";
            BrowseSqlFolderButton.Content = "Папка SQL";
            MsSqlOptionsPanel.Visibility = Visibility.Visible;
            TrustCertCheck.Visibility = Visibility.Visible;
            WindowsAuthCheck.Visibility = Visibility.Visible;
            VerifyAfterCheck.Content = "Проверить копию после создания (RESTORE VERIFYONLY)";
        }
        else if (activeDbmsKind == BackupDbmsKind.PostgreSql)
        {
            if (updateDefaultSqlPath)
                SqlFolderBox.Text = BackupCommandBuilder.BuildDefaultSubdirectory(localRoot, "pg", snapshot.InfobaseName);
            SqlSectionHeader.Text = "Параметры SQL-бэкапа (PostgreSQL pg_dump -Fc)";
            SqlPathHintText.Text = "Утилита pg_dump записывает архив напрямую на этот компьютер или в сетевую папку.";
            BrowseSqlFolderButton.Content = "Обзор…";
            MsSqlOptionsPanel.Visibility = Visibility.Collapsed;
            TrustCertCheck.Visibility = Visibility.Collapsed;
            WindowsAuthCheck.Visibility = Visibility.Collapsed;
            VerifyAfterCheck.Content = "Проверить архив после создания (pg_restore --list)";
        }
        else
        {
            if (updateDefaultSqlPath)
                SqlFolderBox.Text = BackupCommandBuilder.BuildDefaultSubdirectory(localRoot, "sql", snapshot.InfobaseName);
            SqlSectionHeader.Text = "Параметры SQL-бэкапа";
            SqlPathHintText.Text = $"Для СУБД «{activeDetails?.DbmsText ?? "-"}» доступна только выгрузка .dt через ibcmd.";
            BrowseSqlFolderButton.Content = "Обзор…";
            MsSqlOptionsPanel.Visibility = Visibility.Collapsed;
            TrustCertCheck.Visibility = Visibility.Collapsed;
            WindowsAuthCheck.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateTargetSubtitle()
    {
        var choice = CurrentTarget;
        if (choice is null) return;
        var snapshot = choice.Snapshot;
        var serverText = string.IsNullOrWhiteSpace(DbServerBox.Text) ? "-" : DbServerBox.Text.Trim();
        var dbText = string.IsNullOrWhiteSpace(DbNameBox.Text) ? "-" : DbNameBox.Text.Trim();
        var dbmsDisplay = BackupCommandBuilder.FormatDbmsDisplayName(activeDbmsKind, activeDetails?.Dbms);
        TargetSubtitle.Text = $"{snapshot.ServerName} · {dbmsDisplay} ({serverText} / {dbText}) · {snapshot.PlatformVersion}";
    }

    private async Task EnsureTargetDetailsLoadedAsync()
    {
        var choice = CurrentTarget;
        if (choice?.LiveRow is not { } liveRow || liveRow.KnownDetails is { HasDetailedInfo: true })
            return;

        try
        {
            var loaded = await backupsVm.InfobasesViewModel.LoadInfobaseDetailsAsync(liveRow, forceRefresh: false);
            if (loaded is { HasDetailedInfo: true } && ReferenceEquals(CurrentTarget, choice))
            {
                var updatedSnapshot = BackupJobTargetSnapshot.FromLive(liveRow.Profile, liveRow.Cluster, loaded);
                var updatedLiveRow = liveRow with { KnownDetails = loaded };
                var idx = targetChoices.IndexOf(choice);
                if (idx >= 0)
                    targetChoices[idx] = choice with { LiveRow = updatedLiveRow, Snapshot = updatedSnapshot };
                ValidationInfoBar.IsOpen = false;
                ApplySelectedTargetMetadata(preserveExistingPaths: existingJob is not null || userEditedSqlFolder);
                LoadSavedCredentialHints();
                UpdateVisibilityAndPreview();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!ReferenceEquals(CurrentTarget, choice))
                return;

            if (!string.IsNullOrWhiteSpace(currentFallbackSource))
            {
                ShowValidation(
                    $"Сведения из кластера 1С сейчас недоступны (вероятно, остановлен rphost.exe). Параметры СУБД подставлены из {currentFallbackSource} - при необходимости проверьте их в блоке «Подключение к СУБД».",
                    InfoBarSeverity.Informational);
            }
            else
            {
                ShowValidation(
                    $"{ex.Message} Укажите СУБД, сервер и имя базы вручную в блоке «Подключение к СУБД» - резервное копирование работает напрямую с СУБД.",
                    InfoBarSeverity.Warning);
            }
        }
    }

    private void LoadSavedCredentialHints()
    {
        var dbServer = DbServerBox.Text.Trim();
        var dbName = DbNameBox.Text.Trim();
        var dbUser = DbUserBox.Text.Trim();
        if (activeDbmsKind != BackupDbmsKind.Unknown
            && !string.IsNullOrWhiteSpace(dbServer)
            && !string.IsNullOrWhiteSpace(dbName)
            && !string.IsNullOrWhiteSpace(dbUser))
        {
            var credKey = BackupCommandBuilder.BuildDatabaseCredentialKey(activeDbmsKind, dbServer, dbName, dbUser);
            savedDbPassword = backupsVm.CredentialStore.GetPassword(credKey);
        }
        else
        {
            savedDbPassword = null;
        }

        if (!string.IsNullOrEmpty(savedDbPassword))
        {
            DbPasswordBox.PlaceholderText = "Уже сохранён (оставьте пустым, чтобы не менять)";
            SavedPwdHintText.Text = "Пароль СУБД уже сохранён в зашифрованном хранилище Windows. Введите новый, только если хотите заменить его.";
            SavedPwdHintText.Visibility = Visibility.Visible;
        }
        else
        {
            DbPasswordBox.PlaceholderText = "Введите пароль СУБД";
            SavedPwdHintText.Visibility = Visibility.Collapsed;
        }

        var choice = CurrentTarget;
        if (choice is not null && !string.IsNullOrWhiteSpace(IbUserBox.Text))
        {
            var ibKey = BackupCommandBuilder.BuildInfobaseAdminCredentialKey(
                choice.Snapshot.ServerConnectionId,
                choice.Snapshot.ClusterUuid,
                choice.Snapshot.InfobaseUuid,
                IbUserBox.Text);
            savedIbPassword = backupsVm.CredentialStore.GetPassword(ibKey);
            if (!string.IsNullOrEmpty(savedIbPassword))
                IbPasswordBox.PlaceholderText = "Уже сохранён";
        }
        else
        {
            savedIbPassword = null;
            IbPasswordBox.PlaceholderText = "Необязательно";
        }
    }

    private BackupMode GetSelectedMode() => ((ModeComboBox.SelectedItem as ComboBoxItem)?.Tag as string) switch
    {
        "dt" => BackupMode.DtOnly,
        "both" => BackupMode.SqlAndDt,
        _ => BackupMode.SqlOnly
    };

    private BackupDbmsKind GetSelectedDbmsKind() => ((DbmsKindComboBox.SelectedItem as ComboBoxItem)?.Tag as string) switch
    {
        "pgsql" => BackupDbmsKind.PostgreSql,
        "other" => BackupDbmsKind.Unknown,
        _ => BackupDbmsKind.MsSqlServer
    };

    private BackupScheduleKind GetSelectedScheduleKind() => ((ScheduleKindComboBox.SelectedItem as ComboBoxItem)?.Tag as string) switch
    {
        "daily" => BackupScheduleKind.Daily,
        "weekly" => BackupScheduleKind.Weekly,
        "monthly" => BackupScheduleKind.Monthly,
        _ => BackupScheduleKind.Manual
    };

    private BackupSchedulerLogonMode GetSelectedLogonMode() => ((LogonModeComboBox.SelectedItem as ComboBoxItem)?.Tag as string) switch
    {
        "interactive" => BackupSchedulerLogonMode.InteractiveToken,
        _ => BackupSchedulerLogonMode.StoredPassword
    };

    private BackupRetentionKind GetSelectedRetentionKind() => ((RetentionKindComboBox.SelectedItem as ComboBoxItem)?.Tag as string) switch
    {
        "count" => BackupRetentionKind.KeepLastCount,
        "days" => BackupRetentionKind.KeepDays,
        _ => BackupRetentionKind.None
    };

    private bool? GetSelectedEventLogMode() => ((EventLogModeComboBox.SelectedItem as ComboBoxItem)?.Tag as string) switch
    {
        "on" => true,
        "off" => false,
        _ => null
    };

    private BackupScheduleDaysOfWeek GetSelectedDaysOfWeek()
    {
        var days = BackupScheduleDaysOfWeek.None;
        if (DayMonToggle.IsChecked == true) days |= BackupScheduleDaysOfWeek.Monday;
        if (DayTueToggle.IsChecked == true) days |= BackupScheduleDaysOfWeek.Tuesday;
        if (DayWedToggle.IsChecked == true) days |= BackupScheduleDaysOfWeek.Wednesday;
        if (DayThuToggle.IsChecked == true) days |= BackupScheduleDaysOfWeek.Thursday;
        if (DayFriToggle.IsChecked == true) days |= BackupScheduleDaysOfWeek.Friday;
        if (DaySatToggle.IsChecked == true) days |= BackupScheduleDaysOfWeek.Saturday;
        if (DaySunToggle.IsChecked == true) days |= BackupScheduleDaysOfWeek.Sunday;
        return days == BackupScheduleDaysOfWeek.None ? BackupScheduleDaysOfWeek.Sunday : days;
    }

    private void SetDayToggles(BackupScheduleDaysOfWeek days)
    {
        DayMonToggle.IsChecked = days.HasFlag(BackupScheduleDaysOfWeek.Monday);
        DayTueToggle.IsChecked = days.HasFlag(BackupScheduleDaysOfWeek.Tuesday);
        DayWedToggle.IsChecked = days.HasFlag(BackupScheduleDaysOfWeek.Wednesday);
        DayThuToggle.IsChecked = days.HasFlag(BackupScheduleDaysOfWeek.Thursday);
        DayFriToggle.IsChecked = days.HasFlag(BackupScheduleDaysOfWeek.Friday);
        DaySatToggle.IsChecked = days.HasFlag(BackupScheduleDaysOfWeek.Saturday);
        DaySunToggle.IsChecked = days.HasFlag(BackupScheduleDaysOfWeek.Sunday);
    }

    private BackupJobProfile BuildJobProfile()
    {
        var choice = CurrentTarget
            ?? throw new InvalidOperationException("Выберите информационную базу для задания.");

        var snapshot = choice.LiveRow is { } live
            ? BackupJobTargetSnapshot.FromLive(live.Profile, live.Cluster, activeDetails ?? live.KnownDetails ?? live.Infobase)
            : choice.Snapshot;

        var scheduleKind = GetSelectedScheduleKind();
        var time = ScheduleTimePicker.Time;
        var dayOfMonth = double.IsFinite(MonthlyDayNumberBox.Value) ? (int)Math.Clamp(Math.Round(MonthlyDayNumberBox.Value), 1, 28) : 1;

        var retentionKind = GetSelectedRetentionKind();
        var retVal = double.IsFinite(RetentionValueNumberBox.Value) ? (int)Math.Round(RetentionValueNumberBox.Value) : BackupRetentionPolicy.DefaultKeepCount;
        var retention = new BackupRetentionPolicy
        {
            Kind = retentionKind,
            KeepCount = retentionKind == BackupRetentionKind.KeepLastCount ? Math.Clamp(retVal, 1, 365) : BackupRetentionPolicy.DefaultKeepCount,
            KeepDays = retentionKind == BackupRetentionKind.KeepDays ? Math.Clamp(retVal, 1, 3650) : BackupRetentionPolicy.DefaultKeepDays,
            MinimumCopiesToKeep = 1
        };

        var selectedDbmsKind = GetSelectedDbmsKind();
        var effectiveDbms = BackupCommandBuilder.FormatRacDbmsCode(selectedDbmsKind, activeDetails?.Dbms ?? snapshot.Dbms);
        var effectiveDbServer = string.IsNullOrWhiteSpace(DbServerBox.Text) ? null : DbServerBox.Text.Trim();
        var effectiveDbName = string.IsNullOrWhiteSpace(DbNameBox.Text) ? null : DbNameBox.Text.Trim();
        var useWinAuth = selectedDbmsKind == BackupDbmsKind.MsSqlServer && WindowsAuthCheck.IsChecked == true;
        var effectiveDbUser = useWinAuth ? null : (string.IsNullOrWhiteSpace(DbUserBox.Text) ? null : DbUserBox.Text.Trim());

        snapshot = snapshot with
        {
            Dbms = effectiveDbms,
            DbmsKind = selectedDbmsKind,
            DbServer = effectiveDbServer,
            DbName = effectiveDbName,
            DbUser = effectiveDbUser ?? snapshot.DbUser
        };

        var taskName = existingJob is not null && string.Equals(existingJob.Target.InfobaseName, snapshot.InfobaseName, StringComparison.OrdinalIgnoreCase)
            ? existingJob.EffectiveTaskName
            : BackupTaskSchedulerXmlBuilder.BuildTaskName(snapshot.InfobaseName, jobId);

        return new BackupJobProfile
        {
            Id = jobId,
            Name = JobNameBox.Text.Trim(),
            Enabled = JobEnabledSwitch.IsOn,
            Target = snapshot,
            Mode = GetSelectedMode(),
            SqlDestinationDirectory = SqlFolderBox.Text.Trim(),
            DtDestinationDirectory = DtFolderBox.Text.Trim(),
            CopyOnly = CopyOnlyCheck.IsChecked == true,
            Compression = CompressionCheck.IsChecked == true,
            Checksum = ChecksumCheck.IsChecked == true,
            VerifyAfter = VerifyAfterCheck.IsChecked == true,
            LockInfobaseBeforeDt = LockBeforeDtCheck.IsChecked == true,
            TerminateSessionsBeforeDt = LockBeforeDtCheck.IsChecked == true && TerminateSessionsCheck.IsChecked == true,
            UseWindowsAuthentication = useWinAuth,
            DbUserName = effectiveDbUser,
            TrustServerCertificate = TrustCertCheck.IsChecked == true,
            InfobaseAdminUserName = string.IsNullOrWhiteSpace(IbUserBox.Text) ? null : IbUserBox.Text.Trim(),
            Schedule = new BackupScheduleConfig
            {
                Kind = scheduleKind,
                Hour = time.Hours,
                Minute = time.Minutes,
                DaysOfWeek = GetSelectedDaysOfWeek(),
                DayOfMonth = dayOfMonth,
                LogonMode = GetSelectedLogonMode(),
                StartWhenAvailable = StartWhenAvailableCheck.IsChecked == true,
                WakeToRun = WakeToRunCheck.IsChecked == true
            },
            Retention = retention,
            WriteEventLog = GetSelectedEventLogMode(),
            ScheduledTaskName = taskName,
            CreatedAtUtc = existingJob?.CreatedAtUtc ?? DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        }.Normalize();
    }

    private BackupExecutionRequest BuildPreviewExecutionRequest(BackupJobProfile job)
    {
        var choice = CurrentTarget!;
        var profile = choice.LiveRow?.Profile ?? job.Target.ToFallbackProfile();
        var cluster = choice.LiveRow?.Cluster ?? job.Target.ToFallbackCluster();
        var baseInfobase = activeDetails ?? choice.LiveRow?.KnownDetails ?? choice.LiveRow?.Infobase ?? job.Target.ToFallbackInfobase();
        var infobase = baseInfobase with
        {
            Dbms = job.Target.Dbms,
            DbServer = job.Target.DbServer,
            DbName = job.Target.DbName,
            DbUser = job.EffectiveDbUser,
            HasDetailedInfo = !string.IsNullOrWhiteSpace(job.Target.DbServer) && !string.IsNullOrWhiteSpace(job.Target.DbName)
        };
        var effectiveDbPwd = !string.IsNullOrEmpty(DbPasswordBox.Password) ? DbPasswordBox.Password : savedDbPassword;
        var effectiveIbPwd = !string.IsNullOrEmpty(IbPasswordBox.Password) ? IbPasswordBox.Password : savedIbPassword;
        var ibCreds = !string.IsNullOrWhiteSpace(job.InfobaseAdminUserName)
            ? new OneCInfobaseCredentials(job.InfobaseAdminUserName, effectiveIbPwd)
            : null;
        var settings = backupsVm.SettingsStore.Current;

        return OneCBackupOrchestrator.BuildJobExecutionRequest(
            job,
            profile,
            cluster,
            infobase,
            job.Schedule.IsScheduled ? "Расписание" : "Вручную",
            effectiveDbPwd,
            backupsVm.InfobasesViewModel.Registry.GetPassword(profile.Id),
            ibCreds,
            settings.PgDumpExecutablePath,
            settings.BackupCommandTimeoutMinutes);
    }

    private void UpdateVisibilityAndPreview()
    {
        if (!isInitialized) return;

        var mode = GetSelectedMode();
        var hasSql = mode is BackupMode.SqlOnly or BackupMode.SqlAndDt;
        var hasDt = mode is BackupMode.DtOnly or BackupMode.SqlAndDt;

        SqlSectionCard.Visibility = hasSql ? Visibility.Visible : Visibility.Collapsed;
        DtSectionCard.Visibility = hasDt ? Visibility.Visible : Visibility.Collapsed;

        var useWinAuth = activeDbmsKind == BackupDbmsKind.MsSqlServer && WindowsAuthCheck.IsChecked == true;
        SqlCredsGrid.Visibility = useWinAuth ? Visibility.Collapsed : Visibility.Visible;
        RememberDbPasswordCheck.IsEnabled = !useWinAuth;
        TerminateSessionsCheck.IsEnabled = LockBeforeDtCheck.IsChecked == true;
        if (!TerminateSessionsCheck.IsEnabled) TerminateSessionsCheck.IsChecked = false;

        var schedKind = GetSelectedScheduleKind();
        var isScheduled = schedKind != BackupScheduleKind.Manual;
        ScheduleTimePicker.Visibility = isScheduled ? Visibility.Visible : Visibility.Collapsed;
        WeeklyDaysPanel.Visibility = schedKind == BackupScheduleKind.Weekly ? Visibility.Visible : Visibility.Collapsed;
        MonthlyDayNumberBox.Visibility = schedKind == BackupScheduleKind.Monthly ? Visibility.Visible : Visibility.Collapsed;
        SchedulerOptionsPanel.Visibility = isScheduled ? Visibility.Visible : Visibility.Collapsed;

        var logonMode = GetSelectedLogonMode();
        WindowsPasswordPanel.Visibility = isScheduled && logonMode == BackupSchedulerLogonMode.StoredPassword
            ? Visibility.Visible
            : Visibility.Collapsed;
        LogonModeHintText.Text = logonMode == BackupSchedulerLogonMode.StoredPassword
            ? "Работает в фоне всегда: при заблокированном экране (Win+L) и даже после ночной перезагрузки ПК или сервера без входа в систему. Пароль Windows вводится при сохранении и передаётся напрямую в Планировщик Windows."
            : "Пароль Windows вводить не нужно. Бэкап сработает, пока вы вошли в учётную запись (в том числе при блокировке экрана Win+L), но после перезагрузки ПК не запустится, пока вы снова не войдёте в Windows.";

        var retKind = GetSelectedRetentionKind();
        RetentionValueNumberBox.Visibility = retKind != BackupRetentionKind.None ? Visibility.Visible : Visibility.Collapsed;
        if (retKind == BackupRetentionKind.KeepLastCount)
        {
            RetentionValueNumberBox.Header = "Копий (1-365)";
            RetentionValueNumberBox.Maximum = BackupRetentionPolicy.MaxKeepCount;
        }
        else if (retKind == BackupRetentionKind.KeepDays)
        {
            RetentionValueNumberBox.Header = "Дней (1-3650)";
            RetentionValueNumberBox.Maximum = BackupRetentionPolicy.MaxKeepDays;
        }

        if (CurrentTarget is null)
        {
            CommandPreviewText.Text = "# Выберите информационную базу.";
            return;
        }

        var job = BuildJobProfile();
        var needsWinPwd = RequiresWindowsPasswordForSave(job);
        WindowsPasswordBox.PlaceholderText = needsWinPwd
            ? "Нужен Планировщику Windows для запуска без входа (в программе не хранится)"
            : "Уже сохранён в Планировщике (введите только при смене расписания или пароля Windows)";
        var req = BuildPreviewExecutionRequest(job);
        var cmdText = BackupCommandBuilder.BuildMaskedPreview(
            req,
            backupsVm.DiscoveredTools?.MatchedIbcmd?.FilePath,
            backupsVm.SettingsStore.Current.PgDumpExecutablePath ?? backupsVm.DiscoveredTools?.PgDumpPath,
            isMsSqlExpress);

        if (job.Schedule.IsScheduled)
        {
            var exePath = ElevatedWorkerPaths.ResolveWorkerPath();
            var schedHeader = $"# Планировщик Windows: {job.EffectiveTaskName} ({job.Schedule.SummaryText}){Environment.NewLine}"
                + $"\"{exePath}\" {BackupTaskSchedulerXmlBuilder.BuildArguments(job.Id, "scheduled")}{Environment.NewLine}{Environment.NewLine}";
            CommandPreviewText.Text = schedHeader + cmdText;
        }
        else
        {
            CommandPreviewText.Text = cmdText;
        }
    }

    private void ShowValidation(string message, InfoBarSeverity severity = InfoBarSeverity.Warning)
    {
        ValidationInfoBar.Severity = severity;
        ValidationInfoBar.Message = message;
        ValidationInfoBar.IsOpen = !string.IsNullOrWhiteSpace(message);
    }

    private void TargetBaseComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!isInitialized || suppressFormEvents) return;
        ValidationInfoBar.IsOpen = false;
        ApplySelectedTargetMetadata(preserveExistingPaths: false);
        LoadSavedCredentialHints();
        SyncDbmsExpanderState();
        UpdateVisibilityAndPreview();
        _ = EnsureTargetDetailsLoadedAsync();
    }

    private void DbmsKindComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!isInitialized || suppressFormEvents) return;
        activeDbmsKind = GetSelectedDbmsKind();
        suppressFormEvents = true;
        try
        {
            ApplyDbmsUiAppearance(updateDefaultSqlPath: !userEditedSqlFolder);
            UpdateTargetSubtitle();
        }
        finally
        {
            suppressFormEvents = false;
        }
        LoadSavedCredentialHints();
        UpdateVisibilityAndPreview();
    }

    private void DbTargetField_Changed(object sender, TextChangedEventArgs e)
    {
        if (!isInitialized || suppressFormEvents) return;
        if (activeDbmsKind == BackupDbmsKind.MsSqlServer)
        {
            var dbServerDisplay = string.IsNullOrWhiteSpace(DbServerBox.Text) ? "-" : DbServerBox.Text.Trim();
            SqlPathHintText.Text = $"Путь указывается относительно сервера MS SQL ({dbServerDisplay}) или как UNC-шара, доступная службе MSSQLSERVER.";
        }
        UpdateTargetSubtitle();
        LoadSavedCredentialHints();
        UpdateVisibilityAndPreview();
    }

    private void JobNameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (isInitialized && !suppressFormEvents) userEditedName = true;
    }

    private void ModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateVisibilityAndPreview();
    private void ScheduleKindComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateVisibilityAndPreview();
    private void ScheduleTimePicker_TimeChanged(object sender, TimePickerValueChangedEventArgs e) => UpdateVisibilityAndPreview();
    private void LogonModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateVisibilityAndPreview();
    private void RetentionKindComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateVisibilityAndPreview();
    private void NumberOption_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args) => UpdateVisibilityAndPreview();
    private void FormField_Changed(object sender, TextChangedEventArgs e)
    {
        if (!isInitialized || suppressFormEvents) return;
        if (ReferenceEquals(sender, SqlFolderBox))
            userEditedSqlFolder = true;
        UpdateVisibilityAndPreview();
    }
    private void FormOption_Changed(object sender, RoutedEventArgs e) => UpdateVisibilityAndPreview();
    private void WindowsAuthCheck_Click(object sender, RoutedEventArgs e) => UpdateVisibilityAndPreview();
    private void LockBeforeDtCheck_Click(object sender, RoutedEventArgs e) => UpdateVisibilityAndPreview();
    private void DbPasswordBox_Changed(object sender, RoutedEventArgs e) => UpdateVisibilityAndPreview();

    private async void BrowseSqlFolder_Click(object sender, RoutedEventArgs e)
    {
        if (activeDbmsKind == BackupDbmsKind.MsSqlServer)
        {
            if (isBusy) return;
            var dbServer = DbServerBox.Text.Trim();
            var dbName = DbNameBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(dbServer) || string.IsNullOrWhiteSpace(dbName))
            {
                ShowValidation("Сначала укажите сервер и имя базы MS SQL в блоке «Подключение к СУБД».", InfoBarSeverity.Warning);
                return;
            }
            isBusy = true;
            BusyBar.Visibility = Visibility.Visible;
            FormHost.IsEnabled = false;
            try
            {
                var job = BuildJobProfile();
                var req = BuildPreviewExecutionRequest(job);
                var sqlEngine = App.Services.GetRequiredService<ISqlBackupEngine>();
                var info = await Task.Run(() => sqlEngine.CheckMsSqlAsync(dbServer, dbName, req.DbAuth));
                isMsSqlExpress = info.IsExpress;
                if (!string.IsNullOrWhiteSpace(info.DefaultBackupPath))
                {
                    SqlFolderBox.Text = Path.Combine(info.DefaultBackupPath, BackupCommandBuilder.SanitizeFileNamePart(job.Target.InfobaseName));
                    ShowValidation($"Подставлена штатная папка бэкапов MS SQL Server ({info.Edition}).", InfoBarSeverity.Success);
                }
                else
                {
                    ShowValidation("MS SQL Server не вернул путь InstanceDefaultBackupPath.", InfoBarSeverity.Warning);
                }
            }
            catch (Exception ex)
            {
                ShowValidation($"Не удалось получить штатную папку MS SQL: {ex.Message}", InfoBarSeverity.Warning);
            }
            finally
            {
                isBusy = false;
                BusyBar.Visibility = Visibility.Collapsed;
                FormHost.IsEnabled = true;
            }
            return;
        }

        var picked = await PickFolderAsync();
        if (!string.IsNullOrWhiteSpace(picked))
            SqlFolderBox.Text = picked;
    }

    private async void BrowseDtFolder_Click(object sender, RoutedEventArgs e)
    {
        var picked = await PickFolderAsync();
        if (!string.IsNullOrWhiteSpace(picked))
            DtFolderBox.Text = picked;
    }

    private static async Task<string?> PickFolderAsync()
    {
        try
        {
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            var hwnd = Microsoft.UI.Win32Interop.GetWindowFromWindowId(App.MainWindowId);
            InitializeWithWindow.Initialize(picker, hwnd);
            var folder = await picker.PickSingleFolderAsync();
            return folder?.Path;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            App.Logger.Warning("BackupJobEditorDialog", $"Не удалось открыть выбор папки: {ex.Message}");
            return null;
        }
    }

    private async void Preflight_Click(object sender, RoutedEventArgs e)
    {
        if (isBusy || CurrentTarget is null) return;
        isBusy = true;
        BusyBar.Visibility = Visibility.Visible;
        FormHost.IsEnabled = false;
        IsPrimaryButtonEnabled = false;
        PreflightResultsPanel.Children.Clear();
        PreflightResultsPanel.Visibility = Visibility.Collapsed;
        PreflightSummaryText.Text = "Выполняется проверка подключения и утилит…";
        try
        {
            var job = BuildJobProfile();
            var request = BuildPreviewExecutionRequest(job);
            var result = await Task.Run(() => backupsVm.Orchestrator.RunPreflightAsync(request));
            isMsSqlExpress = result.IsMsSqlExpress;
            foreach (var item in result.Items)
            {
                var prefix = !item.Passed ? "✕" : item.IsWarning ? "!" : "✓";
                var tb = new TextBlock
                {
                    Text = $"{prefix} {item.Title}: {item.Detail}",
                    TextWrapping = TextWrapping.Wrap,
                    Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources[
                        !item.Passed
                            ? "AdminConsoleTableCellStatusCriticalTextBlockStyle"
                            : item.IsWarning
                                ? "AdminConsoleTableCellStatusAttentionTextBlockStyle"
                                : "AdminConsoleTableCellStatusSuccessTextBlockStyle"],
                    Margin = new Thickness(0)
                };
                PreflightResultsPanel.Children.Add(tb);
            }
            PreflightResultsPanel.Visibility = Visibility.Visible;
            PreflightSummaryText.Text = result.CanProceed
                ? "Проверка пройдена. Задание готово к сохранению."
                : "Обнаружены ошибки - проверьте настройки подключения и каталогов.";
            UpdateVisibilityAndPreview();
        }
        catch (Exception ex)
        {
            PreflightSummaryText.Text = $"Ошибка проверки: {ex.Message}";
        }
        finally
        {
            isBusy = false;
            BusyBar.Visibility = Visibility.Collapsed;
            FormHost.IsEnabled = true;
            IsPrimaryButtonEnabled = true;
        }
    }

    private void CopyCommands_Click(object sender, RoutedEventArgs e)
    {
        AdminDialogHelpers.CopyText(CommandPreviewText.Text);
        ShowValidation("Предпросмотр команд скопирован в буфер обмена (секреты скрыты).", InfoBarSeverity.Informational);
    }

    private bool RequiresWindowsPasswordForSave(BackupJobProfile candidate)
    {
        if (!candidate.Schedule.IsScheduled || candidate.Schedule.LogonMode != BackupSchedulerLogonMode.StoredPassword)
            return false;
        if (existingJob is null)
            return true;

        var existingTask = backupsVm.TryGetScheduledTaskState(existingJob.EffectiveTaskName);
        if (existingTask is not { Exists: true, LogonMode: BackupSchedulerLogonMode.StoredPassword })
            return true;
        if (!string.Equals(existingJob.EffectiveTaskName, candidate.EffectiveTaskName, StringComparison.OrdinalIgnoreCase))
            return true;

        var prevSched = existingJob.Schedule.Normalize();
        var nextSched = candidate.Schedule.Normalize();
        return prevSched.Kind != nextSched.Kind
            || prevSched.Hour != nextSched.Hour
            || prevSched.Minute != nextSched.Minute
            || prevSched.DaysOfWeek != nextSched.DaysOfWeek
            || prevSched.DayOfMonth != nextSched.DayOfMonth
            || prevSched.LogonMode != nextSched.LogonMode
            || prevSched.StartWhenAvailable != nextSched.StartWhenAvailable
            || prevSched.WakeToRun != nextSched.WakeToRun
            || prevSched.RunWithHighestPrivileges != nextSched.RunWithHighestPrivileges;
    }

    private void Dialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (CurrentTarget is null)
        {
            args.Cancel = true;
            ShowValidation("Выберите информационную базу.");
            return;
        }

        if (string.IsNullOrWhiteSpace(JobNameBox.Text))
        {
            args.Cancel = true;
            ShowValidation("Укажите название задания.");
            return;
        }

        var job = BuildJobProfile();
        if (string.IsNullOrWhiteSpace(job.Target.DbServer))
        {
            args.Cancel = true;
            DbmsAuthExpander.IsExpanded = true;
            ShowValidation("Укажите сервер СУБД в блоке «Подключение к СУБД».");
            return;
        }

        if (string.IsNullOrWhiteSpace(job.Target.DbName))
        {
            args.Cancel = true;
            DbmsAuthExpander.IsExpanded = true;
            ShowValidation("Укажите имя базы в СУБД в блоке «Подключение к СУБД».");
            return;
        }

        if (job.Mode is BackupMode.SqlOnly or BackupMode.SqlAndDt)
        {
            if (activeDbmsKind == BackupDbmsKind.Unknown)
            {
                args.Cancel = true;
                ShowValidation("Для этой СУБД нативный SQL-бэкап не поддерживается. Выберите режим «Выгрузка .dt через ibcmd».");
                return;
            }
            if (string.IsNullOrWhiteSpace(job.SqlDestinationDirectory))
            {
                args.Cancel = true;
                ShowValidation("Укажите папку назначения для SQL-копии.");
                return;
            }
        }

        if (job.Mode is BackupMode.DtOnly or BackupMode.SqlAndDt && string.IsNullOrWhiteSpace(job.DtDestinationDirectory))
        {
            args.Cancel = true;
            ShowValidation("Укажите папку назначения для файла .dt.");
            return;
        }

        var requiresWindowsPwd = RequiresWindowsPasswordForSave(job);
        if (requiresWindowsPwd && string.IsNullOrEmpty(WindowsPasswordBox.Password))
        {
            args.Cancel = true;
            ShowValidation($"Для запуска «Вне зависимости от входа в Windows» введите пароль от учётной записи {currentWindowsUser}.");
            return;
        }

        Result = new BackupJobEditorResult
        {
            Job = job,
            DbPasswordToSave = !job.UseWindowsAuthentication && !string.IsNullOrEmpty(DbPasswordBox.Password) ? DbPasswordBox.Password : null,
            SaveDbPassword = !job.UseWindowsAuthentication && RememberDbPasswordCheck.IsChecked == true && !string.IsNullOrEmpty(DbPasswordBox.Password),
            IbAdminPasswordToSave = !string.IsNullOrWhiteSpace(job.InfobaseAdminUserName) && !string.IsNullOrEmpty(IbPasswordBox.Password) ? IbPasswordBox.Password : null,
            SaveIbAdminPassword = !string.IsNullOrWhiteSpace(job.InfobaseAdminUserName) && RememberIbPasswordCheck.IsChecked == true && !string.IsNullOrEmpty(IbPasswordBox.Password),
            WindowsTaskPassword = job.Schedule.IsScheduled
                && job.Schedule.LogonMode == BackupSchedulerLogonMode.StoredPassword
                && !string.IsNullOrEmpty(WindowsPasswordBox.Password)
                ? WindowsPasswordBox.Password
                : null,
            PreviousTaskName = existingJob?.EffectiveTaskName,
            SkipTaskRegistrationIfUnchanged = !requiresWindowsPwd && string.IsNullOrEmpty(WindowsPasswordBox.Password)
        };
    }

    private void Dialog_Closing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        args.Cancel = isBusy;
    }

    private static string ResolveCurrentWindowsUser()
    {
        try
        {
            return WindowsIdentity.GetCurrent().Name;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            App.Logger.Warning("BackupJobEditorDialog", $"Не удалось определить текущего пользователя Windows: {ex.Message}");
            return $"{Environment.UserDomainName}\\{Environment.UserName}";
        }
    }

    private sealed record TargetChoice(ServerInfobaseRow? LiveRow, BackupJobTargetSnapshot Snapshot, string Label);
}
