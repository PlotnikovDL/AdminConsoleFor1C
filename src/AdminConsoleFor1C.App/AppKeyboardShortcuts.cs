using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI.Core;

namespace AdminConsoleFor1C.App;

internal interface ISectionShortcutHandler
{
    bool TryRefresh();
    bool TryFocusSearch();
    bool TryHandleEscape();
    bool TryHandleDelete();
    bool TryHandleCopy(bool includeHeaders);
}

internal static class AppKeyboardShortcuts
{
    public static bool IsKeyDown(VirtualKey key)
        => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    public static bool IsTextInputFocused(XamlRoot? xamlRoot)
    {
        if (xamlRoot is null) return false;
        var focused = FocusManager.GetFocusedElement(xamlRoot);
        return IsTextInputElement(focused);
    }

    public static bool IsTextInputElement(object? element)
    {
        if (element is TextBox or PasswordBox or RichEditBox or AutoSuggestBox or NumberBox)
            return true;
        if (element is ComboBox { IsEditable: true })
            return true;
        if (element is DependencyObject dep)
        {
            var current = VisualTreeHelper.GetParent(dep);
            var depth = 0;
            while (current is not null && depth < 8)
            {
                if (current is TextBox or PasswordBox or RichEditBox or AutoSuggestBox or NumberBox or ComboBox { IsEditable: true })
                    return true;
                current = VisualTreeHelper.GetParent(current);
                depth++;
            }
        }
        return false;
    }

    public static bool HasActiveTextSelection(XamlRoot? xamlRoot, object? originalSource = null)
    {
        if (HasSelectedText(originalSource)) return true;
        if (xamlRoot is null) return false;
        return HasSelectedText(FocusManager.GetFocusedElement(xamlRoot));
    }

    private static bool HasSelectedText(object? element)
        => element is TextBlock { SelectedText.Length: > 0 }
            or RichTextBlock { SelectedText.Length: > 0 };

    public static bool HasOpenModalDialog(XamlRoot? xamlRoot)
    {
        if (xamlRoot is null) return false;
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot))
        {
            if (popup.Child is ContentDialog)
                return true;
        }
        return false;
    }

    public static bool HasOpenInteractivePopup(XamlRoot? xamlRoot)
    {
        if (xamlRoot is null) return false;
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot))
        {
            if (!popup.IsOpen || popup.Child is null) continue;
            if (popup.Child is ToolTip) continue;
            return true;
        }
        return false;
    }

    public static bool TryDispatch(XamlRoot? xamlRoot, ISectionShortcutHandler handler, KeyRoutedEventArgs e)
    {
        if (e.Handled || xamlRoot is null || HasOpenModalDialog(xamlRoot))
            return false;

        var ctrl = IsKeyDown(VirtualKey.Control);
        var alt = IsKeyDown(VirtualKey.Menu);
        var shift = IsKeyDown(VirtualKey.Shift);
        var win = IsKeyDown(VirtualKey.LeftWindows) || IsKeyDown(VirtualKey.RightWindows);
        if (win || alt) return false;

        if (e.Key == VirtualKey.F5 && !ctrl && !shift)
        {
            if (HasOpenInteractivePopup(xamlRoot))
                return false;
            return handler.TryRefresh();
        }

        if (e.Key == VirtualKey.F && ctrl && !shift)
        {
            if (HasOpenInteractivePopup(xamlRoot))
                return false;
            return handler.TryFocusSearch();
        }

        if (e.Key == VirtualKey.Escape && !ctrl && !shift)
        {
            if (HasOpenInteractivePopup(xamlRoot))
                return false;
            return handler.TryHandleEscape();
        }

        if (e.Key == VirtualKey.Delete && !ctrl && !shift)
        {
            if (HasOpenInteractivePopup(xamlRoot) || IsTextInputFocused(xamlRoot))
                return false;
            return handler.TryHandleDelete();
        }

        if (e.Key == VirtualKey.C && ctrl)
        {
            if (HasOpenInteractivePopup(xamlRoot) || IsTextInputFocused(xamlRoot) || HasActiveTextSelection(xamlRoot, e.OriginalSource))
                return false;
            return handler.TryHandleCopy(includeHeaders: shift);
        }

        return false;
    }
}
