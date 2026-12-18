using AdminConsoleFor1C.App.ViewModels;
using AdminConsoleFor1C.Core.Administration;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AdminConsoleFor1C.App.Dialogs;

public sealed partial class EditInfobaseDialog : ContentDialog
{
    private static readonly IReadOnlyList<InfobaseOption> DbmsChoices =
    [
        new("MSSQLServer", "Microsoft SQL Server"),
        new("PostgreSQL", "PostgreSQL"),
        new("IBMDB2", "IBM DB2"),
        new("OracleDatabase", "Oracle Database")
    ];

    private static readonly IReadOnlyList<InfobaseOption> LicenseChoices =
    [
        new("allow", "Разрешена (выдаются)"),
        new("deny", "Запрещена")
    ];

    private readonly InfobasesPageViewModel owner;
    private readonly ServerInfobaseRow row;
    private readonly OneCInfobaseSummaryInfo initialDetails;
    private readonly string initialDescriptionText;
    private bool busy;

    public bool Saved { get; private set; }

    public EditInfobaseDialog(
        InfobasesPageViewModel owner,
        ServerInfobaseRow row,
        OneCInfobaseSummaryInfo details,
        XamlRoot root)
    {
        this.owner = owner ?? throw new ArgumentNullException(nameof(owner));
        this.row = row ?? throw new ArgumentNullException(nameof(row));
        initialDetails = details ?? throw new ArgumentNullException(nameof(details));

        InitializeComponent();
        XamlRoot = root;
        AdminDialogHelpers.ApplyTheme(this, root);
        DialogBody.Width = Math.Max(300, Math.Min(640, root.Size.Width - 100));

        TargetSubtitle.Text = $"{row.NameText} · {row.ServerText} · {row.ClusterDisplayText} · {row.PlatformText}";
        DbmsBox.ItemsSource = DbmsChoices;
        LicenseDistributionBox.ItemsSource = LicenseChoices;

        DescriptionBox.Text = details.Description ?? string.Empty;
        initialDescriptionText = DescriptionBox.Text;
        DbServerBox.Text = details.DbServer ?? string.Empty;
        DbNameBox.Text = details.DbName ?? string.Empty;
        DbUserBox.Text = details.DbUser ?? string.Empty;
        SecurityLevelText.Text = details.SecurityLevelText;

        DbmsBox.SelectedItem = DbmsChoices.FirstOrDefault(
            o => string.Equals(o.Value, details.Dbms, StringComparison.OrdinalIgnoreCase));
        LicenseDistributionBox.SelectedItem = LicenseChoices.FirstOrDefault(
            o => string.Equals(o.Value, details.LicenseDistribution, StringComparison.OrdinalIgnoreCase))
            ?? LicenseChoices[0];

        Closed += (_, _) =>
        {
            DatabasePasswordBox.Password = string.Empty;
            InlineAuthPassword.Password = string.Empty;
        };
    }

    private void ChangePasswordCheck_Changed(object sender, RoutedEventArgs e)
    {
        var enabled = ChangePasswordCheck.IsChecked == true;
        DatabasePasswordBox.IsEnabled = enabled;
        if (!enabled)
            DatabasePasswordBox.Password = string.Empty;
    }

    private void Auth_Click(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        InlineAuthUser.Text = owner.GetEffectiveCredentials(row)?.UserName ?? string.Empty;
        InlineAuthPassword.Password = string.Empty;
        InlineAuthPanel.Visibility = Visibility.Visible;
        AuthButton.Visibility = Visibility.Collapsed;
    }

    private void InlineAuthApply_Click(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        var user = InlineAuthUser.Text.Trim();
        var password = InlineAuthPassword.Password;
        InlineAuthPassword.Password = string.Empty;
        if (string.IsNullOrWhiteSpace(user))
        {
            ShowStatus("Укажите имя администратора информационной базы.", InfoBarSeverity.Warning);
            return;
        }
        owner.SetInfobaseCredentials(row.Profile.Id, row.Infobase.Uuid, user, password);
        InlineAuthPanel.Visibility = Visibility.Collapsed;
        ShowStatus("Учётные данные администратора ИБ обновлены. Нажмите «Сохранить».", InfoBarSeverity.Informational);
    }

    private async void Primary_Click(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        if (busy) return;

        if (InlineAuthPanel.Visibility == Visibility.Visible)
        {
            var inlineUser = InlineAuthUser.Text.Trim();
            var inlinePassword = InlineAuthPassword.Password;
            if (!string.IsNullOrWhiteSpace(inlineUser))
            {
                InlineAuthPassword.Password = string.Empty;
                owner.SetInfobaseCredentials(row.Profile.Id, row.Infobase.Uuid, inlineUser, inlinePassword);
                InlineAuthPanel.Visibility = Visibility.Collapsed;
            }
            else if (!string.IsNullOrEmpty(inlinePassword))
            {
                ShowStatus("Укажите имя администратора информационной базы.", InfoBarSeverity.Warning);
                return;
            }
        }

        var newDescription = DescriptionBox.Text;
        var oldDescription = initialDescriptionText;

        var selectedLicense = (LicenseDistributionBox.SelectedItem as InfobaseOption)?.Value;
        var oldLicense = initialDetails.LicenseDistribution?.Trim().ToLowerInvariant();
        if (oldLicense is not ("allow" or "deny"))
            oldLicense = "allow";

        var selectedDbms = (DbmsBox.SelectedItem as InfobaseOption)?.Value;
        var oldDbms = initialDetails.Dbms?.Trim();

        var newDbServer = DbServerBox.Text.Trim();
        var oldDbServer = initialDetails.DbServer?.Trim() ?? string.Empty;

        var newDbName = DbNameBox.Text.Trim();
        var oldDbName = initialDetails.DbName?.Trim() ?? string.Empty;

        var newDbUser = DbUserBox.Text.Trim();
        var oldDbUser = initialDetails.DbUser?.Trim() ?? string.Empty;

        var changePassword = ChangePasswordCheck.IsChecked == true;
        var databasePassword = changePassword ? DatabasePasswordBox.Password : null;

        var options = new OneCInfobaseUpdateOptions
        {
            Description = !string.Equals(newDescription, oldDescription, StringComparison.Ordinal) ? newDescription : null,
            LicenseDistribution = selectedLicense is not null && !string.Equals(selectedLicense, oldLicense, StringComparison.OrdinalIgnoreCase)
                ? selectedLicense
                : null,
            Dbms = selectedDbms is not null && !string.Equals(selectedDbms, oldDbms, StringComparison.OrdinalIgnoreCase)
                ? selectedDbms
                : null,
            DbServer = !string.Equals(newDbServer, oldDbServer, StringComparison.Ordinal) ? newDbServer : null,
            DbName = !string.Equals(newDbName, oldDbName, StringComparison.Ordinal) ? newDbName : null,
            DbUser = !string.Equals(newDbUser, oldDbUser, StringComparison.Ordinal) ? newDbUser : null
        };

        if (!options.HasChanges && !changePassword)
        {
            ShowStatus("Параметры не изменены.", InfoBarSeverity.Informational);
            return;
        }

        try
        {
            if (databasePassword is not null && databasePassword.Any(char.IsControl))
                throw new ArgumentException("Пароль СУБД не должен содержать управляющие символы.");
            options.Validate(hasDatabasePasswordChange: changePassword);
        }
        catch (ArgumentException ex)
        {
            ShowStatus(ex.Message, InfoBarSeverity.Warning);
            return;
        }

        var deferral = args.GetDeferral();
        SetBusy(true);
        StatusInfoBar.IsOpen = false;
        AuthButton.Visibility = Visibility.Collapsed;
        try
        {
            var ok = await owner.UpdateInfobaseAsync(
                row,
                options,
                $"Параметры базы «{row.NameText}» обновлены.",
                databasePassword: databasePassword,
                suppressErrorMessage: true);
            if (ok)
            {
                DatabasePasswordBox.Password = string.Empty;
                Saved = true;
                args.Cancel = false;
                return;
            }

            var error = owner.LastActionError ?? "Не удалось обновить параметры информационной базы.";
            ShowStatus(error, InfoBarSeverity.Error, InfobasesPageViewModel.LooksLikeAuthError(error));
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
        FormHost.IsEnabled = !value;
        IsPrimaryButtonEnabled = !value;
        CloseButtonText = value ? string.Empty : "Отмена";
        Progress.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowStatus(string message, InfoBarSeverity severity, bool showAuth = false)
    {
        StatusInfoBar.Severity = severity;
        StatusInfoBar.Message = message;
        StatusInfoBar.IsOpen = !string.IsNullOrWhiteSpace(message);
        AuthButton.Visibility = showAuth ? Visibility.Visible : Visibility.Collapsed;
        FormScroll.ChangeView(null, 0, null);
    }

    private void Dialog_Closing(ContentDialog sender, ContentDialogClosingEventArgs args)
        => args.Cancel = busy;
}
