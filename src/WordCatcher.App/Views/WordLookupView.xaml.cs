using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WordCatcher.App.Themes;
using WordCatcher.App.ViewModels;

namespace WordCatcher.App.Views;

public partial class WordLookupView : System.Windows.Controls.UserControl
{
    public event Action<string>? OpenInLibraryRequested;

    public WordLookupView()
    {
        InitializeComponent();
        WpfUiResourceScope.PreferApplicationResources(this);
    }

    private void View_Loaded(object sender, RoutedEventArgs e)
    {
        UpdateResultColumns();
        if (DataContext is WordLookupViewModel)
        {
            FocusQuery();
        }
    }

    private void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not WordLookupViewModel vm || !vm.ClearHistoryCommand.CanExecute(null)) return;
        if (System.Windows.MessageBox.Show(Window.GetWindow(this),
                "清空这台设备上的查询历史和累计次数？已收藏的生词与语境会保留。",
                "清空查询历史", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
            vm.ClearHistoryCommand.Execute(null);
    }

    public void FocusQuery()
    {
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new System.Action(() =>
        {
            QueryBox.Focus();
            QueryBox.SelectAll();
        }));
    }

    private void ResultColumns_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateResultColumns();

    private void ContextPanel_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateResultColumns();

    private void UpdateResultColumns()
    {
        if (ContextPanel == null || DefinitionPanel == null || SecondaryColumn == null) return;
        var hasContext = ContextPanel.Visibility == Visibility.Visible;
        var stacked = ResultColumns.ActualWidth < 680;
        Grid.SetColumnSpan(ResultHeading, stacked ? 2 : 1);
        Grid.SetRow(ResultActions, stacked ? 1 : 0);
        Grid.SetColumn(ResultActions, stacked ? 0 : 1);
        Grid.SetColumnSpan(ResultActions, stacked ? 2 : 1);
        ResultActions.MaxWidth = stacked ? double.PositiveInfinity : ResultColumns.ActualWidth * 0.58;
        ResultActions.Margin = stacked ? new Thickness(0, 14, 0, 0) : new Thickness(16, 0, 0, 0);
        SecondaryColumn.Width = hasContext && !stacked ? new GridLength(0.85, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(ContextPanel, stacked ? 0 : 1);
        Grid.SetRow(ContextPanel, stacked ? 1 : 0);
        DefinitionPanel.Margin = new Thickness(0, 0, hasContext && !stacked ? 24 : 0, 0);
        ContextPanel.Margin = new Thickness(0, stacked ? 16 : 0, 0, 0);
    }

    private void QueryBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not WordLookupViewModel vm || !vm.IsSuggestionsOpen)
            return;

        if (e.Key == Key.Down)
        {
            vm.MoveSuggestionSelection(1);
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            vm.MoveSuggestionSelection(-1);
            e.Handled = true;
        }
    }

    private void QueryBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not WordLookupViewModel vm)
            return;

        if (e.Key == Key.Escape)
        {
            if (vm.IsSuggestionsOpen)
            {
                vm.DismissSuggestions();
            }
            else
            {
                vm.ClearQueryCommand.Execute(null);
            }
            e.Handled = true;
            return;
        }

        if (e.Key != Key.Enter)
            return;

        if (vm.IsSuggestionsOpen
            && vm.SelectedSuggestionIndex >= 0
            && vm.SelectedSuggestionIndex < vm.Suggestions.Count)
        {
            var chosen = vm.Suggestions[vm.SelectedSuggestionIndex];
            if (vm.SelectSuggestionCommand.CanExecute(chosen))
            {
                vm.SelectSuggestionCommand.Execute(chosen);
                e.Handled = true;
                return;
            }
        }

        if (vm.SearchCommand.CanExecute(null))
        {
            vm.SearchCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void QueryBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (DataContext is WordLookupViewModel vm && SuggestionsPopup?.IsMouseOver != true)
            vm.DismissSuggestions();
    }

    private void SuggestionsList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not WordLookupViewModel vm)
            return;

        for (var current = e.OriginalSource as DependencyObject; current != null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is ListBoxItem { DataContext: string word })
            {
                e.Handled = true;
                if (vm.SelectSuggestionCommand.CanExecute(word))
                    vm.SelectSuggestionCommand.Execute(word);
                return;
            }
        }
    }

    private void OpenInLibrary_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not WordLookupViewModel vm) return;
        var target = !string.IsNullOrWhiteSpace(vm.Lookup.Word)
            ? vm.Lookup.Word.Trim()
            : vm.Lookup.SelectedText.Trim();
        if (!string.IsNullOrEmpty(target))
            OpenInLibraryRequested?.Invoke(target);
    }
}
