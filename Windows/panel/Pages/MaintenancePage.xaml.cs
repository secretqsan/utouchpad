using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Utochpad.Contracts;
using Utochpad.Panel.Controls;
using Utochpad.Panel.Services;
using Windows.ApplicationModel.DataTransfer;

namespace Utochpad.Panel.Pages;

public sealed partial class MaintenancePage : Page
{
    private bool _busy;
    private bool _loadingLogs;
    private readonly List<LogEntry> _entries = [];

    public MaintenancePage()
    {
        InitializeComponent();
        NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Required;
        var version = typeof(App).Assembly.GetName().Version;
        PanelVersionText.Text = $"v{version!.ToString(3)}";
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        App.Service.Updated += OnServiceUpdated;
        UpdateStatus(App.Service.Status);
        _ = LoadLogListAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) =>
        App.Service.Updated -= OnServiceUpdated;

    private void OnServiceUpdated(object? sender, EventArgs e) =>
        DispatcherQueue.TryEnqueue(() => UpdateStatus(App.Service.Status));

    private void UpdateStatus(UiStatus? status)
    {
        ServiceStatus.SetStatus(
            status is null ? "未运行" : "运行中",
            status is null ? StatusTone.Critical : StatusTone.Positive);
        ViiperStatus.SetStatus(
            status is null
                ? "未知"
                : status.ViiperRunning ? "运行中" : "未运行",
            status is null
                ? StatusTone.Neutral
                : status.ViiperRunning ? StatusTone.Positive : StatusTone.Caution);
        ServiceVersionText.Text = status is null ? "—" : $"v{status.Version}";
        ViiperVersionText.Text = string.IsNullOrEmpty(status?.ViiperVersion) ? "—" : status!.ViiperVersion;
        RestartButton.IsEnabled = !_busy && status is not null;
    }

    private async Task LoadLogListAsync()
    {
        if (_loadingLogs)
            return;
        _loadingLogs = true;
        try
        {
            var snapshot = await App.Service.ReadLogsAsync();
            RenderLogList(snapshot);
        }
        catch (Exception ex)
        {
            LogList.Children.Clear();
            _entries.Clear();
            LogEmptyText.Visibility = Visibility.Collapsed;
            ShowNotice(ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            _loadingLogs = false;
        }
    }

    private void RenderLogList(LogSnapshot snapshot)
    {
        var expanded = _entries
            .Where(entry => entry.Expander.IsExpanded)
            .Select(entry => entry.Info.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        LogList.Children.Clear();
        _entries.Clear();

        foreach (var file in snapshot.Files)
        {
            var entry = CreateLogEntry(file);
            _entries.Add(entry);
            LogList.Children.Add(entry.Expander);
        }

        LogEmptyText.Visibility = snapshot.Files.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        var preload = _entries.FirstOrDefault(entry =>
            string.Equals(entry.Info.Name, snapshot.File, StringComparison.OrdinalIgnoreCase));
        if (preload is not null)
        {
            preload.Box.Text = snapshot.Tail;
            preload.TailLoaded = true;
        }

        var reopen = _entries.Where(entry => expanded.Contains(entry.Info.Name)).ToList();
        foreach (var entry in reopen)
        {
            entry.Expander.IsExpanded = true;
            _ = LoadTailAsync(entry);
        }
    }

    private LogEntry CreateLogEntry(LogFileInfo file)
    {
        var box = new TextBox
        {
            FontFamily = new FontFamily("Consolas"),
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 220,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        var copyButton = new Button
        {
            Content = "复制",
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        copyButton.Click += (_, _) => CopyLogText(box.Text);

        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(box);
        content.Children.Add(copyButton);

        var expander = new Expander
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Header = new TextBlock
            {
                Text = $"{file.Name} · {FormatSize(file.SizeBytes)} · {file.ModifiedAt:yyyy-MM-dd HH:mm}",
                TextWrapping = TextWrapping.Wrap,
            },
            Content = content,
        };

        var entry = new LogEntry { Info = file, Expander = expander, Box = box };
        expander.Expanding += (_, _) => _ = LoadTailAsync(entry);
        return entry;
    }

    private async Task LoadTailAsync(LogEntry entry)
    {
        if (entry.TailLoaded)
            return;
        entry.TailLoaded = true;
        try
        {
            var snapshot = await App.Service.ReadLogsAsync(entry.Info.Name);
            entry.Box.Text = snapshot.Tail;
        }
        catch (Exception ex)
        {
            entry.TailLoaded = false;
            ShowNotice(ex.Message, InfoBarSeverity.Error);
        }
    }

    private void OnRefreshLogsClick(object sender, RoutedEventArgs e) =>
        _ = LoadLogListAsync();

    private void OnClearLogsClick(object sender, RoutedEventArgs e) =>
        _ = ClearLogsAsync();

    private async Task ClearLogsAsync()
    {
        if (_busy)
            return;

        _busy = true;
        UpdateStatus(App.Service.Status);
        try
        {
            var dialog = new ContentDialog
            {
                Title = "清除日志",
                Content = "删除所有日志文件？该操作无法撤销。",
                PrimaryButtonText = "清除日志",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = XamlRoot,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                return;

            var result = await App.Service.ClearLogsAsync();
            ShowNotice(
                result.Failed == 0
                    ? $"已清除 {result.Deleted} 个日志文件。"
                    : $"已清除 {result.Deleted} 个日志文件，{result.Failed} 个未能删除。",
                result.Failed == 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
            await LoadLogListAsync();
        }
        catch (Exception ex)
        {
            ShowNotice(ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            _busy = false;
            UpdateStatus(App.Service.Status);
        }
    }

    private void CopyLogText(string text)
    {
        if (text.Length == 0)
            return;

        try
        {
            var data = new DataPackage();
            data.SetText(text);
            Clipboard.SetContent(data);
            ShowNotice("已复制日志。", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowNotice($"复制失败：{ex.Message}", InfoBarSeverity.Error);
        }
    }

    private async void OnRestartClick(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        _busy = true;
        UpdateStatus(App.Service.Status);
        NoticeBar.IsOpen = false;
        try
        {
            await App.Service.RestartViiperAsync();
            ShowNotice("VIIPER 已重启。", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowNotice(ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            _busy = false;
            UpdateStatus(App.Service.Status);
            _ = LoadLogListAsync();
        }
    }

    private static string FormatSize(long bytes) =>
        bytes >= 1024 * 1024
            ? $"{bytes / (1024.0 * 1024):0.0} MB"
            : $"{bytes / 1024.0:0.0} KB";

    private void ShowNotice(string message, InfoBarSeverity severity)
    {
        NoticeBar.Message = message;
        NoticeBar.Severity = severity;
        NoticeBar.IsOpen = true;
    }

    private sealed class LogEntry
    {
        public LogFileInfo Info { get; init; } = null!;
        public Expander Expander { get; init; } = null!;
        public TextBox Box { get; init; } = null!;
        public bool TailLoaded { get; set; }
    }
}
