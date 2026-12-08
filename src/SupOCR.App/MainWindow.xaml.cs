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

    /// <summary>
    /// List position, plus which block of the event this row is. An event that holds a top
    /// note and a dialogue line appears twice, and without this suffix the two rows read as
    /// duplicates of each other.
    /// </summary>
    public string IndexText => Item is null || Item.RegionIndex == 0
        ? Index.ToString("0000")
        : Index.ToString("0000") + "." + Item.RegionIndex;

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

    /// <summary>
    /// Endpoint, model and key for the two optional channels, kept between runs. Read once at
    /// construction so a dialog can be filled from it instead of asking for the same
    /// credentials for every film.
    /// </summary>
    private readonly ApiSettingsStore _settingsStore;
    private ApiSettings _settings;

    private TaskDocument? _task;
    private List<ReviewItem> _allItems = new();
    private readonly ObservableCollection<ReviewRow> _rows = new();

    private ReviewRow? _current;
    private int _cropWidth;
    private int _cropHeight;

    /// <summary>Cancels the run in flight. Replaced at the start of every cancellable run.</summary>
    private CancellationTokenSource? _runCts;

    /// <summary>
    /// Watches the open task's document for writes from another process.
    ///
    /// The desktop app and the MCP server are two front ends over one store, and a film is
    /// routinely read through MCP while this window is open. Without a watch the window keeps
    /// the document it loaded at open time: the footer still says "缺文本 582 · 未识别 48 页"
    /// and half the list reads "(空)" after the other process has already filled all of it.
    /// </summary>
    private FileSystemWatcher? _taskWatcher;

    /// <summary>Collapses the burst of events one atomic replace produces into a single reload.</summary>
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _reloadTimer;

    public MainWindow()
    {
        App.Log("ctor:enter");
        InitializeComponent();
        App.Log("ctor:init-done");

        var tasksRoot = StorageLocator.ResolveTasks();
        App.Log("ctor:tasks=" + tasksRoot);

        _service = new TaskService(new TaskStore(tasksRoot));

        // Settings live beside the task store, not in the per-user profile: the tool is
        // portable and its data root is already the thing the user chose.
        _settingsStore = new ApiSettingsStore(Path.GetDirectoryName(tasksRoot) ?? tasksRoot);
        _settings = _settingsStore.Load();
        App.Log("ctor:settings=" + _settingsStore.FilePath);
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

        // Logged so a blank window can be attributed: if the log stops after this line the
        // problem is in the XAML load, not in a later handler.
        App.Log("ctor:icon-done");

        // Ctrl+Up / Ctrl+Down walk the list without leaving the text box focus.
        ItemList.KeyboardAccelerators[0].Invoked += (_, e) => { MoveSelection(1); e.Handled = true; };
        ItemList.KeyboardAccelerators[1].Invoked += (_, e) => { MoveSelection(-1); e.Handled = true; };

        // A reviewer drags the window constantly; the preview has to follow the pane or a
        // wide crop is either clipped or left too small to read.
        ImageScroller.SizeChanged += (_, _) => ApplyPreviewZoom();

        // A one-line content swap, used only to tell "WinUI cannot paint here" apart from
        // "this window's XAML cannot paint here".
        if (Environment.GetEnvironmentVariable("SUPOCR_MINIMAL_UI") == "1")
        {
            var panel = new Grid { Background = new SolidColorBrush(Colors.DarkOrange) };
            panel.Children.Add(new TextBlock
            {
                Text = "MINIMAL PROBE 最小渲染测试",
                FontSize = 32,
                Foreground = new SolidColorBrush(Colors.Black),
                Margin = new Thickness(40),
            });
            Content = panel;
            App.Log("minimal UI installed");
        }

        Activated += OnFirstActivated;
        RootGrid.Loaded += (_, _) =>
        {
            // Resizing the window from Loaded races the first composition: the app ends up
            // with a complete element tree -- UI Automation finds and even rects every
            // button -- while the client area paints blank, because the swap chain was
            // resized before it had produced a frame. Deferring by one dispatcher turn lets
            // the first frame land, and the resize then composites normally.
            if (Environment.GetEnvironmentVariable("SUPOCR_NO_FIT") == "1")
            {
                App.Log("FitToScreen skipped by SUPOCR_NO_FIT");
            }
            else
            {
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                            FitToScreen();
                });
            }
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

        ReloadTask();
        ApplyFilter();
        UpdateFooter();
        StatusText.Text = $"已接受 {applied} 条建议";
    }

    private void SetBusy(bool busy, string? status = null)
    {
        BusyRing.IsActive = busy;
        CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (status is not null) StatusText.Text = status;
    }

    /// <summary>
    /// Starts a cancellable unit of work.
    ///
    /// The token is captured by the run itself, not by the UI: cancelling marks the run
    /// stopped and lets it release its page lease, so a cancelled page is retryable rather
    /// than stuck as leased until the lease expires.
    /// </summary>
    private CancellationToken BeginRun()
    {
        _runCts?.Dispose();
        _runCts = new CancellationTokenSource();
        return _runCts.Token;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        if (_runCts is null) return;
        _runCts.Cancel();
        StatusText.Text = "正在停止…";
    }

    /// <summary>
    /// Imports a SUP file, asking for the page mode first.
    ///
    /// Slot count is baked into the page images and decides which Direct API channel can
    /// read them, so it has to be chosen before composition. Defaulting silently would
    /// hand a per-page endpoint a page it reads at a third of the density it could.
    /// </summary>
    private async void OnOpenClick(object sender, RoutedEventArgs e)
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        picker.FileTypeFilter.Add(".sup");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var file = await picker.PickSingleFileAsync();
        if (file is null) return;

        var modeBox = new ComboBox
        {
            Header = "页模式",
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        modeBox.Items.Add("文档 OCR · 40 槽 / 1920x3280（按页计费通道，页数约为 1/3）");
        modeBox.Items.Add("Agent · 12 槽 / 1920x1280（聊天视觉通道，标签回显更稳）");
        modeBox.Items.Add("紧凑 · 8 槽 / 1920x1280（模型频繁漏标签时使用）");

        var modeDialog = new ContentDialog
        {
            Title = "导入 " + Path.GetFileName(file.Path),
            Content = new StackPanel
            {
                Spacing = 10,
                Width = 480,
                Children =
                {
                    modeBox,
                    new TextBlock
                    {
                        Text = "页模式决定每页放多少条字幕，导入后由页面图片固化；"
                             + "选错可以在任务里用「重建页面」切换，已识别的文本会保留。",
                        TextWrapping = TextWrapping.Wrap,
                        FontSize = 12,
                        Opacity = 0.7,
                    },
                },
            },
            PrimaryButtonText = "导入",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };

        if (await modeDialog.ShowAsync() != ContentDialogResult.Primary) return;

        var layout = modeBox.SelectedIndex switch
        {
            0 => SupOCR.Rendering.PageLayoutPresets.DocumentOcr,
            2 => SupOCR.Rendering.PageLayoutPresets.Compact,
            _ => SupOCR.Rendering.PageLayoutPresets.Agent,
        };

        SetBusy(true, "正在解析…");

        try
        {
            var result = await Task.Run(() => _service.CreateTask(file.Path, null,
                new TaskBuildOptions { Layout = layout }));

            LoadTask(result.TaskId);
            SetBusy(false, $"解析完成：{result.MergedEvents} 条字幕 / {result.Pages} 页 / {layout.MaxSlots} 槽");
        }
        catch (Exception ex)
        {
            SetBusy(false, "解析失败：" + ex.Message);
        }
    }

    private async void OnLoadTaskClick(object sender, RoutedEventArgs e)
    {
        var tasks = _service.ListTasks();
        var damaged = _service.ListDamagedTasks();

        if (tasks.Count == 0 && damaged.Count == 0)
        {
            StatusText.Text = "没有找到任务";
            return;
        }

        if (tasks.Count == 0)
        {
            var reasons = string.Join("\n", damaged.Select(d => $"{d.TaskId}: {d.Reason}"));
            await new ContentDialog
            {
                Title = "任务都无法读取",
                Content = new TextBlock
                {
                    Text = reasons,
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true,
                },
                CloseButtonText = "知道了",
                XamlRoot = Content.XamlRoot,
            }.ShowAsync();
            return;
        }

        var list = new ListView { Height = 320, Width = 460, SelectionMode = ListViewSelectionMode.Single };
        // A damaged directory is listed but cannot be opened; showing it makes the problem
        // visible instead of leaving the user wondering why a film is missing.
        var entries = tasks
            .Select(t => new { Id = t.TaskId, Text = $"{Path.GetFileName(t.SourcePath)} · {t.Events.Count} 条 · {t.CreatedAt:MM-dd HH:mm}" })
            .Concat(damaged.Select(d => new { Id = d.TaskId, Text = $"⚠ {d.TaskId} · {d.Reason}" }))
            .ToList();

        list.ItemsSource = entries.Select(x => x.Text).ToList();
        list.SelectedIndex = 0;

        var dialog = new ContentDialog
        {
            Title = "选择任务",
            Content = list,
            PrimaryButtonText = "打开",
            SecondaryButtonText = "删除",
            CloseButtonText = "取消",
            XamlRoot = Content.XamlRoot,
        };

        var choice = await dialog.ShowAsync();
        if (choice == ContentDialogResult.None || list.SelectedIndex < 0) return;

        // Resolve by id: the list holds damaged entries too, so an index into "tasks" would
        // point at the wrong film as soon as one is present.
        var pickedId = entries[list.SelectedIndex].Id;
        var picked = tasks.FirstOrDefault(t => t.TaskId == pickedId);
        var damagedEntry = damaged.FirstOrDefault(d => d.TaskId == pickedId);

        if (picked is null)
        {
            if (choice == ContentDialogResult.Secondary && damagedEntry is not null)
            {
                _service.DeleteTask(damagedEntry.TaskId);
                StatusText.Text = "已删除损坏的任务 " + damagedEntry.TaskId;
            }
            else
            {
                StatusText.Text = damagedEntry is null
                    ? "任务已消失"
                    : $"任务无法读取：{damagedEntry.Reason}";
            }
            return;
        }

        if (choice == ContentDialogResult.Secondary)
        {
            // Deleting a task removes composed pages and every recorded decision, and the
            // only way back is re-parsing the SUP and reading it again. Confirm explicitly.
            var confirm = new ContentDialog
            {
                Title = "删除任务",
                Content = Path.GetFileName(picked.SourcePath) + "\n\n"
                        + "会删除 " + picked.Pages.Count + " 页图片和 " + picked.Ocr.Count + " 条识别结果。\n"
                        + "原始 SUP 文件不会被删除，但重新导入后需要重新识别。",
                PrimaryButtonText = "删除",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = Content.XamlRoot,
            };

            if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;

            try
            {
                _service.DeleteTask(picked.TaskId);
                if (picked.TaskId == _task?.TaskId) { _task = null; _rows.Clear(); _allItems.Clear(); UpdateFooter(); }
                StatusText.Text = "已删除任务 " + picked.TaskId;
            }
            catch (Exception ex)
            {
                StatusText.Text = "删除失败：" + ex.Message;
            }
            return;
        }

        LoadTask(picked.TaskId);
    }

    /// <summary>
    /// Re-reads the task document from disk and rebuilds the row set.
    ///
    /// Every mutation goes through TaskService, which writes a fresh document. Holding the
    /// document loaded at open time meant decisions landed on disk and never appeared: the
    /// footer kept saying "已确认 0" while the file said otherwise.
    /// </summary>
    private void ReloadTask()
    {
        if (_task is null) return;
        _task = _service.GetTask(_task.TaskId);
        _allItems = _service.BuildReviewItems(_task).ToList();
    }

    private void LoadTask(string taskId)
    {
        _task = _service.GetTask(taskId);
        _allItems = _service.BuildReviewItems(_task).ToList();

        WatchTask(_task);

        bool hasRows = _allItems.Count > 0;
        ExportButton.IsEnabled = hasRows;
        AcceptAllButton.IsEnabled = hasRows;

        // Auto OCR only makes sense while pages are still outstanding; offering it on a
        // finished task invites a second bill for text that is already there.
        AutoButton.IsEnabled = _task.PendingPages > 0;

        // Proofreading needs text that already exists; on a task with no OCR there is
        // nothing to send and a run would cost a request for an empty prompt.
        ProofreadButton.IsEnabled = _task.Ocr.Count > 0;
        RebuildButton.IsEnabled = true;

        ApplyFilter();
        UpdateFooter();

        if (!hasRows)
        {
            SetBusy(false, "该文件没有解析出任何字幕事件");
        }
    }

    /// <summary>
    /// Points the watcher at the open task's document, replacing any previous one.
    ///
    /// The store writes a unique temporary file and then replaces the document, so the
    /// directory gets Created, Renamed and Changed in quick succession for a single logical
    /// write. Reloading on each one would rebuild the list three times and fight the user's
    /// scroll position, so the events only arm a short timer.
    /// </summary>
    private void WatchTask(TaskDocument task)
    {
        _taskWatcher?.Dispose();
        _taskWatcher = null;

        try
        {
            var file = Path.Combine(task.WorkDirectory, "task.json");
            var directory = Path.GetDirectoryName(file);
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) return;

            _reloadTimer ??= DispatcherQueue.CreateTimer();
            _reloadTimer.Interval = TimeSpan.FromMilliseconds(400);
            _reloadTimer.IsRepeating = false;
            _reloadTimer.Tick += (_, _) => ReloadFromDisk();

            _taskWatcher = new FileSystemWatcher(directory, "task.json")
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                EnableRaisingEvents = true,
            };

            // Every event only re-arms the timer; the reload happens once, after the writes stop.
            FileSystemEventHandler arm = (_, _) => ArmReload();
            _taskWatcher.Changed += arm;
            _taskWatcher.Created += arm;
            _taskWatcher.Renamed += (_, _) => ArmReload();
        }
        catch (Exception ex)
        {
            // A watcher that cannot start must not stop the window from opening; the user can
            // still reload by hand by picking the task again.
            App.Log("watch failed: " + ex.Message);
        }
    }

    private void ArmReload()
    {
        // The event arrives on a pool thread; the timer has to be armed on the UI thread.
        DispatcherQueue.TryEnqueue(() =>
        {
            _reloadTimer?.Stop();
            _reloadTimer?.Start();
        });
    }

    /// <summary>
    /// Rebuilds the view from what is on disk now, keeping the selected row.
    ///
    /// ReloadTask alone is not enough: it refreshes the document and the item list but leaves
    /// the bound rows pointing at the old ReviewItem objects, so the list would still show the
    /// text from before the write.
    /// </summary>
    private void ReloadFromDisk()
    {
        if (_task is null) return;

        // A run started from this window writes the document too; reloading under it would
        // rebuild the list mid-run and lose the progress the user is watching.
        if (_runCts is not null) { ArmReload(); return; }

        try
        {
            int before = ItemList.SelectedIndex;
            string? beforeId = _current?.Item.EventId;

            ReloadTask();
            ApplyFilter();
            UpdateFooter();

            if (_task is not null) AutoButton.IsEnabled = _task.PendingPages > 0;
            App.Log($"reloaded: ocr={_task?.Ocr.Count} sel {before}->{ItemList.SelectedIndex} id={beforeId}");
        }
        catch (Exception ex)
        {
            // The other process may hold the file mid-replace; the next event retries.
            App.Log("reload failed: " + ex.Message);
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

                // Deferred: ScrollIntoView during the rebuild asks a list that has not laid
                // out its new items yet, and lands at the previous offset instead -- which
                // after a reload from disk leaves the selected row far off screen.
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                    () => ItemList.ScrollIntoView(again));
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

        // Confirming a correct line must not require a suggestion: most rows will never get
        // one, and retyping 1199 correct lines by hand is not a review workflow.
        ConfirmButton.IsEnabled = item.OcrText.Length > 0 && !item.IsConfirmed;
        AcceptButton.IsEnabled = item.ProposedText.Length > 0 && item.ProposedText != item.OcrText;
        RejectButton.IsEnabled = item.ProposedText.Length > 0;
        PrevButton.IsEnabled = ItemList.SelectedIndex > 0;
        NextButton.IsEnabled = ItemList.SelectedIndex < _rows.Count - 1;

        ShowImage(item);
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

    /// <summary>
    /// Shows the picture behind one review row.
    ///
    /// The row, not the event: an event can hold two visual blocks, and showing the event's
    /// single crop put the top block's picture beside the bottom block's text. A reviewer then
    /// confirms a reading against a picture that never contained it — the one check that is
    /// supposed to catch a wrong row, pointed at the wrong row.
    /// </summary>
    private void ShowImage(ReviewItem item)
    {
        if (_task is null) { ClearImage(); return; }

        var record = _task.Events.FirstOrDefault(ev => ev.EventId == item.EventId);

        // The row's own region crop wins. Falling back to the event crop keeps tasks written
        // before per-region crops working, and says so, because the picture is then only the
        // first block.
        var rel = item.CropPath ?? record?.CropPath;
        if (rel is null)
        {
            ClearImage();
            ImageInfoText.Text = "无图片";
            return;
        }

        var full = Path.Combine(_task.WorkDirectory, rel.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(full))
        {
            ClearImage();
            ImageInfoText.Text = "图片缺失";
            return;
        }

        PreviewImage.Source = new BitmapImage(new Uri(full));

        var size = CropSize(full) ?? (record?.CropWidth ?? 0, record?.CropHeight ?? 0);
        var suffix = item.CropPath is null ? " 原始字幕图（仅首块）" : " 原始字幕图";
        ImageInfoText.Text = size.Item1 + "x" + size.Item2 + suffix;

        FitPreview(size.Item1, size.Item2);
    }

    /// <summary>
    /// Pixel size of a crop file, read from its PNG header.
    ///
    /// A second block has no width and height on the event record — that pair describes the
    /// first block — so measuring the file is the only way to size the preview correctly.
    /// </summary>
    private static (int Width, int Height)? CropSize(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[24];
            if (stream.Read(header) < 24) return null;

            // PNG: 8-byte signature, then IHDR with width and height as big-endian int32.
            int width = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[16..]);
            int height = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[20..]);
            return width > 0 && height > 0 ? (width, height) : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// Drops the preview and the crop size the zoom rule was fitted to.
    ///
    /// Keeping the old size means a row with no image inherits the previous crop's caps, so
    /// the next real crop is fitted against a pane size that belonged to a different image.
    /// </summary>
    private void ClearImage()
    {
        PreviewImage.Source = null;
        _cropWidth = 0;
        _cropHeight = 0;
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

        // Bounded, never assigned. An explicit Width/Height makes the image's desired size
        // drive the star-sized column, which widens the pane, which enlarges the image
        // again; the loop ends with the content pushed outside the window. Max bounds cannot
        // feed back, and Uniform plus these caps still fits the crop inside the pane.
        double paneWidth = ImageScroller.ActualWidth > 48 ? ImageScroller.ActualWidth - 40 : naturalWidth;
        double paneHeight = ImageScroller.ActualHeight > 48 ? ImageScroller.ActualHeight - 40 : naturalHeight;

        PreviewImage.MaxWidth = Math.Max(1, Math.Min(naturalWidth * MaxEnlargement, paneWidth));
        PreviewImage.MaxHeight = Math.Max(1, Math.Min(naturalHeight * MaxEnlargement, paneHeight));
        PreviewImage.Width = double.NaN;
        PreviewImage.Height = double.NaN;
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

        // The region index is what separates the two blocks of a two-block event; without it
        // an edit on the bottom line would land on the top one.
        _service.ApplyReviewDecision(_task.TaskId, _current.Item.EventId, _current.Item.RegionIndex,
            new ReviewDecision(ReviewDecisionKind.Edit, FinalBox.Text));
        RefreshCurrent(_current.Item.EventId, ItemList.SelectedIndex);
    }

    private void OnResetTextClick(object sender, RoutedEventArgs e)
    {
        if (_task is null || _current is null) return;
        _service.ApplyReviewDecision(_task.TaskId, _current.Item.EventId, _current.Item.RegionIndex,
            new ReviewDecision(ReviewDecisionKind.Reset));
        RefreshCurrent(_current.Item.EventId, ItemList.SelectedIndex);
    }

    /// <summary>
    /// Confirms the OCR text as it stands.
    ///
    /// This records a decision rather than an absence of one, so the row reaches the SRT
    /// with the text the reviewer actually looked at. Without it a reviewer facing a
    /// correct line has no way to approve it short of retyping it.
    /// </summary>
    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        if (_task is null || _current is null) return;

        var text = _current.Item.OcrText;
        if (string.IsNullOrWhiteSpace(text))
        {
            StatusText.Text = "该条没有 OCR 文本，请手动输入";
            return;
        }

        var eventId = _current.Item.EventId;
        _service.ApplyReviewDecision(_task.TaskId, eventId, _current.Item.RegionIndex,
            new ReviewDecision(ReviewDecisionKind.Edit, text));
        RefreshCurrent(eventId, ItemList.SelectedIndex);
    }

    private void OnAcceptClick(object sender, RoutedEventArgs e)
    {
        if (_task is null || _current is null) return;

        var eventId = _current.Item.EventId;
        _service.ApplyReviewDecision(_task.TaskId, eventId, _current.Item.RegionIndex,
            new ReviewDecision(ReviewDecisionKind.Accept));

        int index = ItemList.SelectedIndex;
        RefreshCurrent(eventId, index);
    }

    private void OnRejectClick(object sender, RoutedEventArgs e)
    {
        if (_task is null || _current is null) return;
        _service.ApplyReviewDecision(_task.TaskId, _current.Item.EventId, _current.Item.RegionIndex,
            new ReviewDecision(ReviewDecisionKind.Reject));
        RefreshCurrent(_current.Item.EventId, ItemList.SelectedIndex);
    }

    private void RefreshCurrent(string? eventId, int fallbackIndex)
    {
        if (_task is null) return;

        ReloadTask();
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
        if (_task is null)
        {
            FooterText.Text = "没有载入任务";
            return;
        }

        var summary = ReviewSummariser.Summarise(_allItems);
        var lowCoverage = _service.FindLowCoveragePages(_task.TaskId);

        string footer =
            Path.GetFileName(_task.SourcePath) + " · " + _task.Events.Count + " 条 · " +
            "已确认 " + summary.Confirmed + " · 待校对 " + summary.Pending + " · " +
            "有建议 " + summary.WithSuggestion + " · 不确定 " + summary.OcrUncertain + " · " +
            "缺文本 " + summary.MissingText + " · 页 " + _task.Pages.Count;

        // A page that was read and returned far fewer lines than it carries is the one
        // failure a page size can fix, so it belongs in the footer. Unread pages are a
        // different statement and are named as such, or an untouched task reads as broken.
        int unread = _service.CountUnreadPages(_task.TaskId);
        if (unread > 0) footer += " · 未识别 " + unread + " 页";

        if (lowCoverage.Count > 0)
            footer += " · 漏行页 " + lowCoverage.Count +
                      "（最差 " + lowCoverage.Min(p => p.Coverage).ToString("P0") + "）";

        FooterText.Text = footer;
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

        var saved = _settings;

        var endpointBox = new TextBox
        {
            Header = "接口地址",
            Text = saved.Document.Endpoint,
            PlaceholderText = "https://api.deepseek.com/v1/tools/ocr",
        };

        var keyBox = new PasswordBox
        {
            Header = "API 密钥",
            Password = saved.Document.ApiKey,
            PlaceholderText = "Bearer token",
        };

        var modeBox = new ComboBox { Header = "通道", SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        modeBox.Items.Add("文档 OCR（按页计费，页面 40 槽）");
        modeBox.Items.Add("聊天视觉模型（按 token 计费，页面 12 槽）");

        // A chat channel needs a model name, and hard-coding one would send every user to a
        // model they may not have. The document endpoint has no model to choose, so the
        // field is only used by the second mode.
        var modelBox = new TextBox
        {
            Header = "模型名（仅聊天视觉模型通道使用）",
            Text = saved.Chat.Model,
            PlaceholderText = "例如 gpt-4o-mini",
            IsEnabled = false,
        };

        // Switching the channel has to swap the endpoint and the key with it: the document
        // endpoint is a fixed path and the chat endpoint is the user's own, so carrying one
        // channel's address into the other produces a request the server answers with 404.
        modeBox.SelectionChanged += (_, _) =>
        {
            bool chat = modeBox.SelectedIndex == 1;
            modelBox.IsEnabled = chat;

            string wantedEndpoint = chat ? saved.Chat.Endpoint : saved.Document.Endpoint;
            string wantedKey = chat ? saved.Chat.ApiKey : saved.Document.ApiKey;

            if (wantedEndpoint.Length > 0) endpointBox.Text = wantedEndpoint;
            keyBox.Password = wantedKey;
        };

        var limitBox = new NumberBox
        {
            Header = "最多处理页数（0 表示不限制）",
            Value = 0,
            Minimum = 0,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
        };

        var panel = new StackPanel { Spacing = 10, Width = 460 };
        panel.Children.Add(modeBox);
        panel.Children.Add(modelBox);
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

        var model = (modelBox.Text ?? string.Empty).Trim();

        if (!documentMode && model.Length == 0)
        {
            StatusText.Text = "聊天视觉模型通道需要模型名，未发起任何请求";
            return;
        }

        // Saved only after the values passed validation, so a typo is not written to disk as
        // the default for every later run.
        if (documentMode)
        {
            _settings.Document.Endpoint = endpoint.Length == 0 ? _settings.Document.Endpoint : endpoint;
            _settings.Document.ApiKey = apiKey;
        }
        else
        {
            _settings.Chat.Endpoint = endpoint;
            _settings.Chat.Model = model;
            _settings.Chat.ApiKey = apiKey;
        }

        TrySaveSettings();

        SupOCR.Ocr.IOcrEngine engine = documentMode
            ? new SupOCR.Ocr.DeepSeekOcrEngine(new SupOCR.Ocr.DeepSeekOcrOptions
            {
                ApiKey = apiKey,
                Endpoint = endpoint.Length == 0 ? "https://api.deepseek.com/v1/tools/ocr" : endpoint,
            })
            : new SupOCR.Ocr.OpenAiCompatibleOcrEngine(new SupOCR.Ocr.OcrEngineOptions
            {
                Endpoint = endpoint,
                Model = model,
                ApiKey = apiKey,
            });

        int limit = double.IsNaN(limitBox.Value) || limitBox.Value <= 0 ? 0 : (int)limitBox.Value;

        SetBusy(true, "正在识别…");
        AutoButton.IsEnabled = false;

        var token = BeginRun();

        var progress = new Progress<OcrRunProgress>(p =>
            StatusText.Text = $"识别中 {p.PagesDone}/{p.PagesTotal} 页，已填 {p.EventsFilled} 条");

        try
        {
            var runner = new OcrRunner(_service, engine);
            var options = new OcrRunOptions { LimitPages = limit == 0 ? null : limit };
            var taskId = _task.TaskId;

            var result = await Task.Run(() => runner.RunAsync(taskId, options, progress, token), token);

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
        catch (OperationCanceledException)
        {
            LoadTask(_task.TaskId);
            SetBusy(false, "已停止；已完成的页保持已识别");
        }
        catch (Exception ex)
        {
            SetBusy(false, "识别失败：" + ex.Message);
        }
        finally
        {
            _runCts?.Dispose();
            _runCts = null;
            AutoButton.IsEnabled = _task is not null && _task.PendingPages > 0;
        }
    }

    /// <summary>
    /// Exports through a save picker.
    ///
    /// The previous version wrote beside the source SUP, which is usually a read-only
    /// media folder, so a working export could fail purely on permissions. It also gave no
    /// choice about unreviewed rows. Both are now explicit: the destination is chosen, and
    /// "only confirmed" is offered before anything is written.
    /// </summary>
    /// <summary>
    /// Rebuilds the task's pages with a different page mode.
    ///
    /// Slot count is baked into the page images, so it cannot be changed in place: a task
    /// composed for a chat model holds 12 slots per page and a per-page OCR endpoint reads
    /// 40. Without this the only way out of a wrong choice is to open the SUP again, which
    /// also throws away every OCR row already stored. Rebuilding keeps the task id and the
    /// existing text; only page images and page ownership are replaced.
    /// </summary>
    private async void OnRebuildClick(object sender, RoutedEventArgs e)
    {
        if (_task is null) return;

        var modeBox = new ComboBox
        {
            Header = "页模式",
            SelectedIndex = RequireDocumentMode ? 0 : 1,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        modeBox.Items.Add("文档 OCR（40 槽 / 3280 px，按页计费通道）");
        modeBox.Items.Add("Agent（12 槽 / 1280 px，聊天视觉通道）");
        modeBox.Items.Add("紧凑（8 槽 / 1280 px，模型漏标签时使用）");

        var warn = new TextBlock
        {
            Text = "重建会重新生成全部页面图片，已存储的 OCR 文本和人工决定都保留。"
                 + "已经识别过的页面会回到待处理状态，需要再次识别才会写入文本。",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Opacity = 0.7,
        };

        var panel = new StackPanel { Spacing = 10, Width = 460 };
        panel.Children.Add(modeBox);
        panel.Children.Add(warn);

        var dialog = new ContentDialog
        {
            Title = "重建页面",
            Content = panel,
            PrimaryButtonText = "重建",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        var layout = modeBox.SelectedIndex switch
        {
            0 => SupOCR.Rendering.PageLayoutPresets.DocumentOcr,
            2 => SupOCR.Rendering.PageLayoutPresets.Compact,
            _ => SupOCR.Rendering.PageLayoutPresets.Agent,
        };

        SetBusy(true, "正在重建页面…");
        var source = _task.SourcePath;
        var taskId = _task.TaskId;

        try
        {
            var result = await Task.Run(() => _service.RebuildPages(taskId, layout));
            LoadTask(taskId);
            SetBusy(false, $"已重建：{result.Pages} 页 / {result.Slots} 槽（{result.LayoutName}）");
        }
        catch (Exception ex)
        {
            SetBusy(false, "重建失败：" + ex.Message);
        }
    }

    /// <summary>
    /// True when the current pages hold more than the agent mode's 12 slots, which is the
    /// only signal the task itself carries about which channel it was composed for.
    /// </summary>
    private bool RequireDocumentMode =>
        _task is not null && _task.Pages.Count > 0 &&
        _task.Pages.Max(p => p.Slots.Count) > SupOCR.Rendering.PageLayoutPresets.Agent.MaxSlots;

    /// <summary>
    /// Runs text-only proofreading over the OCR text that already exists.
    ///
    /// No page image is sent: the picture has already been read, and re-sending it would
    /// cost far more than the correction is worth. The result is a set of proposals, so a
    /// wrong suggestion is a rejected row rather than a corrupted subtitle.
    /// </summary>
    private async void OnProofreadClick(object sender, RoutedEventArgs e)
    {
        if (_task is null) return;

        int candidate = _task.Ocr.Count - _task.Manual.Count;
        if (candidate <= 0)
        {
            StatusText.Text = "没有可校对的 OCR 文本";
            return;
        }

        var saved = _settings.Proofread;

        var endpointBox = new TextBox
        {
            Header = "接口地址",
            Text = saved.Endpoint,
            PlaceholderText = "https://api.example.com/v1/chat/completions",
        };

        var modelBox = new TextBox
        {
            Header = "模型名",
            Text = saved.Model,
            PlaceholderText = "例如 deepseek-chat",
        };

        var keyBox = new PasswordBox
        {
            Header = "API 密钥",
            Password = saved.ApiKey,
            PlaceholderText = "Bearer token",
        };

        var batchBox = new NumberBox
        {
            Header = "每次请求行数",
            Value = saved.BatchSize > 0 ? saved.BatchSize : 60,
            Minimum = 1,
            Maximum = 200,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
        };

        var panel = new StackPanel { Spacing = 10, Width = 460 };
        panel.Children.Add(endpointBox);
        panel.Children.Add(modelBox);
        panel.Children.Add(keyBox);
        panel.Children.Add(batchBox);
        panel.Children.Add(new TextBlock
        {
            Text = $"将把 {candidate} 条 OCR 文本分批送校对。产出的是「建议」，"
                 + "不会覆盖 OCR 原文，也不会替你确认；每条都要你接受或拒绝。",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Opacity = 0.7,
        });

        var dialog = new ContentDialog
        {
            Title = "AI 校对（Direct API）",
            Content = panel,
            PrimaryButtonText = "开始",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        var endpoint = (endpointBox.Text ?? string.Empty).Trim();
        var model = (modelBox.Text ?? string.Empty).Trim();
        var apiKey = (keyBox.Password ?? string.Empty).Trim();

        if (endpoint.Length == 0 || model.Length == 0)
        {
            StatusText.Text = "校对需要接口地址和模型名，未发起任何请求";
            return;
        }

        int batch = double.IsNaN(batchBox.Value) || batchBox.Value < 1 ? 60 : (int)batchBox.Value;

        _settings.Proofread.Endpoint = endpoint;
        _settings.Proofread.Model = model;
        _settings.Proofread.ApiKey = apiKey;
        _settings.Proofread.BatchSize = batch;
        TrySaveSettings();

        var engine = new SupOCR.Ocr.OpenAiCompatibleProofreadingEngine(
            new SupOCR.Ocr.ProofreadEngineOptions
            {
                Endpoint = endpoint,
                Model = model,
                ApiKey = apiKey.Length == 0 ? null : apiKey,
                BatchSize = batch,
            });

        SetBusy(true, "正在校对…");
        ProofreadButton.IsEnabled = false;

        var token = BeginRun();

        try
        {
            var runner = new ProofreadRunner(_service, engine);
            var taskId = _task.TaskId;
            var result = await Task.Run(() => runner.RunAsync(taskId, null, token), token);

            string summary = $"校对完成：{result.RequestsSent} 次请求，{result.ProposalsStored} 条建议";
            if (result.Failures > 0) summary += $"，失败 {result.Failures} 批";

            LoadTask(_task.TaskId);
            SetBusy(false, summary);

            if (result.Messages.Count > 0)
            {
                await new ContentDialog
                {
                    Title = "校对报告",
                    Content = new TextBlock
                    {
                        Text = string.Join("\n", result.Messages.Take(8)),
                        TextWrapping = TextWrapping.Wrap,
                        IsTextSelectionEnabled = true,
                    },
                    CloseButtonText = "知道了",
                    XamlRoot = Content.XamlRoot,
                }.ShowAsync();
            }
        }
        catch (OperationCanceledException)
        {
            LoadTask(_task.TaskId);
            SetBusy(false, "已停止；已写入的建议保留");
        }
        catch (Exception ex)
        {
            SetBusy(false, "校对失败：" + ex.Message);
        }
        finally
        {
            _runCts?.Dispose();
            _runCts = null;
            ProofreadButton.IsEnabled = _task is not null && _task.Ocr.Count > 0;
        }
    }

    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (_task is null) return;

        var summary = ReviewSummariser.Summarise(_allItems);
        bool hasUnreviewed = summary.Pending > 0 || summary.MissingText > 0;

        var picker = new Windows.Storage.Pickers.FileSavePicker();
        picker.SuggestedFileName = Path.GetFileNameWithoutExtension(_task.SourcePath);
        picker.FileTypeChoices.Add("SubRip 字幕", new List<string> { ".srt" });

        var defaultDir = Path.GetDirectoryName(_task.SourcePath);
        if (defaultDir is not null && Directory.Exists(defaultDir))
            picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary;

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var file = await picker.PickSaveFileAsync();
        if (file is null) return;

        if (hasUnreviewed)
        {
            var warn = new ContentDialog
            {
                Title = "仍有未完成项",
                Content = "还有 " + summary.Pending + " 条未确认、" + summary.MissingText + " 条缺少文本。\n\n"
                        + "「只导出已确认」会跳过这些条目，产出的 SRT 里每一行都经过人工确认。\n"
                        + "「包含 OCR 原文」会把未确认的行按 OCR 文本写进去。",
                PrimaryButtonText = "只导出已确认",
                SecondaryButtonText = "包含 OCR 原文",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = Content.XamlRoot,
            };

            var choice = await warn.ShowAsync();
            if (choice == ContentDialogResult.None) return;

            bool allowUnconfirmed = choice == ContentDialogResult.Secondary;

            try
            {
                var outcome = _service.ExportSrt(_task.TaskId, file.Path, allowUnconfirmed,
                    allowOverwrite: true);
                SetBusy(false, $"已导出 {outcome.Cues} 条（跳过 {outcome.Skipped} 条无文本）→ {outcome.Path}");
            }
            catch (Exception ex)
            {
                SetBusy(false, "导出失败：" + ex.Message);
            }
            return;
        }

        try
        {
            var outcome = _service.ExportSrt(_task.TaskId, file.Path,
                allowUnconfirmed: true, allowOverwrite: true);
            SetBusy(false, $"已导出 {outcome.Cues} 条 → {outcome.Path}");
        }
        catch (Exception ex)
        {
            SetBusy(false, "导出失败：" + ex.Message);
        }
    }

    /// <summary>
    /// Edits the saved endpoint, model and key for both optional channels.
    ///
    /// This exists because the two run dialogs asked for the same credentials every time:
    /// a film is reviewed over hours, the app is closed between sessions, and the key is not
    /// something a reviewer keeps in their head. One page, three groups, saved once.
    /// </summary>
    private async void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        var documentEndpoint = new TextBox
        {
            Header = "文档 OCR 接口地址",
            Text = _settings.Document.Endpoint,
            PlaceholderText = "https://api.deepseek.com/v1/tools/ocr",
        };

        var documentKey = new PasswordBox
        {
            Header = "文档 OCR API 密钥",
            Password = _settings.Document.ApiKey,
            PlaceholderText = "按页计费通道的密钥",
        };

        var chatEndpoint = new TextBox
        {
            Header = "聊天视觉模型 接口地址",
            Text = _settings.Chat.Endpoint,
            PlaceholderText = "https://api.example.com/v1/chat/completions",
        };

        var chatModel = new TextBox
        {
            Header = "聊天视觉模型 模型名",
            Text = _settings.Chat.Model,
            PlaceholderText = "例如 gpt-4o-mini",
        };

        var chatKey = new PasswordBox
        {
            Header = "聊天视觉模型 API 密钥",
            Password = _settings.Chat.ApiKey,
            PlaceholderText = "按 token 计费通道的密钥",
        };

        var proofEndpoint = new TextBox
        {
            Header = "AI 校对 接口地址",
            Text = _settings.Proofread.Endpoint,
            PlaceholderText = "https://api.example.com/v1/chat/completions",
        };

        var proofModel = new TextBox
        {
            Header = "AI 校对 模型名",
            Text = _settings.Proofread.Model,
            PlaceholderText = "例如 deepseek-chat",
        };

        var proofKey = new PasswordBox
        {
            Header = "AI 校对 API 密钥",
            Password = _settings.Proofread.ApiKey,
            PlaceholderText = "校对通道的密钥",
        };

        var proofBatch = new NumberBox
        {
            Header = "AI 校对 每次请求行数",
            Value = _settings.Proofread.BatchSize > 0 ? _settings.Proofread.BatchSize : 60,
            Minimum = 1,
            Maximum = 200,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
        };

        var panel = new StackPanel { Spacing = 10, Width = 520 };

        panel.Children.Add(GroupHeader("文档 OCR（按页计费，页面 40 槽）"));
        panel.Children.Add(documentEndpoint);
        panel.Children.Add(documentKey);

        panel.Children.Add(GroupHeader("聊天视觉模型（按 token 计费，页面 12 槽）"));
        panel.Children.Add(chatEndpoint);
        panel.Children.Add(chatModel);
        panel.Children.Add(chatKey);

        panel.Children.Add(GroupHeader("AI 校对（读文本，不读图片）"));
        panel.Children.Add(proofEndpoint);
        panel.Children.Add(proofModel);
        panel.Children.Add(proofKey);
        panel.Children.Add(proofBatch);

        // What the file actually contains, said plainly. A settings page that claims to
        // encrypt a key and does not is worse than one that never mentions it.
        panel.Children.Add(new TextBlock
        {
            Text = (_settingsStore.CanProtectKeys
                    ? "密钥用当前 Windows 账户加密后写入："
                    : "当前账户无法加密，密钥将以明文写入：")
                 + _settingsStore.FilePath
                 + "\n换账户或换机器后需要重新填写。留空表示不使用该通道。",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Opacity = 0.7,
            IsTextSelectionEnabled = true,
        });

        var dialog = new ContentDialog
        {
            Title = "设置",
            Content = new ScrollViewer { Content = panel, MaxHeight = 560 },
            PrimaryButtonText = "保存",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        _settings.Document.Endpoint = (documentEndpoint.Text ?? string.Empty).Trim();
        _settings.Document.ApiKey = (documentKey.Password ?? string.Empty).Trim();

        _settings.Chat.Endpoint = (chatEndpoint.Text ?? string.Empty).Trim();
        _settings.Chat.Model = (chatModel.Text ?? string.Empty).Trim();
        _settings.Chat.ApiKey = (chatKey.Password ?? string.Empty).Trim();

        _settings.Proofread.Endpoint = (proofEndpoint.Text ?? string.Empty).Trim();
        _settings.Proofread.Model = (proofModel.Text ?? string.Empty).Trim();
        _settings.Proofread.ApiKey = (proofKey.Password ?? string.Empty).Trim();
        _settings.Proofread.BatchSize =
            double.IsNaN(proofBatch.Value) || proofBatch.Value < 1 ? 60 : (int)proofBatch.Value;

        if (TrySaveSettings())
            StatusText.Text = "设置已保存 → " + _settingsStore.FilePath;
    }

    private static TextBlock GroupHeader(string text) => new()
    {
        Text = text,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        Margin = new Thickness(0, 6, 0, 0),
    };

    /// <summary>
    /// Writes the settings and reports the failure in the status bar instead of throwing.
    ///
    /// A failed save must not abort a run that is otherwise ready to start: the credentials
    /// are in memory either way, and losing them at the next launch is a smaller harm than
    /// refusing to do the work the user just asked for.
    /// </summary>
    private bool TrySaveSettings()
    {
        try
        {
            _settingsStore.Save(_settings);
            return true;
        }
        catch (Exception ex)
        {
            App.Log("settings save failed: " + ex.Message);
            StatusText.Text = "设置未能保存：" + ex.Message;
            return false;
        }
    }
}
