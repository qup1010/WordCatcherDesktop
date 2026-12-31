using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WordCatcher.Core.Enums;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using WordCatcher.App.ViewModels;
using WordCatcher.App.Services;
using WordCatcher.App.Views;
using WordCatcher.App.Windows;
using WordCatcher.Core.Interfaces;
using WordCatcher.Core.Models;

namespace WordCatcher.App.Tests;

[CollectionDefinition("Application resource rendering", DisableParallelization = true)]
public class ApplicationResourceRenderingCollection { }

[Collection("Application resource rendering")]
public class LibraryLayoutTests
{
    [Fact]
    public void SettingsRendersWithActualApplicationResources()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            System.Windows.Application? application = null;
            try
            {
                application = new System.Windows.Application();
                application.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("/WordCatcher.App;component/Themes/DesignSystem.xaml", UriKind.Relative)
                });
                application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                Wpf.Ui.Appearance.ApplicationAccentColorManager.Apply(
                    Color.FromRgb(15, 118, 110), Wpf.Ui.Appearance.ApplicationTheme.Light,
                    systemGlassColor: false, systemAccentColor: false);
                var repo = DispatchProxy.Create<IWordRepository, LibraryViewModelTests.RepositoryProxy>();
                using var startupRegistration = new StartupTestRegistration();
                var (settings, service) = InteractionTests.Settings(startupRegistration.Service);
                settings.InitializeAsync().GetAwaiter().GetResult();
                var syncRepo = DispatchProxy.Create<IWordRepository, InteractionTests.Proxy>();
                var sync = new SyncViewModel(syncRepo, DispatchProxy.Create<IAnkiSyncQueue, InteractionTests.Proxy>(), (ISettingsService)service);
                var (lookup, _, _, _) = LookupViewModelTests.Create();
                var window = new LibraryWindow(new LibraryViewModel(repo, new WordCollectionEvents()), sync, settings, new WordLookupViewModel(lookup));
                Assert.Contains(window.Resources.MergedDictionaries, d => d.Source?.OriginalString.Contains("DesignSystem.xaml") == true);
                ((TabControl)window.FindName("MainTabs")).SelectedItem = window.FindName("SettingsTab");
                var root = (FrameworkElement)window.Content;
                root.Measure(new Size(900, 700));
                root.Arrange(new Rect(0, 0, 900, 700));
                root.UpdateLayout();
                var scroll = (ScrollViewer)window.FindName("SettingsScrollViewer");
                var categoryTabs = (TabControl)window.FindName("SettingsCategoryTabs");
                var startupSwitch = (Wpf.Ui.Controls.ToggleSwitch)window.FindName("StartWithWindowsSwitch");
                startupSwitch.IsChecked = true;
                Assert.True(startupRegistration.Service.IsEnabled);
                ((FrameworkElement)window.FindName("InteractionSettingsGroup")).BringIntoView();
                root.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                root.UpdateLayout();
                RenderState(root, "wordcatcher-startup-enabled.png", 900, 700);
                startupSwitch.IsChecked = false;
                Assert.False(startupRegistration.Service.IsEnabled);
                root.UpdateLayout();
                RenderState(root, "wordcatcher-startup-disabled.png", 900, 700);
                using (var startupKey = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(startupRegistration.KeyPath))
                    startupKey.SetValue("WordCatcherDesktop", "\"C:\\Old Folder\\WordCatcher.App.exe\"");
                // Exercise the actual navigation handler instead of manually refreshing the ViewModel.
                var tabs = (TabControl)window.FindName("MainTabs");
                var draftModel = settings.ApiModel;
                settings.ApiModel = "unsaved-navigation-draft";
                tabs.SelectedItem = window.FindName("LibraryTab");
                tabs.SelectedItem = window.FindName("SettingsTab");
                Assert.True(settings.StartWithWindows);
                Assert.Equal("unsaved-navigation-draft", settings.ApiModel);
                Assert.True(settings.HasUnsavedChanges);
                settings.ApiModel = draftModel;
                root.UpdateLayout();
                var repairButton = (Wpf.Ui.Controls.Button)window.FindName("StartupRepairButton");
                Assert.Equal(Visibility.Visible, repairButton.Visibility);
                RenderState(root, "wordcatcher-startup-repair.png", 900, 700);
                repairButton.Command.Execute(null);
                root.UpdateLayout();
                Assert.False(startupRegistration.Service.NeedsPathRepair);
                Assert.Equal(Visibility.Collapsed, repairButton.Visibility);
                startupSwitch.IsChecked = false;
                var pendingBar = (FrameworkElement)window.FindName("SettingsPendingBar");
                Assert.Equal(Visibility.Collapsed, pendingBar.Visibility);
                settings.ApiModel = "pending-model";
                root.UpdateLayout();
                Assert.Equal(Visibility.Visible, pendingBar.Visibility);
                settings.DiscardChangesCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                root.UpdateLayout();
                Assert.Equal(Visibility.Collapsed, pendingBar.Visibility);

                ((RadioButton)window.FindName("SyncCategoryTab")).IsChecked = true;
                var webDavExp = (Expander)window.FindName("WebDavSettingsGroup");
                var ankiExp = (Expander)window.FindName("AnkiSettingsGroup");
                Assert.False(webDavExp.IsExpanded);
                Assert.False(ankiExp.IsExpanded);
                var syncCat = (TabItem)window.FindName("SyncSettingsCategory");
                if (syncCat.Content is DependencyObject syncContent)
                    SetExpanders(syncContent, true);
                root.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                root.UpdateLayout();
                scroll.ScrollToEnd();
                root.UpdateLayout();
                Assert.True(scroll.ScrollableHeight > 0);
                if (syncCat.Content is DependencyObject syncCollapse)
                    SetExpanders(syncCollapse, false);
                System.Windows.Data.BindingOperations.GetBindingExpression(webDavExp, Expander.IsExpandedProperty)?.UpdateTarget();
                System.Windows.Data.BindingOperations.GetBindingExpression(ankiExp, Expander.IsExpandedProperty)?.UpdateTarget();
                root.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                ((RadioButton)window.FindName("GeneralCategoryTab")).IsChecked = true;
                root.UpdateLayout();

                var ocrRow = (FrameworkElement)window.FindName("OcrHotkeySettingsRow");
                var retryOcrPanel = (FrameworkElement)window.FindName("OcrHotkeyUnavailablePanel");
                var retryOcrButton = (Wpf.Ui.Controls.Button)window.FindName("RetryOcrHotkeyButton");
                ocrRow.BringIntoView();
                root.UpdateLayout();
                Assert.NotNull(retryOcrButton.Command);
                Assert.Equal(Visibility.Visible, retryOcrPanel.Visibility);
                settings.IsOcrHotkeyRegistered = true;
                root.UpdateLayout();
                Assert.Equal(Visibility.Collapsed, retryOcrPanel.Visibility);
                settings.IsOcrHotkeyRegistered = false;

                var selectionMode = (ComboBox)window.FindName("MouseSelectionTriggerModeBox");
                var selectionBlacklist = (FrameworkElement)window.FindName("MouseSelectionBlacklistCard");
                Assert.False(selectionMode.IsEnabled);
                Assert.False(selectionBlacklist.IsEnabled);
                settings.MouseSelectionEnabled = true;
                Assert.True(selectionMode.IsEnabled);
                Assert.True(selectionBlacklist.IsEnabled);
                Assert.Equal(MouseSelectionSettings.Pill, selectionMode.SelectedValue);
                selectionMode.SelectedIndex = 1;
                Assert.Equal(MouseSelectionSettings.AutoEnglish, settings.MouseSelectionTriggerMode);
                scroll.ScrollToEnd();
                root.UpdateLayout();
                RenderState(root, "wordcatcher-settings-mouse-selection.png", 900, 700);
                settings.DiscardChangesCommand.ExecuteAsync(null).GetAwaiter().GetResult();

                ((RadioButton)window.FindName("LookupCategoryTab")).IsChecked = true;
                scroll.ScrollToTop();
                root.UpdateLayout();
                var onlineSuggestionsSwitch = (Wpf.Ui.Controls.ToggleSwitch)window.FindName("OnlineSuggestionsSwitch");
                Assert.False(onlineSuggestionsSwitch.IsChecked);
                onlineSuggestionsSwitch.IsChecked = true;
                settings.PreferenceSaveTask.GetAwaiter().GetResult();
                Assert.True(service.Settings.Dictionary.OnlineSuggestionsEnabled);
                onlineSuggestionsSwitch.IsChecked = false;
                settings.PreferenceSaveTask.GetAwaiter().GetResult();
                Assert.False(service.Settings.Dictionary.OnlineSuggestionsEnabled);
                var bidirectionalSwitch = (Wpf.Ui.Controls.ToggleSwitch)window.FindName("AutoBidirectionalTranslationSwitch");
                Assert.True(bidirectionalSwitch.IsChecked);
                bidirectionalSwitch.IsChecked = false;
                settings.PreferenceSaveTask.GetAwaiter().GetResult();
                Assert.False(service.Settings.AutoBidirectionalTranslation);
                bidirectionalSwitch.IsChecked = true;
                settings.PreferenceSaveTask.GetAwaiter().GetResult();
                root.UpdateLayout();
                RenderState(root, "wordcatcher-settings-bidirectional.png", 900, 700);
                ((RadioButton)window.FindName("GeneralCategoryTab")).IsChecked = true;
                scroll.ScrollToTop();
                root.UpdateLayout();

                foreach (var page in new[] { "LibraryTab", "LookupTab", "SyncTab", "SettingsTab" })
                {
                    ((TabControl)window.FindName("MainTabs")).SelectedItem = window.FindName(page);
                    root.Measure(new Size(900, 700));
                    root.Arrange(new Rect(0, 0, 900, 700));
                    root.UpdateLayout();
                }
                ((TabControl)window.FindName("MainTabs")).SelectedItem = window.FindName("SettingsTab");
                root.Measure(new Size(640, 480));
                root.Arrange(new Rect(0, 0, 640, 480));
                root.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                root.UpdateLayout();
                Assert.Equal(64, ((ColumnDefinition)window.FindName("NavigationColumn")).Width.Value);
                Assert.Equal(Wpf.Ui.Controls.NavigationViewPaneDisplayMode.LeftMinimal,
                    ((Wpf.Ui.Controls.NavigationView)window.FindName("AppNavigation")).PaneDisplayMode);
                RenderState(root, "wordcatcher-settings-compact.png", 640, 480);

                var categories = new[]
                {
                    ("GeneralCategoryTab", "GeneralSettingsCategory", 0),
                    ("PersonalizationCategoryTab", "PersonalizationSettingsCategory", 1),
                    ("LookupCategoryTab", "LookupSettingsCategory", 2),
                    ("AiCategoryTab", "AiSettingsCategory", 3),
                    ("SyncCategoryTab", "SyncSettingsCategory", 4),
                    ("AboutCategoryTab", "AboutSettingsCategory", 5)
                };
                foreach (var (tabBtnName, categoryName, expectedIndex) in categories)
                {
                    ((RadioButton)window.FindName(tabBtnName)).IsChecked = true;
                    Assert.Equal(expectedIndex, categoryTabs.SelectedIndex);
                    root.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    root.UpdateLayout();
                    RenderState(root, $"wordcatcher-settings-{categoryName}-640.png", 640, 480);
                    if (categoryName == "GeneralSettingsCategory")
                    {
                        var retryPanel = (FrameworkElement)window.FindName("OcrHotkeyUnavailablePanel");
                        var retryBtn = (FrameworkElement)window.FindName("RetryOcrHotkeyButton");
                        Assert.Equal(Visibility.Visible, retryPanel.Visibility);
                        var btnTopLeft = retryBtn.TransformToAncestor(retryPanel).Transform(new Point(0, 0));
                        Assert.True(btnTopLeft.X >= 0 && btnTopLeft.X + retryBtn.ActualWidth <= retryPanel.ActualWidth + 0.5,
                            $"RetryOcrHotkeyButton clipped at 640px: X={btnTopLeft.X}, W={retryBtn.ActualWidth}, PanelW={retryPanel.ActualWidth}");
                    }

                    var category = (TabItem)window.FindName(categoryName);
                    if (category.Content is DependencyObject contentRoot)
                        SetExpanders(contentRoot, true);
                    root.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    root.UpdateLayout();
                    RenderState(root, $"wordcatcher-settings-{categoryName}-expanded-640.png", 640, 480);
                    scroll.ScrollToEnd();
                    root.UpdateLayout();
                    RenderState(root, $"wordcatcher-settings-{categoryName}-bottom-640.png", 640, 480);
                    if (category.Content is DependencyObject collapseRoot)
                        SetExpanders(collapseRoot, false);
                    root.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    scroll.ScrollToTop();
                }

                ((RadioButton)window.FindName("LookupCategoryTab")).IsChecked = true;
                var dictExpander = (Expander)window.FindName("DictionaryManagementExpander");
                dictExpander.IsExpanded = true;
                root.UpdateLayout();
                RenderState(dictExpander, "wordcatcher-dictionary-options.png",
                    Math.Max(360, (int)Math.Ceiling(dictExpander.ActualWidth)),
                    Math.Max(120, (int)Math.Ceiling(dictExpander.ActualHeight)));
                dictExpander.IsExpanded = false;

                ((RadioButton)window.FindName("GeneralCategoryTab")).IsChecked = true;
                settings.RecordHotkeyCommand.Execute(null);
                Assert.True(settings.IsRecordingHotkey);
                ((FrameworkElement)window.FindName("InteractionSettingsGroup")).BringIntoView();
                root.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                root.UpdateLayout();
                RenderState(root, "wordcatcher-hotkey-recording-640.png", 640, 480);
                settings.CancelHotkeyRecordingCommand.Execute(null);
                Assert.False(settings.IsRecordingHotkey);

                root.Measure(new Size(1180, 700));
                root.Arrange(new Rect(0, 0, 1180, 700));
                root.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                root.UpdateLayout();
                Assert.Equal(208, ((ColumnDefinition)window.FindName("NavigationColumn")).Width.Value);
                RenderState(root, "wordcatcher-settings-light-1180.png", 1180, 700);
                // Off-screen layout does not fire the window's IsVisibleChanged preview refresh.
                var sample = LookupViewModelTests.Create().Item1;
                ((System.Windows.Controls.Image)window.FindName("PopupModePreview")).Source =
                    LookupWindow.RenderPreview(sample, settings.PopupDefaultMode);
                foreach (var (tabBtnName, slug) in new[]
                {
                    ("GeneralCategoryTab", "general"),
                    ("PersonalizationCategoryTab", "personalization"),
                    ("LookupCategoryTab", "lookup"),
                    ("AiCategoryTab", "ai"),
                    ("SyncCategoryTab", "sync"),
                    ("AboutCategoryTab", "about")
                })
                {
                    ((RadioButton)window.FindName(tabBtnName)).IsChecked = true;
                    root.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    root.UpdateLayout();
                    RenderState(root, $"wordcatcher-settings-{slug}-1180.png", 1180, 700);
                }

                var rules = (Expander)window.FindName("AppRulesExpander");
                var mouse = (Expander)window.FindName("MouseSelectionExpander");
                var reading = (Expander)window.FindName("ReadingOptionsExpander");
                var speech = (Expander)window.FindName("SpeechOptionsExpander");
                var enabled = settings.MouseSelectionEnabled;
                Assert.False(rules.IsExpanded);
                Assert.False(reading.IsExpanded);
                Assert.False(speech.IsExpanded);
                Assert.True(window.ApplySettingsSearch("禁用划词的应用") > 0);
                Assert.True(mouse.IsExpanded && rules.IsExpanded);
                Assert.Equal(enabled, settings.MouseSelectionEnabled);
                Assert.True(window.ApplySettingsSearch("学术阅读提示") > 0);
                Assert.False(rules.IsExpanded);
                Assert.Equal(enabled, mouse.IsExpanded);
                Assert.True(reading.IsExpanded);
                Assert.True(window.ApplySettingsSearch("口音") > 0);
                Assert.False(reading.IsExpanded);
                Assert.True(speech.IsExpanded);
                Assert.Equal(2, categoryTabs.SelectedIndex);
                Assert.True(window.ApplySettingsSearch("WebDAV") > 0);
                Assert.Equal(4, categoryTabs.SelectedIndex);
                Assert.Equal(0, window.ApplySettingsSearch(string.Empty));
                Assert.Equal(Visibility.Visible, ((FrameworkElement)window.FindName("PersonalizationLeftColumn")).Visibility);
                Assert.Equal(Visibility.Visible, ((FrameworkElement)window.FindName("FloatingPreviewPanel")).Visibility);

                var updateBanner = (FrameworkElement)window.FindName("UpdateReminderBanner");
                Assert.Equal(Visibility.Collapsed, updateBanner.Visibility);
                settings.AvailableUpdateVersion = "99.0.0";
                settings.HasAvailableUpdate = true;
                settings.IsUpdateBannerVisible = true;
                root.UpdateLayout();
                Assert.Equal(Visibility.Visible, updateBanner.Visibility);
                settings.IsUpdateBannerVisible = false;
                root.UpdateLayout();
                Assert.Equal(Visibility.Collapsed, updateBanner.Visibility);

                Assert.True(window.ApplySettingsSearch("自动检查更新") > 0);
                Assert.Equal(5, categoryTabs.SelectedIndex);
                Assert.Equal(0, window.ApplySettingsSearch(string.Empty));

                ((RadioButton)window.FindName("SyncCategoryTab")).IsChecked = true;
                root.UpdateLayout();
                RenderState(root, "wordcatcher-settings-sync-light-1180.png", 1180, 700);

                ThemeManager.ApplyTheme(ThemeManager.DarkMode);
                root.UpdateLayout();
                RenderState(root, "wordcatcher-settings-sync-dark-1180.png", 1180, 700);
                ((RadioButton)window.FindName("GeneralCategoryTab")).IsChecked = true;
                root.UpdateLayout();
                RenderState(root, "wordcatcher-settings-dark-1180.png", 1180, 700);
                ((TabControl)window.FindName("MainTabs")).SelectedItem = window.FindName("LibraryTab");
                root.UpdateLayout();
                RenderState(root, "wordcatcher-library-dark-1180.png", 1180, 700);
                ThemeManager.ApplyTheme(ThemeManager.LightMode, UiSettings.ThemePresetTeal);

                var (previewLookup, _, _, _) = LookupViewModelTests.Create();
                previewLookup.StartLookupAsync(LookupViewModelTests.Capture()).GetAwaiter().GetResult();
                var previewLookupWindow = new LookupWindow(previewLookup);
                var lookupRoot = (FrameworkElement)previewLookupWindow.Content;

                ((TabControl)window.FindName("MainTabs")).SelectedItem = window.FindName("SettingsTab");
                ((RadioButton)window.FindName("PersonalizationCategoryTab")).IsChecked = true;
                var settingsNav = (Wpf.Ui.Controls.NavigationViewItem)window.FindName("SettingsNavigationItem");
                foreach (var preset in new[]
                {
                    UiSettings.ThemePresetTeal,
                    UiSettings.ThemePresetPrism,
                    UiSettings.ThemePresetLinen,
                    UiSettings.ThemePresetInk
                })
                {
                    settings.ThemePreset = preset;
                    ThemeManager.SyncElementResources(previewLookupWindow);
                    root.UpdateLayout();
                    AssertNavigationAccent(settingsNav);
                    RenderState(root, $"wordcatcher-settings-{preset}.png", 1180, 700);
                    lookupRoot.Measure(new Size(420, double.PositiveInfinity));
                    lookupRoot.Arrange(new Rect(0, 0, 420, lookupRoot.DesiredSize.Height));
                    lookupRoot.UpdateLayout();
                    RenderState(lookupRoot, $"wordcatcher-lookup-{preset}.png", 420, Math.Clamp((int)Math.Ceiling(lookupRoot.DesiredSize.Height), 200, 680));
                }

                previewLookupWindow.Close();
                settings.ThemePreset = UiSettings.ThemePresetTeal;
                ThemeManager.ApplyTheme(ThemeManager.LightMode, UiSettings.ThemePresetTeal);
                ((RadioButton)window.FindName("GeneralCategoryTab")).IsChecked = true;
                root.UpdateLayout();

                window.ShowSettings();
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Assert.True(window.IsVisible);
                window.Hide();

                var lookupWindow = new LookupWindow(lookup);
                AssertAllSymbolIconsClean(window, lookupWindow, requireIdealAntiAliasing: true, renderMorePopup: true);
            }
            catch (Exception ex) { failure = ex; }
            finally
            {
                if (application != null)
                {
                    application.Resources.MergedDictionaries.Clear();
                    application.Resources.Clear();
                    application.Shutdown();
                }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
        Assert.Null(failure);
    }

    [Fact]
    public void SelectionPillWindowMorphsShapeAndBorderPerPreset()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            SelectionPillWindow? pill = null;
            try
            {
                ThemeManager.ApplyTheme(ThemeManager.LightMode, UiSettings.ThemePresetTeal);
                pill = new SelectionPillWindow();

                Assert.Equal(new CornerRadius(11), pill.PillCornerRadiusForTest);
                Assert.Equal(new Thickness(1), pill.PillBorderThicknessForTest);

                ThemeManager.ApplyTheme(ThemeManager.LightMode, UiSettings.ThemePresetInk);
                Assert.Equal(new CornerRadius(10), pill.PillCornerRadiusForTest);
                Assert.Equal(new Thickness(1), pill.PillBorderThicknessForTest);

                ThemeManager.ApplyTheme(ThemeManager.LightMode, UiSettings.ThemePresetLinen);
                Assert.Equal(new CornerRadius(13), pill.PillCornerRadiusForTest);
                Assert.Equal(new Thickness(1), pill.PillBorderThicknessForTest);

                ThemeManager.ApplyTheme(ThemeManager.LightMode, UiSettings.ThemePresetPrism);
                Assert.Equal(new CornerRadius(16), pill.PillCornerRadiusForTest);
                Assert.Equal(new Thickness(0), pill.PillBorderThicknessForTest);
            }
            catch (Exception ex) { failure = ex; }
            finally
            {
                pill?.Close();
                ThemeManager.ApplyTheme(ThemeManager.LightMode, UiSettings.ThemePresetTeal);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)));
        Assert.Null(failure);
    }

    [Fact]
    public void OnboardingOverlayRendersBlurredBackdropAndFitsWithoutScrolling()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                ThemeManager.ApplyTheme(ThemeManager.LightMode);

                var repo = DispatchProxy.Create<IWordRepository, LibraryViewModelTests.RepositoryProxy>();
                var (settings, service) = InteractionTests.Settings();
                settings.InitializeAsync().GetAwaiter().GetResult();
                var syncRepo = DispatchProxy.Create<IWordRepository, InteractionTests.Proxy>();
                var sync = new SyncViewModel(syncRepo, DispatchProxy.Create<IAnkiSyncQueue, InteractionTests.Proxy>(), (ISettingsService)service);
                var (lookup, _, _, _) = LookupViewModelTests.Create();
                var window = new LibraryWindow(new LibraryViewModel(repo, new WordCollectionEvents()), sync, settings, new WordLookupViewModel(lookup));

                ((TabControl)window.FindName("MainTabs")).SelectedItem = window.FindName("SettingsTab");
                var root = (FrameworkElement)window.Content;
                root.Measure(new Size(1180, 780));
                root.Arrange(new Rect(0, 0, 1180, 780));
                root.UpdateLayout();

                var offlineDict = DispatchProxy.Create<IOfflineDictionaryService, OnboardingOfflineDictProxy>();
                var dictInstaller = DispatchProxy.Create<IDictionaryInstaller, OnboardingDictInstallerProxy>();
                var onboardingVm = new OnboardingViewModel((ISettingsService)service, offlineDict, dictInstaller, isReplay: false);
                onboardingVm.MouseSelectionEnabled = true;

                var host = (Border)window.FindName("OnboardingHost");
                Assert.Null(host.Child);
                window.ShowOnboardingOverlay(onboardingVm);
                Assert.True(window.IsOnboardingOpen);

                var mainContent = (FrameworkElement)window.FindName("MainWindowContent");
                Assert.False(mainContent.IsHitTestVisible);
                var blur = Assert.IsType<BlurEffect>(mainContent.Effect);
                Assert.Equal(KernelType.Gaussian, blur.KernelType);

                var overlay = Assert.IsType<OnboardingOverlayView>(host.Child);
                Assert.Equal(Visibility.Visible, ((Button)overlay.FindName("StartUsingButton")).Visibility);
                Assert.Equal(Visibility.Visible, overlay.Visibility);
                overlay.CancelAnimations(); // Capture the settled card, even before the first render tick.
                blur.BeginAnimation(BlurEffect.RadiusProperty, null);
                blur.Radius = 14;

                root.Measure(new Size(1180, 780));
                root.Arrange(new Rect(0, 0, 1180, 780));
                root.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                root.UpdateLayout();

                var cardHost = (FrameworkElement)overlay.FindName("CardHostGrid");
                var scroll = (ScrollViewer)overlay.FindName("OnboardingContentScroll");
                Assert.True(cardHost.ActualHeight <= 500, $"Expected Step 1 card height <= 500, actual={cardHost.ActualHeight}");
                Assert.Equal(0, scroll.ScrollableHeight);
                RenderState(root, "wordcatcher-onboarding-step1-light.png", 1180, 780);

                onboardingVm.NextStepCommand.Execute(null);
                onboardingVm.SelectOfflineFirstCommand.Execute(null);
                root.Measure(new Size(1180, 780));
                root.Arrange(new Rect(0, 0, 1180, 780));
                root.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                root.UpdateLayout();

                Assert.True(cardHost.ActualHeight <= 500, $"Expected Step 2 card height <= 500, actual={cardHost.ActualHeight}");
                Assert.Equal(0, scroll.ScrollableHeight);
                RenderState(root, "wordcatcher-onboarding-step2-light.png", 1180, 780);

                ThemeManager.ApplyTheme(ThemeManager.DarkMode);
                root.UpdateLayout();
                RenderState(root, "wordcatcher-onboarding-step2-dark.png", 1180, 780);
                onboardingVm.PreviousStepCommand.Execute(null);
                root.UpdateLayout();
                RenderState(root, "wordcatcher-onboarding-step1-dark.png", 1180, 780);
                ThemeManager.ApplyTheme(ThemeManager.LightMode);

                onboardingVm.SkipCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                var closeDeadline = DateTime.UtcNow.AddSeconds(2);
                while (overlay.Visibility == Visibility.Visible && DateTime.UtcNow < closeDeadline)
                {
                    var frame = new System.Windows.Threading.DispatcherFrame();
                    var timer = new System.Windows.Threading.DispatcherTimer(
                        TimeSpan.FromMilliseconds(30),
                        System.Windows.Threading.DispatcherPriority.Background,
                        (_, _) => frame.Continue = false,
                        root.Dispatcher);
                    timer.Start();
                    System.Windows.Threading.Dispatcher.PushFrame(frame);
                    timer.Stop();
                }
                Assert.False(window.IsOnboardingOpen);
                Assert.Equal(Visibility.Collapsed, overlay.Visibility);
                Assert.Null(host.Child);
                Assert.Null(mainContent.Effect);
                Assert.True(mainContent.IsHitTestVisible);
                window.Hide();
            }
            catch (Exception ex) { failure = ex; }
            finally { ThemeManager.ApplyTheme(ThemeManager.LightMode, UiSettings.ThemePresetTeal); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
        Assert.Null(failure);
    }

    public class OnboardingOfflineDictProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            "get_" + nameof(IOfflineDictionaryService.IsInstalled) => false,
            "get_" + nameof(IOfflineDictionaryService.Metadata) => null,
            _ => Task.FromResult<TranslationResult?>(null)
        };
    }

    public class OnboardingDictInstallerProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Task.CompletedTask;
    }

    [Fact]
    public void EmptyLibraryUsesSingleWorkspace()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var repo = DispatchProxy.Create<IWordRepository, LibraryViewModelTests.RepositoryProxy>();
                var vm = new LibraryViewModel(repo, new WordCollectionEvents());
                var (settingsVm, settingsService) = InteractionTests.Settings();
                settingsVm.InitializeAsync().GetAwaiter().GetResult();
                var syncRepo = DispatchProxy.Create<IWordRepository, InteractionTests.Proxy>();
                var syncVm = new SyncViewModel(syncRepo, DispatchProxy.Create<IAnkiSyncQueue, InteractionTests.Proxy>(), (ISettingsService)settingsService);
                var (lookupVm, _, _, _) = LookupViewModelTests.Create();
                var window = new LibraryWindow(vm, syncVm, settingsVm, new WordLookupViewModel(lookupVm));
                var root = (FrameworkElement)window.Content;
                Assert.Equal(WindowStyle.None, window.WindowStyle);
                Assert.Equal(42, WindowChrome.GetWindowChrome(window)?.CaptionHeight);
                Assert.True(WindowChrome.GetIsHitTestVisibleInChrome((Button)window.FindName("CloseButton")));
                var tabs = (TabControl)window.FindName("MainTabs");
                var libraryTab = (TabItem)window.FindName("LibraryTab");
                var lookupTab = (TabItem)window.FindName("LookupTab");
                tabs.SelectedItem = libraryTab;

                root.Measure(new Size(1180, 700));
                root.Arrange(new Rect(0, 0, 1180, 700));
                root.UpdateLayout();

                var libraryNavigationItem = (Wpf.Ui.Controls.NavigationViewItem)window.FindName("LibraryNavigationItem");
                var lookupNavigationItem = (Wpf.Ui.Controls.NavigationViewItem)window.FindName("LookupNavigationItem");
                Assert.True(libraryNavigationItem.IsActive);
                Assert.False(lookupNavigationItem.IsActive);
                Assert.Equal(Visibility.Visible, libraryNavigationItem.Visibility);
                Assert.NotNull(libraryNavigationItem.Template);
                Assert.True(libraryNavigationItem.ActualWidth > 0);
                Assert.True(libraryNavigationItem.ActualHeight > 0);
                AssertNavigationAccent(libraryNavigationItem);
                tabs.SelectedItem = lookupTab;
                root.UpdateLayout();
                Assert.False(libraryNavigationItem.IsActive);
                Assert.True(lookupNavigationItem.IsActive);
                AssertNavigationAccent(lookupNavigationItem);
                var settingsNavigationItem = (Wpf.Ui.Controls.NavigationViewItem)window.FindName("SettingsNavigationItem");
                settingsNavigationItem.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Same(window.FindName("SettingsTab"), tabs.SelectedItem);
                Assert.True(settingsNavigationItem.IsActive);
                root.UpdateLayout();
                AssertNavigationAccent(settingsNavigationItem);
                tabs.SelectedItem = (TabItem)window.FindName("SyncTab");
                root.UpdateLayout();
                AssertNavigationAccent((Wpf.Ui.Controls.NavigationViewItem)window.FindName("SyncNavigationItem"));
                tabs.SelectedItem = libraryTab;
                root.UpdateLayout();

                Assert.Equal(Visibility.Visible, ((FrameworkElement)window.FindName("EmptyLibraryWorkspace")).Visibility);
                Assert.Equal(Visibility.Collapsed, ((FrameworkElement)window.FindName("LibraryWorkspace")).Visibility);

                Assert.Equal(Visibility.Collapsed, ((FrameworkElement)window.FindName("StartReviewButton")).Visibility);
                Assert.True(((FrameworkElement)window.FindName("FirstLookupBox")).ActualWidth > 160);
                RenderState(root, "wordcatcher-titlebar-1180.png", 1180, 42);
                RenderState(root, "wordcatcher-navigation-accent.png", 208, 260);
                var bitmap = new RenderTargetBitmap(1180, 700, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(root);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var file = File.Create(Path.Combine(Path.GetTempPath(), "wordcatcher-LibraryEmpty-1180.png"));
                encoder.Save(file);
            }
            catch (Exception ex) { failure = ex; }
            finally { ThemeManager.ApplyTheme(ThemeManager.LightMode, UiSettings.ThemePresetTeal); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    [Fact]
    public void LibraryRendersAtMinimumAndDefaultSizes()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var repo = DispatchProxy.Create<IWordRepository, LibraryViewModelTests.RepositoryProxy>();
                var vm = new LibraryViewModel(repo, new WordCollectionEvents());
                var word = new Word { DisplayWord = "serendipity", Reading = "/ˌserənˈdɪpəti/", PartOfSpeech = "noun", Definition = "意外发现美好事物的能力；机缘巧合。\nThe occurrence of events by chance in a happy or beneficial way.", MemoryHook = "在阅读中，收藏一次不期而遇。" };
                vm.Words.Add(word);
                vm.Words.Add(new Word { DisplayWord = "perspective", Reading = "/pəˈspektɪv/", PartOfSpeech = "noun", Definition = "观点；视角" });
                vm.SelectedWord = word;
                vm.MatchingWordCount = 2;
                word.OccurrenceCount = 1;
                vm.Occurrences.Add(new Occurrence { Sentence = "It was pure serendipity that we found this book.", ContextTranslation = "找到这本书完全是意外之喜。", SourceProcess = "Reader" });
                var contexts = vm.Occurrences.ToArray();
                ((LibraryViewModelTests.RepositoryProxy)repo).ReadOccurrences = id =>
                    Task.FromResult<IReadOnlyList<Occurrence>>(id == word.Id ? contexts : Array.Empty<Occurrence>());
                var (settingsVm, settingsService) = InteractionTests.Settings();
                settingsVm.InitializeAsync().GetAwaiter().GetResult();
                var syncRepo = DispatchProxy.Create<IWordRepository, InteractionTests.Proxy>();
                ((InteractionTests.Proxy)syncRepo).Jobs.Add(new SyncJob { Status = SyncStatus.Retryable, Word = word, LastError = "Anki 尚未启动，请打开 Anki 后重试。" });
                var syncVm = new SyncViewModel(syncRepo, DispatchProxy.Create<IAnkiSyncQueue, InteractionTests.Proxy>(), (ISettingsService)settingsService);
                syncVm.InitializeAsync().GetAwaiter().GetResult();
                var (lookupVm, _, _, _) = LookupViewModelTests.Create();
                var window = new LibraryWindow(vm, syncVm, settingsVm, new WordLookupViewModel(lookupVm));
                var root = (FrameworkElement)window.Content;
                foreach (var page in new[] { "LibraryTab", "LookupTab", "SyncTab", "SettingsTab" })
                foreach (var width in new[] { 900, 1180 })
                {
                    ((TabControl)window.FindName("MainTabs")).SelectedItem = window.FindName(page);
                    root.Measure(new Size(width, 700));
                    root.Arrange(new Rect(0, 0, width, 700));
                    root.UpdateLayout();
                    if (page == "LookupTab")
                    {
                        var lookupPage = (WordLookupView)window.FindName("LookupPage");
                        Assert.Equal(Visibility.Visible, ((FrameworkElement)lookupPage.FindName("LookupEmptyState")).Visibility);
                        Assert.Equal(Visibility.Collapsed, ((FrameworkElement)lookupPage.FindName("LookupResultScroll")).Visibility);
                    }
                    if (page == "LibraryTab")
                    {
                        var list = (ListBox)window.FindName("WordList");
                        list.SelectAll();
                        Assert.Equal(2, vm.SelectedWords.Count);
                        Assert.True(vm.DeleteSelectedCommand.CanExecute(null));
                        list.UnselectAll();
                        list.SelectedItem = word;
                        root.UpdateLayout();
                    }
                    var bitmap = new RenderTargetBitmap(width, 700, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(root);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var file = File.Create(Path.Combine(Path.GetTempPath(), $"wordcatcher-{page}-{width}.png"));
                    encoder.Save(file);
                    Assert.True(root.ActualWidth > 0);

                    if (page == "SettingsTab")
                    {
                        var settingsScroll = (ScrollViewer)window.FindName("SettingsScrollViewer");
                        ((RadioButton)window.FindName("SyncCategoryTab")).IsChecked = true;
                        var webDavExp = (Expander)window.FindName("WebDavSettingsGroup");
                        var ankiExp = (Expander)window.FindName("AnkiSettingsGroup");
                        var syncCat = (TabItem)window.FindName("SyncSettingsCategory");
                        if (syncCat.Content is DependencyObject syncContent)
                            SetExpanders(syncContent, true);
                        root.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                        root.UpdateLayout();
                        settingsScroll.ScrollToEnd();
                        root.UpdateLayout();
                        Assert.True(settingsScroll.ScrollableHeight > 0);
                        var bottomBitmap = new RenderTargetBitmap(width, 700, 96, 96, PixelFormats.Pbgra32);
                        bottomBitmap.Render(root);
                        var bottomEncoder = new PngBitmapEncoder();
                        bottomEncoder.Frames.Add(BitmapFrame.Create(bottomBitmap));
                        using var bottomFile = File.Create(Path.Combine(Path.GetTempPath(), $"wordcatcher-SettingsBottom-{width}.png"));
                        bottomEncoder.Save(bottomFile);
                        if (syncCat.Content is DependencyObject syncCollapse)
                            SetExpanders(syncCollapse, false);
                        System.Windows.Data.BindingOperations.GetBindingExpression(webDavExp, Expander.IsExpandedProperty)?.UpdateTarget();
                        System.Windows.Data.BindingOperations.GetBindingExpression(ankiExp, Expander.IsExpandedProperty)?.UpdateTarget();
                        root.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                        settingsScroll.ScrollToTop();
                        ((RadioButton)window.FindName("GeneralCategoryTab")).IsChecked = true;
                        root.UpdateLayout();
                    }
                }

                // 最小窗口下草稿操作与编辑操作仍可见，不被滚动内容挤出。
                settingsVm.ApiModel = "unsaved-draft";
                ((TabControl)window.FindName("MainTabs")).SelectedItem = window.FindName("SettingsTab");
                root.Measure(new Size(900, 600));
                root.Arrange(new Rect(0, 0, 900, 600));
                root.UpdateLayout();
                foreach (var name in new[] { "DiscardSettingsButton", "SettingsSaveButton" })
                {
                    var button = (FrameworkElement)window.FindName(name);
                    Assert.Equal(Visibility.Visible, button.Visibility);
                    Assert.True(button.ActualWidth > 0);
                    var bottom = button.TransformToAncestor(root).Transform(new Point(0, button.ActualHeight));
                    Assert.InRange(bottom.Y, 0, 600);
                }
                RenderState(root, "wordcatcher-SettingsDraft-900x600.png", 900, 600);

                ((TabControl)window.FindName("MainTabs")).SelectedItem = window.FindName("LibraryTab");
                vm.StartEditCommand.Execute(null);
                root.Measure(new Size(900, 600));
                root.Arrange(new Rect(0, 0, 900, 600));
                root.UpdateLayout();
                Assert.True(((FrameworkElement)window.FindName("EditWordBox")).ActualHeight > 0);
                RenderState(root, "wordcatcher-LibraryEdit-900x600.png", 900, 600);
                vm.CancelEditCommand.Execute(null);
                root.UpdateLayout();

                var wordList = (ListBox)window.FindName("WordList");
                var wordRow = Assert.IsType<ListBoxItem>(wordList.ItemContainerGenerator.ContainerFromItem(word));
                var summary = Assert.IsType<TextBlock>(FindVisualDescendant<TextBlock>(wordRow,
                    block => block.Text == word.DefinitionSummary));
                Assert.Equal(Visibility.Visible, summary.Visibility);

                FinishReviewPreparation(StartReviewInLayout());
                root.Measure(new Size(900, 700));
                root.Arrange(new Rect(0, 0, 900, 700));
                root.UpdateLayout();
                Assert.Equal(Visibility.Collapsed, ((FrameworkElement)window.FindName("WordDetailsPanel")).Visibility);
                AssertSummaryHidden();
                Assert.Equal("It was pure ", ((System.Windows.Documents.Run)window.FindName("ReviewPromptPrefixRun")).Text);
                Assert.Equal("serendipity", ((System.Windows.Documents.Run)window.FindName("ReviewPromptHighlightRun")).Text);
                Assert.Equal(" that we found this book.", ((System.Windows.Documents.Run)window.FindName("ReviewPromptSuffixRun")).Text);
                Assert.Equal(Visibility.Collapsed, ((FrameworkElement)window.FindName("ReviewFallbackTargetBadge")).Visibility);
                RenderState(root, "wordcatcher-LibraryReview-900.png", 900, 700);
                var nextReview = (Button)window.FindName("NextReviewButton");
                var beforeFlip = nextReview.TransformToAncestor(root).Transform(new Point());
                Assert.True(nextReview.Focusable);
                Assert.True(nextReview.IsTabStop);
                Assert.True(KeyboardNavigation.GetAcceptsReturn(nextReview));
                Assert.False(window.HandleReviewShortcut(Key.Tab, ModifierKeys.None, nextReview));
                Assert.False(window.HandleReviewShortcut(Key.Enter, ModifierKeys.None, nextReview));
                Assert.True(window.HandleReviewShortcut(Key.Space, ModifierKeys.None, nextReview));
                root.UpdateLayout();
                var afterFlip = nextReview.TransformToAncestor(root).Transform(new Point());
                Assert.InRange(Math.Abs(afterFlip.X - beforeFlip.X), 0, 0.5);
                Assert.InRange(Math.Abs(afterFlip.Y - beforeFlip.Y), 0, 0.5);
                AssertSummaryHidden();
                var reviewPanel = (FrameworkElement)window.FindName("ReviewControlsPanel");
                foreach (var btnName in new[] { "PrevReviewButton", "ToggleAnswerButton", "MarkAgainReviewButton", "NextReviewButton" })
                {
                    var btn = (FrameworkElement)window.FindName(btnName);
                    Assert.Equal(Visibility.Visible, btn.Visibility);
                    var topLeft = btn.TransformToAncestor(reviewPanel).Transform(new Point(0, 0));
                    Assert.True(topLeft.X >= -0.5 && topLeft.X + btn.ActualWidth <= reviewPanel.ActualWidth + 0.5,
                        $"Review button {btnName} clipped at 900px: X={topLeft.X}, W={btn.ActualWidth}, PanelW={reviewPanel.ActualWidth}");
                }
                RenderState(root, "wordcatcher-LibraryReviewAnswer-900.png", 900, 700);

                // The footer stays put even when scrolling a long answer in a small workspace.
                vm.ExitReviewCommand.Execute(null);
                var reviewRepository = (LibraryViewModelTests.RepositoryProxy)repo;
                var originalReadOccurrences = reviewRepository.ReadOccurrences;
                var originalEdits = contexts[0].Edits;
                contexts[0].Edits = new LearningEdits(
                    string.Join("\n", Enumerable.Repeat("Long practice answer with enough text to scroll.", 36)), null, string.Empty);
                var followUp = new Occurrence
                {
                    Sentence = string.Join(" ", Enumerable.Repeat("It was pure serendipity that we found another book.", 32)),
                    SelectedText = "serendipity",
                    SelectionOffset = 12
                };
                reviewRepository.ReadOccurrences = id => id == word.Id
                    ? Task.FromResult<IReadOnlyList<Occurrence>>([contexts[0], followUp])
                    : originalReadOccurrences(id);
                FinishReviewPreparation(StartReviewInLayout());
                var detail = (ScrollViewer)window.FindName("DetailScroll");
                foreach (var size in new[] { new Size(640, 480), new Size(900, 600) })
                {
                    if (vm.IsAnswerRevealed) vm.ToggleAnswerCommand.Execute(null);
                    root.Measure(size);
                    root.Arrange(new Rect(new Point(), size));
                    root.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    root.UpdateLayout();
                    var pin = nextReview.TransformToAncestor(root).Transform(new Point());
                    vm.ToggleAnswerCommand.Execute(null);
                    root.UpdateLayout();
                    Assert.True(detail.ViewportHeight > 0);
                    Assert.True(detail.ScrollableHeight > 20);
                    detail.ScrollToEnd();
                    root.UpdateLayout();
                    Assert.True(detail.VerticalOffset > 20);
                    var afterScroll = nextReview.TransformToAncestor(root).Transform(new Point());
                    Assert.InRange(Math.Abs(afterScroll.X - pin.X), 0, 0.5);
                    Assert.InRange(Math.Abs(afterScroll.Y - pin.Y), 0, 0.5);
                    Assert.InRange(afterScroll.Y + nextReview.ActualHeight, 0, size.Height + 0.5);
                    Assert.True(nextReview.IsEnabled);
                    if (size.Width == 640) RenderState(root, "wordcatcher-LibraryReviewLong-640.png", 640, 480);

                    foreach (var btnName in new[] { "PrevReviewButton", "ToggleAnswerButton", "MarkAgainReviewButton", "NextReviewButton" })
                    {
                        var button = (Button)window.FindName(btnName);
                        var location = button.TransformToAncestor(reviewPanel).Transform(new Point());
                        Assert.InRange(location.X + button.ActualWidth, 0, reviewPanel.ActualWidth + 0.5);
                        Assert.True(button.Focusable && button.IsTabStop);
                    }
                }
                RenderState(root, "wordcatcher-LibraryReviewLong-900.png", 900, 600);
                Assert.True(window.HandleReviewShortcut(Key.Right, ModifierKeys.None, nextReview));
                root.UpdateLayout();
                Assert.Same(word, vm.SelectedWord);
                Assert.Same(followUp, vm.CurrentReviewOccurrence);
                Assert.True(detail.ScrollableHeight > 20); // Not only clamped to zero because the card is shorter.
                Assert.InRange(detail.VerticalOffset, 0, 0.5);
                vm.ExitReviewCommand.Execute(null);
                contexts[0].Edits = originalEdits;

                var pendingContexts = new TaskCompletionSource<IReadOnlyList<Occurrence>>(TaskCreationOptions.RunContinuationsAsynchronously);
                reviewRepository.ReadOccurrences = _ => pendingContexts.Task;
                var preparation = StartReviewInLayout();
                root.UpdateLayout();
                var preparationBar = (FrameworkElement)window.FindName("ReviewPreparationBar");
                var cancelPreparation = (Button)window.FindName("CancelReviewPreparationButton");
                Assert.Equal(Visibility.Visible, preparationBar.Visibility);
                Assert.True(cancelPreparation.IsEnabled && cancelPreparation.IsTabStop);
                Assert.True(KeyboardNavigation.GetAcceptsReturn(cancelPreparation));
                Assert.False(vm.IsReviewMode);
                cancelPreparation.Command.Execute(cancelPreparation.CommandParameter);
                Assert.False(cancelPreparation.IsEnabled);
                pendingContexts.SetResult(contexts);
                FinishReviewPreparation(preparation);
                root.UpdateLayout();
                Assert.Equal(Visibility.Collapsed, preparationBar.Visibility);
                Assert.False(vm.IsReviewMode);
                reviewRepository.ReadOccurrences = originalReadOccurrences;
                root.UpdateLayout();
                Assert.Equal(Visibility.Visible, ((FrameworkElement)window.FindName("WordDetailsPanel")).Visibility);
                Assert.Equal(Visibility.Visible, summary.Visibility);
                Assert.Equal(word.DefinitionSummary, summary.Text);

                var maskToggle = (System.Windows.Controls.Primitives.ToggleButton)window.FindName("MaskDefinitionToggle");
                maskToggle.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, true);
                root.UpdateLayout();
                Assert.True(vm.IsDefinitionMasked);
                AssertSummaryHidden();
                maskToggle.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, false);
                root.UpdateLayout();
                Assert.False(vm.IsDefinitionMasked);
                Assert.Equal(Visibility.Visible, summary.Visibility);
                Assert.Equal(word.DefinitionSummary, summary.Text);

                Task StartReviewInLayout()
                {
                    var previous = SynchronizationContext.Current;
                    SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(root.Dispatcher));
                    try { return vm.StartReviewCommand.ExecuteAsync(null); }
                    finally { SynchronizationContext.SetSynchronizationContext(previous); }
                }

                void FinishReviewPreparation(Task operation)
                {
                    if (!operation.IsCompleted)
                    {
                        var frame = new System.Windows.Threading.DispatcherFrame();
                        _ = operation.ContinueWith(_ =>
                        {
                            root.Dispatcher.BeginInvoke(new Action(() => frame.Continue = false));
                        }, TaskScheduler.Default);
                        System.Windows.Threading.Dispatcher.PushFrame(frame);
                    }
                    operation.GetAwaiter().GetResult();
                }

                void AssertSummaryHidden()
                {
                    Assert.Equal(Visibility.Collapsed, summary.Visibility);
                    Assert.Empty(summary.Text);
                }

                // 导出完整词库不应取决于当前筛选是否匹配任何词条。
                vm.Words.Clear();
                root.Measure(new Size(900, 600));
                root.Arrange(new Rect(0, 0, 900, 600));
                root.UpdateLayout();
                Assert.True(((System.Windows.Controls.Button)window.FindName("ExportBackupButton")).IsEnabled);

                ((TabControl)window.FindName("MainTabs")).SelectedItem = window.FindName("SyncTab");
                var history = (Expander)window.FindName("SyncHistoryExpander");
                history.IsExpanded = true;
                root.Measure(new Size(900, 700));
                root.Arrange(new Rect(0, 0, 900, 700));
                root.UpdateLayout();
                var historyBitmap = new RenderTargetBitmap(900, 700, 96, 96, PixelFormats.Pbgra32);
                historyBitmap.Render(root);
                var historyEncoder = new PngBitmapEncoder();
                historyEncoder.Frames.Add(BitmapFrame.Create(historyBitmap));
                using (var file = File.Create(Path.Combine(Path.GetTempPath(), "wordcatcher-SyncHistory-900.png")))
                    historyEncoder.Save(file);
                history.IsExpanded = false;

                var jobsProxy = (InteractionTests.Proxy)syncRepo;
                foreach (var (name, enabled, status, expected) in new[]
                {
                    ("Waiting", true, (SyncStatus?)SyncStatus.Pending, SyncPageState.Waiting),
                    ("Complete", true, (SyncStatus?)SyncStatus.Synced, SyncPageState.Complete),
                    ("Disabled", false, (SyncStatus?)null, SyncPageState.Disabled),
                    ("Empty", true, (SyncStatus?)null, SyncPageState.Empty)
                })
                {
                    jobsProxy.Jobs.Clear();
                    if (status.HasValue)
                        jobsProxy.Jobs.Add(new SyncJob { Status = status.Value, Word = new Word { DisplayWord = "serendipity" } });
                    settingsService.Settings.Anki.Enabled = enabled;
                    syncVm.RefreshAsync().GetAwaiter().GetResult();
                    Assert.Equal(expected, syncVm.PageState);
                    ((TabControl)window.FindName("MainTabs")).SelectedItem = window.FindName("SyncTab");
                    root.Measure(new Size(900, 700));
                    root.Arrange(new Rect(0, 0, 900, 700));
                    root.UpdateLayout();
                    var bitmap = new RenderTargetBitmap(900, 700, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(root);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var file = File.Create(Path.Combine(Path.GetTempPath(), $"wordcatcher-Sync{name}-900.png"));
                    encoder.Save(file);
                    if (name == "Disabled")
                    {
                        var openSettings = (Button)window.FindName("OpenAnkiSettingsButton");
                        Assert.Equal(Visibility.Visible, openSettings.Visibility);
                        openSettings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.Same(window.FindName("SettingsTab"), ((TabControl)window.FindName("MainTabs")).SelectedItem);
                        Assert.Equal(4, ((TabControl)window.FindName("SettingsCategoryTabs")).SelectedIndex);
                    }
                }
            }
            catch (Exception ex) { failure = ex; }
            finally { ThemeManager.ApplyTheme(ThemeManager.LightMode, UiSettings.ThemePresetTeal); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    [Fact]
    public void NavigationHintClickNavigatesToHotkeySettingsAndReadingNoticeRendersInBothThemes()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            ReadingNotice? lightNotice = null;
            ReadingNotice? darkNotice = null;
            try
            {
                ThemeManager.ApplyTheme(ThemeManager.LightMode, UiSettings.ThemePresetTeal);
                var repo = DispatchProxy.Create<IWordRepository, LibraryViewModelTests.RepositoryProxy>();
                var (settingsVm, settingsService) = InteractionTests.Settings();
                settingsVm.InitializeAsync().GetAwaiter().GetResult();
                var syncRepo = DispatchProxy.Create<IWordRepository, InteractionTests.Proxy>();
                var syncVm = new SyncViewModel(syncRepo, DispatchProxy.Create<IAnkiSyncQueue, InteractionTests.Proxy>(), (ISettingsService)settingsService);
                var (lookupVm, _, _, _) = LookupViewModelTests.Create();
                var window = new LibraryWindow(new LibraryViewModel(repo, new WordCollectionEvents()), syncVm, settingsVm, new WordLookupViewModel(lookupVm));

                var mainTabs = (TabControl)window.FindName("MainTabs");
                var categoryTabs = (TabControl)window.FindName("SettingsCategoryTabs");
                var navHint = (FrameworkElement)window.FindName("NavigationHint");
                mainTabs.SelectedItem = window.FindName("LibraryTab");
                window.SelectSettingsCategory(3);
                mainTabs.SelectedItem = window.FindName("LibraryTab");

                navHint.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseLeftButtonUpEvent,
                    Source = navHint
                });
                Assert.Same(window.FindName("SettingsTab"), mainTabs.SelectedItem);
                Assert.Equal(0, categoryTabs.SelectedIndex);
                window.Hide();

                lightNotice = new ReadingNotice(() => { }, () => { });
                var lightRoot = (FrameworkElement)lightNotice.Content;
                lightRoot.Measure(new Size(440, 120));
                lightRoot.Arrange(new Rect(0, 0, lightRoot.DesiredSize.Width, lightRoot.DesiredSize.Height));
                lightRoot.UpdateLayout();
                var manualBtn = (Button)lightNotice.FindName("Manual");
                var actionBtn = (Button)lightNotice.FindName("ActionButton");
                Assert.Equal(Visibility.Visible, manualBtn.Visibility);
                Assert.Equal(Visibility.Visible, actionBtn.Visibility);
                Assert.True(manualBtn.ActualWidth > 0 && actionBtn.ActualWidth > 0);
                RenderState(lightRoot, "wordcatcher-reading-notice-light.png",
                    (int)Math.Ceiling(lightRoot.DesiredSize.Width),
                    (int)Math.Ceiling(lightRoot.DesiredSize.Height));

                ThemeManager.ApplyTheme(ThemeManager.DarkMode, UiSettings.ThemePresetTeal);
                darkNotice = new ReadingNotice(() => { }, () => { });
                var darkRoot = (FrameworkElement)darkNotice.Content;
                darkRoot.Measure(new Size(440, 120));
                darkRoot.Arrange(new Rect(0, 0, darkRoot.DesiredSize.Width, darkRoot.DesiredSize.Height));
                darkRoot.UpdateLayout();
                RenderState(darkRoot, "wordcatcher-reading-notice-dark.png",
                    (int)Math.Ceiling(darkRoot.DesiredSize.Width),
                    (int)Math.Ceiling(darkRoot.DesiredSize.Height));
            }
            catch (Exception ex) { failure = ex; }
            finally
            {
                lightNotice?.Close();
                darkNotice?.Close();
                ThemeManager.ApplyTheme(ThemeManager.LightMode, UiSettings.ThemePresetTeal);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        Assert.Null(failure);
    }

    [Fact]
    public void AllAppSymbolIconsUseBmpCodepointsAndIdealAntiAliasing()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var repo = DispatchProxy.Create<IWordRepository, LibraryViewModelTests.RepositoryProxy>();
                var vm = new LibraryViewModel(repo, new WordCollectionEvents());
                var (settingsVm, settingsService) = InteractionTests.Settings();
                settingsVm.InitializeAsync().GetAwaiter().GetResult();
                var syncRepo = DispatchProxy.Create<IWordRepository, InteractionTests.Proxy>();
                var syncVm = new SyncViewModel(syncRepo, DispatchProxy.Create<IAnkiSyncQueue, InteractionTests.Proxy>(), (ISettingsService)settingsService);
                var (lookupVm, _, _, _) = LookupViewModelTests.Create();
                lookupVm.StartLookupAsync(LookupViewModelTests.Capture()).GetAwaiter().GetResult();

                var libraryWindow = new LibraryWindow(vm, syncVm, settingsVm, new WordLookupViewModel(lookupVm));
                var lookupWindow = new LookupWindow(lookupVm);
                // When run outside Application.Current (already shut down by SettingsRendersWithActualApplicationResources),
                // verify BMP safety everywhere and Ideal anti-aliasing on all non-nested-template icons.
                AssertAllSymbolIconsClean(libraryWindow, lookupWindow, requireIdealAntiAliasing: false, renderMorePopup: true);
            }
            catch (Exception ex) { failure = ex; }
            finally { ThemeManager.ApplyTheme(ThemeManager.LightMode, UiSettings.ThemePresetTeal); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
        Assert.Null(failure);
    }

    private static void AssertAllSymbolIconsClean(
        LibraryWindow libraryWindow,
        LookupWindow lookupWindow,
        bool requireIdealAntiAliasing,
        bool renderMorePopup)
    {
        var libraryRoot = (FrameworkElement)libraryWindow.Content;
        var mainTabs = (TabControl)libraryWindow.FindName("MainTabs");
        var previousTab = mainTabs.SelectedItem;
        var previousCategory = ((RadioButton)libraryWindow.FindName("GeneralCategoryTab")).IsChecked == true
            ? "GeneralCategoryTab"
            : ((RadioButton)libraryWindow.FindName("PersonalizationCategoryTab")).IsChecked == true
                ? "PersonalizationCategoryTab"
                : ((RadioButton)libraryWindow.FindName("LookupCategoryTab")).IsChecked == true
                    ? "LookupCategoryTab"
                    : ((RadioButton)libraryWindow.FindName("AiCategoryTab")).IsChecked == true
                        ? "AiCategoryTab"
                        : ((RadioButton)libraryWindow.FindName("SyncCategoryTab")).IsChecked == true
                            ? "SyncCategoryTab"
                            : "AboutCategoryTab";

        foreach (var tabName in new[] { "LookupTab", "SyncTab", "SettingsTab", "LibraryTab" })
        {
            mainTabs.SelectedItem = libraryWindow.FindName(tabName);
            if (tabName == "SettingsTab")
            {
                foreach (var catName in new[] { "GeneralCategoryTab", "PersonalizationCategoryTab", "LookupCategoryTab", "AiCategoryTab", "SyncCategoryTab", "AboutCategoryTab" })
                {
                    ((RadioButton)libraryWindow.FindName(catName)).IsChecked = true;
                    libraryRoot.Measure(new Size(1180, 700));
                    libraryRoot.Arrange(new Rect(0, 0, 1180, 700));
                    libraryRoot.UpdateLayout();
                }
                ((RadioButton)libraryWindow.FindName(previousCategory)).IsChecked = true;
            }
            libraryRoot.Measure(new Size(1180, 700));
            libraryRoot.Arrange(new Rect(0, 0, 1180, 700));
            libraryRoot.UpdateLayout();
        }
        mainTabs.SelectedItem = previousTab;

        var importButton = (FrameworkElement)libraryWindow.FindName("ImportBackupButton");
        var popupContent = Assert.IsType<Border>(((FrameworkElement)importButton.Parent).Parent);
        popupContent.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/WordCatcher.App;component/Themes/DesignSystem.xaml", UriKind.Relative)
        });
        popupContent.Measure(new Size(300, 300));
        popupContent.Arrange(new Rect(0, 0, popupContent.DesiredSize.Width, popupContent.DesiredSize.Height));
        popupContent.UpdateLayout();
        if (renderMorePopup)
        {
            RenderState(popupContent, "wordcatcher-library-more-popup.png",
                (int)Math.Ceiling(popupContent.DesiredSize.Width),
                (int)Math.Ceiling(popupContent.DesiredSize.Height));
        }

        var lookupRoot = (FrameworkElement)lookupWindow.Content;
        lookupRoot.Measure(new Size(420, double.PositiveInfinity));
        lookupRoot.Arrange(new Rect(0, 0, 420, lookupRoot.DesiredSize.Height));
        lookupRoot.UpdateLayout();

        var icons = CollectSymbolIcons(libraryRoot)
            .Concat(CollectSymbolIcons(popupContent))
            .Concat(CollectSymbolIcons(lookupRoot))
            .Distinct()
            .ToList();

        Assert.NotEmpty(icons);
        var crispIcons = icons.OfType<WordCatcher.App.Controls.CrispSymbolIcon>().ToList();
        Assert.True(crispIcons.Count > 0, "Expected CrispSymbolIcon instances across measured views.");

        foreach (var crispIcon in crispIcons)
        {
            var codepoint = (uint)crispIcon.Symbol;
            var visualParent = VisualTreeHelper.GetParent(crispIcon);
            var parentInfo = $"{crispIcon.TemplatedParent?.GetType().Name ?? visualParent?.GetType().Name ?? crispIcon.Parent?.GetType().Name ?? "<none>"}";
            Assert.True(codepoint <= 0xFFFF, $"CrispSymbolIcon {crispIcon.Symbol} (0x{codepoint:X}) on {parentInfo} exceeds BMP.");
            if (visualParent is not null)
            {
                var path = FindVisualDescendant<System.Windows.Shapes.Path>(crispIcon);
                Assert.True(path is not null, $"Expected rendered Path inside CrispSymbolIcon {crispIcon.Symbol} (Parent={parentInfo}).");
                Assert.True(path!.Data is not null && !path.Data.Bounds.IsEmpty, $"Expected non-empty glyph geometry inside CrispSymbolIcon {crispIcon.Symbol}.");
                Assert.True(path.Data!.IsFrozen, $"Expected frozen geometry on CrispSymbolIcon {crispIcon.Symbol}.");
                Assert.False(path.UseLayoutRounding, $"Expected UseLayoutRounding=false on CrispSymbolIcon {crispIcon.Symbol} path.");
                Assert.False(path.SnapsToDevicePixels, $"Expected SnapsToDevicePixels=false on CrispSymbolIcon {crispIcon.Symbol} path.");

                var image = FindVisualDescendant<System.Windows.Controls.Image>(crispIcon);
                Assert.True(image?.Source is System.Windows.Media.Imaging.BitmapSource { IsFrozen: true, PixelWidth: > 0, PixelHeight: > 0 },
                    $"Expected frozen supersampled BitmapSource inside CrispSymbolIcon {crispIcon.Symbol} (Parent={parentInfo}).");
                Assert.Equal(BitmapScalingMode.NearestNeighbor, RenderOptions.GetBitmapScalingMode(image!));
            }
        }

        foreach (var icon in icons.OfType<Wpf.Ui.Controls.SymbolIcon>())
        {
            var codepoint = (uint)icon.Symbol;
            var visualParent = VisualTreeHelper.GetParent(icon);
            var parentInfo = $"{icon.TemplatedParent?.GetType().Name ?? visualParent?.GetType().Name ?? icon.Parent?.GetType().Name ?? "<none>"}";
            Assert.True(codepoint <= 0xFFFF, $"Symbol {icon.Symbol} (0x{codepoint:X}) on {parentInfo} exceeds BMP and truncates in WPF UTF-16 rendering.");
            if ((requireIdealAntiAliasing && visualParent is not null) || (visualParent is not null && icon.TemplatedParent is null))
            {
                var formatting = TextOptions.GetTextFormattingMode(icon);
                var rendering = TextOptions.GetTextRenderingMode(icon);
                Assert.True(formatting == TextFormattingMode.Ideal,
                    $"Expected Ideal TextFormattingMode on {icon.Symbol} (Name='{icon.Name}', Parent={parentInfo}), actual={formatting}.");
                Assert.True(rendering == TextRenderingMode.Grayscale,
                    $"Expected Grayscale TextRenderingMode on {icon.Symbol} (Name='{icon.Name}', Parent={parentInfo}), actual={rendering}.");
            }
        }
    }

    private static T? FindVisualDescendant<T>(DependencyObject root, Predicate<T>? predicate = null)
        where T : DependencyObject
    {
        var childCount = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < childCount; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match && (predicate == null || predicate(match)))
                return match;

            var nested = FindVisualDescendant(child, predicate);
            if (nested is not null)
                return nested;
        }

        return null;
    }

    private static IEnumerable<Wpf.Ui.Controls.IconElement> CollectSymbolIcons(DependencyObject root)
    {
        if (root is WordCatcher.App.Controls.CrispSymbolIcon or Wpf.Ui.Controls.SymbolIcon)
            yield return (Wpf.Ui.Controls.IconElement)root;

        var seen = new HashSet<DependencyObject>();
        if (root is Visual || root is System.Windows.Media.Media3D.Visual3D)
        {
            var childCount = VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < childCount; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (seen.Add(child))
                {
                    foreach (var nested in CollectSymbolIcons(child))
                        yield return nested;
                }
            }
        }

        foreach (var logicalChild in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (seen.Add(logicalChild))
            {
                foreach (var nested in CollectSymbolIcons(logicalChild))
                    yield return nested;
            }
        }

        if (root is Wpf.Ui.Controls.CardControl card)
        {
            if (card.Icon is WordCatcher.App.Controls.CrispSymbolIcon or Wpf.Ui.Controls.SymbolIcon && seen.Add(card.Icon))
                yield return card.Icon;
        }
        else if (root is Wpf.Ui.Controls.CardExpander expander)
        {
            if (expander.Icon is WordCatcher.App.Controls.CrispSymbolIcon or Wpf.Ui.Controls.SymbolIcon && seen.Add(expander.Icon))
                yield return expander.Icon;
        }
        else if (root is Wpf.Ui.Controls.NavigationViewItem navItem)
        {
            if (navItem.Icon is WordCatcher.App.Controls.CrispSymbolIcon or Wpf.Ui.Controls.SymbolIcon && seen.Add(navItem.Icon))
                yield return navItem.Icon;
        }
        else if (root is TabControl tabControl)
        {
            foreach (var tab in tabControl.Items.OfType<DependencyObject>())
            {
                if (seen.Add(tab))
                {
                    foreach (var nested in CollectSymbolIcons(tab))
                        yield return nested;
                }
            }
        }
    }

    private static void AssertNavigationAccent(Wpf.Ui.Controls.NavigationViewItem item)
    {
        var indicator = Assert.IsType<System.Windows.Shapes.Rectangle>(item.Template.FindName("ActiveRectangle", item));
        var brush = Assert.IsType<SolidColorBrush>(indicator.Fill);
        Assert.Equal(Color.FromRgb(15, 118, 110), brush.Color);
    }

    private static void RenderState(FrameworkElement root, string fileName, int width, int height)
    {
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        if (width >= 600 && root.TryFindResource("CanvasBrush") is Brush canvasBrush)
        {
            var bgVisual = new DrawingVisual();
            using (var context = bgVisual.RenderOpen())
                context.DrawRectangle(canvasBrush, null, new Rect(0, 0, width, height));
            bitmap.Render(bgVisual);
        }
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(Path.GetTempPath(), fileName));
        encoder.Save(file);
    }

    private static void SetExpanders(DependencyObject root, bool expanded)
    {
        if (root is Expander expander) expander.IsExpanded = expanded;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>()) SetExpanders(child, expanded);
    }
}
