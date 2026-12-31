using System.Windows;
using System.Windows.Threading;
using WordCatcher.App.Services;
using WordCatcher.App.ViewModels;

namespace WordCatcher.App.Windows;

internal partial class ReadingNotice : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly LookupViewModel? _saved;
    private readonly Action? _ocr;
    private readonly Action? _manual;

    private ReadingNotice()
    {
        InitializeComponent();
        ThemeManager.SyncElementResources(this);
        _timer.Tick += (_, _) => Close();
        Closed += (_, _) => _timer.Stop();
        MouseEnter += (_, _) => _timer.Stop();
        MouseLeave += (_, _) => { if (IsVisible && ActionButton.IsEnabled) _timer.Start(); };
        Loaded += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            Left = area.Right - ActualWidth - 10;
            Top = area.Bottom - ActualHeight - 10;
            _timer.Start();
        };
    }

    internal ReadingNotice(LookupViewModel saved) : this()
    {
        _saved = saved;
        Message.Text = $"{saved.SavedStatusText} · {saved.Word}";
        if (!string.IsNullOrEmpty(saved.SyncStatusText)) Message.Text += "\n" + saved.SyncStatusText;
        if (!saved.CanUndoSave) ActionButton.Visibility = Visibility.Collapsed;
        ActionButton.ToolTip = string.IsNullOrEmpty(saved.SyncStatusText)
            ? "撤销本次收藏"
            : "撤销本地收藏，已同步的 Anki 卡片将保留";
    }

    internal ReadingNotice(Action ocr, Action manual) : this()
    {
        _ocr = ocr;
        _manual = manual;
        Message.Text = "未能读取选中文字";
        Manual.Visibility = Visibility.Visible;
        ActionButton.Content = "截图取词";
        _timer.Interval = TimeSpan.FromSeconds(8);
    }

    private void Manual_Click(object sender, RoutedEventArgs e)
    {
        Close();
        _manual?.Invoke();
    }

    private async void Action_Click(object sender, RoutedEventArgs e)
    {
        if (_saved == null)
        {
            Close();
            _ocr?.Invoke();
            return;
        }
        _timer.Stop();
        ActionButton.IsEnabled = false;
        await _saved.UndoSaveCommand.ExecuteAsync(null);
        if (!IsVisible) return;
        Message.Text = _saved.SavedStatusText;
        ActionButton.IsEnabled = true;
        if (!_saved.CanUndoSave) ActionButton.Visibility = Visibility.Collapsed;
        _timer.Interval = TimeSpan.FromSeconds(_saved.CanUndoSave ? 5 : 2);
        _timer.Start();
    }
}
