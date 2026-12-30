using System.Diagnostics;
using System.Runtime.InteropServices;
using AdminConsoleFor1C.App.ViewModels;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using AdminConsoleFor1C.Core.Settings;
using FluentIcons.Common;
using FluentIcons.WinUI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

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

    private static bool installUpdateDialogOpen;

    public static bool HasOpenContentDialog(XamlRoot? xamlRoot)
    {
        if (xamlRoot is null)
            return false;
        return VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot)
            .Any(static popup => popup.Child is ContentDialog);
    }

    public static async Task<bool> TryConfirmAndInstallUpdateAsync(
        XamlRoot? xamlRoot,
        AppUpdateCoordinator coordinator,
        bool automaticPrompt)
    {
        if (xamlRoot is null || coordinator.PreparedUpdate is not { } prepared || coordinator.IsBusy)
            return false;

        // Avoid throwing COMException or interrupting the user if another ContentDialog is open.
        if (installUpdateDialogOpen || HasOpenContentDialog(xamlRoot))
            return false;

        installUpdateDialogOpen = true;
        try
        {
            var version = ReleaseVersionParser.FormatShort(prepared.Release.Version);
            var details = prepared.InstallKind == AppInstallKind.Installer
                ? $"Обновление {version} загружено и проверено по SHA-256.\n\nПриложение закроется, запустится установщик Windows (может потребоваться подтверждение UAC), после чего консоль откроется снова.\n\nНастройки, подключения и пароли сохранятся."
                : $"Обновление {version} загружено и проверено по SHA-256.\n\nПриложение закроется, обновит файлы в каталоге «{prepared.TargetDirectory}» и запустится снова. При ошибке прежние файлы будут восстановлены автоматически.\n\nНастройки, подключения и пароли сохранятся.";

            var dialog = new ContentDialog
            {
                XamlRoot = xamlRoot,
                RequestedTheme = ResolveTheme(xamlRoot),
                Title = $"Установить обновление {version}?",
                Content = new TextBlock { Text = details, TextWrapping = TextWrapping.Wrap, MaxWidth = 480 },
                PrimaryButtonText = "Установить и перезапустить",
                CloseButtonText = automaticPrompt ? "Позже" : "Отмена",
                DefaultButton = ContentDialogButton.Primary
            };

            ContentDialogResult result;
            try
            {
                result = await dialog.ShowAsync();
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException)
            {
                App.Logger.Warning("AppUpdate", $"Failed to display update confirmation dialog: {ex.Message}");
                return false;
            }

            if (result != ContentDialogResult.Primary)
                return false;
        }
        finally
        {
            installUpdateDialogOpen = false;
        }

        var launchResult = await coordinator.LaunchPreparedUpdateAsync(relaunch: true);
        if (launchResult.Status == AppUpdateLaunchStatus.Launched)
        {
            App.RequestShutdown();
            return true;
        }

        return false;
    }

    public static bool TryOpenHttpsUrl(string? url, out string? errorMessage)
    {
        errorMessage = null;
        if (string.IsNullOrWhiteSpace(url)
            || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            errorMessage = "Некорректная ссылка для открытия.";
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo { FileName = uri.AbsoluteUri, UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = $"Не удалось открыть ссылку: {ex.Message}";
            return false;
        }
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

    public static async Task<bool> ConfirmRemoveServerConnectionAsync(
        XamlRoot xamlRoot,
        ServerConnectionItemViewModel target,
        Func<Guid, Task> removeByIdAsync)
    {
        ArgumentNullException.ThrowIfNull(xamlRoot);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(removeByIdAsync);

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            RequestedTheme = ResolveTheme(xamlRoot),
            Title = "Удалить подключение?",
            Content = $"{target.Name}\n{target.AddressText}\n\nБудет удалена только запись в этой консоли."
                + (target.LocalService is null ? string.Empty : " Локальная служба продолжит отображаться автоматически."),
            PrimaryButtonText = "Удалить подключение",
            CloseButtonText = "Отмена",
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return false;

        await removeByIdAsync(target.Profile.Id);
        return true;
    }

    public static void PopulateServerConnectionMenu(
        MenuFlyout flyout,
        IReadOnlyList<ServerConnectionItemViewModel> connections,
        ServerConnectionItemViewModel? selectedServer,
        bool canEdit,
        Func<Task> refreshAllAsync,
        Func<OneCServerConnectionProfile?, Task> editServerAsync,
        Func<ServerConnectionItemViewModel, Task> removeServerAsync,
        Action<string?> navigateToServices)
    {
        ArgumentNullException.ThrowIfNull(flyout);
        PopulateServerConnectionMenuItems(
            flyout.Items, connections, selectedServer, canEdit,
            refreshAllAsync, editServerAsync, removeServerAsync, navigateToServices);
    }

    public static void PopulateServerConnectionMenuItems(
        IList<MenuFlyoutItemBase> items,
        IReadOnlyList<ServerConnectionItemViewModel> connections,
        ServerConnectionItemViewModel? selectedServer,
        bool canEdit,
        Func<Task> refreshAllAsync,
        Func<OneCServerConnectionProfile?, Task> editServerAsync,
        Func<ServerConnectionItemViewModel, Task> removeServerAsync,
        Action<string?> navigateToServices)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(connections);
        ArgumentNullException.ThrowIfNull(refreshAllAsync);
        ArgumentNullException.ThrowIfNull(editServerAsync);
        ArgumentNullException.ThrowIfNull(removeServerAsync);
        ArgumentNullException.ThrowIfNull(navigateToServices);

        items.Clear();

        var refreshAllItem = new MenuFlyoutItem
        {
            Text = "Обновить все серверы",
            Icon = new FluentIcon { Icon = Icon.ArrowClockwise, IconSize = IconSize.Size16 },
            IsEnabled = canEdit
        };
        refreshAllItem.Click += async (_, _) => await refreshAllAsync();
        items.Add(refreshAllItem);

        var addServerItem = new MenuFlyoutItem
        {
            Text = "Добавить сервер…",
            Icon = new FluentIcon { Icon = Icon.Add, IconSize = IconSize.Size16 },
            IsEnabled = canEdit
        };
        addServerItem.Click += async (_, _) => await editServerAsync(null);
        items.Add(addServerItem);

        items.Add(new MenuFlyoutSeparator());

        if (selectedServer is not null)
        {
            var editSelectedItem = new MenuFlyoutItem
            {
                Text = $"Изменить «{selectedServer.Name}»…",
                Icon = new FluentIcon { Icon = Icon.Edit, IconSize = IconSize.Size16 },
                IsEnabled = canEdit
            };
            editSelectedItem.Click += async (_, _) => await editServerAsync(selectedServer.Profile);
            items.Add(editSelectedItem);

            if (!selectedServer.IsDiscovered)
            {
                var removeSelectedItem = new MenuFlyoutItem
                {
                    Text = $"Удалить «{selectedServer.Name}»…",
                    Icon = new FluentIcon { Icon = Icon.Delete, IconSize = IconSize.Size16 },
                    IsEnabled = canEdit
                };
                removeSelectedItem.Click += async (_, _) => await removeServerAsync(selectedServer);
                items.Add(removeSelectedItem);
            }

            if (selectedServer.LocalService is { } localService)
            {
                var openServiceItem = new MenuFlyoutItem
                {
                    Text = "Перейти к службе Windows…",
                    Icon = new FluentIcon { Icon = Icon.Server, IconSize = IconSize.Size16 }
                };
                openServiceItem.Click += (_, _) => navigateToServices(localService.Name);
                items.Add(openServiceItem);
            }

            return;
        }

        var savedConnections = ServerConnectionPresentation.OrderForDisplay(
                connections.Where(static c => !c.IsDiscovered),
                static c => c.Profile,
                static c => c.LocalService is not null,
                Environment.MachineName)
            .OrderBy(static c => string.IsNullOrWhiteSpace(c.Error) ? 1 : 0)
            .ToArray();

        if (savedConnections.Length == 1)
        {
            var saved = savedConnections[0];
            var editSavedItem = new MenuFlyoutItem
            {
                Text = $"Изменить «{saved.Name}»…",
                Icon = new FluentIcon { Icon = Icon.Edit, IconSize = IconSize.Size16 },
                IsEnabled = canEdit
            };
            editSavedItem.Click += async (_, _) => await editServerAsync(saved.Profile);
            items.Add(editSavedItem);

            var removeSavedItem = new MenuFlyoutItem
            {
                Text = $"Удалить «{saved.Name}»…",
                Icon = new FluentIcon { Icon = Icon.Delete, IconSize = IconSize.Size16 },
                IsEnabled = canEdit
            };
            removeSavedItem.Click += async (_, _) => await removeServerAsync(saved);
            items.Add(removeSavedItem);
        }
        else if (savedConnections.Length > 1)
        {
            var editSubMenu = new MenuFlyoutSubItem
            {
                Text = "Изменить сохранённый сервер",
                Icon = new FluentIcon { Icon = Icon.Edit, IconSize = IconSize.Size16 },
                IsEnabled = canEdit
            };
            var removeSubMenu = new MenuFlyoutSubItem
            {
                Text = "Удалить сохранённый сервер",
                Icon = new FluentIcon { Icon = Icon.Delete, IconSize = IconSize.Size16 },
                IsEnabled = canEdit
            };

            foreach (var saved in savedConnections)
            {
                var target = saved;
                var label = string.IsNullOrWhiteSpace(target.Error)
                    ? target.Name
                    : $"{target.Name} · ошибка подключения";

                var editItem = new MenuFlyoutItem { Text = label, IsEnabled = canEdit };
                editItem.Click += async (_, _) => await editServerAsync(target.Profile);
                editSubMenu.Items.Add(editItem);

                var removeItem = new MenuFlyoutItem { Text = label, IsEnabled = canEdit };
                removeItem.Click += async (_, _) => await removeServerAsync(target);
                removeSubMenu.Items.Add(removeItem);
            }

            items.Add(editSubMenu);
            items.Add(removeSubMenu);
        }

        if (connections.Any(static c => c.LocalService is not null))
        {
            if (savedConnections.Length > 0)
                items.Add(new MenuFlyoutSeparator());

            var manageServicesItem = new MenuFlyoutItem
            {
                Text = "Управление локальными службами…",
                Icon = new FluentIcon { Icon = Icon.Server, IconSize = IconSize.Size16 }
            };
            manageServicesItem.Click += (_, _) => navigateToServices(null);
            items.Add(manageServicesItem);
        }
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
            lines.Add(FormatClipboardRow(columns, item));
        }

        return CopyText(string.Join("\r\n", lines));
    }

    public static bool CopyTableViewItem(WinUI.TableView.TableView table, object item, bool includeHeaders = false)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(item);

        var columns = table.Columns.VisibleColumns.ToArray();
        if (columns.Length == 0) return false;

        var lines = new List<string>(includeHeaders ? 2 : 1);
        if (includeHeaders)
            lines.Add(string.Join('\t', columns.Select(static c => SanitizeClipboardCell(c.Header))));
        lines.Add(FormatClipboardRow(columns, item));
        return CopyText(string.Join("\r\n", lines));
    }

    public static bool CopyText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
            return true;
        }
        catch (COMException ex)
        {
            App.Logger.Warning("Clipboard", $"Failed to copy text to clipboard: {ex.Message}");
            return false;
        }
    }

    private static string FormatClipboardRow(WinUI.TableView.TableViewColumn[] columns, object item)
        => string.Join('\t', columns.Select(c =>
            c.ClipboardContentBinding is null ? string.Empty : SanitizeClipboardCell(c.GetClipboardContent(item))));

    private static string SanitizeClipboardCell(object? value)
        => value?.ToString()?.Replace('\t', ' ').Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ') ?? string.Empty;
}
