using System.Collections.ObjectModel;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SupOCR.Application;
using SupOCR.Domain;

namespace SupOCR.App;

public sealed class ReviewRow
{
    public ReviewItem Item { get; set; } = null!;
    public int Index { get; set; }

    public string IndexText => Index.ToString("0000");

    public string Preview => Item is null || string.IsNullOrEmpty(Item.EffectiveText)
        ? "(空)"
        : Item.EffectiveText.Replace("\n", " / ");

    public Brush StatusBrush
    {
        get
        {
            if (Item is null) return new SolidColorBrush(Colors.Gray);
            return Item.State switch
            {
                ReviewState.Confirmed => new SolidColorBrush(Colors.SeaGreen),
                ReviewState.SuggestionProposed => new SolidColorBrush(Colors.Orange),
                ReviewState.OcrFailed => new SolidColorBrush(Colors.IndianRed),
                ReviewState.OcrUncertain => new SolidColorBrush(Colors.Goldenrod),
                _ => new SolidColorBrush(Colors.Gray),
            };
        }
    }
}

public sealed partial class MainWindow : Window
{
    private readonly TaskService _service;
    private TaskDocument? _task;
    private List<ReviewItem> _allItems = new();
    private readonly ObservableCollection<ReviewRow> _rows = new();

    private ReviewRow? _current;

    public MainWindow()
    {
        App.Log("ctor:enter");
        InitializeComponent();
        App.Log("ctor:init-done");

        var tasksRoot = StorageLocator.ResolveTasks();
        App.Log("ctor:tasks=" + tasksRoot);

        _service = new TaskService(new TaskStore(tasksRoot));
        ItemList.ItemsSource = _rows;
        Title = "SupOCR - SUP/PGS 字幕 OCR";

        // Ctrl+Up / Ctrl+Down walk the list without leaving the text box focus.
        ItemList.KeyboardAccelerators[0].Invoked += (_, e) => { MoveSelection(1); e.Handled = true; };
        ItemList.KeyboardAccelerators[1].Invoked += (_, e) => { MoveSelection(-1); e.Handled = true; };

        Activated += OnFirstActivated;
        RootGrid.Loaded += (_, _) =>
        {
            FitToScreen();
            var size = AppWindow.Size;
            App.Log($"layout: app-window={size.Width}x{size.Height} root={RootGrid.ActualWidth}x{RootGrid.ActualHeight} scale={RootGrid.XamlRoot?.RasterizationScale}");
        };
        App.Log("ctor:done");
    }

    private void OnFirstActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated) return;
        Activated -= OnFirstActivated;

        try
        {
            var tasks = _service.ListTasks();
            App.Log("activated:tasks=" + tasks.Count);
            if (tasks.Count > 0) LoadTask(tasks[0].TaskId);
            App.Log("activated:loaded");
        }
        catch (Exception ex)
        {
            App.Log("activated failed: " + ex);
        }
    }

    /// <summary>
    /// Sizes the window against the work area rather than a fixed pixel size. On a
    /// scaled display a hard-coded 1440x900 overflows the desktop and clips the right
    /// pane, which is exactly the pane a reviewer needs.
    /// </summary>
    private void FitToScreen()
    {
        try
        {
            var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(
                AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary);

            var work = area.WorkArea;

            // WorkArea is in physical pixels; XAML lays out in logical pixels. The window
            // must be sized so that the *logical* area is big enough, or a scaled display
            // silently squeezes the three panes into a narrower space than they need.
            double scale = RootGrid.XamlRoot?.RasterizationScale ?? 1.0;
            int targetLogicalWidth = 1400;
            int targetLogicalHeight = 820;

            int width = (int)Math.Min(targetLogicalWidth * scale, work.Width * 0.96);
            int height = (int)Math.Min(targetLogicalHeight * scale, work.Height * 0.96);

            AppWindow.Resize(new Windows.Graphics.SizeInt32(width, height));
            AppWindow.Move(new Windows.Graphics.PointInt32(
                work.X + (work.Width - width) / 2,
                work.Y + (work.Height - height) / 2));
        }
        catch (Exception ex)
        {
            App.Log("FitToScreen failed: " + ex.Message);
        }
    }

    private async void OnAcceptAllClick(object sender, RoutedEventArgs e)
    {
        if (_task is null) return;

        var withSuggestion = _allItems.Where(i => i.ProposedText.Length > 0).ToList();
        if (withSuggestion.Count == 0)
        {
            StatusText.Text = "当前任务没有 AI 修改建议";
            return;
        }

        var confirm = new ContentDialog
        {
            Title = "批量接受建议",
            Content = $"将接受 {withSuggestion.Count} 条 AI 建议（仅限有建议的条目）。\n"
                    + "没有建议的条目不会被改动，不确定项也不会被当作已确认。",
            PrimaryButtonText = "接受",
            CloseButtonText = "取消",
            XamlRoot = Content.XamlRoot,
        };

        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;

        int applied = _service.AcceptSuggestions(_task.TaskId, withSuggestion.Select(i => i.EventId));

        _allItems = _service.BuildReviewItems(_task).ToList();
        ApplyFilter();
        UpdateFooter();
        StatusText.Text = $"已接受 {applied} 条建议";
    }

    private void SetBusy(bool busy, string? status = null)
    {
        BusyRing.IsActive = busy;
        if (status is not null) StatusText.Text = status;
    }

    private async void OnOpenClick(object sender, RoutedEventArgs e)
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        picker.FileTypeFilter.Add(".sup");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var file = await picker.PickSingleFileAsync();
        if (file is null) return;

        SetBusy(true, "正在解析…");

        try
        {
            var result = await Task.Run(() => _service.CreateTask(file.Path));
            LoadTask(result.TaskId);
            SetBusy(false, $"解析完成：{result.MergedEvents} 条字幕 / {result.Pages} 页");
        }
        catch (Exception ex)
        {
            SetBusy(false, "解析失败：" + ex.Message);
        }
    }

    private async void OnLoadTaskClick(object sender, RoutedEventArgs e)
    {
        var tasks = _service.ListTasks();
        if (tasks.Count == 0)
        {
            StatusText.Text = "没有找到任务";
            return;
        }

        var list = new ListView { Height = 320, Width = 460, SelectionMode = ListViewSelectionMode.Single };
        list.ItemsSource = tasks
            .Select(t => $"{Path.GetFileName(t.SourcePath)} · {t.Events.Count} 条 · {t.CreatedAt:MM-dd HH:mm}")
            .ToList();
        list.SelectedIndex = 0;

        var dialog = new ContentDialog
        {
            Title = "选择任务",
            Content = list,
            PrimaryButtonText = "打开",
            CloseButtonText = "取消",
            XamlRoot = Content.XamlRoot,
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary || list.SelectedIndex < 0) return;
        LoadTask(tasks[list.SelectedIndex].TaskId);
    }

    private void LoadTask(string taskId)
    {
        _task = _service.GetTask(taskId);
        _allItems = _service.BuildReviewItems(_task).ToList();

        bool hasRows = _allItems.Count > 0;
        ExportButton.IsEnabled = hasRows;
        AcceptAllButton.IsEnabled = hasRows;

        ApplyFilter();
        UpdateFooter();

        if (!hasRows)
        {
            SetBusy(false, "该文件没有解析出任何字幕事件");
        }
    }

    private void ApplyFilter()
    {
        if (_task is null) return;

        string filter = (FilterBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "全部";
        string search = SearchBox.Text?.Trim() ?? string.Empty;

        IEnumerable<ReviewItem> query = filter switch
        {
            "待校对" => _allItems.Where(i => !i.IsConfirmed),
            "有修改建议" => _allItems.Where(i => i.ProposedText.Length > 0),
            "不确定" => _allItems.Where(i => i.State == ReviewState.OcrUncertain),
            "OCR 失败" => _allItems.Where(i => i.State == ReviewState.OcrFailed),
            "已确认" => _allItems.Where(i => i.IsConfirmed),
            _ => _allItems,
        };

        if (search.Length > 0)
        {
            query = query.Where(i =>
                i.EffectiveText.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                i.ProposedText.Contains(search, StringComparison.OrdinalIgnoreCase));
        }

        var selectedId = _current?.Item.EventId;

        _rows.Clear();
        foreach (var item in query) _rows.Add(new ReviewRow { Item = item, Index = _allItems.IndexOf(item) });

        FilterCountText.Text = $"{_rows.Count} / {_allItems.Count}";

        if (selectedId is not null)
        {
            var again = _rows.FirstOrDefault(r => r.Item.EventId == selectedId);
            if (again is not null)
            {
                ItemList.SelectedItem = again;
                ItemList.ScrollIntoView(again);
                return;
            }
        }

        if (_rows.Count > 0 && ItemList.SelectedItem is null)
        {
            ItemList.SelectedIndex = 0;
            ItemList.ScrollIntoView(_rows[0]);
        }
    }

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e) => ApplyFilter();

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ItemList.SelectedItem is not ReviewRow row) return;


        _current = row;
        var item = row.Item;

        OcrText.Text = string.IsNullOrEmpty(item.OcrText) ? "(未识别)" : item.OcrText;
        SuggestionText.Text = string.IsNullOrEmpty(item.ProposedText) ? "(无建议)" : item.ProposedText;
        FinalBox.Text = item.FinalText;

        ReasonText.Text = string.IsNullOrEmpty(item.ChangeReason) ? string.Empty : "原因：" + item.ChangeReason;
        UncertainText.Text = string.IsNullOrEmpty(item.UncertainCharacters)
            ? string.Empty
            : "不确定字符：" + item.UncertainCharacters;

        ConfirmStateText.Text = item.IsConfirmed ? "已确认" : "尚未确认";
        TimeText.Text = Format(item.StartPts) + " -> " + Format(item.EndPts);

        AcceptButton.IsEnabled = item.ProposedText.Length > 0 && item.ProposedText != item.OcrText;
        RejectButton.IsEnabled = item.ProposedText.Length > 0;
        PrevButton.IsEnabled = ItemList.SelectedIndex > 0;
        NextButton.IsEnabled = ItemList.SelectedIndex < _rows.Count - 1;

        ShowImage(item.EventId);
    }

    private void MoveSelection(int delta)
    {
        int next = ItemList.SelectedIndex + delta;
        if (next >= 0 && next < _rows.Count) ItemList.SelectedIndex = next;
    }

    private void OnPrevClick(object sender, RoutedEventArgs e)
    {
        if (ItemList.SelectedIndex > 0) ItemList.SelectedIndex--;
    }

    private void OnNextClick(object sender, RoutedEventArgs e)
    {
        if (ItemList.SelectedIndex < _rows.Count - 1) ItemList.SelectedIndex++;
    }

    private void ShowImage(string eventId)
    {
        if (_task is null) { PreviewImage.Source = null; return; }

        var record = _task.Events.FirstOrDefault(ev => ev.EventId == eventId);
        if (record?.CropPath is null)
        {
            PreviewImage.Source = null;
            ImageInfoText.Text = "无图片";
            return;
        }

        var full = Path.Combine(_task.WorkDirectory, record.CropPath.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(full))
        {
            PreviewImage.Source = null;
            ImageInfoText.Text = "图片缺失";
            return;
        }

        PreviewImage.Source = new BitmapImage(new Uri(full));
        ImageInfoText.Text = record.CropWidth + "x" + record.CropHeight + " 原始字幕图";
    }

    private static string Format(long pts)
    {
        var ts = TimeSpan.FromTicks(pts * TimeSpan.TicksPerSecond / 90_000);
        return ts.ToString(@"hh\:mm\:ss\.fff");
    }

    private void OnFinalTextChanged(object sender, TextChangedEventArgs e)
    {
        // Saving is an explicit decision, not a keystroke side effect.
    }

    private void OnSaveTextClick(object sender, RoutedEventArgs e)
    {
        if (_task is null || _current is null) return;
        _service.ApplyReviewDecision(_task.TaskId, _current.Item.EventId,
            new ReviewDecision(ReviewDecisionKind.Edit, FinalBox.Text));
        RefreshCurrent(_current.Item.EventId, ItemList.SelectedIndex);
    }

    private void OnResetTextClick(object sender, RoutedEventArgs e)
    {
        if (_task is null || _current is null) return;
        _service.ApplyReviewDecision(_task.TaskId, _current.Item.EventId,
            new ReviewDecision(ReviewDecisionKind.Reset));
        RefreshCurrent(_current.Item.EventId, ItemList.SelectedIndex);
    }

    private void OnAcceptClick(object sender, RoutedEventArgs e)
    {
        if (_task is null || _current is null) return;

        var eventId = _current.Item.EventId;
        _service.ApplyReviewDecision(_task.TaskId, eventId, new ReviewDecision(ReviewDecisionKind.Accept));

        int index = ItemList.SelectedIndex;
        RefreshCurrent(eventId, index);
    }

    private void OnRejectClick(object sender, RoutedEventArgs e)
    {
        if (_task is null || _current is null) return;
        _service.ApplyReviewDecision(_task.TaskId, _current.Item.EventId,
            new ReviewDecision(ReviewDecisionKind.Reject));
        RefreshCurrent(_current.Item.EventId, ItemList.SelectedIndex);
    }

    private void RefreshCurrent(string? eventId, int fallbackIndex)
    {
        if (_task is null) return;

        _allItems = _service.BuildReviewItems(_task).ToList();
        ApplyFilter();

        if (eventId is not null)
        {
            var row = _rows.FirstOrDefault(r => r.Item.EventId == eventId);
            if (row is not null) { ItemList.SelectedItem = row; UpdateFooter(); return; }
        }

        if (fallbackIndex >= 0 && fallbackIndex < _rows.Count) ItemList.SelectedIndex = fallbackIndex;
        UpdateFooter();
    }

    private void UpdateFooter()
    {
        if (_task is null) return;

        var summary = ReviewSummariser.Summarise(_allItems);
        FooterText.Text =
            Path.GetFileName(_task.SourcePath) + " · " + _task.Events.Count + " 条 · " +
            "已确认 " + summary.Confirmed + " · 待校对 " + summary.Pending + " · " +
            "有建议 " + summary.WithSuggestion + " · 不确定 " + summary.OcrUncertain + " · " +
            "缺文本 " + summary.MissingText + " · 页 " + _task.Pages.Count;
    }

    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (_task is null) return;

        var summary = ReviewSummariser.Summarise(_allItems);

        if (summary.Pending > 0 || summary.MissingText > 0)
        {
            var warn = new ContentDialog
            {
                Title = "仍有未完成项",
                Content = "还有 " + summary.Pending + " 条未确认、" + summary.MissingText + " 条缺少文本。\n"
                        + "导出会写入已确认的文本，未确认的条目按 OCR 原文输出。",
                PrimaryButtonText = "仍然导出",
                CloseButtonText = "取消",
                XamlRoot = Content.XamlRoot,
            };

            if (await warn.ShowAsync() != ContentDialogResult.Primary) return;
        }

        try
        {
            var outcome = _service.ExportSrt(_task.TaskId);
            SetBusy(false, "已导出 " + outcome.Cues + " 条 → " + outcome.Path);
        }
        catch (Exception ex)
        {
            SetBusy(false, "导出失败：" + ex.Message);
        }
    }
}
