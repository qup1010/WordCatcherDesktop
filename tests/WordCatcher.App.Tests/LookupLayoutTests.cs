using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WordCatcher.App.Services;
using WordCatcher.App.ViewModels;
using WordCatcher.App.Views;
using WordCatcher.Core.Models;
using WordCatcher.App.Windows;

namespace WordCatcher.App.Tests;

[Collection("Application resource rendering")]
public class LookupLayoutTests
{
    [Fact]
    public void SettingsPreviewRendersAllThreeCardSizesWithoutLookup()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var (vm, lookup, _, _) = LookupViewModelTests.Create();
                lookup.Lookup = _ => throw new InvalidOperationException("Preview must stay offline");
                BitmapSource Render(string mode) => LookupWindow.RenderPreview(vm, mode);
                var minimal = Render(UiSettings.PopupModeMinimal);
                var mini = Render(UiSettings.PopupModeMini);
                var full = Render(UiSettings.PopupModeFull);
                Assert.InRange(minimal.Width, 72, 340);
                Assert.Equal(352, mini.Width);
                Assert.Equal(420, full.Width);
                Assert.InRange(minimal.Height, 40, 100);
                Assert.InRange(mini.Height, 140, 290);
                Assert.InRange(full.Height, 300, 520);
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)));
        Assert.Null(failure);
    }

    [Fact]
    public void OutsideMouseDownDismissesVisibleUnpinnedCardWithoutActivation()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            LookupWindow? window = null;
            try
            {
                var (vm, _, _, _) = LookupViewModelTests.Create();
                window = new LookupWindow(vm) { ShowActivated = false };
                window.Show();
                Assert.True(window.PositionNearCursor(new ScreenPoint(100, 100)));
                Assert.False(window.IsActive);
                var origin = window.PointToScreen(new Point(0, 0));
                var inside = new ScreenPoint((int)origin.X + 8, (int)origin.Y + 8);
                var outside = new ScreenPoint(inside.X - 1000, inside.Y);
                bool ShouldQueue(ScreenPoint point) =>
                    Task.Run(() => window.ShouldQueueDismissForMouseDown(point)).GetAwaiter().GetResult();

                Assert.True(window.ContainsPhysicalPoint(inside));
                Assert.False(window.ContainsPhysicalPoint(outside));
                Assert.False(ShouldQueue(inside));
                window.DismissForMouseDown(inside);
                Assert.True(window.IsVisible);

                var menu = new ContextMenu
                {
                    PlacementTarget = (FrameworkElement)window.Content,
                    Placement = PlacementMode.Bottom,
                    VerticalOffset = 6,
                    Items = { new MenuItem { Header = "Copy" } }
                };
                menu.IsOpen = true;
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                menu.UpdateLayout();
                try
                {
                    var menuOrigin = menu.PointToScreen(new Point(0, 0));
                    var menuPoint = new ScreenPoint((int)menuOrigin.X + 10, (int)menuOrigin.Y + 10);
                    Assert.False(window.ContainsPhysicalPoint(menuPoint));
                    Assert.True(ShouldQueue(menuPoint));
                    window.DismissForMouseDown(menuPoint);
                    Assert.True(window.IsVisible);
                }
                finally { menu.IsOpen = false; }

                var pin = (ToggleButton)window.FindName("PinToggle");
                pin.IsChecked = true;
                Assert.False(ShouldQueue(outside));
                window.DismissForMouseDown(outside);
                Assert.True(window.IsVisible);
                pin.IsChecked = false;

                var closed = false;
                window.Closed += (_, _) => closed = true;
                var dismissal = Task.Run(() =>
                {
                    Assert.True(window.ShouldQueueDismissForMouseDown(outside));
                    return window.Dispatcher.InvokeAsync(() => window.DismissForMouseDown(outside));
                }).GetAwaiter().GetResult();
                dismissal.Wait();
                Assert.True(closed);
                Assert.False(window.ContainsPhysicalPoint(inside));
                Assert.False(ShouldQueue(outside));
                window = null;
            }
            catch (Exception ex) { failure = ex; }
            finally { window?.Close(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)));
        Assert.Null(failure);
    }

    [Fact]
    public void PopupDragHandleIsSeparateFromHeaderActions()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var (vm, _, _, _) = LookupViewModelTests.Create();
                var window = new LookupWindow(vm);
                var handle = Assert.IsType<Border>(window.FindName("HeaderDragHandle"));
                var dragArea = Assert.IsType<Border>(window.FindName("HeaderDragArea"));
                var speaker = Assert.IsAssignableFrom<ButtonBase>(window.FindName("SpeakButton"));

                Assert.Equal(72, handle.Width);
                Assert.Equal(18, handle.Height);
                Assert.Equal(Cursors.SizeAll.ToString(), handle.Cursor.ToString());
                Assert.Equal(Cursors.SizeAll.ToString(), dragArea.Cursor.ToString());
                Assert.DoesNotContain(speaker, Descendants(handle));
                Assert.DoesNotContain(speaker, Descendants(dragArea));
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    [Fact]
    public void RealDigitalEntryRendersCompactAndExpandedWithoutLosingFooter()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var (vm, service, _, _) = LookupViewModelTests.Create();
                vm.StartLookupAsync(LookupViewModelTests.Capture()).GetAwaiter().GetResult();
                var window = new LookupWindow(vm);
                var root = (FrameworkElement)window.Content;
                foreach (var mode in new[] { "compact", "pinned", "expanded", "sense", "saved", "long", "sentence-mini" })
                {
                    if (mode == "pinned") ((ToggleButton)window.FindName("PinToggle")).IsChecked = true;
                    if (mode == "expanded") ((ToggleButton)window.FindName("PinToggle")).IsChecked = false;
                    if (mode == "expanded") vm.ToggleDetailsCommand.Execute(null);
                    if (mode == "saved") vm.SaveCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                    if (mode == "long")
                    {
                        const string sentence = "When readers look up an unfamiliar word, they often remember it better if they can see how it was used in the sentence they were reading.";
                        service.Lookup = _ => Task.FromResult(new TranslationResult(sentence, "", "",
                            "读者查生词时，如果能看到这个词在刚读过的句子里是怎么用的，往往更容易记住它。", "", null,
                            WordCatcher.Core.Enums.LookupSource.MachineTranslation, null, null));
                        vm.StartLookupAsync(LookupViewModelTests.Capture(sentence)).GetAwaiter().GetResult();
                    }
                    if (mode == "sentence-mini")
                    {
                        vm.PopupMode = UiSettings.PopupModeMini;
                    }
                    root.Measure(new Size(420, double.PositiveInfinity));
                    root.Arrange(new Rect(0, 0, 420, root.DesiredSize.Height));
                    root.UpdateLayout();
                    if (mode == "sense")
                    {
                        root.Measure(new Size(420, double.PositiveInfinity));
                        root.Arrange(new Rect(0, 0, 420, root.DesiredSize.Height));
                        root.UpdateLayout();
                        var scroll = (ScrollViewer)window.FindName("ResultScroll");
                        var more = Descendants(root).OfType<Expander>().First(e => e.Header?.ToString()?.Contains("更多例句") == true && e.ActualHeight > 0);
                        var toggle = Descendants(more).OfType<ToggleButton>().First();
                        var collapsed = more.ActualHeight;
                        toggle.IsChecked = true;
                        root.UpdateLayout();
                        Assert.True(more.IsExpanded && more.ActualHeight > collapsed);
                        toggle.IsChecked = false;
                        root.UpdateLayout();
                        Assert.False(more.IsExpanded);
                        scroll.ScrollToVerticalOffset(230);
                        root.UpdateLayout();
                    }
                    Assert.InRange(root.ActualHeight, 200, 680);
                    if (mode == "compact") Assert.True(root.ActualHeight < 460);
                    var save = Descendants(root).OfType<Button>().Single(b => b.Name == "SaveWordButton");
                    if (mode == "saved") Assert.Equal("已收藏", save.Content);
                    if (mode is "long" or "sentence-mini")
                    {
                        var body = (FrameworkElement)window.FindName(mode == "long" ? "FullCardBody" : "CompactSentenceBody");
                        var translation = Descendants(body).OfType<TextBox>().Single(t => t.Text == vm.Definition && t.ActualHeight > 0);
                        FrameworkElement source = mode == "long"
                            ? Descendants(body).OfType<TextBox>().Single(t => t.Text == vm.SelectedText && t.TextWrapping == TextWrapping.Wrap && t.IsReadOnly)
                            : (TextBlock)window.FindName("SentencePreview");
                        Assert.True(source.ActualHeight > 0);
                        Assert.True(translation.TranslatePoint(new Point(0, translation.ActualHeight), root).Y <= source.TranslatePoint(new Point(), root).Y);
                    }
                    var position = save.TransformToAncestor(root).Transform(new Point(0, 0));
                    Assert.True(position.Y + save.ActualHeight <= root.ActualHeight);
                    var bitmap = new RenderTargetBitmap(420, (int)Math.Ceiling(root.DesiredSize.Height), 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(root);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var file = File.Create(Path.Combine(Path.GetTempPath(), $"wordcatcher-digital-{mode}.png"));
                    encoder.Save(file);
                }
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    [Theory]
    [InlineData(UiSettings.PopupModeMini, 352, "Light")]
    [InlineData(UiSettings.PopupModeMini, 352, "Dark")]
    [InlineData(UiSettings.PopupModeMinimal, 320, "Light")]
    public void CompactCardSavesWithoutMovingAndCollapsesWithDraftIntact(string mode, int width, string theme)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            LookupWindow? window = null;
            try
            {
                var (vm, service, repo, _) = LookupViewModelTests.Create();
                vm.IsPopup = true;
                vm.PopupMode = mode;
                repo.Save = _ => Task.FromResult((new Word(), new Occurrence { Id = "added", WasCreated = true }, new SyncJob()));
                window = new LookupWindow(vm);
                ThemeManager.ApplyTheme(theme, UiSettings.ThemePresetTeal);
                ThemeManager.SyncElementResources(window);
                var root = (FrameworkElement)window.Content;
                var full = (ContentControl)window.FindName("FullCardBody");
                var pin = (ToggleButton)window.FindName("PinToggle");
                var navigation = (StackPanel)window.FindName("ReadingNavigation");
                var collapse = (Button)window.FindName("CollapseCardButton");
                var undo = (Button)window.FindName("UndoWordButton");
                var save = (Button)window.FindName(mode == UiSettings.PopupModeMini ? "SaveWordButton" : "MinimalSaveButton");
                window.StartLookupAsync(LookupViewModelTests.Capture()).GetAwaiter().GetResult();
                service.Lookup = _ => throw new InvalidOperationException("Changing presentation must not repeat a query.");

                Layout(width, mode + "-ready");
                var height = root.ActualHeight;
                var copy = (Button)window.FindName("CopyResultButton");
                var copyLeft = copy.TranslatePoint(new Point(), root).X;
                var saveRight = save.TranslatePoint(new Point(save.ActualWidth, 0), root).X;
                AssertCompactBody();
                Assert.Empty(Descendants(full).OfType<TextBox>());
                Assert.True(save.IsEnabled);
                vm.SaveCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                Layout(width, mode + "-saved");
                Assert.Equal(height, root.ActualHeight);
                Assert.True(vm.CanUndoSave);
                Assert.False(save.IsEnabled);
                Assert.DoesNotContain("Enter 保存", vm.ShortcutHintText);
                if (mode == UiSettings.PopupModeMini)
                {
                    Assert.Equal(Visibility.Visible, undo.Visibility);
                    Assert.True(undo.ActualWidth > 20);
                    Assert.True(undo.TranslatePoint(new Point(), root).X >= saveRight);
                    Assert.Equal("已存入生词库", save.ToolTip);
                    Assert.Equal(copyLeft, copy.TranslatePoint(new Point(), root).X);
                    Assert.True(copyLeft >= undo.TranslatePoint(new Point(undo.ActualWidth, 0), root).X);
                }

                vm.ExpandToFullCommand.Execute(null);
                Layout(420, mode + "-expanded");
                Assert.Same(vm, full.Content);
                Assert.NotNull(full.ContentTemplate);
                Assert.True(full.ActualHeight > 40);
                Assert.Equal(Visibility.Visible, collapse.Visibility);
                Assert.Equal(Visibility.Visible, undo.Visibility);
                Assert.True(collapse.TranslatePoint(new Point(collapse.ActualWidth, 0), root).X <= 420);
                pin.IsChecked = true;
                Layout(420);
                Assert.Equal(Visibility.Collapsed, navigation.Visibility);
                Assert.Equal(mode == UiSettings.PopupModeMinimal ? Visibility.Collapsed : Visibility.Visible, collapse.Visibility);
                pin.IsChecked = false;

                var edit = (Button)window.FindName("EditNotesButton");
                edit.Command.Execute(null);
                Layout(420);
                var note = Descendants(full).OfType<TextBox>().Single(box => box.Name == "NoteEditor");
                Assert.True(note.IsEnabled && note.ActualHeight > 40);
                note.Text = "读到这里时的笔记";
                Descendants(full).OfType<TextBox>().Single(box => box.Name == "DefinitionEditor").Text = "手写释义";
                Layout(420, mode + "-draft");
                var actions = new[] { "SaveWordButton", "UndoWordButton", "PopupAiButton", "EditNotesButton", "CopyResultButton", "CollapseCardButton" };
                double right = 0;
                foreach (var name in actions)
                {
                    var action = (Button)window.FindName(name);
                    if (action.Visibility != Visibility.Visible) continue;
                    Assert.True(action.TranslatePoint(new Point(), root).X >= right, name);
                    right = action.TranslatePoint(new Point(action.ActualWidth, 0), root).X;
                }
                Assert.True(right <= 420);
                Assert.True(collapse.IsEnabled);
                collapse.Command.Execute(null);
                Layout(width, mode + "-returned");
                AssertCompactBody();
                Assert.True(vm.CanSave);
                Assert.Equal("更新当前语境", vm.SaveButtonText);
                if (vm.IsMiniMode) Assert.Contains("Enter 保存", vm.ShortcutHintText);
                Assert.Equal("手写释义", vm.EditDefinition);
                Assert.Equal("读到这里时的笔记", vm.LearningNote);

                vm.ExpandToFullCommand.Execute(null);
                Layout(420);
                Assert.True(full.ActualHeight > 40);
                Assert.Contains(Descendants(full).OfType<TextBox>(), t => t.Text == "手写释义");
                edit.Command.Execute(null);
                Layout(420);
                Assert.Contains(Descendants(full).OfType<TextBlock>(), t => t.Text.Contains("读到这里时的笔记"));
                vm.UndoSaveCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                Layout(420, mode + "-undone");
                Assert.Equal("added", repo.UndoneId);
                Assert.Equal(Visibility.Collapsed, undo.Visibility);
                Assert.True(vm.CanSave);
                Assert.Equal("读到这里时的笔记", vm.LearningNote);

                collapse.Command.Execute(null);
                Layout(width);
                AssertCompactBody();
                vm.ExpandToFullCommand.Execute(null);
                pin.IsChecked = true;
                service.Lookup = capture => Task.FromResult(LookupViewModelTests.Digital() with { Word = capture.SelectedText });
                window.StartLookupAsync(LookupViewModelTests.Capture("digitalized")).GetAwaiter().GetResult();
                Layout(420);
                Assert.Equal(Visibility.Visible, navigation.Visibility);
                Assert.True(vm.PreviousReadingCommand.CanExecute(null));
                vm.ClearPopupReadings();
                Layout(420);
                Assert.Equal(Visibility.Collapsed, navigation.Visibility);

                if (mode == UiSettings.PopupModeMini)
                {
                    pin.IsChecked = false;
                    vm.PopupMode = mode;
                    service.Lookup = capture => Task.FromResult(LookupViewModelTests.Digital() with
                    {
                        Word = capture.SelectedText, Reading = "/ɪˌlɛktrəʊɛnˌsɛfələˈɡræfɪkli/"
                    });
                    window.StartLookupAsync(LookupViewModelTests.Capture("electroencephalographically")).GetAwaiter().GetResult();
                    Layout(width, "long-word");
                    var word = (TextBlock)window.FindName("Headword");
                    var speak = (Button)window.FindName("SpeakButton");
                    Assert.True(word.ActualWidth > 0 && speak.ActualWidth >= 28);
                    Assert.True(word.TranslatePoint(new Point(word.ActualWidth, 0), root).X <= speak.TranslatePoint(new Point(), root).X);
                    Assert.True(speak.TranslatePoint(new Point(speak.ActualWidth, 0), root).X <= pin.TranslatePoint(new Point(), root).X);
                }

                void AssertCompactBody()
                {
                    Assert.Equal(mode, vm.PopupMode);
                    if (vm.IsMinimalMode)
                    {
                        Assert.True(((ScrollViewer)window.FindName("MinimalScroll")).ActualHeight > 40);
                        return;
                    }

                    Assert.Null(full.Content);
                    Assert.Null(full.ContentTemplate);
                    var miniBody = (StackPanel)window.FindName("MiniWordBody");
                    var definitions = Assert.Single(miniBody.Children.OfType<ItemsControl>());
                    Assert.Equal(2, definitions.Items.Count);
                    Assert.True(definitions.ActualHeight > 40);
                    Assert.True(((ScrollViewer)window.FindName("ResultScroll")).ActualHeight > 40);
                }

                void Layout(int cardWidth, string? image = null)
                {
                    for (var i = 0; i < 2; i++)
                    {
                        root.Measure(new Size(cardWidth, double.PositiveInfinity));
                        root.Arrange(new Rect(0, 0, cardWidth, root.DesiredSize.Height));
                        root.UpdateLayout();
                        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    }
                    if (vm.IsFullCard)
                    {
                        var scroll = (ScrollViewer)window.FindName("ResultScroll");
                        Assert.True(scroll.ActualHeight > 40);
                        Assert.Contains(Descendants(full).OfType<ItemsControl>(), list => list.HasItems && list.ActualHeight > 30);
                    }
                    if (image == null) return;
                    var bitmap = new RenderTargetBitmap(cardWidth, (int)Math.Ceiling(root.DesiredSize.Height), 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(root);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var file = File.Create(Path.Combine(Path.GetTempPath(), $"wordcatcher-card-{theme}-{image}.png"));
                    encoder.Save(file);
                }
            }
            catch (Exception ex) { failure = ex; }
            finally
            {
                window?.Close();
                ThemeManager.ApplyTheme(ThemeManager.LightMode, UiSettings.ThemePresetTeal);
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        Assert.Null(failure);
    }

    [Fact]
    public void MinimalExpandActionOnlyAppearsForMeasuredOverflow()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var (vm, _, _, _) = LookupViewModelTests.Create();
                vm.PopupMode = UiSettings.PopupModeMinimal;
                vm.StartLookupAsync(LookupViewModelTests.Capture()).GetAwaiter().GetResult();
                var window = new LookupWindow(vm);
                var root = (FrameworkElement)window.Content;
                var standard = (Border)window.FindName("StandardContent");
                Assert.Null(standard.Parent);
                var expansion = (Button)window.FindName("MinimalExpandButton");
                var scroll = (ScrollViewer)window.FindName("MinimalScroll");

                Layout();
                Assert.Equal(0, scroll.ScrollableHeight);
                Assert.Equal(Visibility.Collapsed, expansion.Visibility);

                vm.SelectedText = "A longer source sentence for checking actual scroll overflow in the card.";
                vm.Definition = string.Join("\n", Enumerable.Repeat("这是一行较长的译文，用于测试滚动区域。", 12));
                Layout();
                Assert.True(scroll.ScrollableHeight > 100);
                Assert.Equal(Visibility.Visible, expansion.Visibility);
                Assert.True(expansion.Focusable && expansion.IsTabStop);
                Assert.Equal("展开全文", System.Windows.Automation.AutomationProperties.GetName(expansion));
                Assert.Same(vm.ExpandToFullCommand, expansion.Command);

                vm.SaveFeedback = "保存失败，请检查本地存储后重试。";
                Layout(196);
                var status = Descendants(root).OfType<TextBlock>().First(t => t.Text == vm.SavedStatusText && t.ActualHeight > 0);
                Assert.True(scroll.ViewportHeight >= 44);
                Assert.True(scroll.ViewportHeight < 146);
                Assert.True(expansion.TranslatePoint(new Point(0, expansion.ActualHeight), root).Y <= 196);
                Assert.True(status.TranslatePoint(new Point(0, status.ActualHeight), root).Y <= 196);
                vm.SaveFeedback = string.Empty;

                vm.Definition = "短译文。";
                Layout();
                Assert.Equal(0, scroll.ScrollableHeight);
                Assert.Equal(Visibility.Collapsed, expansion.Visibility);

                vm.Definition = string.Join("\n", Enumerable.Repeat("长译文", 12));
                Layout();
                Assert.Equal(Visibility.Visible, expansion.Visibility);
                expansion.Command.Execute(expansion.CommandParameter);
                Layout();
                Assert.True(vm.IsFullCard);
                Assert.Same(window.FindName("StandardCardContainer"), standard.Parent);
                Assert.Same(vm, standard.DataContext);
                Assert.Same(vm.SaveCommand, ((Button)window.FindName("SaveWordButton")).Command);
                Assert.Equal(Visibility.Collapsed, expansion.Visibility);
                window.Close();

                void Layout(double maxHeight = double.PositiveInfinity)
                {
                    for (var i = 0; i < 3; i++)
                    {
                        root.Measure(new Size(310, maxHeight));
                        root.Arrange(new Rect(0, 0, 310, root.DesiredSize.Height));
                        root.UpdateLayout();
                        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    }
                }
            }
            catch (Exception ex) { failure = ex; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        Assert.Null(failure);
    }

    [Fact]
    public void SavedPopupAllowsAiUsingButtonAndShortcutButDisablesBothWhenBusy()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var (vm, lookup, _, _) = LookupViewModelTests.Create();
                var calls = 0;
                lookup.Lookup = _ =>
                {
                    calls++;
                    return Task.FromResult(LookupViewModelTests.Digital());
                };
                vm.StartLookupAsync(LookupViewModelTests.Capture()).GetAwaiter().GetResult();
                var window = new LookupWindow(vm);
                var root = (FrameworkElement)window.Content;
                vm.SaveCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                root.Measure(new Size(420, 620));
                root.Arrange(new Rect(0, 0, 420, 620));
                root.UpdateLayout();
                var ai = (Button)window.FindName("PopupAiButton");
                Assert.Same(vm.ForceAiCommand, ai.Command);
                Assert.True(vm.IsSaved);
                Assert.False(vm.CanSave);
                Assert.True(ai.IsEnabled);
                vm.IsSaving = true;
                Assert.False(ai.IsEnabled);
                Assert.Equal(((SolidColorBrush)window.FindResource("TextMutedBrush")).Color, ((SolidColorBrush)ai.Foreground).Color);
                Assert.False(window.TryHandleAiShortcut(Key.Enter, ModifierKeys.Control));
                Assert.Equal(1, calls);

                vm.IsSaving = false;
                Assert.True(ai.IsEnabled);
                Assert.False(window.TryHandleAiShortcut(Key.Enter, ModifierKeys.None));
                Assert.True(window.TryHandleAiShortcut(Key.Enter, ModifierKeys.Control));
                Assert.Equal(2, calls);
                window.Close();
            }
            catch (Exception ex) { failure = ex; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        Assert.Null(failure);
    }

    [Theory]
    [InlineData("LightTheme.xaml")]
    [InlineData("DarkTheme.xaml")]
    public void PopupReadingAndShortcutUseReadableThemeText(string theme)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var (vm, service, _, _) = LookupViewModelTests.Create();
                vm.StartLookupAsync(LookupViewModelTests.Capture()).GetAwaiter().GetResult();
                var window = new LookupWindow(vm);
                window.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri($"/WordCatcher.App;component/Themes/{theme}", UriKind.Relative)
                });
                var root = (FrameworkElement)window.Content;
                root.Measure(new Size(420, 620));
                root.Arrange(new Rect(0, 0, 420, 620));
                root.UpdateLayout();
                var reading = (TextBox)window.FindName("PopupReadingTextBox");
                var hint = (TextBlock)window.FindName("ShortcutHintTextBlock");
                var secondary = ((SolidColorBrush)window.FindResource("TextSecondaryBrush")).Color;
                var background = ((SolidColorBrush)window.FindResource("SurfaceBrush")).Color;
                Assert.Equal(secondary, ((SolidColorBrush)reading.Foreground).Color);
                Assert.Equal(secondary, ((SolidColorBrush)hint.Foreground).Color);
                Assert.Equal(1.0, hint.Opacity);
                Assert.InRange(reading.FontSize, 12, 14);
                Assert.True(Contrast(secondary, background) > 5);
                window.Close();
            }
            catch (Exception ex) { failure = ex; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        Assert.Null(failure);

        static double Contrast(Color x, Color y)
        {
            var a = Luminance(x);
            var b = Luminance(y);
            return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
        }

        static double Luminance(Color color) => .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
        static double Linear(byte channel) => channel / 255.0 <= .04045
            ? channel / 255.0 / 12.92 : Math.Pow((channel / 255.0 + .055) / 1.055, 2.4);
    }

    [Theory]
    [InlineData(UiSettings.PopupModeFull, "OcrSourceText")]
    [InlineData(UiSettings.PopupModeMini, "OcrSourceText")]
    [InlineData(UiSettings.PopupModeMinimal, "MinimalOcrSourceText")]
    [InlineData("main", "MainOcrSourceText")]
    public void OcrSentenceIsInteractiveWhileTranslationIsPendingAndAfterFailure(string mode, string sourceName)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            LookupWindow? window = null;
            try
            {
                const string sentence = "Digital, then digital.";
                var (vm, lookup, _, _) = LookupViewModelTests.Create();
                var pending = new TaskCompletionSource<TranslationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                lookup.Lookup = _ => pending.Task;
                var capture = LookupViewModelTests.Capture(sentence) with { SourceProcess = "ScreenOcr", Sentence = sentence };
                var dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                FrameworkElement root;
                FrameworkElement namedView;
                Task initial;
                if (mode == "main")
                {
                    var page = new WordLookupViewModel(vm);
                    root = namedView = new WordLookupView { DataContext = page };
                    initial = page.OpenHandoffAsync(new MainWindowLookupHandoff(
                        capture, null, null, false, false, false, null, null, false, false, false));
                }
                else
                {
                    vm.PopupMode = mode;
                    window = new LookupWindow(vm);
                    root = (FrameworkElement)window.Content;
                    namedView = window;
                    initial = window.StartLookupAsync(capture);
                }

                void Layout()
                {
                    root.Measure(mode == "main" ? new Size(720, 600) : new Size(420, double.PositiveInfinity));
                    root.Arrange(new Rect(new Point(), root.DesiredSize));
                    root.UpdateLayout();
                }

                Layout();
                Assert.False(initial.IsCompleted);
                Assert.False(vm.HasResult);
                var text = Assert.IsAssignableFrom<TextBlock>(namedView.FindName(sourceName));
                Assert.True(text.ActualHeight > 0);
                Assert.Equal(sentence, text.Text);
                var links = text.Inlines.OfType<Hyperlink>().ToArray();
                Assert.Equal(3, links.Length);
                Assert.Same(vm.SelectOcrTokenCommand, links[^1].Command);
                Assert.Same(vm.OcrSentenceTokens[2], links[^1].CommandParameter);
                Assert.True(links[^1].IsEnabled);

                if (mode == UiSettings.PopupModeFull)
                {
                    var bitmap = new RenderTargetBitmap(420, (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(root);
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(bitmap));
                    using var image = File.Create(Path.Combine(Path.GetTempPath(), "wordcatcher-OcrPending.png"));
                    png.Save(image);
                }

                pending.SetException(new InvalidOperationException("Test translation unavailable"));
                var frame = new DispatcherFrame();
                _ = initial.ContinueWith(_ =>
                {
                    dispatcher.BeginInvoke(new Action(() => frame.Continue = false));
                }, TaskScheduler.Default);
                Dispatcher.PushFrame(frame);
                initial.GetAwaiter().GetResult();
                Layout();
                Assert.True(vm.HasError);
                Assert.True(text.ActualHeight > 0);
                Assert.True(links[^1].IsEnabled);

                CaptureResult? selected = null;
                lookup.Lookup = word => { selected = word; return Task.FromResult(LookupViewModelTests.Digital()); };
                vm.SelectOcrTokenCommand.ExecuteAsync(links[^1].CommandParameter).GetAwaiter().GetResult();
                Assert.Equal(14, selected?.SentenceOffset);
                Assert.Equal(sentence, selected?.Sentence);
                Assert.True(vm.HasResult);
                Assert.False(vm.HasError);
                Assert.Same(links[^1], text.Inlines.OfType<Hyperlink>().Last());
            }
            catch (Exception ex) { failure = ex; }
            finally
            {
                window?.Close();
                SynchronizationContext.SetSynchronizationContext(null);
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        Assert.Null(failure);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject node)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
