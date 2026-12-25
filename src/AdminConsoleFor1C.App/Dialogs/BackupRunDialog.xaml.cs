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
    private readonly BackupDbmsKind dbmsKind;
    private string? savedDbPassword;
    private bool isBusy;
    private bool isInitialized;
    private bool isMsSqlExpress;

    internal BackupExecutionRequest? ResultRequest { get; private set; }

    public BackupRunDialog(
        BackupsPageViewModel backupsVm,
        ServerInfobaseRow row,
        OneCInfobaseSummaryInfo details,
        XamlRoot root)
    {
        this.backupsVm = backupsVm ?? throw new ArgumentNullException(nameof(backupsVm));
        this.row = row ?? throw new ArgumentNullException(nameof(row));
        this.details = details ?? throw new ArgumentNullException(nameof(details));
        dbmsKind = BackupCommandBuilder.ParseDbmsKind(details.Dbms);

        InitializeComponent();
        XamlRoot = root;
        AdminDialogHelpers.ApplyTheme(this, root);
        DialogRoot.Width = Math.Max(340, Math.Min(720, root.Size.Width - 96));
        Title = $"Резервная копия · {row.NameText}";
        TargetSubtitle.Text = $"{row.ServerText} · {BackupCommandBuilder.FormatDbmsDisplayName(dbmsKind, details.Dbms)} ({details.DbServerText} / {details.DbNameText}) · {row.PlatformText}";

        InitializeFormValues();
        isInitialized = true;
        UpdateVisibilityAndPreview();

        Closed += (_, _) =>
        {
            DbPasswordBox.Password = string.Empty;
            IbPasswordBox.Password = string.Empty;
        };
    }

    private void InitializeFormValues()
    {
        var settings = backupsVm.SettingsStore.Current;
        var localRoot = settings.BackupDefaultRootDirectory ?? BackupCommandBuilder.DefaultLocalBackupRoot;

        if (dbmsKind == BackupDbmsKind.MsSqlServer)
        {
            SqlFolderBox.Text = !string.IsNullOrWhiteSpace(settings.BackupDefaultSqlDirectory)
                ? Path.Combine(settings.BackupDefaultSqlDirectory, BackupCommandBuilder.SanitizeFileNamePart(row.NameText))
                : BackupCommandBuilder.BuildDefaultSubdirectory(localRoot, "sql", row.NameText);
            SqlSectionHeader.Text = "Параметры SQL-бэкапа (MS SQL Server)";
            SqlPathHintText.Text = $"Путь указывается относительно сервера MS SQL ({details.DbServerText}) или как сетевая шара UNC, доступная службе MSSQLSERVER. Папка создаётся на сервере автоматически через xp_create_subdir.";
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
            SqlFolderBox.Text = BackupCommandBuilder.BuildDefaultSubdirectory(localRoot, "pg", row.NameText);
            SqlSectionHeader.Text = "Параметры SQL-бэкапа (PostgreSQL pg_dump -Fc)";
            SqlPathHintText.Text = "Утилита pg_dump записывает архив напрямую на этот компьютер или в сетевую папку.";
            BrowseSqlFolderButton.Visibility = Visibility.Visible;
            MsSqlOptionsPanel.Visibility = Visibility.Collapsed;
            TrustCertCheck.Visibility = Visibility.Collapsed;
            WindowsAuthCheck.Visibility = Visibility.Collapsed;
            VerifyAfterCheck.Content = "Проверить архив после создания (pg_restore --list)";
        }
        else
        {
            SqlFolderBox.Text = BackupCommandBuilder.BuildDefaultSubdirectory(localRoot, "sql", row.NameText);
            SqlSectionHeader.Text = "Параметры SQL-бэкапа";
            SqlPathHintText.Text = $"Для СУБД «{details.DbmsText}» доступна только выгрузка .dt через ibcmd.";
            MsSqlOptionsPanel.Visibility = Visibility.Collapsed;
            TrustCertCheck.Visibility = Visibility.Collapsed;
            WindowsAuthCheck.Visibility = Visibility.Collapsed;
        }

        DtFolderBox.Text = BackupCommandBuilder.BuildDefaultSubdirectory(localRoot, "dt", row.NameText);
        DtSectionHeader.Text = $"Параметры выгрузки .dt (ibcmd · платформа {row.PlatformText})";

        CopyOnlyCheck.IsChecked = settings.BackupDefaultCopyOnly;
        CompressionCheck.IsChecked = settings.BackupDefaultCompression;
        ChecksumCheck.IsChecked = settings.BackupDefaultChecksum;
        VerifyAfterCheck.IsChecked = settings.BackupDefaultVerifyAfter;
        TrustCertCheck.IsChecked = settings.BackupDefaultTrustServerCertificate;
        LockBeforeDtCheck.IsChecked = settings.BackupDefaultUnlockInFinally;

        DbUserBox.Text = details.DbUser ?? string.Empty;
        WindowsAuthCheck.IsChecked = dbmsKind == BackupDbmsKind.MsSqlServer && string.IsNullOrWhiteSpace(details.DbUser);

        var credKey = BackupCommandBuilder.BuildDatabaseCredentialKey(dbmsKind, details.DbServer, details.DbName, DbUserBox.Text);
        savedDbPassword = backupsVm.CredentialStore.GetPassword(credKey);
        if (!string.IsNullOrEmpty(savedDbPassword))
        {
            DbPasswordBox.PlaceholderText = "Сохранён в Windows DPAPI (оставьте пустым, чтобы использовать)";
            SavedPwdHintText.Text = "Для этой БД найден сохранённый пароль в Windows DPAPI. Введите новый, только если хотите его заменить.";
            SavedPwdHintText.Visibility = Visibility.Visible;
            RememberDbPasswordCheck.IsChecked = true;
        }

        var existingIbCreds = backupsVm.InfobasesViewModel.GetEffectiveCredentials(row);
        if (existingIbCreds is not null)
        {
            IbUserBox.Text = existingIbCreds.UserName ?? string.Empty;
            if (!string.IsNullOrEmpty(existingIbCreds.Password))
                IbPasswordBox.PlaceholderText = "Используется пароль из текущей сессии";
        }

        ModeComboBox.SelectedIndex = dbmsKind == BackupDbmsKind.Unknown ? 1 : 0;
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
        return new BackupExecutionRequest
        {
            Profile = row.Profile,
            Cluster = row.Cluster,
            Infobase = details,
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

    private void ModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateVisibilityAndPreview();
    private void FormField_Changed(object sender, TextChangedEventArgs e) => UpdateVisibilityAndPreview();
    private void FormOption_Changed(object sender, RoutedEventArgs e) => UpdateVisibilityAndPreview();
    private void WindowsAuthCheck_Click(object sender, RoutedEventArgs e) => UpdateVisibilityAndPreview();
    private void LockBeforeDtCheck_Click(object sender, RoutedEventArgs e) => UpdateVisibilityAndPreview();
    private void DbPasswordBox_Changed(object sender, RoutedEventArgs e) => UpdateVisibilityAndPreview();

    private async void BrowseSqlFolder_Click(object sender, RoutedEventArgs e)
    {
        if (dbmsKind == BackupDbmsKind.MsSqlServer)
        {
            if (isBusy || string.IsNullOrWhiteSpace(details.DbServer) || string.IsNullOrWhiteSpace(details.DbName))
                return;
            isBusy = true;
            BusyBar.Visibility = Visibility.Visible;
            FormHost.IsEnabled = false;
            try
            {
                var req = BuildRequest();
                var sqlEngine = App.Services.GetRequiredService<ISqlBackupEngine>();
                var info = await Task.Run(() => sqlEngine.CheckMsSqlAsync(details.DbServer, details.DbName, req.DbAuth));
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
        catch (Exception)
        {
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
