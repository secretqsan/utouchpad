using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Utochpad.Contracts;
using Utochpad.Panel.Controls;
using Utochpad.Panel.Services;

namespace Utochpad.Panel.Pages;

public sealed partial class PasswordPage : Page
{
    public PasswordViewModel ViewModel { get; } = new();

    public PasswordPage()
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

    private void OnPasswordKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter)
            return;

        e.Handled = true;
        if (ViewModel.SendCommand.CanExecute(null))
            ViewModel.SendCommand.Execute(null);
    }
}

public sealed partial class PasswordViewModel : ObservableObject
{
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial string Password { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial bool IsSending { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial bool IsConnected { get; set; }

    [ObservableProperty]
    public partial bool HasPassword { get; set; }

    [ObservableProperty]
    public partial string NoticeMessage { get; set; }

    [ObservableProperty]
    public partial InfoBarSeverity NoticeSeverity { get; set; }

    [ObservableProperty]
    public partial bool IsNoticeOpen { get; set; }

    public PasswordViewModel()
    {
        Password = "";
        NoticeMessage = "";
    }

    public string SendButtonText => IsSending ? "等待手机确认…" : "发送到手机";

    public bool CanEditPassword => !IsSending;

    public Visibility StatusVisibility =>
        IsConnected ? Visibility.Visible : Visibility.Collapsed;

    public string StatusText => HasPassword ? "已保存" : "未保存";

    public StatusTone StatusTone =>
        HasPassword ? StatusTone.Positive : StatusTone.Neutral;

    public string HelpText => IsConnected
        ? "请填写 Windows 账户密码，不是 PIN 码。"
        : "手机未连接，请打开手机上的 Utochpad。";

    public void UpdateFromStatus(UiStatus? status)
    {
        IsConnected = status?.PhoneConnected == true;
        HasPassword = status?.PhoneHasPassword == true;
    }

    partial void OnIsSendingChanged(bool value)
    {
        OnPropertyChanged(nameof(SendButtonText));
        OnPropertyChanged(nameof(CanEditPassword));
    }

    partial void OnIsConnectedChanged(bool value)
    {
        OnPropertyChanged(nameof(StatusVisibility));
        OnPropertyChanged(nameof(HelpText));
    }

    partial void OnHasPasswordChanged(bool value)
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusTone));
    }

    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task SendAsync()
    {
        if (!CanSend())
            return;

        IsSending = true;
        ShowNotice("请在手机上确认指纹…", InfoBarSeverity.Informational);

        try
        {
            await App.Service.SetPasswordAsync(Password);
            Password = "";
            ShowNotice("已发送到手机", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowNotice(ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            IsSending = false;
        }
    }

    private bool CanSend() =>
        !IsSending && IsConnected && !string.IsNullOrWhiteSpace(Password);

    private void ShowNotice(string message, InfoBarSeverity severity)
    {
        NoticeMessage = message;
        NoticeSeverity = severity;
        IsNoticeOpen = true;
    }
}
