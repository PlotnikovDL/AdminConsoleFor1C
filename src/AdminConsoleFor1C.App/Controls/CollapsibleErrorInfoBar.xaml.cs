using FluentIcons.Common;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace AdminConsoleFor1C.App.Controls;

public sealed partial class CollapsibleErrorInfoBar : UserControl
{
    private const int CollapsedPreviewMaxLength = 150;

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(CollapsibleErrorInfoBar),
        new PropertyMetadata("Подключение", OnVisualPropertyChanged));

    public static readonly DependencyProperty MessageProperty = DependencyProperty.Register(
        nameof(Message), typeof(string), typeof(CollapsibleErrorInfoBar),
        new PropertyMetadata(string.Empty, OnMessageChanged));

    public static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register(
        nameof(IsOpen), typeof(bool), typeof(CollapsibleErrorInfoBar),
        new PropertyMetadata(false, OnIsOpenChanged));

    public static readonly DependencyProperty SeverityProperty = DependencyProperty.Register(
        nameof(Severity), typeof(InfoBarSeverity), typeof(CollapsibleErrorInfoBar),
        new PropertyMetadata(InfoBarSeverity.Error, OnVisualPropertyChanged));

    public static readonly DependencyProperty ItemCountProperty = DependencyProperty.Register(
        nameof(ItemCount), typeof(int), typeof(CollapsibleErrorInfoBar),
        new PropertyMetadata(0, OnVisualPropertyChanged));

    public static readonly DependencyProperty IsExpandedProperty = DependencyProperty.Register(
        nameof(IsExpanded), typeof(bool), typeof(CollapsibleErrorInfoBar),
        new PropertyMetadata(false, OnVisualPropertyChanged));

    public static readonly DependencyProperty MaxContentHeightProperty = DependencyProperty.Register(
        nameof(MaxContentHeight), typeof(double), typeof(CollapsibleErrorInfoBar),
        new PropertyMetadata(180d, OnVisualPropertyChanged));

    public static readonly DependencyProperty ToggleAutomationIdProperty = DependencyProperty.Register(
        nameof(ToggleAutomationId), typeof(string), typeof(CollapsibleErrorInfoBar),
        new PropertyMetadata(string.Empty, OnAutomationIdChanged));

    public static readonly DependencyProperty CopyAutomationIdProperty = DependencyProperty.Register(
        nameof(CopyAutomationId), typeof(string), typeof(CollapsibleErrorInfoBar),
        new PropertyMetadata(string.Empty, OnAutomationIdChanged));

    private string? dismissedMessage;
    private bool updatingInner;
    private int copyFeedbackVersion;

    public CollapsibleErrorInfoBar()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            ApplyAutomationIds();
            UpdatePresentation();
        };
        Unloaded += (_, _) => ResetCopyFeedback();
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string? Message
    {
        get => (string?)GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }

    public bool IsOpen
    {
        get => (bool)GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    public InfoBarSeverity Severity
    {
        get => (InfoBarSeverity)GetValue(SeverityProperty);
        set => SetValue(SeverityProperty, value);
    }

    public int ItemCount
    {
        get => (int)GetValue(ItemCountProperty);
        set => SetValue(ItemCountProperty, value);
    }

    public bool IsExpanded
    {
        get => (bool)GetValue(IsExpandedProperty);
        set => SetValue(IsExpandedProperty, value);
    }

    public double MaxContentHeight
    {
        get => (double)GetValue(MaxContentHeightProperty);
        set => SetValue(MaxContentHeightProperty, value);
    }

    public string ToggleAutomationId
    {
        get => (string)GetValue(ToggleAutomationIdProperty);
        set => SetValue(ToggleAutomationIdProperty, value);
    }

    public string CopyAutomationId
    {
        get => (string)GetValue(CopyAutomationIdProperty);
        set => SetValue(CopyAutomationIdProperty, value);
    }

    private static void OnVisualPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is CollapsibleErrorInfoBar bar) bar.UpdatePresentation();
    }

    private static void OnAutomationIdChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is CollapsibleErrorInfoBar bar) bar.ApplyAutomationIds();
    }

    private static void OnMessageChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not CollapsibleErrorInfoBar bar) return;
        var next = (e.NewValue as string)?.Trim();
        if (string.IsNullOrEmpty(next) || !string.Equals(next, bar.dismissedMessage, StringComparison.Ordinal))
        {
            bar.dismissedMessage = null;
            bar.ResetCopyFeedback();
            if (bar.IsExpanded)
                bar.IsExpanded = false;
        }
        bar.UpdatePresentation();
    }

    private static void OnIsOpenChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not CollapsibleErrorInfoBar bar) return;
        if (e.NewValue is false)
        {
            bar.dismissedMessage = null;
            if (bar.IsExpanded)
                bar.IsExpanded = false;
        }
        bar.UpdatePresentation();
    }

    private void ApplyAutomationIds()
    {
        if (ToggleExpandButton is not null && !string.IsNullOrEmpty(ToggleAutomationId))
            AutomationProperties.SetAutomationId(ToggleExpandButton, ToggleAutomationId);
        if (CopyButton is not null && !string.IsNullOrEmpty(CopyAutomationId))
            AutomationProperties.SetAutomationId(CopyButton, CopyAutomationId);
    }

    private void UpdatePresentation()
    {
        if (InnerInfoBar is null) return;

        var raw = Message?.Trim() ?? string.Empty;
        var isDismissed = !string.IsNullOrEmpty(raw) && string.Equals(raw, dismissedMessage, StringComparison.Ordinal);
        var shouldShow = IsOpen && !string.IsNullOrEmpty(raw) && !isDismissed;

        updatingInner = true;
        try
        {
            if (!shouldShow)
            {
                ResetCopyFeedback();
                InnerInfoBar.IsOpen = false;
                Visibility = Visibility.Collapsed;
                return;
            }

            Visibility = Visibility.Visible;
            InnerInfoBar.Title = Title;
            InnerInfoBar.Severity = Severity;
            ExpandedScrollViewer.MaxHeight = double.IsFinite(MaxContentHeight) && MaxContentHeight > 40 ? MaxContentHeight : 180d;

            var lines = raw
                .Split(["\r\n", "\n", "\r"], StringSplitOptions.RemoveEmptyEntries)
                .Select(static line => line.Trim())
                .Where(static line => line.Length > 0)
                .ToArray();

            var firstLine = lines.Length > 0 ? lines[0] : raw;
            var displayCount = ItemCount > 0 ? ItemCount : lines.Length;
            var isCollapsible = lines.Length > 1 || ItemCount > 1 || firstLine.Length > CollapsedPreviewMaxLength;

            if (!isCollapsible)
            {
                InnerInfoBar.Message = firstLine;
                ContentPanel.Visibility = Visibility.Collapsed;
                SummaryRow.Visibility = Visibility.Collapsed;
                ExpandedScrollViewer.Visibility = Visibility.Collapsed;
            }
            else if (IsExpanded)
            {
                InnerInfoBar.Message = displayCount > 1 ? $"Сообщений: {displayCount}" : string.Empty;
                FullMessageTextBlock.Text = raw;
                ToggleExpandButton.Content = "Свернуть";
                PreviewTextBlock.Visibility = Visibility.Collapsed;
                SummaryRow.Margin = new Thickness(0, -6, 12, 4);
                SummaryRow.Visibility = Visibility.Visible;
                ExpandedScrollViewer.Visibility = Visibility.Visible;
                ContentPanel.Visibility = Visibility.Visible;
            }
            else
            {
                InnerInfoBar.Message = displayCount > 1 ? $"Сообщений: {displayCount}" : string.Empty;
                ToggleExpandButton.Content = displayCount > 1 ? $"Показать все ({displayCount})" : "Подробнее";
                PreviewTextBlock.Text = firstLine;
                PreviewTextBlock.Visibility = Visibility.Visible;
                SummaryRow.Margin = new Thickness(0, -6, 12, 10);
                SummaryRow.Visibility = Visibility.Visible;
                ExpandedScrollViewer.Visibility = Visibility.Collapsed;
                ContentPanel.Visibility = Visibility.Visible;
            }

            InnerInfoBar.IsOpen = true;
        }
        finally
        {
            updatingInner = false;
        }
    }

    private void ToggleExpandButton_Click(object sender, RoutedEventArgs e)
        => IsExpanded = !IsExpanded;

    private async void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        var text = Message?.Trim();
        if (string.IsNullOrEmpty(text)) return;

        try
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
        }
        catch (Exception)
        {
            return;
        }

        var version = ++copyFeedbackVersion;
        CopyButtonIcon.Icon = Icon.Checkmark;
        CopyButtonText.Text = "Скопировано";
        await Task.Delay(1500);
        if (version == copyFeedbackVersion && CopyButtonText is not null && IsLoaded)
        {
            CopyButtonIcon.Icon = Icon.Copy;
            CopyButtonText.Text = "Копировать";
        }
    }

    private void ResetCopyFeedback()
    {
        copyFeedbackVersion++;
        if (CopyButtonIcon is not null)
            CopyButtonIcon.Icon = Icon.Copy;
        if (CopyButtonText is not null)
            CopyButtonText.Text = "Копировать";
    }

    private void InnerInfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (updatingInner || args.Reason != InfoBarCloseReason.CloseButton) return;
        ResetCopyFeedback();
        dismissedMessage = Message?.Trim();
        IsExpanded = false;
        Visibility = Visibility.Collapsed;
    }
}
