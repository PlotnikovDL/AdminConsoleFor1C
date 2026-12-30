using AdminConsoleFor1C.App.ViewModels;
using AdminConsoleFor1C.Core.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AdminConsoleFor1C.App.Dialogs;

public sealed partial class ServiceRegistrationDialog : ContentDialog
{
    private readonly AgentsPageViewModel owner;
    private readonly ServiceRegistrationViewModel viewModel;
    private readonly bool isEditingRunningService;

    public ServiceRegistrationDialog(
        AgentsPageViewModel owner,
        XamlRoot root,
        string? executablePath = null,
        OneCServiceInfo? editingService = null)
    {
        this.owner = owner;
        isEditingRunningService = editingService is not null
            && string.Equals(editingService.State, "Running", StringComparison.OrdinalIgnoreCase);
        viewModel = owner.CreateRegistrationViewModel(executablePath, editingService);
        InitializeComponent();
        XamlRoot = root;
        AdminDialogHelpers.ApplyTheme(this, root);
        DataContext = viewModel;
        DialogContent.Width = Math.Max(280, Math.Min(600, root.Size.Width - 96));
        Loaded += async (_, _) =>
        {
            SyncExecutablePathText();
            await viewModel.LoadAccountsAsync();
        };
        Closed += (_, _) => ClearPasswords();
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(viewModel.AccountIndex) or nameof(viewModel.ChangeAccount))
                ClearPasswords();
            if (args.PropertyName is nameof(viewModel.ServiceKindIndex) or nameof(viewModel.ExecutablePaths))
                DispatcherQueue?.TryEnqueue(SyncExecutablePathText);
        };
    }

    private void SyncExecutablePathText()
    {
        if (ExecutablePathCombo is null) return;
        var target = viewModel.ExecutablePath;
        var match = viewModel.ExecutablePaths.FirstOrDefault(p => string.Equals(p, target, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
        {
            ExecutablePathCombo.SelectedItem = null;
            ExecutablePathCombo.SelectedItem = match;
        }
        ExecutablePathCombo.Text = target;
    }

    private async void Register_Click(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;

        var deferral = args.GetDeferral();
        try
        {
            if (viewModel.IsEditMode)
            {
                var update = viewModel.ValidateUpdate(UserPassword.Password, ConfirmPassword.Password);
                if (update is null)
                {
                    ExpandSectionForValidationError();
                    return;
                }
                viewModel.IsBusy = true;
                await owner.UpdateServiceAsync(update, UserPassword.Password, isEditingRunningService);
                args.Cancel = false;
            }
            else
            {
                var request = viewModel.Validate(UserPassword.Password, ConfirmPassword.Password);
                if (request is null)
                {
                    ExpandSectionForValidationError();
                    return;
                }
                viewModel.IsBusy = true;
                await owner.RegisterServiceAsync(request, UserPassword.Password);
                args.Cancel = false;
            }
        }
        catch (Exception exception)
        {
            viewModel.ErrorMessage = exception.Message;
        }
        finally
        {
            viewModel.IsBusy = false;
            ClearPasswords();
            deferral.Complete();
        }
    }

    private void Dialog_Closing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        args.Cancel = viewModel.IsBusy;
    }

    private void ExpandSectionForValidationError()
    {
        if (viewModel.UserAccountVisibility == Visibility.Visible)
            AccountExpander.IsExpanded = true;
        else
            AdvancedServiceExpander.IsExpanded = true;
    }

    private void ClearPasswords()
    {
        UserPassword.Password = string.Empty;
        ConfirmPassword.Password = string.Empty;
    }
}
