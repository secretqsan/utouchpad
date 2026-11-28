using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Utochpad.Contracts;
using Utochpad.Panel.Services;

namespace Utochpad.Panel.Pages;

public sealed partial class SettingsPage : Page
{
    public SettingsViewModel ViewModel { get; } = new();

    public SettingsPage()
    {
        InitializeComponent();
        NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Required;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        App.Service.Updated += OnServiceUpdated;
        ViewModel.UpdateFromStatus(App.Service.Status);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) =>
        App.Service.Updated -= OnServiceUpdated;

    private void OnServiceUpdated(object? sender, EventArgs e) =>
        DispatcherQueue.TryEnqueue(() => ViewModel.UpdateFromStatus(App.Service.Status));
}

public sealed partial class SettingsViewModel : ObservableObject
{
    public const string AutoLabel = "自动";

    private bool _rebuilding;
    private bool _applying;
    private bool _dirty;
    private string _signature = "";
    private string _selectedHost = AutoLabel;

    public SettingsViewModel()
    {
        Hosts.Add(AutoLabel);
        NoticeMessage = "";
    }

    public ObservableCollection<string> Hosts { get; } = [];

    [ObservableProperty]
    public partial string NoticeMessage { get; set; }

    [ObservableProperty]
    public partial InfoBarSeverity NoticeSeverity { get; set; }

    [ObservableProperty]
    public partial bool IsNoticeOpen { get; set; }

    public string SelectedHost
    {
        get => _selectedHost;
        set
        {
            if (string.IsNullOrEmpty(value))
                return;
            // 列表重建时 ComboBox 会清空并重新选中，双向绑定会把这两次
            // 变化回写进来；此时若再通知，会与绑定互相触发直到栈溢出。
            if (_rebuilding)
                return;
            if (!SetProperty(ref _selectedHost, value))
                return;
            _dirty = true;
            _ = ApplyAsync();
        }
    }

    public void UpdateFromStatus(UiStatus? status)
    {
        if (status is null)
            return;

        var hosts = status.Hosts;
        var preferred = status.PreferredHost;
        var signature = string.Join("\n", hosts) + "\n" + (preferred ?? "");
        if (signature == _signature)
            return;
        _signature = signature;

        _rebuilding = true;
        try
        {
            Hosts.Clear();
            Hosts.Add(AutoLabel);
            foreach (var host in hosts)
                Hosts.Add(host);

            _selectedHost = preferred is not null && Array.IndexOf(hosts, preferred) >= 0
                ? preferred
                : AutoLabel;
        }
        finally
        {
            _rebuilding = false;
        }

        OnPropertyChanged(nameof(SelectedHost));
    }

    private async Task ApplyAsync()
    {
        if (_applying)
            return;

        _applying = true;
        try
        {
            // A change made while an earlier apply is in flight wins: it is
            // applied again once the current round completes.
            while (_dirty)
            {
                _dirty = false;
                var target = _selectedHost;
                try
                {
                    await App.Service.SetPreferredHostAsync(target == AutoLabel ? null : target);
                    ShowNotice("已生效，手机重新配对后使用新地址。", InfoBarSeverity.Success);
                }
                catch (Exception ex)
                {
                    ShowNotice(ex.Message, InfoBarSeverity.Error);
                }
            }
        }
        finally
        {
            _applying = false;
        }
    }

    private void ShowNotice(string message, InfoBarSeverity severity)
    {
        NoticeMessage = message;
        NoticeSeverity = severity;
        IsNoticeOpen = true;
    }
}
