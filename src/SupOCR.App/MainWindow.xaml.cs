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
    private int _cropWidth;
    private int _cropHeight;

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

        // The compiled-in icon resource covers Explorer and the taskbar; an unpackaged
        // WinUI window still starts with the default icon, so the title bar and Alt-Tab
        // have to be told explicitly.
        try
        {
            var ico = Path.Combine(AppContext.BaseDirectory, "Assets", "supocr.ico");
            if (File.Exists(ico)) AppWindow.SetIcon(ico);
            else App.Log("icon missing: " + ico);
        }
        catch (Exception ex)
        {
            App.Log("SetIcon failed: " + ex.Message);
        }

        // Ctrl+Up / Ctrl+Down walk the list without leaving the text box focus.
        ItemList.KeyboardAccelerators[0].Invoked += (_, e) => { MoveSelection(1); e.Handled = true; };
        ItemList.KeyboardAccelerators[1].Invoked += (_, e) => { MoveSelection(-1); e.Handled = true; };

        // A reviewer drags the window constantly; the preview has to follow the pane or a
        // wide crop is either clipped or left too small to read.
        ImageScroller.SizeChanged += (_, _) => ApplyPreviewZoom();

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

        // Auto OCR only makes sense while pages are still outstanding; offering it on a
        // finished task invites a second bill for text that is already there.
        AutoButton.IsEnabled = _task.PendingPages > 0;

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

        FitPreview(record.CropWidth, record.CropHeight);
    }

    /// <summary>
    /// Sizes the preview so a crop is enlarged enough to read but never beyond a sane zoom.
    ///
    /// Subtitle crops range from a 120x40 two-character cue to a 1920x200 full-width line.
    /// Plain uniform scaling blows the small ones up to pane width until a glyph reads as
    /// texture, and leaves the large ones unaffected. The rule is therefore: fit the pane,
    /// but cap the enlargement at 3x of the crop's own pixels and never exceed the pane.
    /// </summary>
    private void FitPreview(int cropWidth, int cropHeight)
    {
        _cropWidth = cropWidth;
        _cropHeight = cropHeight;
        ApplyPreviewZoom();
    }

    private void ApplyPreviewZoom()
    {
        if (_cropWidth <= 0 || _cropHeight <= 0) return;

        double raster = PreviewImage.XamlRoot?.RasterizationScale ?? 1.0;
        const double MaxEnlargement = 3.0;

        // Logical units are what XAML lays out in; the crop is measured in physical pixels.
        double naturalWidth = _cropWidth / raster;
        double naturalHeight = _cropHeight / raster;

        // The pane, not the image, decides the ceiling. Capping the image at its own size
        // let a wide crop overflow the pane and be clipped, which reads exactly like a
        // truncated subtitle even though the crop underneath is complete.
        double paneWidth = ImageScroller.ActualWidth > 48 ? ImageScroller.ActualWidth - 40 : naturalWidth;
        double paneHeight = ImageScroller.ActualHeight > 48 ? ImageScroller.ActualHeight - 40 : naturalHeight;

        double fit = Math.Min(paneWidth / naturalWidth, paneHeight / naturalHeight);
        double zoom = Math.Min(fit, MaxEnlargement);

        PreviewImage.Width = Math.Max(1, naturalWidth * zoom);
        PreviewImage.Height = Math.Max(1, naturalHeight * zoom);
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

    /// <summary>
    /// Runs the direct OCR channel from the desktop app.
    ///
    /// The page images were composed for one of two readers and the choice is baked into
    /// them, so the dialog asks which channel will read them rather than guessing from a
    /// model name. Nothing is sent until the user confirms, and the run reports what it
    /// actually did rather than closing silently on a partial failure.
    /// </summary>
    private async void OnAutoOcrClick(object sender, RoutedEventArgs e)
    {
        if (_task is null) return;

        var endpointBox = new TextBox
        {
            Header = "接口地址",
            Text = "https://api.deepseek.com/v1/tools/ocr",
            PlaceholderText = "https://api.deepseek.com/v1/tools/ocr",
        };

        var keyBox = new PasswordBox
        {
            Header = "API 密钥",
            PlaceholderText = "Bearer token",
        };

        var modeBox = new ComboBox { Header = "通道", SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        modeBox.Items.Add("文档 OCR（按页计费，页面 40 槽）");
        modeBox.Items.Add("聊天视觉模型（按 token 计费，页面 12 槽）");

        var limitBox = new NumberBox
        {
            Header = "最多处理页数（0 表示不限制）",
            Value = 0,
            Minimum = 0,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
        };

        var panel = new StackPanel { Spacing = 10, Width = 460 };
        panel.Children.Add(modeBox);
        panel.Children.Add(endpointBox);
        panel.Children.Add(keyBox);
        panel.Children.Add(limitBox);
        panel.Children.Add(new TextBlock
        {
            Text = "只处理尚未识别或已过期的页；已识别的页不会被重新计费。"
                 + "通道必须与建任务时选的页模式一致，否则需要先重建任务。",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Opacity = 0.7,
        });

        var dialog = new ContentDialog
        {
            Title = "自动识别（Direct API）",
            Content = panel,
            PrimaryButtonText = "开始",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        var apiKey = (keyBox.Password ?? string.Empty).Trim();
        if (apiKey.Length == 0)
        {
            StatusText.Text = "没有填写密钥，未发起任何请求";
            return;
        }

        bool documentMode = modeBox.SelectedIndex == 0;
        var endpoint = (endpointBox.Text ?? string.Empty).Trim();

        SupOCR.Ocr.IOcrEngine engine = documentMode
            ? new SupOCR.Ocr.DeepSeekOcrEngine(new SupOCR.Ocr.DeepSeekOcrOptions
            {
                ApiKey = apiKey,
                Endpoint = endpoint.Length == 0 ? "https://api.deepseek.com/v1/tools/ocr" : endpoint,
            })
            : new SupOCR.Ocr.OpenAiCompatibleOcrEngine(new SupOCR.Ocr.OcrEngineOptions
            {
                Endpoint = endpoint,
                Model = "vision",
                ApiKey = apiKey,
            });

        int limit = double.IsNaN(limitBox.Value) || limitBox.Value <= 0 ? 0 : (int)limitBox.Value;

        SetBusy(true, "正在识别…");
        AutoButton.IsEnabled = false;

        var progress = new Progress<OcrRunProgress>(p =>
            StatusText.Text = $"识别中 {p.PagesDone}/{p.PagesTotal} 页，已填 {p.EventsFilled} 条");

        try
        {
            var runner = new OcrRunner(_service, engine);
            var options = new OcrRunOptions { LimitPages = limit == 0 ? null : limit };

            var result = await Task.Run(() => runner.RunAsync(_task.TaskId, options, progress, CancellationToken.None));

            string summary = $"完成 {result.PagesProcessed} 页，填入 {result.EventsFilled} 条"
                           + (result.PagesFailed > 0 ? $"，失败 {result.PagesFailed} 页" : string.Empty);

            LoadTask(_task.TaskId);
            SetBusy(false, summary);

            if (result.Failures.Count > 0)
            {
                var detail = string.Join("\n", result.Failures.Take(8));
                await new ContentDialog
                {
                    Title = "识别报告",
                    Content = new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
                    CloseButtonText = "知道了",
                    XamlRoot = Content.XamlRoot,
                }.ShowAsync();
            }
        }
        catch (Exception ex)
        {
            SetBusy(false, "识别失败：" + ex.Message);
        }
        finally
        {
            AutoButton.IsEnabled = _task is not null && _task.PendingPages > 0;
        }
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
