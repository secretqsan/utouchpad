using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using QRCoder;
using Utochpad.Contracts;
using Utochpad.Panel.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;

namespace Utochpad.Panel.Pages;

public sealed partial class PairingPage : Page
{
    private readonly DispatcherQueueTimer _expiryTimer;
    private bool _pairing;
    private bool _busy;
    private bool _wasPaired;
    private string _manualCode = "";
    private int _pairVersionAtStart;
    private DateTimeOffset _expiresAt;
    private DateTimeOffset _autoStartCooldownUntil;

    public PairingPage()
    {
        InitializeComponent();
        NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Required;
        _expiryTimer = DispatcherQueue.CreateTimer();
        _expiryTimer.Interval = TimeSpan.FromSeconds(1);
        _expiryTimer.Tick += OnExpiryTimerTick;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        App.Service.Updated += OnServiceUpdated;
        if (_pairing)
            _expiryTimer.Start();
        var status = App.Service.Status;
        UpdateStatus(status);
        MaybeAutoStartPairing(status);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        App.Service.Updated -= OnServiceUpdated;
        _expiryTimer.Stop();
    }

    private void OnServiceUpdated(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            var status = App.Service.Status;

            if (_pairing)
            {
                if (status is null)
                {
                    ResetPairing();
                }
                else if (status.PairVersion != _pairVersionAtStart)
                {
                    ResetPairing();
                    ShowNotice("配对成功。", InfoBarSeverity.Success);
                }
            }

            UpdateStatus(status);
            MaybeAutoStartPairing(status);
        });
    }

    private void MaybeAutoStartPairing(UiStatus? status)
    {
        if (_busy || _pairing)
            return;
        if (status is null || status.Paired)
            return;
        if (DateTimeOffset.UtcNow < _autoStartCooldownUntil)
            return;
        _ = StartPairingAsync();
    }

    private async void OnPairButtonClick(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        NoticeBar.IsOpen = false;
        await StartPairingAsync();
    }

    private async Task StartPairingAsync()
    {
        if (_busy)
            return;

        _busy = true;
        UpdateStatus(App.Service.Status);
        try
        {
            var info = await App.Service.BeginPairingAsync();
            _manualCode = info.ManualCode;
            _pairVersionAtStart = info.PairVersion;
            _expiresAt = info.ExpiresAt;
            _wasPaired = App.Service.Status?.Paired == true;
            ManualCodeBox.Text = _manualCode;

            using var generator = new QRCodeGenerator();
            using var qrData = generator.CreateQrCode(info.QrJson, QRCodeGenerator.ECCLevel.Q);
            var png = new PngByteQRCode(qrData).GetGraphic(12);
            await SetQrImageAsync(png);

            _pairing = true;
            UpdatePairingVisibility();
            _expiryTimer.Start();
        }
        catch (Exception ex)
        {
            ResetPairing();
            ShowNotice(ex.Message, InfoBarSeverity.Error);
            _autoStartCooldownUntil = DateTimeOffset.UtcNow.AddSeconds(10);
        }
        finally
        {
            _busy = false;
            UpdateStatus(App.Service.Status);
        }
    }

    private void OnCopyCodeClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_manualCode))
            return;

        try
        {
            var data = new DataPackage();
            data.SetText(_manualCode);
            Clipboard.SetContent(data);
            ShowNotice("已复制配对码。", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowNotice($"复制失败，请手动选择文本复制：{ex.Message}", InfoBarSeverity.Error);
        }

    }

    private async Task SetQrImageAsync(byte[] png)
    {
        using var stream = new InMemoryRandomAccessStream();
        using var writer = new DataWriter(stream);
        writer.WriteBytes(png);
        await writer.StoreAsync();
        writer.DetachStream();
        stream.Seek(0);

        var bitmap = new BitmapImage();
        await bitmap.SetSourceAsync(stream);
        QrImage.Source = bitmap;
    }

    private void OnExpiryTimerTick(DispatcherQueueTimer sender, object args)
    {
        if (!_pairing)
            return;
        if (DateTimeOffset.UtcNow >= _expiresAt)
        {
            if (_wasPaired)
            {
                ResetPairing();
                ShowNotice("二维码已过期，请重新配对。", InfoBarSeverity.Warning);
            }
            else
            {
                _ = StartPairingAsync();
            }
            return;
        }

        ExpiryText.Text = $"有效期至 {_expiresAt.ToLocalTime():HH:mm:ss}";
    }

    private void UpdateStatus(UiStatus? status)
    {
        if (status is null)
        {
            DeviceNameText.Text = "Utochpad 服务";
            ConnectionText.Text = "未连接";
            ConnectionText.Foreground = ResourceBrush("TextFillColorSecondaryBrush");
            PhoneHintText.Text = "无法连接后台服务，请确认 Utochpad 服务正在运行。";
            PhonePairButton.Visibility = Visibility.Collapsed;
        }
        else if (status.Paired)
        {
            DeviceNameText.Text = string.IsNullOrEmpty(status.DeviceName) ? "已配对手机" : status.DeviceName;
            ConnectionText.Text = status.PhoneConnected ? "已连接" : "未连接";
            ConnectionText.Foreground = ResourceBrush(
                status.PhoneConnected ? "SystemFillColorSuccessBrush" : "TextFillColorSecondaryBrush");
            PhoneHintText.Text = status.PhoneConnected
                ? "手机已就绪，可用作触控板、Radial 与指纹解锁。"
                : "在手机上打开 Utochpad App 以连接。";
            PhonePairButton.Visibility = Visibility.Visible;
        }

        UpdatePairingVisibility();
    }

    private void UpdatePairingVisibility()
    {
        var showQr = _pairing || _busy || App.Service.Status is { Paired: false };
        PhonePanel.Visibility = showQr ? Visibility.Collapsed : Visibility.Visible;
        PairingPanel.Visibility = showQr ? Visibility.Visible : Visibility.Collapsed;

        var loading = showQr && !_pairing;
        QrProgress.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        QrProgress.IsActive = loading;

        ManualPanel.Visibility = _pairing ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ResetPairing()
    {
        _pairing = false;
        _manualCode = "";
        _expiryTimer.Stop();
        QrImage.Source = null;
        ManualCodeBox.Text = "";
        ExpiryText.Text = "";
        UpdateStatus(App.Service.Status);
    }

    private static Brush ResourceBrush(string key) =>
        (Brush)Application.Current.Resources[key];

    private void ShowNotice(string message, InfoBarSeverity severity)
    {
        NoticeBar.Message = message;
        NoticeBar.Severity = severity;
        NoticeBar.IsOpen = true;
    }
}
