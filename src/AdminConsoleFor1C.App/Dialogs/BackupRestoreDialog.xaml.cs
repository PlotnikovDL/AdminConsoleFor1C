using System.Diagnostics;
using AdminConsoleFor1C.App.ViewModels;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Backups;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace AdminConsoleFor1C.App.Dialogs;

public sealed partial class BackupRestoreDialog : ContentDialog
{
    private readonly BackupsPageViewModel backupsVm;
    private readonly IReadOnlyList<ServerInfobaseRow> targets;
    private OneCInfobaseSummaryInfo? loadedTargetDetails;
    private string? savedDbPassword;
    private bool isBusy;
    private bool isInitialized;
    private bool suppressFormEvents;

    internal BackupRestoreRequest? ResultRequest { get; private set; }

    public BackupRestoreDialog(
        BackupsPageViewModel backupsVm,
        IReadOnlyList<ServerInfobaseRow> targets,
        ServerInfobaseRow? initialTarget,
        string? initialSourcePath,
        XamlRoot root)
    {
        this.backupsVm = backupsVm ?? throw new ArgumentNullException(nameof(backupsVm));
        this.targets = targets ?? throw new ArgumentNullException(nameof(targets));

        InitializeComponent();
        XamlRoot = root;
        AdminDialogHelpers.ApplyTheme(this, root);
        DialogRoot.Width = Math.Max(340, Math.Min(620, root.Size.Width - 96));

        TargetBaseComboBox.ItemsSource = this.targets;
        if (initialTarget is not null)
        {
            TargetBaseComboBox.SelectedItem = this.targets.FirstOrDefault(t => t.InfobaseKey == initialTarget.InfobaseKey)
                ?? (this.targets.Count > 0 ? this.targets[0] : null);
        }
        else
        {
            TargetBaseComboBox.SelectedIndex = this.targets.Count > 0 ? 0 : -1;
        }

        SourceFileBox.Text = initialSourcePath ?? string.Empty;
        TrustCertCheck.IsChecked = backupsVm.SettingsStore.Current.BackupDefaultTrustServerCertificate;
        isInitialized = true;

        Loaded += async (_, _) => await LoadTargetDetailsAsync();
        Closed += (_, _) => DbPasswordBox.Password = string.Empty;
    }

    private ServerInfobaseRow? SelectedTarget => TargetBaseComboBox.SelectedItem as ServerInfobaseRow;

    private async Task LoadTargetDetailsAsync()
    {
        if (SelectedTarget is not { } target)
        {
            loadedTargetDetails = null;
            SyncState();
            return;
        }

        isBusy = true;
        BusyBar.Visibility = Visibility.Visible;
        FormHost.IsEnabled = false;
        try
        {
            loadedTargetDetails = await backupsVm.InfobasesViewModel.LoadInfobaseDetailsAsync(target, forceRefresh: false);
            var dbms = BackupCommandBuilder.ParseDbmsKind(loadedTargetDetails.Dbms);
            ApplyTargetDbFields(target, loadedTargetDetails, fallbackSource: null, racError: null);
            TargetDbSummaryText.Text = $"СУБД: {BackupCommandBuilder.FormatDbmsDisplayName(dbms, loadedTargetDetails.Dbms)} · Сервер БД: {loadedTargetDetails.DbServerText} · Имя БД: {loadedTargetDetails.DbNameText}";
        }
        catch (Exception ex)
        {
            var (fallback, fallbackSource) = backupsVm.ResolveBestKnownInfobaseDetails(target);
            loadedTargetDetails = fallback;
            ApplyTargetDbFields(target, fallback, fallbackSource, ex.Message);
        }
        finally
        {
            isBusy = false;
            BusyBar.Visibility = Visibility.Collapsed;
            FormHost.IsEnabled = true;
            SyncState();
        }
    }

    private void ApplyTargetDbFields(
        ServerInfobaseRow target,
        OneCInfobaseSummaryInfo info,
        string? fallbackSource,
        string? racError)
    {
        suppressFormEvents = true;
        try
        {
            var dbms = BackupCommandBuilder.ParseDbmsKind(info.Dbms);
            DbNameBox.PlaceholderText = $"Например, {target.NameText}";

            if (dbms is BackupDbmsKind.MsSqlServer or BackupDbmsKind.PostgreSql)
            {
                DbmsKindComboBox.SelectedIndex = dbms == BackupDbmsKind.PostgreSql ? 1 : 0;
                DbServerBox.Text = info.DbServer ?? string.Empty;
                DbNameBox.Text = info.DbName ?? string.Empty;
                DbUserBox.Text = info.DbUser ?? string.Empty;
            }
            else
            {
                var suggested = backupsVm.SuggestServerDbDefaults(target.Profile, target.ServerText);
                var fileFormat = BackupCommandBuilder.DetectArtifactFormat(SourceFileBox.Text);
                dbms = fileFormat switch
                {
                    BackupArtifactFormat.MsSqlBak => BackupDbmsKind.MsSqlServer,
                    BackupArtifactFormat.PostgreSqlDump => BackupDbmsKind.PostgreSql,
                    _ => suggested.DbmsKind
                };
                DbmsKindComboBox.SelectedIndex = dbms == BackupDbmsKind.PostgreSql ? 1 : 0;
                DbServerBox.Text = !string.IsNullOrWhiteSpace(info.DbServer) ? info.DbServer : suggested.DbServer;
                DbNameBox.Text = info.DbName ?? string.Empty;
                DbUserBox.Text = info.DbUser ?? suggested.DbUser ?? string.Empty;
            }

            WindowsAuthCheck.Visibility = dbms == BackupDbmsKind.MsSqlServer ? Visibility.Visible : Visibility.Collapsed;
            TrustCertCheck.Visibility = dbms == BackupDbmsKind.MsSqlServer ? Visibility.Visible : Visibility.Collapsed;
            WindowsAuthCheck.IsChecked = dbms == BackupDbmsKind.MsSqlServer && string.IsNullOrWhiteSpace(DbUserBox.Text);
            LoadSavedCredentialHints();

            if (!string.IsNullOrWhiteSpace(racError))
            {
                TargetDbSummaryText.Text = !string.IsNullOrWhiteSpace(fallbackSource)
                    ? $"Кластер 1С не ответил на rac infobase info. Параметры СУБД подставлены из {fallbackSource} - при необходимости проверьте их ниже."
                    : $"Кластер 1С не вернул параметры базы ({racError}). Укажите СУБД, сервер и имя целевой базы вручную ниже.";
            }

            RestoreAdvancedExpander.IsExpanded = !string.IsNullOrWhiteSpace(racError)
                || string.IsNullOrWhiteSpace(DbServerBox.Text)
                || string.IsNullOrWhiteSpace(DbNameBox.Text)
                || (WindowsAuthCheck.IsChecked != true && string.IsNullOrWhiteSpace(savedDbPassword));
        }
        finally
        {
            suppressFormEvents = false;
        }
    }

    private BackupDbmsKind GetSelectedDbmsKind() => ((DbmsKindComboBox.SelectedItem as ComboBoxItem)?.Tag as string) switch
    {
        "pgsql" => BackupDbmsKind.PostgreSql,
        _ => BackupDbmsKind.MsSqlServer
    };

    private void LoadSavedCredentialHints()
    {
        var dbms = GetSelectedDbmsKind();
        var dbServer = DbServerBox.Text.Trim();
        var dbName = DbNameBox.Text.Trim();
        var dbUser = DbUserBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(dbServer) && !string.IsNullOrWhiteSpace(dbName) && !string.IsNullOrWhiteSpace(dbUser))
        {
            var credKey = BackupCommandBuilder.BuildDatabaseCredentialKey(dbms, dbServer, dbName, dbUser);
            savedDbPassword = backupsVm.CredentialStore.GetPassword(credKey);
        }
        else
        {
            savedDbPassword = null;
        }

        if (!string.IsNullOrEmpty(savedDbPassword))
        {
            DbPasswordBox.PlaceholderText = "Уже сохранён";
            SavedPwdHintText.Text = "Используется сохранённый пароль СУБД из зашифрованного хранилища Windows (введите новый, если нужно заменить).";
            SavedPwdHintText.Visibility = Visibility.Visible;
        }
        else
        {
            DbPasswordBox.PlaceholderText = string.Empty;
            SavedPwdHintText.Visibility = Visibility.Collapsed;
        }
    }

    private OneCInfobaseSummaryInfo BuildEffectiveTargetInfobase(ServerInfobaseRow target)
    {
        var baseInfo = loadedTargetDetails ?? target.KnownDetails ?? target.Infobase;
        var dbms = GetSelectedDbmsKind();
        var dbServer = string.IsNullOrWhiteSpace(DbServerBox.Text) ? null : DbServerBox.Text.Trim();
        var dbName = string.IsNullOrWhiteSpace(DbNameBox.Text) ? null : DbNameBox.Text.Trim();
        var dbUser = string.IsNullOrWhiteSpace(DbUserBox.Text) ? null : DbUserBox.Text.Trim();
        return baseInfo with
        {
            Dbms = BackupCommandBuilder.FormatRacDbmsCode(dbms, baseInfo.Dbms),
            DbServer = dbServer,
            DbName = dbName,
            DbUser = dbUser ?? baseInfo.DbUser,
            HasDetailedInfo = !string.IsNullOrWhiteSpace(dbServer) && !string.IsNullOrWhiteSpace(dbName)
        };
    }

    private BackupRestoreRequest? BuildRequest()
    {
        if (SelectedTarget is not { } target) return null;
        var info = BuildEffectiveTargetInfobase(target);
        var dbms = GetSelectedDbmsKind();
        var useWinAuth = dbms == BackupDbmsKind.MsSqlServer && WindowsAuthCheck.IsChecked == true;
        var effectivePwd = !string.IsNullOrEmpty(DbPasswordBox.Password) ? DbPasswordBox.Password : savedDbPassword;

        return new BackupRestoreRequest
        {
            TargetProfile = target.Profile,
            TargetCluster = target.Cluster,
            TargetInfobase = info,
            SourceFilePath = SourceFileBox.Text.Trim(),
            ConfirmedInfobaseName = ConfirmBaseNameBox.Text.Trim(),
            DbAuth = new BackupDatabaseAuth
            {
                UseWindowsAuthentication = useWinAuth,
                UserName = DbUserBox.Text.Trim(),
                Password = useWinAuth ? null : effectivePwd,
                TrustServerCertificate = TrustCertCheck.IsChecked == true
            },
            ClusterAdminPassword = backupsVm.InfobasesViewModel.Registry.GetPassword(target.Profile.Id),
            InfobaseAdminCredentials = backupsVm.InfobasesViewModel.GetEffectiveCredentials(target),
            TerminateSessionsBeforeRestore = TerminateSessionsCheck.IsChecked == true,
            Checksum = backupsVm.SettingsStore.Current.BackupDefaultChecksum,
            PreferredPgRestorePath = backupsVm.SettingsStore.Current.PgDumpExecutablePath,
            CommandTimeoutSeconds = backupsVm.SettingsStore.Current.BackupCommandTimeoutMinutes * 60
        };
    }

    private void SyncState()
    {
        if (!isInitialized) return;
        var target = SelectedTarget;
        var info = target is not null ? BuildEffectiveTargetInfobase(target) : null;
        var expectedName = info?.Name ?? target?.NameText ?? string.Empty;
        ConfirmBaseNameBox.Header = string.IsNullOrWhiteSpace(expectedName)
            ? "Для подтверждения введите точное имя целевой базы"
            : $"Для подтверждения введите точное имя целевой базы: {expectedName}";
        ConfirmBaseNameBox.PlaceholderText = expectedName;

        var dbms = GetSelectedDbmsKind();
        WindowsAuthCheck.Visibility = dbms == BackupDbmsKind.MsSqlServer ? Visibility.Visible : Visibility.Collapsed;
        TrustCertCheck.Visibility = dbms == BackupDbmsKind.MsSqlServer ? Visibility.Visible : Visibility.Collapsed;
        var useWinAuth = dbms == BackupDbmsKind.MsSqlServer && WindowsAuthCheck.IsChecked == true;
        SqlCredsGrid.Visibility = useWinAuth ? Visibility.Collapsed : Visibility.Visible;

        var format = BackupCommandBuilder.DetectArtifactFormat(SourceFileBox.Text);
        string? mismatch = null;
        if (!string.IsNullOrWhiteSpace(SourceFileBox.Text))
        {
            if (format == BackupArtifactFormat.Unknown)
                mismatch = "Поддерживаются только файлы с расширением .bak (MS SQL), .dump / .backup (PostgreSQL) и .dt (ibcmd).";
            else if (dbms != BackupDbmsKind.Unknown && !BackupCommandBuilder.IsFormatCompatibleWithDbms(format, dbms))
                mismatch = $"Формат {format} несовместим с СУБД целевой базы ({BackupCommandBuilder.FormatDbmsDisplayName(dbms, info?.Dbms)}).";
        }

        CompatibilityWarningBar.Message = mismatch ?? string.Empty;
        CompatibilityWarningBar.IsOpen = !string.IsNullOrWhiteSpace(mismatch);

        var req = BuildRequest();
        if (req is not null)
        {
            CommandPreviewText.Text = BackupCommandBuilder.BuildMaskedRestorePreview(
                req,
                backupsVm.DiscoveredTools?.MatchedIbcmd?.FilePath,
                backupsVm.DiscoveredTools?.PgRestorePath);
        }

        var nameMatches = !string.IsNullOrWhiteSpace(expectedName)
            && string.Equals(ConfirmBaseNameBox.Text.Trim(), expectedName, StringComparison.Ordinal);
        var hasDbTarget = !string.IsNullOrWhiteSpace(DbServerBox.Text) && !string.IsNullOrWhiteSpace(DbNameBox.Text);
        IsPrimaryButtonEnabled = !isBusy
            && target is not null
            && hasDbTarget
            && !string.IsNullOrWhiteSpace(SourceFileBox.Text)
            && format != BackupArtifactFormat.Unknown
            && string.IsNullOrWhiteSpace(mismatch)
            && nameMatches;
    }

    private void DbmsKindComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!isInitialized || suppressFormEvents) return;
        LoadSavedCredentialHints();
        SyncState();
    }

    private void DbTargetField_Changed(object sender, TextChangedEventArgs e)
    {
        if (!isInitialized || suppressFormEvents) return;
        LoadSavedCredentialHints();
        SyncState();
    }

    private void SourceFileBox_TextChanged(object sender, TextChangedEventArgs e) => SyncState();
    private void ConfirmBaseNameBox_TextChanged(object sender, TextChangedEventArgs e) => SyncState();
    private void AuthOption_Changed(object sender, RoutedEventArgs e) => SyncState();

    private async void TargetBaseComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!isInitialized) return;
        ConfirmBaseNameBox.Text = string.Empty;
        await LoadTargetDetailsAsync();
    }

    private async void BrowseSourceFile_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add(".bak");
            picker.FileTypeFilter.Add(".dump");
            picker.FileTypeFilter.Add(".backup");
            picker.FileTypeFilter.Add(".dt");
            var hwnd = Microsoft.UI.Win32Interop.GetWindowFromWindowId(App.MainWindowId);
            InitializeWithWindow.Initialize(picker, hwnd);
            var file = await picker.PickSingleFileAsync();
            if (file is not null)
                SourceFileBox.Text = file.Path;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"BackupRestoreDialog file picker failed: {ex.Message}");
        }
    }

    private void Dialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var req = BuildRequest();
        if (req is null)
        {
            args.Cancel = true;
            return;
        }

        ResultRequest = req;
    }

    private void Dialog_Closing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        args.Cancel = isBusy;
    }
}
