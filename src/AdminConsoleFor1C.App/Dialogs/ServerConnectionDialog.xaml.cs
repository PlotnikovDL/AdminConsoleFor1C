using AdminConsoleFor1C.App.ViewModels;
using AdminConsoleFor1C.Application.Services;
using AdminConsoleFor1C.Core.Administration;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace AdminConsoleFor1C.App.Dialogs;

public sealed partial class ServerConnectionDialog : ContentDialog, IDisposable
{
    private readonly ServerConnectionRegistry registry;
    private readonly ServerConnectionEditorViewModel viewModel;
    private readonly CancellationTokenSource lifetimeCts = new();
    private CancellationTokenSource? testCts;
    private int disposed;
    private bool isPickingFolder;

    public bool Saved { get; private set; }
    public Guid? SavedConnectionId { get; private set; }

    public ServerConnectionDialog(ServerConnectionRegistry registry, XamlRoot root, OneCServerConnectionProfile? profile = null)
    {
        this.registry = registry ?? throw new ArgumentNullException(nameof(registry));
        viewModel = App.CreateConnectionEditorViewModel(profile);
        InitializeComponent();
        XamlRoot = root;
        AdminDialogHelpers.ApplyTheme(this, root);
        DataContext = viewModel;
        DialogRoot.Width = Math.Max(320, Math.Min(540, root.Size.Width - 100));
        DialogRoot.MaxHeight = Math.Max(320, Math.Min(820, root.Size.Height - 220));
        Resources["ContentDialogMaxHeight"] = Math.Max(480, Math.Min(960, root.Size.Height - 80));

        if (profile is not null)
        {
            var clusterHasPersisted = registry.HasPersistedPassword(profile.Id, OneCCredentialKind.ClusterAdmin);
            var clusterPassword = registry.GetPassword(profile.Id, OneCCredentialKind.ClusterAdmin);
            ClusterPassword.Password = clusterPassword ?? string.Empty;
            viewModel.RememberClusterPassword = clusterHasPersisted && clusterPassword is { Length: > 0 };

            var infobaseHasPersisted = registry.HasPersistedPassword(profile.Id, OneCCredentialKind.InfobaseAdmin);
            var infobasePassword = registry.GetPassword(profile.Id, OneCCredentialKind.InfobaseAdmin);
            InfobasePassword.Password = infobasePassword ?? string.Empty;
            viewModel.RememberInfobasePassword = infobaseHasPersisted && infobasePassword is { Length: > 0 };

            if ((clusterHasPersisted && clusterPassword is null) || (infobaseHasPersisted && infobasePassword is null))
                viewModel.DiscoveryMessage = "Не удалось расшифровать сохранённый пароль. При необходимости введите его заново.";
            if (!string.IsNullOrWhiteSpace(profile.InfobaseUser)
                || InfobasePassword.Password.Length > 0
                || profile.RasMode != OneCRasConnectionMode.LocalManaged)
            {
                AdvancedConnectionExpander.IsExpanded = true;
            }
        }

        Loaded += async (_, _) => await viewModel.LoadAsync(lifetimeCts.Token);
        Closed += OnClosed;
    }

    private void OnClosed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        Dispose();
        ClusterPassword.Password = string.Empty;
        InfobasePassword.Password = string.Empty;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        CancelPendingTest();
        lifetimeCts.Cancel();
        lifetimeCts.Dispose();
    }

    private void Dialog_Closing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        if (viewModel.IsSaving)
            args.Cancel = true;
    }

    private async void BrowsePlatform_Click(object sender, RoutedEventArgs e)
    {
        if (isPickingFolder) return;
        isPickingFolder = true;
        try
        {
            var windowId = XamlRoot?.ContentIslandEnvironment?.AppWindowId ?? App.MainWindowId;
            var picker = new FolderPicker(windowId)
            {
                CommitButtonText = "Выбрать каталог",
                SuggestedStartLocation = PickerLocationId.ComputerFolder
            };
            var result = await picker.PickSingleFolderAsync();
            if (result is not null && !string.IsNullOrWhiteSpace(result.Path))
                viewModel.PlatformDirectory = result.Path;
        }
        catch (Exception ex)
        {
            viewModel.Error = "Не удалось открыть выбор папки: " + ex.Message;
        }
        finally
        {
            isPickingFolder = false;
        }
    }

    private async void TestConnection_Click(object sender, RoutedEventArgs e)
    {
        CancelPendingTest();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(lifetimeCts.Token);
        testCts = cts;
        try
        {
            await viewModel.TestConnectionAsync(ClusterPassword.Password, cts.Token);
        }
        finally
        {
            if (ReferenceEquals(testCts, cts)) testCts = null;
            cts.Dispose();
        }
    }

    private void CancelTest_Click(object sender, RoutedEventArgs e) => CancelPendingTest();

    private void CancelPendingTest()
    {
        var cts = testCts;
        if (cts is null) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException ex) { App.Logger.Warning("ServerConnectionDialog", $"Test cancellation token already disposed: {ex.Message}"); }
    }

    private async void Save_Click(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        if (viewModel.IsSaving) return;
        CancelPendingTest();
        var deferral = args.GetDeferral();
        viewModel.IsSaving = true;
        IsPrimaryButtonEnabled = false;
        try
        {
            var profile = await viewModel.ValidateAsync(lifetimeCts.Token);
            if (profile is null)
            {
                if (string.IsNullOrWhiteSpace(viewModel.PlatformDirectory))
                    AdvancedConnectionExpander.IsExpanded = true;
                return;
            }
            var credentials = new OneCServerCredentialsInput(
                ClusterPassword.Password,
                viewModel.RememberClusterPassword,
                InfobasePassword.Password,
                viewModel.RememberInfobasePassword);
            await registry.SaveConnectionAsync(profile, credentials, lifetimeCts.Token);
            Saved = true;
            SavedConnectionId = profile.Id;
            args.Cancel = false;
        }
        catch (Exception ex)
        {
            viewModel.Error = ex.Message;
        }
        finally
        {
            viewModel.IsSaving = false;
            IsPrimaryButtonEnabled = true;
            deferral.Complete();
        }
    }
}
