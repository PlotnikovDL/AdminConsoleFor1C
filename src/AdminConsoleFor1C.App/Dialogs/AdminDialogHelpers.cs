using AdminConsoleFor1C.App.ViewModels;
using AdminConsoleFor1C.Core.Administration;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AdminConsoleFor1C.App.Dialogs;

internal static class AdminDialogHelpers
{
    public static readonly IReadOnlyList<string> TerminationReasonPresets =
    [
        "Сеанс завершён администратором.",
        "Выполняется обновление информационной базы.",
        "Плановая перезагрузка сервера 1С.",
        "Превышено время ожидания / зависший сеанс.",
        "Завершение по запросу пользователя."
    ];

    public static ElementTheme ResolveTheme(XamlRoot? xamlRoot)
        => xamlRoot?.Content is FrameworkElement root ? root.RequestedTheme : ElementTheme.Default;

    public static void ApplyTheme(ContentDialog dialog, XamlRoot? xamlRoot)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        dialog.RequestedTheme = ResolveTheme(xamlRoot);
    }

    public static async Task<OneCInfobaseCredentials?> PromptInfobaseCredentialsAsync(
        XamlRoot xamlRoot,
        string infobaseName,
        string? initialUserName = null)
    {
        var userBox = new TextBox
        {
            Header = "Администратор информационной базы",
            Text = initialUserName ?? string.Empty,
            PlaceholderText = "Имя пользователя 1С"
        };
        var passwordBox = new PasswordBox
        {
            Header = "Пароль"
        };
        var note = new TextBlock
        {
            Text = "Учётные данные хранятся только в памяти до закрытия приложения и не записываются в server-connections.json.",
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["AdminConsoleDetailLabelTextBlockStyle"]
        };

        var panel = new StackPanel { Spacing = 12, MinWidth = 360 };
        panel.Children.Add(new TextBlock { Text = $"База: {infobaseName}", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(userBox);
        panel.Children.Add(passwordBox);
        panel.Children.Add(note);

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            RequestedTheme = ResolveTheme(xamlRoot),
            Title = "Вход в информационную базу",
            Content = panel,
            PrimaryButtonText = "Применить",
            CloseButtonText = "Отмена",
            DefaultButton = ContentDialogButton.Primary
        };

        var result = await dialog.ShowAsync();
        var password = passwordBox.Password;
        passwordBox.Password = string.Empty;
        if (result != ContentDialogResult.Primary || string.IsNullOrWhiteSpace(userBox.Text))
            return null;

        return new OneCInfobaseCredentials(userBox.Text.Trim(), password);
    }

    public static async Task<string?> ConfirmTerminateSessionsAsync(
        XamlRoot xamlRoot,
        IReadOnlyList<ServerSessionRow> rows,
        string? initialReason = null)
    {
        var designerCount = rows.Count(static r => r.IsDesigner);
        var backgroundCount = rows.Count(static r => r.IsBackgroundJob);

        var reasonBox = new TextBox
        {
            Header = "Сообщение пользователям",
            Text = string.IsNullOrWhiteSpace(initialReason) ? TerminationReasonPresets[0] : initialReason,
            TextWrapping = TextWrapping.Wrap
        };
        var presetBox = new ComboBox
        {
            Header = "Быстрый выбор причины",
            ItemsSource = TerminationReasonPresets,
            PlaceholderText = "Выберите шаблон сообщения",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        presetBox.SelectionChanged += (_, _) =>
        {
            if (presetBox.SelectedItem is string preset)
                reasonBox.Text = preset;
        };

        var content = new StackPanel { Spacing = 14, MaxWidth = 540, MinWidth = 420 };
        content.Children.Add(new TextBlock
        {
            Text = $"Будут завершены выбранные сеансы: {rows.Count}. Несохранённые данные пользователей могут быть потеряны.",
            TextWrapping = TextWrapping.Wrap
        });

        if (designerCount > 0 || backgroundCount > 0)
        {
            var warningParts = new List<string>();
            if (designerCount > 0)
                warningParts.Add($"Конфигуратор (Designer): {designerCount} - возможна потеря несохранённых изменений конфигурации.");
            if (backgroundCount > 0)
                warningParts.Add($"Фоновые задания (BackgroundJob): {backgroundCount} - будет прервана выполняемая регламентная операция.");
            content.Children.Add(new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = InfoBarSeverity.Warning,
                Title = "Выбраны чувствительные сеансы",
                Message = string.Join("\n", warningParts)
            });
        }

        content.Children.Add(new ScrollViewer
        {
            MaxHeight = 200,
            Content = new TextBlock
            {
                Text = string.Join("\n", rows.Select(static r => r.ConfirmationText)),
                TextWrapping = TextWrapping.Wrap
            }
        });
        content.Children.Add(presetBox);
        content.Children.Add(reasonBox);

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            RequestedTheme = ResolveTheme(xamlRoot),
            Title = "Завершить выбранные сеансы?",
            Content = content,
            PrimaryButtonText = "Завершить",
            CloseButtonText = "Отмена",
            DefaultButton = ContentDialogButton.Close
        };

        return await dialog.ShowAsync() == ContentDialogResult.Primary
            ? reasonBox.Text
            : null;
    }

    public static async Task<bool> ConfirmActionAsync(
        XamlRoot xamlRoot,
        string title,
        string message,
        string primaryButtonText)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            RequestedTheme = ResolveTheme(xamlRoot),
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 480 },
            PrimaryButtonText = primaryButtonText,
            CloseButtonText = "Отмена",
            DefaultButton = ContentDialogButton.Close
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    // WinUI.TableView 1.4.1 omits non-TableViewBoundColumn columns (including TableViewTemplateColumn)
    // in its built-in GetCellsContent, so copy explicitly via each column's GetClipboardContent().
    public static void HandleTableViewCopy(
        WinUI.TableView.TableView table,
        WinUI.TableView.TableViewCopyToClipboardEventArgs e)
    {
        if (CopyTableViewSelection(table, e.IncludeHeaders))
            e.Handled = true;
    }

    public static bool CopyTableViewSelection(WinUI.TableView.TableView table, bool includeHeaders)
    {
        var rowIndices = table.SelectedRanges
            .SelectMany(static range => Enumerable.Range(range.FirstIndex, (int)range.Length))
            .Distinct()
            .Where(i => i >= 0 && i < table.Items.Count)
            .OrderBy(static i => i)
            .ToArray();
        if (rowIndices.Length == 0 && table.SelectedItem is not null)
        {
            var index = table.Items.IndexOf(table.SelectedItem);
            if (index >= 0) rowIndices = [index];
        }
        if (rowIndices.Length == 0) return false;

        var columns = table.Columns.VisibleColumns.ToArray();
        if (columns.Length == 0) return false;

        var lines = new List<string>(rowIndices.Length + (includeHeaders ? 1 : 0));
        if (includeHeaders)
            lines.Add(string.Join('\t', columns.Select(static c => SanitizeClipboardCell(c.Header))));

        foreach (var rowIndex in rowIndices)
        {
            var item = table.Items[rowIndex];
            lines.Add(string.Join('\t', columns.Select(c =>
                c.ClipboardContentBinding is null ? string.Empty : SanitizeClipboardCell(c.GetClipboardContent(item)))));
        }

        var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
        package.SetText(string.Join("\r\n", lines));
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        return true;
    }

    private static string SanitizeClipboardCell(object? value)
        => value?.ToString()?.Replace('\t', ' ').Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ') ?? string.Empty;
}
