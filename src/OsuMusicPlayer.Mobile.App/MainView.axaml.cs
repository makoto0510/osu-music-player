using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace OsuMusicPlayer.Mobile.App;

public partial class MainView : UserControl
{
    private readonly DispatcherTimer progressTimer;
    private Slider? seekSlider;
    private bool isDraggingSeek;

    public MainView()
    {
        AvaloniaXamlLoader.Load(this);
        seekSlider = this.FindControl<Slider>("SeekSlider");
        if (seekSlider is not null)
        {
            seekSlider.AddHandler(PointerPressedEvent, OnSeekPointerPressed, RoutingStrategies.Tunnel);
            seekSlider.AddHandler(PointerReleasedEvent, OnSeekPointerReleased, RoutingStrategies.Tunnel);
        }

        progressTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        progressTimer.Tick += OnProgressTimerTick;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        progressTimer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        progressTimer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnSeekPointerPressed(object? sender, PointerPressedEventArgs e) => isDraggingSeek = true;

    private void OnSeekPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        isDraggingSeek = false;
        if (seekSlider is not null && DataContext is MobileViewModel vm)
        {
            _ = vm.SeekToRatioAsync(seekSlider.Value);
        }
    }

    private void OnProgressTimerTick(object? sender, EventArgs e)
    {
        if (!isDraggingSeek && DataContext is MobileViewModel vm)
        {
            _ = vm.RefreshPlaybackProgressAsync();
        }
    }
}
