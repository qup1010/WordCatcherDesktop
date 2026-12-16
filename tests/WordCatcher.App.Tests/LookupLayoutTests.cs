using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WordCatcher.App.ViewModels;
using WordCatcher.App.Views;
using WordCatcher.Core.Models;
using WordCatcher.App.Windows;

namespace WordCatcher.App.Tests;

[Collection("Application resource rendering")]
public class LookupLayoutTests
{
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
                var (vm, _, _, _) = LookupViewModelTests.Create();
                vm.StartLookupAsync(LookupViewModelTests.Capture()).GetAwaiter().GetResult();
                var window = new LookupWindow(vm);
                var root = (FrameworkElement)window.Content;
                foreach (var mode in new[] { "compact", "pinned", "expanded", "sense", "saved", "long" })
                {
                    if (mode == "pinned") ((ToggleButton)window.FindName("PinToggle")).IsChecked = true;
                    if (mode == "expanded") ((ToggleButton)window.FindName("PinToggle")).IsChecked = false;
                    if (mode == "expanded") vm.ToggleDetailsCommand.Execute(null);
                    if (mode == "saved") vm.SaveCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                    if (mode == "long")
                    {
                        vm.SelectedText = string.Join(" ", Enumerable.Repeat("This is a long sentence with enough detail to require wrapping.", 6));
                        vm.Word = vm.SelectedText;
                        vm.Definition = "这是一段需要换行显示的长句译文。";
                        vm.DisplayPosGroups = null;
                        vm.MemoryHook = null;
                        vm.IsDetailsExpanded = false;
                        vm.CanExpandDetails = false;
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
                        scroll.ScrollToVerticalOffset(230);
                        root.UpdateLayout();
                    }
                    Assert.InRange(root.ActualHeight, 200, 680);
                    if (mode == "compact") Assert.True(root.ActualHeight < 460);
                    var save = Descendants(root).OfType<Button>().Single(b => b.Name == "SaveWordButton");
                    if (mode == "saved") Assert.Equal("已收藏", save.Content);
                    if (mode == "long") Assert.Contains(Descendants(root).OfType<TextBox>(), text => text.Text == vm.SelectedText && text.TextWrapping == TextWrapping.Wrap && text.IsReadOnly);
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
