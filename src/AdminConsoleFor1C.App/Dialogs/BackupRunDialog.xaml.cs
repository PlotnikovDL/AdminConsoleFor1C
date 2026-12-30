using System.Diagnostics;
using AdminConsoleFor1C.App.ViewModels;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Backups;
using AdminConsoleFor1C.Core.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace AdminConsoleFor1C.App.Dialogs;

public sealed partial class BackupRunDialog : ContentDialog
{
    private readonly BackupsPageViewModel backupsVm;
    private readonly ServerInfobaseRow row;
    private readonly OneCInfobaseSummaryInfo details;
    private readonly string? initialStatusMessage;
    private readonly InfoBarSeverity initialStatusSeverity;
    private BackupDbmsKind dbmsKind;
    private string? savedDbPassword;
    private bool isBusy;
    private bool isInitialized;
    private bool suppressFormEvents;
    private bool userEditedSqlFolder;
    private bool isMsSqlExpress;

    internal BackupExecutionRequest? ResultRequest { get; private set; }

    public BackupRunDialog(
        BackupsPageViewModel backupsVm,
        ServerInfobaseRow row,
        OneCInfobaseSummaryInfo details,
        XamlRoot root,
        string? racLoadWarning = null,
        string? fallbackSource = null)
    {
        this.backupsVm = backupsVm ?? throw new ArgumentNullException(nameof(backupsVm));
        this.row = row ?? throw new ArgumentNullException(nameof(row));
        this.details = details ?? throw new ArgumentNullException(nameof(details));

        if (!string.IsNullOrWhiteSpace(racLoadWarning))
        {
            if (!string.IsNullOrWhiteSpace(fallbackSource))
            {
                initialStatusMessage = $"Сведения из кластера 1С сейчас недоступны (вероятно, остановлен rphost.exe). Параметры СУБД подставлены из {fallbackSource} - при необходимости проверьте их в блоке «Подключение к СУБД».";
                initialStatusSeverity = InfoBarSeverity.Informational;
            }
            else
            {
                initialStatusMessage = $"{racLoadWarning} Укажите СУБД, сервер и имя базы вручную в блоке «Подключение к СУБД» - резервное копирование работает напрямую с СУБД.";
                initialStatusSeverity = InfoBarSeverity.Warning;
            }
        }

        InitializeComponent();
        XamlRoot = root;
        AdminDialogHelpers.ApplyTheme(this, root);
        DialogRoot.Width = Math.Max(340, Math.Min(640, root.Size.Width - 96));
        Title = $"Резервная копия · {row.NameText}";

        InitializeFormValues();
        isInitialized = true;
        UpdateVisibilityAndPreview();
        if (!string.IsNullOrWhiteSpace(initialStatusMessage) && !ValidationInfoBar.IsOpen)
            ShowValidation(initialStatusMessage, initialStatusSeverity);

        Closed += (_, _) =>
        {
            DbPasswordBox.Password = string.Empty;
            IbPasswordBox.Password = string.Empty;
        };
    }

    private void InitializeFormValues()
    {
        suppressFormEvents = true;
        try
        {
            var settings = backupsVm.SettingsStore.Current;
            var localRoot = settings.BackupDefaultRootDirectory ?? BackupCommandBuilder.DefaultLocalBackupRoot;
            var parsedKind = BackupCommandBuilder.ParseDbmsKind(details.Dbms);
            var hasExplicitUnsupportedDbms = !string.IsNullOrWhiteSpace(details.Dbms) && parsedKind == BackupDbmsKind.Unknown;
            DbNameBox.PlaceholderText = $"Например, {row.NameText}";

            if (hasExplicitUnsupportedDbms)
            {
                OtherDbmsComboItem.Content = $"Другая ({details.Dbms}) - только .dt";
                OtherDbmsComboItem.Visibility = Visibility.Visible;
                DbmsKindComboBox.SelectedIndex = 2;
                dbmsKind = BackupDbmsKind.Unknown;
                DbServerBox.Text = details.DbServer ?? string.Empty;
                DbNameBox.Text = details.DbName ?? string.Empty;
                DbUserBox.Text = details.DbUser ?? string.Empty;
            }
            else if (parsedKind is BackupDbmsKind.MsSqlServer or BackupDbmsKind.PostgreSql)
            {
                OtherDbmsComboItem.Visibility = Visibility.Collapsed;
                DbmsKindComboBox.SelectedIndex = parsedKind == BackupDbmsKind.PostgreSql ? 1 : 0;
                dbmsKind = parsedKind;
                DbServerBox.Text = details.DbServer ?? string.Empty;
                DbNameBox.Text = details.DbName ?? string.Empty;
                DbUserBox.Text = details.DbUser ?? string.Empty;
            }
            else
            {
                var suggested = backupsVm.SuggestServerDbDefaults(row.Profile, row.ServerText);
                OtherDbmsComboItem.Visibility = Visibility.Collapsed;
                DbmsKindComboBox.SelectedIndex = suggested.DbmsKind == BackupDbmsKind.PostgreSql ? 1 : 0;
                dbmsKind = suggested.DbmsKind;
                DbServerBox.Text = !string.IsNullOrWhiteSpace(details.DbServer) ? details.DbServer : suggested.DbServer;
                DbNameBox.Text = details.DbName ?? string.Empty;
                DbUserBox.Text = details.DbUser ?? suggested.DbUser ?? string.Empty;
            }

            ApplyDbmsUiAppearance(updateDefaultSqlPath: true);

            DtFolderBox.Text = BackupCommandBuilder.BuildDefaultSubdirectory(localRoot, "dt", row.NameText);
            DtSectionHeader.Text = $"Параметры выгрузки .dt (ibcmd · платформа {row.PlatformText})";

            CopyOnlyCheck.IsChecked = settings.BackupDefaultCopyOnly;
            CompressionCheck.IsChecked = settings.BackupDefaultCompression;
            ChecksumCheck.IsChecked = settings.BackupDefaultChecksum;
            VerifyAfterCheck.IsChecked = settings.BackupDefaultVerifyAfter;
            TrustCertCheck.IsChecked = settings.BackupDefaultTrustServerCertificate;
            LockBeforeDtCheck.IsChecked = settings.BackupDefaultUnlockInFinally;

            WindowsAuthCheck.IsChecked = dbmsKind == BackupDbmsKind.MsSqlServer && string.IsNullOrWhiteSpace(DbUserBox.Text);
            LoadSavedCredentialHints();

            var existingIbCreds = backupsVm.InfobasesViewModel.GetEffectiveCredentials(row);
            if (existingIbCreds is not null)
            {
                IbUserBox.Text = existingIbCreds.UserName ?? string.Empty;
                if (!string.IsNullOrEmpty(existingIbCreds.Password))
                    IbPasswordBox.PlaceholderText = "Используется пароль из текущей сессии";
            }

            ModeComboBox.SelectedIndex = dbmsKind == BackupDbmsKind.Unknown ? 1 : 0;
            UpdateTargetSubtitle();
            DbAuthExpander.IsExpanded = !string.IsNullOrWhiteSpace(initialStatusMessage)
                || string.IsNullOrWhiteSpace(DbServerBox.Text)
                || string.IsNullOrWhiteSpace(DbNameBox.Text)
                || (WindowsAuthCheck.IsChecked != true && string.IsNullOrWhiteSpace(savedDbPassword));
        }
        finally
        {
            suppressFormEvents = false;
        }
    }

    private void ApplyDbmsUiAppearance(bool updateDefaultSqlPath)
    {
        var settings = backupsVm.SettingsStore.Current;
        var localRoot = settings.BackupDefaultRootDirectory ?? BackupCommandBuilder.DefaultLocalBackupRoot;
        var dbServerDisplay = string.IsNullOrWhiteSpace(DbServerBox.Text) ? "-" : DbServerBox.Text.Trim();

        if (dbmsKind == BackupDbmsKind.MsSqlServer)
        {
            if (updateDefaultSqlPath)
            {
                SqlFolderBox.Text = !string.IsNullOrWhiteSpace(settings.BackupDefaultSqlDirectory)
                    ? Path.Combine(settings.BackupDefaultSqlDirectory, BackupCommandBuilder.SanitizeFileNamePart(row.NameText))
                    : BackupCommandBuilder.BuildDefaultSubdirectory(localRoot, "sql", row.NameText);
            }
            SqlSectionHeader.Text = "Параметры SQL-бэкапа (MS SQL Server)";
            SqlPathHintText.Text = $"Путь указывается относительно сервера MS SQL ({dbServerDisplay}) или как сетевая шара UNC, доступная службе MSSQLSERVER. Папка создаётся на сервере автоматически через xp_create_subdir.";
            BrowseSqlFolderButton.Content = "Папка SQL";
            ToolTipService.SetToolTip(BrowseSqlFolderButton, "Подставить штатную папку резервных копий экземпляра MS SQL Server (InstanceDefaultBackupPath)");
            BrowseSqlFolderButton.Visibility = Visibility.Visible;
            MsSqlOptionsPanel.Visibility = Visibility.Visible;
            TrustCertCheck.Visibility = Visibility.Visible;
            WindowsAuthCheck.Visibility = Visibility.Visible;
            VerifyAfterCheck.Content = "Проверить копию после создания (RESTORE VERIFYONLY)";
        }
        else if (dbmsKind == BackupDbmsKind.PostgreSql)
        {
            if (updateDefaultSqlPath)
                SqlFolderBox.Text = BackupCommandBuilder.BuildDefaultSubdirectory(localRoot, "pg", row.NameText);
            SqlSectionHeader.Text = "Параметры SQL-бэкапа (PostgreSQL pg_dump -Fc)";
            SqlPathHintText.Text = "Утилита pg_dump записывает архив напрямую на этот компьютер или в сетевую папку.";
            BrowseSqlFolderButton.Content = "Обзор…";
            BrowseSqlFolderButton.Visibility = Visibility.Visible;
            MsSqlOptionsPanel.Visibility = Visibility.Collapsed;
            TrustCertCheck.Visibility = Visibility.Collapsed;
            WindowsAuthCheck.Visibility = Visibility.Collapsed;
            VerifyAfterCheck.Content = "Проверить архив после создания (pg_restore --list)";
        }
        else
        {
            if (updateDefaultSqlPath)
                SqlFolderBox.Text = BackupCommandBuilder.BuildDefaultSubdirectory(localRoot, "sql", row.NameText);
            SqlSectionHeader.Text = "Параметры SQL-бэкапа";
            SqlPathHintText.Text = $"Для СУБД «{details.DbmsText}» доступна только выгрузка .dt через ibcmd.";
            MsSqlOptionsPanel.Visibility = Visibility.Collapsed;
            TrustCertCheck.Visibility = Visibility.Collapsed;
            WindowsAuthCheck.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateTargetSubtitle()
    {
        var serverText = string.IsNullOrWhiteSpace(DbServerBox.Text) ? "-" : DbServerBox.Text.Trim();
        var dbText = string.IsNullOrWhiteSpace(DbNameBox.Text) ? "-" : DbNameBox.Text.Trim();
        TargetSubtitle.Text = $"{row.ServerText} · {BackupCommandBuilder.FormatDbmsDisplayName(dbmsKind, details.Dbms)} ({serverText} / {dbText}) · {row.PlatformText}";
    }

    private void LoadSavedCredentialHints()
    {
        var dbServer = DbServerBox.Text.Trim();
        var dbName = DbNameBox.Text.Trim();
        var dbUser = DbUserBox.Text.Trim();
        if (dbmsKind != BackupDbmsKind.Unknown
            && !string.IsNullOrWhiteSpace(dbServer)
            && !string.IsNullOrWhiteSpace(dbName)
            && !string.IsNullOrWhiteSpace(dbUser))
        {
            var credKey = BackupCommandBuilder.BuildDatabaseCredentialKey(dbmsKind, dbServer, dbName, dbUser);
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
            RememberDbPasswordCheck.IsChecked = true;
        }
        else
        {
            DbPasswordBox.PlaceholderText = "Введите пароль СУБД";
            SavedPwdHintText.Visibility = Visibility.Collapsed;
        }
    }

    private BackupDbmsKind GetSelectedDbmsKind() => ((DbmsKindComboBox.SelectedItem as ComboBoxItem)?.Tag as string) switch
    {
        "pgsql" => BackupDbmsKind.PostgreSql,
        "other" => BackupDbmsKind.Unknown,
        _ => BackupDbmsKind.MsSqlServer
    };

    private OneCInfobaseSummaryInfo BuildEffectiveInfobaseDetails()
    {
        var effectiveDbServer = string.IsNullOrWhiteSpace(DbServerBox.Text) ? null : DbServerBox.Text.Trim();
        var effectiveDbName = string.IsNullOrWhiteSpace(DbNameBox.Text) ? null : DbNameBox.Text.Trim();
        var effectiveDbUser = string.IsNullOrWhiteSpace(DbUserBox.Text) ? null : DbUserBox.Text.Trim();
        return details with
        {
            Dbms = BackupCommandBuilder.FormatRacDbmsCode(dbmsKind, details.Dbms),
            DbServer = effectiveDbServer,
            DbName = effectiveDbName,
            DbUser = effectiveDbUser ?? details.DbUser,
            HasDetailedInfo = !string.IsNullOrWhiteSpace(effectiveDbServer) && !string.IsNullOrWhiteSpace(effectiveDbName)
        };
    }

    private BackupMode GetSelectedMode() => ((ModeComboBox.SelectedItem as ComboBoxItem)?.Tag as string) switch
    {
        "dt" => BackupMode.DtOnly,
        "both" => BackupMode.SqlAndDt,
        _ => BackupMode.SqlOnly
    };

    private BackupExecutionRequest BuildRequest()
    {
        var mode = GetSelectedMode();
        var useWinAuth = dbmsKind == BackupDbmsKind.MsSqlServer && WindowsAuthCheck.IsChecked == true;
        var enteredDbPwd = DbPasswordBox.Password;
        var effectiveDbPwd = !string.IsNullOrEmpty(enteredDbPwd) ? enteredDbPwd : savedDbPassword;

        var existingIb = backupsVm.InfobasesViewModel.GetEffectiveCredentials(row);
        var ibUser = IbUserBox.Text.Trim();
        var ibPwd = !string.IsNullOrEmpty(IbPasswordBox.Password)
            ? IbPasswordBox.Password
            : string.Equals(ibUser, existingIb?.UserName, StringComparison.Ordinal) ? existingIb?.Password : null;
        var ibCreds = !string.IsNullOrWhiteSpace(ibUser) ? new OneCInfobaseCredentials(ibUser, ibPwd) : null;

        var settings = backupsVm.SettingsStore.Current;
        var effectiveDetails = BuildEffectiveInfobaseDetails();
        return new BackupExecutionRequest
        {
            Profile = row.Profile,
            Cluster = row.Cluster,
            Infobase = effectiveDetails,
            Mode = mode,
            Trigger = "Вручную",
            SqlDestinationDirectory = SqlFolderBox.Text.Trim(),
            DtDestinationDirectory = DtFolderBox.Text.Trim(),
            CopyOnly = CopyOnlyCheck.IsChecked == true,
            Compression = CompressionCheck.IsChecked == true,
            Checksum = ChecksumCheck.IsChecked == true,
            VerifyAfter = VerifyAfterCheck.IsChecked == true,
            LockInfobaseBeforeDt = LockBeforeDtCheck.IsChecked == true,
            TerminateSessionsBeforeDt = LockBeforeDtCheck.IsChecked == true && TerminateSessionsCheck.IsChecked == true,
            KeepLockAfterBackup = false,
            DbAuth = new BackupDatabaseAuth
            {
                UseWindowsAuthentication = useWinAuth,
                UserName = DbUserBox.Text.Trim(),
                Password = useWinAuth ? null : effectiveDbPwd,
                TrustServerCertificate = TrustCertCheck.IsChecked == true,
                RememberPassword = RememberDbPasswordCheck.IsChecked == true
            },
            ClusterAdminPassword = backupsVm.InfobasesViewModel.Registry.GetPassword(row.Profile.Id),
            InfobaseAdminCredentials = ibCreds,
            PreferredPgDumpPath = settings.PgDumpExecutablePath,
            CommandTimeoutSeconds = settings.BackupCommandTimeoutMinutes * 60
        };
    }

    private void UpdateVisibilityAndPreview()
    {
        if (!isInitialized) return;

        var mode = GetSelectedMode();
        var hasSql = mode is BackupMode.SqlOnly or BackupMode.SqlAndDt;
        var hasDt = mode is BackupMode.DtOnly or BackupMode.SqlAndDt;

        SqlSectionCard.Visibility = hasSql ? Visibility.Visible : Visibility.Collapsed;
        DtSectionCard.Visibility = hasDt ? Visibility.Visible : Visibility.Collapsed;
        DtLockWarningBar.IsOpen = hasDt;

        var useWinAuth = dbmsKind == BackupDbmsKind.MsSqlServer && WindowsAuthCheck.IsChecked == true;
        SqlCredsGrid.Visibility = useWinAuth ? Visibility.Collapsed : Visibility.Visible;
        RememberDbPasswordCheck.IsEnabled = !useWinAuth;
        TerminateSessionsCheck.IsEnabled = LockBeforeDtCheck.IsChecked == true;
        if (!TerminateSessionsCheck.IsEnabled) TerminateSessionsCheck.IsChecked = false;

        if (hasSql && dbmsKind == BackupDbmsKind.Unknown)
        {
            ShowValidation($"Для СУБД «{details.DbmsText}» нативный SQL-бэкап не поддерживается. Выберите режим «Выгрузка .dt через ibcmd».");
        }
        else if (!string.IsNullOrWhiteSpace(initialStatusMessage))
        {
            ShowValidation(initialStatusMessage, initialStatusSeverity);
        }
        else
        {
            ValidationInfoBar.IsOpen = false;
        }

        var req = BuildRequest();
        CommandPreviewText.Text = BackupCommandBuilder.BuildMaskedPreview(
            req,
            backupsVm.DiscoveredTools?.MatchedIbcmd?.FilePath,
            backupsVm.SettingsStore.Current.PgDumpExecutablePath ?? backupsVm.DiscoveredTools?.PgDumpPath,
            isMsSqlExpress);
    }

    private void ShowValidation(string message, InfoBarSeverity severity = InfoBarSeverity.Warning)
    {
        ValidationInfoBar.Severity = severity;
        ValidationInfoBar.Message = message;
        ValidationInfoBar.IsOpen = !string.IsNullOrWhiteSpace(message);
    }

    private void DbmsKindComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!isInitialized || suppressFormEvents) return;
        dbmsKind = GetSelectedDbmsKind();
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
        if (dbmsKind == BackupDbmsKind.MsSqlServer)
        {
            var dbServerDisplay = string.IsNullOrWhiteSpace(DbServerBox.Text) ? "-" : DbServerBox.Text.Trim();
            SqlPathHintText.Text = $"Путь указывается относительно сервера MS SQL ({dbServerDisplay}) или как сетевая шара UNC, доступная службе MSSQLSERVER. Папка создаётся на сервере автоматически через xp_create_subdir.";
        }
        UpdateTargetSubtitle();
        LoadSavedCredentialHints();
        UpdateVisibilityAndPreview();
    }

    private void ModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateVisibilityAndPreview();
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
        if (dbmsKind == BackupDbmsKind.MsSqlServer)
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
                var req = BuildRequest();
                var sqlEngine = App.Services.GetRequiredService<ISqlBackupEngine>();
                var info = await Task.Run(() => sqlEngine.CheckMsSqlAsync(dbServer, dbName, req.DbAuth));
                isMsSqlExpress = info.IsExpress;
                if (!string.IsNullOrWhiteSpace(info.DefaultBackupPath))
                {
                    SqlFolderBox.Text = Path.Combine(info.DefaultBackupPath, BackupCommandBuilder.SanitizeFileNamePart(row.NameText));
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
        catch (Exception ex)
        {
            Trace.WriteLine($"BackupRunDialog folder picker failed: {ex.Message}");
            return null;
        }
    }

    private async void Preflight_Click(object sender, RoutedEventArgs e)
    {
        if (isBusy) return;
        isBusy = true;
        BusyBar.Visibility = Visibility.Visible;
        FormHost.IsEnabled = false;
        IsPrimaryButtonEnabled = false;
        PreflightResultsPanel.Children.Clear();
        PreflightResultsPanel.Visibility = Visibility.Collapsed;
        PreflightSummaryText.Text = "Выполняется проверка подключения и утилит…";
        try
        {
            var request = BuildRequest();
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
                ? "Проверка пройдена. Можно запускать резервное копирование."
                : "Обнаружены ошибки, исправьте их перед запуском.";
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

    private void CopyPowerShell_Click(object sender, RoutedEventArgs e)
    {
        var req = BuildRequest();
        var script = BackupCommandBuilder.BuildPowerShellScriptPreview(
            req,
            backupsVm.DiscoveredTools?.MatchedIbcmd?.FilePath,
            backupsVm.SettingsStore.Current.PgDumpExecutablePath ?? backupsVm.DiscoveredTools?.PgDumpPath,
            isMsSqlExpress);
        AdminDialogHelpers.CopyText(script);
        ShowValidation("Автономный PowerShell-скрипт (.ps1) скопирован в буфер обмена.", InfoBarSeverity.Informational);
    }

    private void Dialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var req = BuildRequest();
        if (string.IsNullOrWhiteSpace(req.Infobase.DbServer))
        {
            args.Cancel = true;
            DbAuthExpander.IsExpanded = true;
            ShowValidation("Укажите сервер СУБД в блоке «Подключение к СУБД».");
            return;
        }

        if (string.IsNullOrWhiteSpace(req.Infobase.DbName))
        {
            args.Cancel = true;
            DbAuthExpander.IsExpanded = true;
            ShowValidation("Укажите имя базы в СУБД в блоке «Подключение к СУБД».");
            return;
        }

        if (req.Mode is BackupMode.SqlOnly or BackupMode.SqlAndDt)
        {
            if (dbmsKind == BackupDbmsKind.Unknown)
            {
                args.Cancel = true;
                ShowValidation($"СУБД «{details.DbmsText}» не поддерживается для SQL-бэкапа. Выберите режим «Выгрузка .dt».");
                return;
            }
            if (string.IsNullOrWhiteSpace(req.SqlDestinationDirectory))
            {
                args.Cancel = true;
                ShowValidation("Укажите папку назначения для SQL-копии.");
                return;
            }
        }

        if (req.Mode is BackupMode.DtOnly or BackupMode.SqlAndDt && string.IsNullOrWhiteSpace(req.DtDestinationDirectory))
        {
            args.Cancel = true;
            ShowValidation("Укажите папку назначения для файла .dt.");
            return;
        }

        ResultRequest = req;
    }

    private void Dialog_Closing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        args.Cancel = isBusy;
    }
}
