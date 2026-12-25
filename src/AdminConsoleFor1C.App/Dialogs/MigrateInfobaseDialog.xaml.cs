using AdminConsoleFor1C.App.ViewModels;
using AdminConsoleFor1C.Core.Administration;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AdminConsoleFor1C.App.Dialogs;

public sealed partial class MigrateInfobaseDialog : ContentDialog
{
    private static readonly IReadOnlyList<InfobaseOption> DbmsChoices =
    [
        new("MSSQLServer", "Microsoft SQL Server"),
        new("PostgreSQL", "PostgreSQL"),
        new("IBMDB2", "IBM DB2"),
        new("OracleDatabase", "Oracle Database")
    ];

    private static readonly IReadOnlyList<InfobaseOption> SecurityChoices =
    [
        new("0", "Выключено"),
        new("1", "Только при установке соединения"),
        new("2", "Постоянно")
    ];

    private static readonly IReadOnlyList<InfobaseOption> BaseLocaleChoices =
    [
        new("ru_RU", "Русский (Россия)"),
        new("en_US", "Английский (США)"),
        new("be_BY", "Белорусский (Беларусь)"),
        new("kk_KZ", "Казахский (Казахстан)"),
        new("uk_UA", "Украинский (Украина)")
    ];

    private static readonly IReadOnlyList<string> DateOffsets = ["0", "2000"];

    private readonly InfobasesPageViewModel owner;
    private readonly ServerInfobaseRow source;
    private readonly IReadOnlyList<InfobaseMigrationTarget> targets;
    private bool busy;
    private bool finishedWithNotice;

    public InfobaseMigrationResult? Result { get; private set; }
    public Guid? TargetConnectionId { get; private set; }

    public MigrateInfobaseDialog(
        InfobasesPageViewModel owner,
        ServerInfobaseRow source,
        OneCInfobaseSummaryInfo details,
        XamlRoot root)
    {
        this.owner = owner ?? throw new ArgumentNullException(nameof(owner));
        this.source = source ?? throw new ArgumentNullException(nameof(source));
        ArgumentNullException.ThrowIfNull(details);

        InitializeComponent();
        XamlRoot = root;
        AdminDialogHelpers.ApplyTheme(this, root);
        DialogBody.Width = Math.Max(320, Math.Min(680, root.Size.Width - 100));

        SourceSubtitle.Text = $"Источник: {source.NameText} · {source.ServerText} · {source.ClusterDisplayText} · {source.PlatformText}";

        targets = owner.GetMigrationTargets();
        TargetComboBox.ItemsSource = targets;
        TargetComboBox.SelectedItem = targets.FirstOrDefault(t =>
            t.Server.Profile.Id != source.Profile.Id
            || !ServerScopeFilterViewModel.UuidEquals(t.Cluster.Uuid, source.Cluster.Uuid))
            ?? (targets.Count > 0 ? targets[0] : null);

        NameBox.Text = details.Name ?? source.Infobase.Name ?? string.Empty;
        DescriptionBox.Text = details.Description ?? string.Empty;
        DbmsBox.ItemsSource = DbmsChoices;
        DbmsBox.SelectedItem = DbmsChoices.FirstOrDefault(
            o => string.Equals(o.Value, details.Dbms, StringComparison.OrdinalIgnoreCase))
            ?? DbmsChoices[0];
        DbServerBox.Text = details.DbServer ?? string.Empty;
        DbNameBox.Text = details.DbName ?? string.Empty;
        DbUserBox.Text = details.DbUser ?? string.Empty;

        var localeChoices = BaseLocaleChoices.ToList();
        var rawLocale = details.Locale?.Trim();
        if (!string.IsNullOrWhiteSpace(rawLocale)
            && !localeChoices.Any(l => string.Equals(l.Value, rawLocale, StringComparison.OrdinalIgnoreCase)))
        {
            localeChoices.Insert(0, new InfobaseOption(rawLocale, rawLocale));
        }
        LocaleBox.ItemsSource = localeChoices;
        LocaleBox.SelectedItem = !string.IsNullOrWhiteSpace(rawLocale)
            ? localeChoices.FirstOrDefault(l => string.Equals(l.Value, rawLocale, StringComparison.OrdinalIgnoreCase))
            : localeChoices.FirstOrDefault(l => l.Value == "ru_RU") ?? localeChoices[0];

        DateOffsetBox.ItemsSource = DateOffsets;
        var rawOffset = details.DateOffset?.Trim();
        var defaultOffset = string.Equals((DbmsBox.SelectedItem as InfobaseOption)?.Value, "MSSQLServer", StringComparison.OrdinalIgnoreCase)
            ? "2000"
            : "0";
        DateOffsetBox.SelectedItem = rawOffset is "0" or "2000" ? rawOffset : defaultOffset;

        SecurityBox.ItemsSource = SecurityChoices;
        var rawSecurity = details.SecurityLevel?.Trim();
        SecurityBox.SelectedItem = SecurityChoices.FirstOrDefault(s => s.Value == rawSecurity) ?? SecurityChoices[0];

        ScheduledJobsDenyCheck.IsChecked = details.AreScheduledJobsDenied;
        LicenseDistributionCheck.IsChecked = !string.Equals(details.LicenseDistribution, "deny", StringComparison.OrdinalIgnoreCase);

        var sourceBlockedReason = owner.GetMutationBlockedReason(source.Profile.Id);
        if (!string.IsNullOrWhiteSpace(sourceBlockedReason))
        {
            DropSourceCheck.IsEnabled = false;
            DropSourceNote.Text = $"Удаление исходной регистрации недоступно: {sourceBlockedReason}";
            ToolTipService.SetToolTip(DropSourceCheck, sourceBlockedReason);
        }

        if (targets.Count == 0)
        {
            IsPrimaryButtonEnabled = false;
            ShowStatus(
                "Нет подходящих подключённых серверов для переноса. Подключите целевой сервер с совпадающей версией платформы и повторите попытку.",
                InfoBarSeverity.Warning);
        }
        else if (targets.Count == 1
            && targets[0].Server.Profile.Id == source.Profile.Id
            && ServerScopeFilterViewModel.UuidEquals(targets[0].Cluster.Uuid, source.Cluster.Uuid))
        {
            ShowStatus(
                "Подключён только исходный кластер. Для переноса на другой сервер подключите его в разделе «Информационные базы» (или укажите новое имя для регистрации в том же кластере).",
                InfoBarSeverity.Informational);
        }

        Closed += (_, _) => DatabasePasswordBox.Password = string.Empty;
    }

    private async void Primary_Click(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        if (busy || finishedWithNotice) return;

        if (TargetComboBox.SelectedItem is not InfobaseMigrationTarget target)
        {
            ShowStatus("Выберите целевой сервер и кластер.", InfoBarSeverity.Warning);
            return;
        }

        var options = new OneCEmptyInfobaseOptions
        {
            Name = NameBox.Text.Trim(),
            Description = DescriptionBox.Text,
            Dbms = (DbmsBox.SelectedItem as InfobaseOption)?.Value ?? string.Empty,
            DbServer = DbServerBox.Text.Trim(),
            DbName = DbNameBox.Text.Trim(),
            DbUser = DbUserBox.Text.Trim(),
            Locale = (LocaleBox.SelectedItem as InfobaseOption)?.Value ?? "ru_RU",
            DateOffset = int.TryParse(DateOffsetBox.SelectedItem as string, out var offset) ? offset : 0,
            SecurityLevel = int.TryParse((SecurityBox.SelectedItem as InfobaseOption)?.Value, out var sec) ? sec : 0,
            CreateDatabase = false,
            ScheduledJobsDeny = ScheduledJobsDenyCheck.IsChecked == true,
            LicenseDistribution = LicenseDistributionCheck.IsChecked == true
        };

        try
        {
            options.Validate();
        }
        catch (ArgumentException ex)
        {
            ShowStatus(ex.Message, InfoBarSeverity.Warning);
            return;
        }

        if (InfobasesPageViewModel.IsSameClusterAndName(source, target.Server.Profile.Id, target.Cluster.Uuid, options.Name))
        {
            ShowStatus("Нельзя перенести базу в тот же кластер под тем же именем. Выберите другой кластер или измените имя.", InfoBarSeverity.Warning);
            return;
        }

        var dropSource = DropSourceCheck.IsChecked == true && DropSourceCheck.IsEnabled;
        var databasePassword = DatabasePasswordBox.Password;
        if (databasePassword.Any(char.IsControl))
        {
            ShowStatus("Пароль СУБД не должен содержать управляющие символы.", InfoBarSeverity.Warning);
            return;
        }

        var deferral = args.GetDeferral();
        SetBusy(true);
        StatusInfoBar.IsOpen = false;
        try
        {
            var result = await owner.MigrateInfobaseAsync(
                source,
                target.Server.Profile,
                target.Cluster,
                options,
                databasePassword,
                dropSource);
            Result = result;
            TargetConnectionId = target.Server.Profile.Id;

            if (result.Created && !result.IsWarning)
            {
                DatabasePasswordBox.Password = string.Empty;
                args.Cancel = false;
                return;
            }

            if (result.Created || result.ResultUncertain)
            {
                finishedWithNotice = true;
                DatabasePasswordBox.Password = string.Empty;
                ShowStatus(result.Message, result.IsWarning ? InfoBarSeverity.Warning : InfoBarSeverity.Error);
                return;
            }

            ShowStatus(result.Message, InfoBarSeverity.Error);
        }
        finally
        {
            SetBusy(false);
            deferral.Complete();
        }
    }

    private void SetBusy(bool value)
    {
        busy = value;
        FormHost.IsEnabled = !value && !finishedWithNotice;
        IsPrimaryButtonEnabled = !value && !finishedWithNotice && targets.Count > 0;
        CloseButtonText = value
            ? string.Empty
            : finishedWithNotice ? "Закрыть и обновить список" : "Отмена";
        Progress.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowStatus(string message, InfoBarSeverity severity)
    {
        StatusInfoBar.Severity = severity;
        StatusInfoBar.Message = message;
        StatusInfoBar.IsOpen = !string.IsNullOrWhiteSpace(message);
        FormScroll.ChangeView(null, 0, null);
    }

    private void Dialog_Closing(ContentDialog sender, ContentDialogClosingEventArgs args)
        => args.Cancel = busy;
}
