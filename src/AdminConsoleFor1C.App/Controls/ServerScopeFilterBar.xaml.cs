using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace AdminConsoleFor1C.App.Controls;

public sealed partial class ServerScopeFilterBar : UserControl
{
    public static readonly DependencyProperty ClusterAutomationIdProperty = DependencyProperty.Register(
        nameof(ClusterAutomationId), typeof(string), typeof(ServerScopeFilterBar),
        new PropertyMetadata(string.Empty, OnAutomationIdChanged));

    public static readonly DependencyProperty InfobaseAutomationIdProperty = DependencyProperty.Register(
        nameof(InfobaseAutomationId), typeof(string), typeof(ServerScopeFilterBar),
        new PropertyMetadata(string.Empty, OnAutomationIdChanged));

    public static readonly DependencyProperty SearchAutomationIdProperty = DependencyProperty.Register(
        nameof(SearchAutomationId), typeof(string), typeof(ServerScopeFilterBar),
        new PropertyMetadata(string.Empty, OnAutomationIdChanged));

    private int? filterColumns;

    public ServerScopeFilterBar()
    {
        InitializeComponent();
        SizeChanged += (_, e) => UpdateLayout(e.NewSize.Width);
        Loaded += (_, _) =>
        {
            ApplyAutomationIds();
            UpdateLayout(ActualWidth);
        };
    }

    public string ClusterAutomationId
    {
        get => (string)GetValue(ClusterAutomationIdProperty);
        set => SetValue(ClusterAutomationIdProperty, value);
    }

    public string InfobaseAutomationId
    {
        get => (string)GetValue(InfobaseAutomationIdProperty);
        set => SetValue(InfobaseAutomationIdProperty, value);
    }

    public string SearchAutomationId
    {
        get => (string)GetValue(SearchAutomationIdProperty);
        set => SetValue(SearchAutomationIdProperty, value);
    }

    public bool FocusSearch()
    {
        if (SearchFilter is null || !SearchFilter.IsEnabled) return false;
        var focused = SearchFilter.Focus(FocusState.Keyboard);
        SearchFilter.SelectAll();
        return focused;
    }

    public bool TryClearSearch()
    {
        if (SearchFilter is null || string.IsNullOrEmpty(SearchFilter.Text)) return false;
        SearchFilter.Text = string.Empty;
        return true;
    }

    private static void OnAutomationIdChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ServerScopeFilterBar bar) bar.ApplyAutomationIds();
    }

    private void ApplyAutomationIds()
    {
        if (ClusterFilter is null || InfobaseFilter is null || SearchFilter is null) return;
        if (!string.IsNullOrEmpty(ClusterAutomationId))
            AutomationProperties.SetAutomationId(ClusterFilter, ClusterAutomationId);
        if (!string.IsNullOrEmpty(InfobaseAutomationId))
            AutomationProperties.SetAutomationId(InfobaseFilter, InfobaseAutomationId);
        if (!string.IsNullOrEmpty(SearchAutomationId))
            AutomationProperties.SetAutomationId(SearchFilter, SearchAutomationId);
    }

    private void UpdateLayout(double containerWidth)
    {
        if (FiltersGrid is null || containerWidth <= 0) return;
        var width = Math.Max(0, Math.Min(1320, containerWidth - 20));
        FiltersGrid.Width = width;
        var columns = width < 560 ? 1 : width < 900 ? 2 : 4;
        if (filterColumns == columns) return;
        filterColumns = columns;
        FiltersGrid.ColumnDefinitions[3].Width = columns == 4
            ? new GridLength(1.6, GridUnitType.Star)
            : new GridLength(1, GridUnitType.Star);
        FiltersGrid.RowDefinitions.Clear();
        for (var i = 0; i < 4 / columns; i++)
            FiltersGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        FrameworkElement[] filters = [ServerFilter, ClusterFilter, InfobaseFilter, SearchFilter];
        for (var i = 0; i < filters.Length; i++)
        {
            Grid.SetColumn(filters[i], i % columns * (4 / columns));
            Grid.SetColumnSpan(filters[i], 4 / columns);
            Grid.SetRow(filters[i], i / columns);
        }
    }
}
