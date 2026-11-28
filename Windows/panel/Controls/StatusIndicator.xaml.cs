using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Utochpad.Panel.Controls;

public enum StatusTone
{
    Neutral,
    Positive,
    Caution,
    Critical,
}

public sealed partial class StatusIndicator : UserControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text),
        typeof(string),
        typeof(StatusIndicator),
        new PropertyMetadata("", OnTextChanged));

    public static readonly DependencyProperty ToneProperty = DependencyProperty.Register(
        nameof(Tone),
        typeof(StatusTone),
        typeof(StatusIndicator),
        new PropertyMetadata(StatusTone.Neutral, OnToneChanged));

    public StatusIndicator()
    {
        InitializeComponent();
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public StatusTone Tone
    {
        get => (StatusTone)GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }

    public void SetStatus(string text, StatusTone tone)
    {
        Text = text;
        Tone = tone;
    }

    private static void OnTextChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args) =>
        ((StatusIndicator)sender).Label.Text = (string)args.NewValue;

    private static void OnToneChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var control = (StatusIndicator)sender;
        control.Dot.Fill = (Brush)control.Resources[$"Status{args.NewValue}Brush"];
    }
}
