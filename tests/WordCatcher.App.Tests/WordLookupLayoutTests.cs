using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WordCatcher.App.ViewModels;
using WordCatcher.App.Views;
using WordCatcher.Core.Models;

namespace WordCatcher.App.Tests;

[Collection("Application resource rendering")]
public sealed class WordLookupLayoutTests
{
    [Theory]
    [InlineData(560, 400)]
    [InlineData(360, 320)]
    public void SaveAndUndoStayAdjacentAndVisibleInShortLookupPage(int width, int height)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var (lookup, _, repo, _) = LookupViewModelTests.Create();
                repo.Save = _ => Task.FromResult((new Word(), new Occurrence { Id = "test-context", WasCreated = true }, new SyncJob()));
                var pageVm = new WordLookupViewModel(lookup) { Query = "digital" };
                pageVm.SearchCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                var view = new WordLookupView { DataContext = pageVm };
                var save = (Button)view.FindName("LookupSaveButton");
                var undo = (Button)view.FindName("LookupUndoButton");
                var ai = (Button)view.FindName("LookupAiButton");
                Layout();
                Assert.Equal(Visibility.Collapsed, undo.Visibility);
                Assert.True(save.IsEnabled);
                lookup.SaveCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                Layout();

                Assert.False(save.IsEnabled);
                Assert.True(ai.IsEnabled);
                Assert.Equal(Visibility.Visible, undo.Visibility);
                var saveOrigin = save.TransformToAncestor(view).Transform(new Point());
                var undoOrigin = undo.TransformToAncestor(view).Transform(new Point());
                Assert.InRange(undoOrigin.Y, saveOrigin.Y - 1, saveOrigin.Y + 42);
                Assert.InRange(undoOrigin.Y + undo.ActualHeight, 0, height);
                Assert.InRange(undoOrigin.X + undo.ActualWidth, 0, width);

                undo.Command.Execute(undo.CommandParameter);
                Layout();
                Assert.Equal("test-context", repo.UndoneId);
                Assert.Equal(Visibility.Collapsed, undo.Visibility);
                Assert.True(save.IsEnabled);

                void Layout()
                {
                    view.Measure(new Size(width, height));
                    view.Arrange(new Rect(0, 0, width, height));
                    view.UpdateLayout();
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
    public void LookupPageRendersResultAtDesktopWidth()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var (lookupVm, _, _, _) = LookupViewModelTests.Create();
                var pageVm = new WordLookupViewModel(lookupVm) { Query = "digital" };
                pageVm.SearchCommand.ExecuteAsync(null).GetAwaiter().GetResult();

                var view = new WordLookupView { DataContext = pageVm };
                view.Measure(new Size(880, 620));
                view.Arrange(new Rect(0, 0, 880, 620));
                view.UpdateLayout();

                Assert.True(view.ActualWidth > 0);
                var actions = (WrapPanel)view.FindName("ResultActions");
                Assert.Equal(0, Grid.GetRow(actions));
                Assert.Equal(1, Grid.GetColumn(actions));
                Assert.True(lookupVm.HasResult);
                Assert.Equal(Visibility.Visible, view.FindName("QueryBox") is TextBox queryBox
                    ? queryBox.Visibility
                    : Visibility.Collapsed);

                var bitmap = new RenderTargetBitmap(880, 620, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(view);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var file = File.Create(Path.Combine(Path.GetTempPath(), "wordcatcher-WordLookup-880.png"));
                encoder.Save(file);

                view.Measure(new Size(560, 620));
                view.Arrange(new Rect(0, 0, 560, 620));
                view.UpdateLayout();
                Assert.Equal(1, Grid.GetRow(actions));
                Assert.Equal(2, Grid.GetColumnSpan(actions));
                var contextPanel = (FrameworkElement)view.FindName("ContextPanel");
                Assert.Equal(1, Grid.GetRow(contextPanel));
                Assert.Equal(0, Grid.GetColumn(contextPanel));
                var narrow = new RenderTargetBitmap(560, 620, 96, 96, PixelFormats.Pbgra32);
                narrow.Render(view);
                var narrowEncoder = new PngBitmapEncoder();
                narrowEncoder.Frames.Add(BitmapFrame.Create(narrow));
                using var narrowFile = File.Create(Path.Combine(Path.GetTempPath(), "wordcatcher-WordLookup-560.png"));
                narrowEncoder.Save(narrowFile);

                lookupVm.HasError = true;
                lookupVm.ErrorMessage = "重新生成失败，已保留原结果。";
                view.UpdateLayout();
                var error = (FrameworkElement)view.FindName("LookupErrorPanel");
                var result = (FrameworkElement)view.FindName("LookupResultScroll");
                Assert.True(error.ActualHeight > 0);
                Assert.True(result.ActualHeight > 0);
                Assert.True(result.TransformToAncestor(view).Transform(new Point()).Y >=
                    error.TransformToAncestor(view).Transform(new Point()).Y + error.ActualHeight - 1);
                var recovery = new RenderTargetBitmap(560, 620, 96, 96, PixelFormats.Pbgra32);
                recovery.Render(view);
                var recoveryEncoder = new PngBitmapEncoder();
                recoveryEncoder.Frames.Add(BitmapFrame.Create(recovery));
                using (var recoveryFile = File.Create(Path.Combine(Path.GetTempPath(), "wordcatcher-LookupRecovery-560.png"))) recoveryEncoder.Save(recoveryFile);
                lookupVm.HasError = false;

                var input = Assert.IsType<TextBox>(view.FindName("QueryBox"));
                input.Text = string.Empty;
                view.UpdateLayout();
                var placeholder = (FrameworkElement)input.Template.FindName("Placeholder", input);
                var placeholderX = placeholder.TransformToAncestor(input).Transform(new Point()).X;
                var caretX = input.GetRectFromCharacterIndex(0).X;
                Assert.True(Math.Abs(caretX - placeholderX) <= 2, $"Caret {caretX}, placeholder {placeholderX}");
                input.Text = "digital 数字化";
                input.SelectAll();
                Assert.Equal(input.Text, input.SelectedText);
                foreach (var scale in new[] { 1.25, 1.5, 2.0 })
                {
                    view.UpdateLayout();
                    var scaled = new RenderTargetBitmap((int)(560 * scale), (int)(620 * scale),
                        96 * scale, 96 * scale, PixelFormats.Pbgra32);
                    scaled.Render(view);
                    var scaledEncoder = new PngBitmapEncoder();
                    scaledEncoder.Frames.Add(BitmapFrame.Create(scaled));
                    using var scaledFile = File.Create(Path.Combine(Path.GetTempPath(), $"wordcatcher-WordLookup-{scale:0.00}.png"));
                    scaledEncoder.Save(scaledFile);
                }

                lookupVm.MemoryHook = null;
                lookupVm.ContextTranslation = string.Empty;
                view.Measure(new Size(880, 620));
                view.Arrange(new Rect(0, 0, 880, 620));
                view.UpdateLayout();
                Assert.Equal(Visibility.Collapsed, contextPanel.Visibility);
                var columns = (Grid)view.FindName("ResultColumns");
                Assert.Equal(0, columns.ColumnDefinitions[1].ActualWidth);

                var edit = (Button)view.FindName("LookupEditButton");
                var notes = (Control)view.FindName("LookupNotes");
                Assert.Equal(Visibility.Collapsed, notes.Visibility);
                edit.Command.Execute(null);
                view.UpdateLayout();
                Assert.Equal(Visibility.Visible, notes.Visibility);
                var note = (TextBox)notes.Template.FindName("NoteEditor", notes);
                Assert.True(note.IsEnabled && note.ActualHeight > 40);
                note.Text = "给没有原句的词补一条笔记";
                edit.Command.Execute(null);
                view.UpdateLayout();
                Assert.Equal("给没有原句的词补一条笔记", lookupVm.LearningNote);
                Assert.Equal(Visibility.Visible, notes.Visibility);
                Assert.Equal(0, columns.ColumnDefinitions[1].ActualWidth);
                lookupVm.LearningNote = string.Empty;

                pageVm.RecentLookups = [new WordCatcher.Core.Interfaces.QueryHistoryItem(
                    new WordCatcher.Core.Models.CaptureResult("digital", "WordCatcher", "查词页面", new(0, 0), DateTimeOffset.Now),
                    new WordCatcher.Core.Models.TranslationResult("digital", "", "adj.", "数字的；数码的", "", null, default, null, null))];
                var history = (StackPanel)view.FindName("LookupHistoryPanel");
                Assert.Equal(Visibility.Collapsed, history.Visibility);
                ((System.Windows.Controls.Primitives.ToggleButton)view.FindName("LookupHistoryToggle")).IsChecked = true;
                Assert.True(pageVm.HistoryExpanded);
                Assert.Equal(Visibility.Visible, history.Visibility);
                view.UpdateLayout();
                var historyBitmap = new RenderTargetBitmap(880, 620, 96, 96, PixelFormats.Pbgra32);
                historyBitmap.Render(view);
                var historyEncoder = new PngBitmapEncoder();
                historyEncoder.Frames.Add(BitmapFrame.Create(historyBitmap));
                using var historyFile = File.Create(Path.Combine(Path.GetTempPath(), "wordcatcher-LookupHistory-880.png"));
                historyEncoder.Save(historyFile);
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }
}
