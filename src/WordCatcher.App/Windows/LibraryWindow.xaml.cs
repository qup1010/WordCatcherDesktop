using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using TextBox = System.Windows.Controls.TextBox;
using Panel = System.Windows.Controls.Panel;
using WordCatcher.App.Services;
using WordCatcher.App.Themes;
using WordCatcher.App.ViewModels;

namespace WordCatcher.App.Windows;

public partial class LibraryWindow : Window
{
    private readonly LibraryViewModel _libraryVm;
    private readonly SyncViewModel _syncVm;
    private readonly SettingsViewModel _settingsVm;
    private readonly WordLookupViewModel? _lookupVm;
    private readonly DispatcherTimer _syncRefreshTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private DateTimeOffset _lastDeactivatedUtc = DateTimeOffset.MinValue;
    private OnboardingViewModel? _activeOnboardingVm;
    private Action<bool>? _onboardingCloseHandler;
    private Func<bool, Task>? _onOnboardingClosedAsync;
    private TaskCompletionSource? _onboardingExitTcs;
    private int _onboardingSessionVersion;

    public bool IsOnboardingOpen => _activeOnboardingVm != null && OnboardingOverlay.Visibility == Visibility.Visible;

    private const int MonitorDefaultToNearest = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct Win32Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Win32Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MonitorInfo
    {
        public int Size;
        public Win32Rect Monitor;
        public Win32Rect WorkArea;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out Win32Rect lpRect);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hWnd, ref Win32Point lpPoint);

    public LibraryWindow(
        LibraryViewModel libraryVm,
        SyncViewModel syncVm,
        SettingsViewModel settingsVm,
        WordLookupViewModel? lookupVm = null)
    {
        InitializeComponent();
        RootLayoutGrid.SizeChanged += (_, _) => UpdateResponsiveLayout();
        WpfUiResourceScope.PreferApplicationResources(this);
        _libraryVm = libraryVm;
        _syncVm = syncVm;
        _settingsVm = settingsVm;
        _lookupVm = lookupVm;
        _syncRefreshTimer.Tick += async (_, _) => await _syncVm.RefreshAsync();
        DataContext = _settingsVm;

        LibraryTab.DataContext = _libraryVm;
        LookupTab.DataContext = _lookupVm;
        LookupPage.OpenInLibraryRequested += ShowLibraryForWord;
        SyncTab.DataContext = _syncVm;
        SettingsTab.DataContext = _settingsVm;
        _settingsVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsViewModel.ApiKey) && ApiKeyBox.Password != _settingsVm.ApiKey)
                ApiKeyBox.Password = _settingsVm.ApiKey;
            if (e.PropertyName == nameof(SettingsViewModel.WebDavPassword) && WebDavPasswordBox.Password != _settingsVm.WebDavPassword)
                WebDavPasswordBox.Password = _settingsVm.WebDavPassword;
            if (e.PropertyName is nameof(SettingsViewModel.ThemePreset)
                or nameof(SettingsViewModel.ThemeMode)
                or nameof(SettingsViewModel.MouseSelectionPillSize)
                or nameof(SettingsViewModel.MouseSelectionPillOpacityMode))
            {
                UpdateFloatingPreviewChrome();
            }
        };
        ThemeManager.RegisterFloatingStyleTarget(PillPreviewHost);
        ThemeManager.RegisterFloatingStyleTarget(FloatingStylePreviewHost);
        ThemeManager.FloatingStyleChanged += OnFloatingStyleChanged;
        Closed += (_, _) => ThemeManager.FloatingStyleChanged -= OnFloatingStyleChanged;
        UpdateFloatingPreviewChrome();
        _libraryVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LibraryViewModel.IsEditing) && _libraryVm.IsEditing)
                Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                {
                    EditWordBox.Focus();
                    EditWordBox.SelectAll();
                }));
            if (e.PropertyName == nameof(LibraryViewModel.SelectedWord))
                DetailScroll.ScrollToTop();
        };
        MainTabs.SelectionChanged += async (_, e) =>
        {
            if (e.Source != MainTabs) return;
            UpdateNavigationSelection();
            UpdateSyncRefreshTimer();
            if (IsLoaded) AnimateElementEntrance(MainTabs, MainTabsTransform);
            if (MainTabs.SelectedItem == SettingsTab) _settingsVm.RefreshStartupState();
            if (e.Source == MainTabs && MainTabs.SelectedItem != SettingsTab)
            {
                _settingsVm.CancelHotkeyRecording();
                _settingsVm.CancelOcrHotkeyRecording();
            }
            if (e.Source == MainTabs && IsLoaded && MainTabs.SelectedItem == SyncTab)
                await _syncVm.RefreshAsync();
        };

        Loaded += OnLoaded;
        SourceInitialized += (_, _) =>
        {
            FitToCurrentDisplay();
            if (WindowBackdrop.TryApply(this, 42, ThemeManager.IsDarkActive))
            {
                Background = System.Windows.Media.Brushes.Transparent;
                NavigationRailBorder.Background = System.Windows.Media.Brushes.Transparent;
                TitleBar.SetResourceReference(Border.BackgroundProperty, "TitleBarGlassBrush");
            }
            UpdateWindowStateVisuals();
        };
        UpdateNavigationSelection();
        StateChanged += (_, _) =>
        {
            UpdateWindowStateVisuals();
            Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(UpdateWindowStateVisuals));
        };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            FitToCurrentDisplay();
            UpdateWindowStateVisuals();
        }));
        SizeChanged += (_, _) =>
        {
            if (WindowState == WindowState.Maximized)
            {
                UpdateWindowStateVisuals();
            }
        };
        Deactivated += (_, _) =>
        {
            _lastDeactivatedUtc = DateTimeOffset.UtcNow;
            _settingsVm.CancelHotkeyRecording();
            _settingsVm.CancelOcrHotkeyRecording();
        };
        Activated += (_, _) =>
        {
            if (MainTabs.SelectedItem == SettingsTab) _settingsVm.RefreshStartupState();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible)
            {
                _settingsVm.CancelHotkeyRecording();
                _settingsVm.CancelOcrHotkeyRecording();
            }
            else if (MainTabs.SelectedItem == LookupTab && _lookupVm is { HistoryExpanded: true } lookup &&
                     lookup.LoadHistoryCommand.CanExecute(null))
            {
                lookup.LoadHistoryCommand.Execute(null);
            }
            UpdateSyncRefreshTimer();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (IsOnboardingOpen)
            {
                if (e.Key == Key.Escape && _activeOnboardingVm?.SkipCommand.CanExecute(null) == true)
                {
                    _activeOnboardingVm.SkipCommand.Execute(null);
                    e.Handled = true;
                }
                return;
            }
            if (_settingsVm.IsRecordingHotkey || _settingsVm.IsRecordingOcrHotkey)
            {
                var key = e.Key == Key.System ? e.SystemKey : e.Key;
                if (_settingsVm.IsRecordingOcrHotkey)
                    _settingsVm.CaptureOcrHotkey(key, Keyboard.Modifiers);
                else
                    _settingsVm.CaptureHotkey(key, Keyboard.Modifiers);
                e.Handled = key != Key.Tab;
                return;
            }
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is >= Key.D1 and <= Key.D4)
            {
                MainTabs.SelectedIndex = e.Key - Key.D1;
                e.Handled = true;
                return;
            }
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (MainTabs.SelectedItem == LookupTab) LookupPage.FocusQuery();
                else if (MainTabs.SelectedItem == SettingsTab)
                {
                    SettingsSearchBox.Focus();
                    SettingsSearchBox.SelectAll();
                }
                else if (!_libraryVm.IsEditing)
                {
                    MainTabs.SelectedItem = LibraryTab;
                    SearchBox.Focus();
                    SearchBox.SelectAll();
                }
                e.Handled = true;
            }
            if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (MainTabs.SelectedItem == SettingsTab && _settingsVm.SaveSettingsCommand.CanExecute(null))
                    _settingsVm.SaveSettingsCommand.Execute(null);
                else if (MainTabs.SelectedItem == LibraryTab && _libraryVm.IsEditing && _libraryVm.SaveEditCommand.CanExecute(null))
                    _libraryVm.SaveEditCommand.Execute(null);
                e.Handled = true;
            }
            if (MainTabs.SelectedItem == LibraryTab && _libraryVm.IsReviewMode && Keyboard.Modifiers == ModifierKeys.None)
            {
                var focused = Keyboard.FocusedElement as DependencyObject;
                if (focused is not TextBox)
                {
                    if (e.Key == Key.Space)
                    {
                        _libraryVm.ToggleAnswerCommand.Execute(null);
                        e.Handled = true;
                        return;
                    }
                    if (e.Key is Key.Right or Key.J)
                    {
                        _libraryVm.NextReviewCardCommand.Execute(null);
                        e.Handled = true;
                        return;
                    }
                    if (e.Key is Key.Left or Key.K)
                    {
                        _libraryVm.PrevReviewCardCommand.Execute(null);
                        e.Handled = true;
                        return;
                    }
                    if (e.Key == Key.P)
                    {
                        _libraryVm.SpeakWordCommand.Execute(null);
                        e.Handled = true;
                        return;
                    }
                    if (e.Key == Key.M)
                    {
                        _libraryVm.ToggleMarkReviewAgainCommand.Execute(null);
                        e.Handled = true;
                        return;
                    }
                    if (e.Key == Key.Escape)
                    {
                        _libraryVm.ExitReviewCommand.Execute(null);
                        e.Handled = true;
                        return;
                    }
                }
            }
            if (e.Key == Key.Escape && MainTabs.SelectedItem == LibraryTab)
            {
                if (_libraryVm.IsEditing && _libraryVm.CancelEditCommand.CanExecute(null))
                {
                    _libraryVm.CancelEditCommand.Execute(null);
                    e.Handled = true;
                    return;
                }
                if (_libraryVm.IsEditingContext && _libraryVm.CancelContextEditCommand.CanExecute(null))
                {
                    _libraryVm.CancelContextEditCommand.Execute(null);
                    e.Handled = true;
                    return;
                }
            }
            if (e.Key == Key.F2 && Keyboard.Modifiers == ModifierKeys.None
                && MainTabs.SelectedItem == LibraryTab && _libraryVm.StartEditCommand.CanExecute(null))
            {
                _libraryVm.StartEditCommand.Execute(null);
                e.Handled = true;
                return;
            }
            if (MainTabs.SelectedItem == LibraryTab
                && !_libraryVm.IsReviewMode
                && !_libraryVm.IsEditing
                && !_libraryVm.IsEditingContext
                && Keyboard.Modifiers == ModifierKeys.None
                && Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase
                && Keyboard.FocusedElement is not PasswordBox)
            {
                if (e.Key == Key.P && _libraryVm.SelectedWord != null)
                {
                    _libraryVm.SpeakWordCommand.Execute(null);
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.M)
                {
                    _libraryVm.IsDefinitionMasked = !_libraryVm.IsDefinitionMasked;
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.Delete)
                {
                    if (_libraryVm.HasMultipleSelectedWords && _libraryVm.DeleteSelectedCommand.CanExecute(null))
                    {
                        _libraryVm.DeleteSelectedCommand.Execute(null);
                        e.Handled = true;
                    }
                    else if (_libraryVm.DeleteWordCommand.CanExecute(null))
                    {
                        _libraryVm.DeleteWordCommand.Execute(null);
                        e.Handled = true;
                    }
                }
            }
        };
    }

    public void ShowBackgroundWebDavFailure(string message)
    {
        _libraryVm.StatusMessage = $"WebDAV 同步失败：{message} 可在「同步状态」中处理。";
    }

    private bool? _compactLayout;

    private void UpdateResponsiveLayout()
    {
        if (RootLayoutGrid.ActualWidth <= 0) return;
        var compact = RootLayoutGrid.ActualWidth < 980;
        if (_compactLayout == compact) return;
        _compactLayout = compact;
        BrandColumn.Width = NavigationColumn.Width = new GridLength(compact ? 64 : 208);
        BrandText.Visibility = NavigationHint.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        AppNavigation.PaneDisplayMode = compact
            ? Wpf.Ui.Controls.NavigationViewPaneDisplayMode.LeftMinimal
            : Wpf.Ui.Controls.NavigationViewPaneDisplayMode.Left;
        foreach (var (item, title) in new[]
        {
            (LibraryNavigationItem, "生词库"), (LookupNavigationItem, "查词"),
            (SyncNavigationItem, "同步状态"), (SettingsNavigationItem, "设置")
        })
        {
            item.Content = compact ? null : title;
            System.Windows.Automation.AutomationProperties.SetName(item, title);
        }
        LibraryListColumn.MinWidth = compact ? 180 : 250;
        LibraryListColumn.Width = compact ? new GridLength(0.6, GridUnitType.Star) : new GridLength(300);
    }

    private void FitToCurrentDisplay()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return;
        var dpi = WordCatcher.App.Interop.NativeMethods.GetDpiForWindow(hwnd);
        var fit = WindowSizing.Fit(Width, Height,
            info.WorkArea.Right - info.WorkArea.Left,
            info.WorkArea.Bottom - info.WorkArea.Top, dpi > 0 ? dpi / 96.0 : 1.0);
        MinWidth = fit.MinWidth;
        MinHeight = fit.MinHeight;
        if (WindowState == WindowState.Normal)
        {
            Width = fit.Width;
            Height = fit.Height;
        }
    }

    private void UpdateWindowStateVisuals()
    {
        var maximized = WindowState == WindowState.Maximized;
        MaximizeGlyph.Text = maximized ? "\uE923" : "\uE922";
        MaximizeButton.ToolTip = maximized ? "向下还原" : "最大化";
        System.Windows.Automation.AutomationProperties.SetName(MaximizeButton, maximized ? "向下还原" : "最大化");

        if (RootLayoutGrid == null) return;

        if (!maximized)
        {
            RootLayoutGrid.Margin = new Thickness(0);
            RootLayoutGrid.MaxWidth = double.PositiveInfinity;
            RootLayoutGrid.MaxHeight = double.PositiveInfinity;
            return;
        }

        // Compensate for the Win32 maximized border overhang so the top-right
        // caption buttons (Minimize / Maximize / Close) never clip off-screen.
        var fallbackBorder = SystemParameters.WindowResizeBorderThickness;
        var margin = new Thickness(
            Math.Max(6, fallbackBorder.Left + 4),
            Math.Max(6, fallbackBorder.Top + 4),
            Math.Max(6, fallbackBorder.Right + 4),
            Math.Max(6, fallbackBorder.Bottom + 4));

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero && GetClientRect(hwnd, out var clientRect))
        {
            var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
            var monitorInfo = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref monitorInfo))
            {
                var topLeft = new Win32Point { X = clientRect.Left, Y = clientRect.Top };
                var bottomRight = new Win32Point { X = clientRect.Right, Y = clientRect.Bottom };
                ClientToScreen(hwnd, ref topLeft);
                ClientToScreen(hwnd, ref bottomRight);

                var dpi = VisualTreeHelper.GetDpi(this);
                var scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
                var scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

                var leftOverhang = Math.Max(0, monitorInfo.WorkArea.Left - topLeft.X) / scaleX;
                var topOverhang = Math.Max(0, monitorInfo.WorkArea.Top - topLeft.Y) / scaleY;
                var rightOverhang = Math.Max(0, bottomRight.X - monitorInfo.WorkArea.Right) / scaleX;
                var bottomOverhang = Math.Max(0, bottomRight.Y - monitorInfo.WorkArea.Bottom) / scaleY;

                if (leftOverhang > 0 || topOverhang > 0 || rightOverhang > 0 || bottomOverhang > 0)
                {
                    margin = new Thickness(leftOverhang, topOverhang, rightOverhang, bottomOverhang);
                }

                var workWidthDip = (monitorInfo.WorkArea.Right - monitorInfo.WorkArea.Left) / scaleX;
                var workHeightDip = (monitorInfo.WorkArea.Bottom - monitorInfo.WorkArea.Top) / scaleY;
                if (workWidthDip > 0 && workHeightDip > 0)
                {
                    RootLayoutGrid.MaxWidth = workWidthDip;
                    RootLayoutGrid.MaxHeight = workHeightDip;
                }
            }
        }

        RootLayoutGrid.Margin = margin;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateWindowStateVisuals();
        UpdateSyncRefreshTimer();
        await _libraryVm.InitializeAsync();
        await _syncVm.InitializeAsync();
        await _settingsVm.InitializeAsync();
    }

    public void ShowLibrary()
    {
        MainTabs.SelectedItem = LibraryTab;
        ShowAndActivate();
        if (IsLoaded && !_libraryVm.IsEditing) _ = _libraryVm.InitializeAsync();
    }

    public void ShowLibraryForWord(string word)
    {
        MainTabs.SelectedItem = LibraryTab;
        if (_libraryVm.IsReviewMode) _libraryVm.ExitReviewCommand.Execute(null);
        ShowAndActivate();
        _ = _libraryVm.FocusWordAsync(word);
    }

    public async Task ShowLibraryForHandoffAsync(MainWindowLookupHandoff handoff)
    {
        MainTabs.SelectedItem = LibraryTab;
        if (_libraryVm.IsReviewMode) _libraryVm.ExitReviewCommand.Execute(null);
        ShowAndActivate();
        var wordText = !string.IsNullOrWhiteSpace(handoff.Result?.Word)
            ? handoff.Result.Word
            : handoff.Capture.SelectedText;
        await _libraryVm.FocusWordAsync(wordText, handoff.SavedWordId, handoff.SavedOccurrenceId).ConfigureAwait(true);
        var focusedMatched = _libraryVm.SelectedWord != null
            && (string.IsNullOrWhiteSpace(handoff.SavedWordId)
                ? string.Equals(_libraryVm.SelectedWord.DisplayWord, wordText.Trim(), StringComparison.OrdinalIgnoreCase)
                : _libraryVm.SelectedWord.Id == handoff.SavedWordId);
        if (!focusedMatched && _lookupVm != null)
        {
            await ShowLookupHandoffAsync(handoff).ConfigureAwait(true);
        }
    }

    public void ShowLookupWithQuery(string query)
    {
        MainTabs.SelectedItem = LookupTab;
        ShowAndActivate();
        if (_lookupVm != null) _ = _lookupVm.SearchForQueryAsync(query);
        Dispatcher.BeginInvoke(new Action(() => LookupPage.FocusQuery()));
    }

    public async Task ShowLookupHandoffAsync(MainWindowLookupHandoff handoff)
    {
        MainTabs.SelectedItem = LookupTab;
        ShowAndActivate();
        if (_lookupVm != null)
        {
            await _lookupVm.OpenHandoffAsync(handoff).ConfigureAwait(true);
        }
        _ = Dispatcher.BeginInvoke(new Action(() => LookupPage.FocusQuery()));
    }

    private void OccurrenceList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (OccurrenceList.SelectedItem != null)
        {
            OccurrenceList.ScrollIntoView(OccurrenceList.SelectedItem);
        }
    }

    private void WordList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source == WordList && _libraryVm != null)
            _libraryVm.SetSelectedWords(System.Linq.Enumerable.OfType<WordCatcher.Core.Models.Word>(WordList.SelectedItems));
    }

    public void ShowLookup()
    {
        MainTabs.SelectedItem = LookupTab;
        ShowAndActivate();
        Dispatcher.BeginInvoke(new Action(() => LookupPage.FocusQuery()));
    }

    public void ShowSync()
    {
        MainTabs.SelectedItem = SyncTab;
        ShowAndActivate();
        if (IsLoaded) _ = _syncVm.RefreshAsync();
    }

    private void UpdateSyncRefreshTimer()
    {
        if (IsLoaded && IsVisible && MainTabs.SelectedItem == SyncTab)
            _syncRefreshTimer.Start();
        else
            _syncRefreshTimer.Stop();
    }

    private void NavigationItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string destination }) return;

        MainTabs.SelectedItem = destination switch
        {
            "Library" => LibraryTab,
            "Lookup" => LookupTab,
            "Sync" => SyncTab,
            "Settings" => SettingsTab,
            _ => MainTabs.SelectedItem
        };
        if (MainTabs.SelectedItem == LookupTab) LookupPage.FocusQuery();
    }

    private void UpdateNavigationSelection()
    {
        LibraryNavigationItem.IsActive = MainTabs.SelectedItem == LibraryTab;
        LookupNavigationItem.IsActive = MainTabs.SelectedItem == LookupTab;
        SyncNavigationItem.IsActive = MainTabs.SelectedItem == SyncTab;
        SettingsNavigationItem.IsActive = MainTabs.SelectedItem == SettingsTab;
    }

    private void OpenAnkiSettings_Click(object sender, RoutedEventArgs e)
    {
        MainTabs.SelectedItem = SettingsTab;
        SelectSettingsCategory(4, AnkiSettingsGroup);
    }

    private void LookupMissingSearchQuery_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_libraryVm.SearchQuery))
            ShowLookupWithQuery(_libraryVm.SearchQuery.Trim());
    }

    private void SettingsCategoryTab_Checked(object sender, RoutedEventArgs e)
    {
        if (SettingsCategoryTabs == null || sender is not FrameworkElement { Tag: string tag } || !int.TryParse(tag, out var index))
            return;

        if (SettingsCategoryTabs.SelectedIndex != index)
            SettingsCategoryTabs.SelectedIndex = index;

        SettingsScrollViewer?.ScrollToTop();
        if (IsLoaded) AnimateElementEntrance(SettingsCategoryTabs, SettingsCategoryTransform);
    }

    public void SelectSettingsCategory(int index, FrameworkElement? scrollTarget = null)
    {
        var tabs = new[]
        {
            GeneralCategoryTab,
            PersonalizationCategoryTab,
            LookupCategoryTab,
            AiCategoryTab,
            SyncCategoryTab,
            AboutCategoryTab
        };
        if (index >= 0 && index < tabs.Length)
            tabs[index].IsChecked = true;

        if (SettingsCategoryTabs != null)
            SettingsCategoryTabs.SelectedIndex = Math.Clamp(index, 0, tabs.Length - 1);

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (scrollTarget != null)
                scrollTarget.BringIntoView();
            else
                SettingsScrollViewer?.ScrollToTop();
        }));
    }

    private void OpenWebDavSettings_Click(object sender, RoutedEventArgs e)
    {
        MainTabs.SelectedItem = SettingsTab;
        SelectSettingsCategory(4, WebDavSettingsGroup);
    }

    private void SettingsSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ApplySettingsSearch(SettingsSearchBox.Text);
    }

    private void SettingsSearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !string.IsNullOrEmpty(SettingsSearchBox.Text))
        {
            SettingsSearchBox.Text = string.Empty;
            e.Handled = true;
        }
    }

    private void ClearSettingsSearchButton_Click(object sender, RoutedEventArgs e)
    {
        SettingsSearchBox.Text = string.Empty;
        SettingsSearchBox.Focus();
    }

    internal int ApplySettingsSearch(string? rawQuery)
    {
        var query = (rawQuery ?? string.Empty).Trim();
        var hasQuery = !string.IsNullOrWhiteSpace(query);
        ClearSettingsSearchButton.Visibility = hasQuery ? Visibility.Visible : Visibility.Collapsed;

        var totalMatches = 0;
        var firstMatchedCategory = -1;
        var currentCategoryMatches = 0;

        for (var i = 0; i < SettingsCategoryTabs.Items.Count; i++)
        {
            if (SettingsCategoryTabs.Items[i] is not TabItem tab || tab.Content is not Panel container)
                continue;

            var categoryMatches = FilterSettingsPanel(container, query);
            totalMatches += categoryMatches;
            if (categoryMatches > 0 && firstMatchedCategory < 0)
                firstMatchedCategory = i;
            if (i == SettingsCategoryTabs.SelectedIndex)
                currentCategoryMatches = categoryMatches;
        }

        if (!hasQuery)
        {
            SettingsSearchResultHint.Visibility = Visibility.Collapsed;
            SettingsSearchResultHint.Text = string.Empty;
            return 0;
        }

        if (currentCategoryMatches == 0 && firstMatchedCategory >= 0)
            SelectSettingsCategory(firstMatchedCategory);

        SettingsSearchResultHint.Text = totalMatches > 0
            ? $"找到 {totalMatches} 项相关设置"
            : "未找到匹配的设置项";
        SettingsSearchResultHint.Visibility = Visibility.Visible;
        return totalMatches;
    }

    private static int FilterSettingsPanel(Panel panel, string query)
    {
        var hasQuery = !string.IsNullOrWhiteSpace(query);
        var matches = 0;
        TextBlock? pendingHeader = null;
        var sectionHasMatch = false;

        foreach (UIElement child in panel.Children)
        {
            if (child is TextBlock header && header.Tag as string != "SettingsSubtitle" && !string.IsNullOrWhiteSpace(header.Text))
            {
                if (pendingHeader != null)
                    pendingHeader.Visibility = !hasQuery || sectionHasMatch ? Visibility.Visible : Visibility.Collapsed;
                pendingHeader = header;
                sectionHasMatch = false;
                continue;
            }

            if (!hasQuery)
            {
                if (child.ReadLocalValue(VisibilityProperty) != DependencyProperty.UnsetValue
                    && !System.Windows.Data.BindingOperations.IsDataBound(child, VisibilityProperty))
                {
                    child.ClearValue(VisibilityProperty);
                }

                if (child is Expander resetExp)
                    System.Windows.Data.BindingOperations.GetBindingExpression(resetExp, Expander.IsExpandedProperty)?.UpdateTarget();

                if (child is Border { Tag: "SettingsGroupCard", Child: Panel groupStack })
                {
                    foreach (UIElement row in groupStack.Children)
                    {
                        if (row.ReadLocalValue(VisibilityProperty) != DependencyProperty.UnsetValue
                            && !System.Windows.Data.BindingOperations.IsDataBound(row, VisibilityProperty))
                        {
                            row.ClearValue(VisibilityProperty);
                        }
                    }
                }
                else if (child is Grid { Name: "PersonalizationPreviewGrid" } resetGrid)
                {
                    foreach (UIElement part in resetGrid.Children)
                    {
                        if (part.ReadLocalValue(VisibilityProperty) != DependencyProperty.UnsetValue)
                            part.ClearValue(VisibilityProperty);
                        if (part is Panel leftCol)
                            FilterSettingsPanel(leftCol, string.Empty);
                    }
                }
                continue;
            }

            if (System.Windows.Data.BindingOperations.IsDataBound(child, VisibilityProperty))
                continue;

            if (child is Border { Tag: "SettingsGroupCard", Child: Panel rowStack })
            {
                var rowMatches = FilterGroupCardRows(rowStack, query);
                child.Visibility = rowMatches > 0 ? Visibility.Visible : Visibility.Collapsed;
                if (rowMatches > 0)
                {
                    matches += rowMatches;
                    sectionHasMatch = true;
                }
                continue;
            }

            if (child is Grid { Name: "PersonalizationPreviewGrid" } splitGrid)
            {
                var gridMatches = 0;
                foreach (UIElement part in splitGrid.Children)
                {
                    if (part is Panel leftCol)
                    {
                        var leftMatches = FilterSettingsPanel(leftCol, query);
                        part.Visibility = leftMatches > 0 ? Visibility.Visible : Visibility.Collapsed;
                        gridMatches += leftMatches;
                    }
                    else
                    {
                        var partMatched = CollectElementText(part).Contains(query, StringComparison.OrdinalIgnoreCase);
                        part.Visibility = partMatched ? Visibility.Visible : Visibility.Collapsed;
                        if (partMatched)
                            gridMatches++;
                    }
                }

                child.Visibility = gridMatches > 0 ? Visibility.Visible : Visibility.Collapsed;
                if (gridMatches > 0)
                {
                    matches += gridMatches;
                    sectionHasMatch = true;
                }
                continue;
            }

            var text = CollectElementText(child);
            var matched = text.Contains(query, StringComparison.OrdinalIgnoreCase);
            child.Visibility = matched ? Visibility.Visible : Visibility.Collapsed;
            if (matched)
            {
                matches++;
                sectionHasMatch = true;
                if (child is Expander exp && exp.Content is DependencyObject expContent
                    && CollectElementText(expContent).Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    exp.IsExpanded = true;
                }
            }
        }

        if (pendingHeader != null)
            pendingHeader.Visibility = !hasQuery || sectionHasMatch ? Visibility.Visible : Visibility.Collapsed;

        return matches;
    }

    private static int FilterGroupCardRows(Panel rowStack, string query)
    {
        var matches = 0;
        foreach (UIElement item in rowStack.Children)
        {
            if (item is Border { Tag: "SettingsDivider" })
            {
                item.Visibility = Visibility.Collapsed;
                continue;
            }

            if (System.Windows.Data.BindingOperations.IsDataBound(item, VisibilityProperty))
                continue;

            var matched = CollectElementText(item).Contains(query, StringComparison.OrdinalIgnoreCase);
            item.Visibility = matched ? Visibility.Visible : Visibility.Collapsed;
            if (matched) matches++;
        }

        Border? pendingDivider = null;
        var hasVisibleRowBefore = false;
        foreach (UIElement item in rowStack.Children)
        {
            if (item is Border { Tag: "SettingsDivider" } divider)
            {
                if (hasVisibleRowBefore) pendingDivider = divider;
                continue;
            }

            if (item.Visibility == Visibility.Visible)
            {
                if (hasVisibleRowBefore && pendingDivider != null)
                {
                    pendingDivider.Visibility = Visibility.Visible;
                    pendingDivider = null;
                }
                hasVisibleRowBefore = true;
            }
        }

        return matches;
    }

    private static string CollectElementText(DependencyObject root)
    {
        var sb = new System.Text.StringBuilder();
        void Walk(object? obj)
        {
            if (obj == null) return;
            switch (obj)
            {
                case TextBlock tb when !string.IsNullOrWhiteSpace(tb.Text):
                    sb.Append(' ').Append(tb.Text);
                    break;
                case Wpf.Ui.Controls.CardControl card:
                    if (card.Header is string chs) sb.Append(' ').Append(chs);
                    else Walk(card.Header);
                    Walk(card.Content);
                    break;
                case Wpf.Ui.Controls.CardExpander exp:
                    if (exp.Header is string ehs) sb.Append(' ').Append(ehs);
                    else Walk(exp.Header);
                    Walk(exp.Content);
                    break;
                case ContentControl cc:
                    if (cc.Content is string s) sb.Append(' ').Append(s);
                    else Walk(cc.Content);
                    if (cc is HeaderedContentControl hcc)
                    {
                        if (hcc.Header is string hs) sb.Append(' ').Append(hs);
                        else Walk(hcc.Header);
                    }
                    break;
                case Decorator dec:
                    Walk(dec.Child);
                    break;
                case Panel panel:
                    foreach (UIElement item in panel.Children) Walk(item);
                    break;
                case ItemsControl ic:
                    foreach (var item in ic.Items) Walk(item);
                    break;
            }
        }
        Walk(root);
        return sb.ToString();
    }

    private static void AnimateElementEntrance(UIElement element, TranslateTransform transform)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var fade = new DoubleAnimation(0.76, 1.0, TimeSpan.FromMilliseconds(140)) { EasingFunction = ease };
        var slide = new DoubleAnimation(8.0, 0.0, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease };
        element.BeginAnimation(OpacityProperty, fade);
        transform.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    public void ToggleVisibility()
    {
        var recentlyActive = (DateTimeOffset.UtcNow - _lastDeactivatedUtc) < TimeSpan.FromMilliseconds(450);
        if (IsVisible && WindowState != WindowState.Minimized && (IsActive || recentlyActive))
        {
            Hide();
            return;
        }

        ShowLibrary();
    }

    public void ShowSettings()
    {
        MainTabs.SelectedItem = SettingsTab;
        _settingsVm.RefreshStartupState();
        ShowAndActivate();
    }

    public void ShowAboutSettings()
    {
        MainTabs.SelectedItem = SettingsTab;
        _settingsVm.RefreshStartupState();
        SelectSettingsCategory(5);
        ShowAndActivate();
    }

    public void ActivateOnboarding() => ShowAndActivate();

    public void ShowOnboardingOverlay(OnboardingViewModel viewModel, Func<bool, Task>? onClosed = null)
    {
        if (IsOnboardingOpen)
        {
            ShowAndActivate();
            return;
        }

        _settingsVm.CancelHotkeyRecording();
        _settingsVm.CancelOcrHotkeyRecording();

        _onboardingSessionVersion++;
        _onboardingExitTcs?.TrySetResult();
        _onboardingExitTcs = null;
        _activeOnboardingVm = viewModel;
        _onOnboardingClosedAsync = onClosed;
        _onboardingCloseHandler = saved => _ = CloseOnboardingOverlayAsync(saved);
        viewModel.CloseRequested += _onboardingCloseHandler;

        OnboardingOverlay.CancelAnimations();
        OnboardingOverlay.DataContext = viewModel;
        OnboardingOverlay.ResetScroll();
        OnboardingOverlay.Visibility = Visibility.Visible;

        MainWindowContent.IsHitTestVisible = false;
        var blur = new BlurEffect { Radius = 0, KernelType = KernelType.Gaussian };
        MainWindowContent.Effect = blur;
        var blurAnimation = new DoubleAnimation(0, 14, TimeSpan.FromMilliseconds(200))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        blur.BeginAnimation(BlurEffect.RadiusProperty, blurAnimation);

        OnboardingOverlay.PlayEntranceAnimation();
        ShowAndActivate();

        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (IsOnboardingOpen)
            {
                OnboardingOverlay.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            }
        }));
    }

    public async Task CloseOnboardingOverlayAsync(bool saved = false)
    {
        var vm = _activeOnboardingVm;
        var handler = _onboardingCloseHandler;
        var onClosed = _onOnboardingClosedAsync;

        if (vm != null && handler != null)
            vm.CloseRequested -= handler;

        _activeOnboardingVm = null;
        _onboardingCloseHandler = null;
        _onOnboardingClosedAsync = null;
        MainWindowContent.IsHitTestVisible = true;

        var sessionVersion = ++_onboardingSessionVersion;
        if (MainWindowContent.Effect is BlurEffect blur)
        {
            var blurOut = new DoubleAnimation(blur.Radius, 0.0, TimeSpan.FromMilliseconds(125))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };
            blur.BeginAnimation(BlurEffect.RadiusProperty, blurOut);
        }

        if (OnboardingOverlay.Visibility == Visibility.Visible)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _onboardingExitTcs = tcs;
            OnboardingOverlay.PlayExitAnimation(() =>
            {
                if (ReferenceEquals(_onboardingExitTcs, tcs))
                    _onboardingExitTcs = null;
                if (_onboardingSessionVersion == sessionVersion)
                {
                    OnboardingOverlay.Visibility = Visibility.Collapsed;
                    OnboardingOverlay.DataContext = null;
                    MainWindowContent.Effect = null;
                }
                tcs.TrySetResult();
            });
            await tcs.Task.ConfigureAwait(false);
            if (_onboardingSessionVersion != sessionVersion)
                return;

            if (onClosed != null)
                await Dispatcher.InvokeAsync(() => onClosed(saved)).Task.Unwrap().ConfigureAwait(false);
            return;
        }

        OnboardingOverlay.Visibility = Visibility.Collapsed;
        OnboardingOverlay.DataContext = null;
        MainWindowContent.Effect = null;

        if (onClosed != null)
            await onClosed(saved).ConfigureAwait(true);
    }

    private void ShowAndActivate()
    {
        if (!IsVisible)
        {
            Show();
        }
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
        Activate();
        Focus();
    }

    private void OnFloatingStyleChanged(string _, bool __)
    {
        if (CheckAccess())
            UpdateFloatingPreviewChrome();
        else
            Dispatcher.InvokeAsync(UpdateFloatingPreviewChrome);
    }

    private void UpdateFloatingPreviewChrome()
    {
        var sizeDip = WordCatcher.Core.Models.MouseSelectionSettings.NormalizePillSize(_settingsVm.MouseSelectionPillSize) switch
        {
            WordCatcher.Core.Models.MouseSelectionSettings.PillSizeCompact => 26.0,
            WordCatcher.Core.Models.MouseSelectionSettings.PillSizeLarge => 38.0,
            _ => 32.0
        };
        PillPreviewBorder.Width = sizeDip;
        PillPreviewBorder.Height = sizeDip;
        var emblemSize = Math.Round(sizeDip * 0.72);
        PillPreviewEmblem.Width = emblemSize;
        PillPreviewEmblem.Height = emblemSize;

        var ratio = PillPreviewHost.TryFindResource("PillCornerRadiusRatio") is double r ? r : 0.31;
        PillPreviewBorder.CornerRadius = new CornerRadius(Math.Round(sizeDip * ratio));
        PillPreviewBorder.Opacity = WordCatcher.Core.Models.MouseSelectionSettings.NormalizePillOpacityMode(_settingsVm.MouseSelectionPillOpacityMode)
            == WordCatcher.Core.Models.MouseSelectionSettings.PillOpacitySubtle ? 0.82 : 1.0;

        var blur = PillPreviewHost.TryFindResource("PillShadowBlur") is double b ? b : 14.0;
        var shadowOpacity = PillPreviewHost.TryFindResource("PillShadowOpacity") is double o ? o : 0.14;
        PillPreviewBorder.Effect = new DropShadowEffect
        {
            BlurRadius = blur,
            Opacity = shadowOpacity,
            ShadowDepth = 2,
            Direction = 270,
            Color = Colors.Black
        };
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (IsOnboardingOpen && _activeOnboardingVm != null)
        {
            _activeOnboardingVm.HandleWindowClosing();
            _ = CloseOnboardingOverlayAsync(false);
        }
        // Hide to tray rather than exiting
        e.Cancel = true;
        Hide();
        base.OnClosing(e);
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            _libraryVm.ClearSearchCommand.Execute(null);
            e.Handled = true;
        }
        if (e.Key == Key.Enter)
        {
            if (_libraryVm.SearchCommand.CanExecute(null))
            {
                _libraryVm.SearchCommand.Execute(null);
            }
        }
    }

    private void ApiKeyBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_settingsVm != null && _settingsVm.ApiKey != ApiKeyBox.Password)
            _settingsVm.ApiKey = ApiKeyBox.Password;
    }

    private void WebDavPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_settingsVm != null && _settingsVm.WebDavPassword != WebDavPasswordBox.Password)
            _settingsVm.WebDavPassword = WebDavPasswordBox.Password;
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void MaximizeButton_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void CloseLibraryMorePopup_Click(object sender, RoutedEventArgs e)
    {
        LibraryMoreButton.IsChecked = false;
    }

    private void PersonalizationPreviewGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (PersonalizationPreviewGrid == null || ThemePresetGrid == null || FloatingPreviewPanel == null)
            return;

        var width = PersonalizationPreviewGrid.ActualWidth;
        var sideBySide = width >= 820;
        if (sideBySide)
        {
            PersonalizationSpacerColumn.Width = new GridLength(14);
            PersonalizationPreviewColumn.Width = new GridLength(368);
            Grid.SetRow(FloatingPreviewPanel, 0);
            Grid.SetColumn(FloatingPreviewPanel, 2);
            FloatingPreviewPanel.Margin = new Thickness(0);
            ThemePresetGrid.Columns = 2;
        }
        else
        {
            PersonalizationSpacerColumn.Width = new GridLength(0);
            PersonalizationPreviewColumn.Width = new GridLength(0);
            Grid.SetRow(FloatingPreviewPanel, 1);
            Grid.SetColumn(FloatingPreviewPanel, 0);
            FloatingPreviewPanel.Margin = new Thickness(0, 8, 0, 8);
            ThemePresetGrid.Columns = width >= 520 ? 3 : 2;
        }
    }
}
