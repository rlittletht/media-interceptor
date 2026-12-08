using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Media;

namespace LocalMediaController;

public enum OverlayIconKind
{
    VolumeLow,
    VolumeMedium,
    VolumeHigh,
    VolumeMuted,
    Play,
    PlayPauseToggle,
    Pause,
    Next,
    Previous,
    Stop
}

public readonly record struct LocalMediaOverlayDisplay(
    string Caption,
    string PrimaryText,
    string SecondaryText,
    OverlayIconKind Icon,
    bool ShowVolumeBar,
    double VolumePercent);

public sealed partial class LocalMediaOverlayWindow : Window
{
    private bool _nativeStylesApplied;
    private static readonly Duration FadeInDuration = new(TimeSpan.FromMilliseconds(70));
    private static readonly Duration FadeOutDuration = new(TimeSpan.FromMilliseconds(180));

    public LocalMediaOverlayWindow()
    {
        InitializeComponent();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyNativeStyles();
    }

    internal void ApplyDisplay(LocalMediaOverlayDisplay display)
    {
        CaptionText.Text = display.Caption;
        PrimaryText.Text = display.PrimaryText;
        SecondaryText.Text = display.SecondaryText;

        var geometry = (Geometry)FindResource(display.Icon switch
        {
            OverlayIconKind.VolumeLow => "IconVolumeLowGeometry",
            OverlayIconKind.VolumeMedium => "IconVolumeMediumGeometry",
            OverlayIconKind.VolumeHigh => "IconVolumeHighGeometry",
            OverlayIconKind.VolumeMuted => "IconVolumeMutedGeometry",
            OverlayIconKind.Play => "IconPlayGeometry",
            OverlayIconKind.PlayPauseToggle => "IconPlayPauseToggleGeometry",
            OverlayIconKind.Pause => "IconPauseGeometry",
            OverlayIconKind.Next => "IconNextGeometry",
            OverlayIconKind.Previous => "IconPreviousGeometry",
            OverlayIconKind.Stop => "IconStopGeometry",
            _ => "IconPlayGeometry"
        });

        PrimaryIconPath.Data = geometry;
        PrimaryIconPath.Stroke = (Brush)FindResource("OverlayPrimaryTextBrush");
        PrimaryIconPath.Fill = display.Icon is OverlayIconKind.Play or OverlayIconKind.PlayPauseToggle or OverlayIconKind.Next or OverlayIconKind.Previous or OverlayIconKind.Stop
            ? (Brush)FindResource("OverlayPrimaryTextBrush")
            : Brushes.Transparent;

        VolumePanel.Visibility = display.ShowVolumeBar ? Visibility.Visible : Visibility.Collapsed;
        VolumeProgress.Value = Math.Clamp(display.VolumePercent, 0d, 100d);
    }

    internal void PrepareForShow()
    {
        BeginAnimation(OpacityProperty, null);
        Opacity = 1d;
        Visibility = Visibility.Visible;
    }

    internal void StartFadeIn(Action onCompleted)
    {
        BeginAnimation(OpacityProperty, null);
        Opacity = 0d;

        var animation = new DoubleAnimation(0d, 1d, FadeInDuration)
        {
            FillBehavior = FillBehavior.Stop
        };

        animation.Completed += (_, _) =>
        {
            Opacity = 1d;
            onCompleted();
        };

        BeginAnimation(OpacityProperty, animation, HandoffBehavior.SnapshotAndReplace);
    }

    internal void CancelOpacityAnimations()
    {
        BeginAnimation(OpacityProperty, null);
    }

    public void ApplyNativeStyles()
    {
        if (_nativeStylesApplied)
        {
            return;
        }

        if (PresentationSource.FromVisual(this) is not HwndSource source || source.Handle == IntPtr.Zero)
        {
            return;
        }

        var stylePtr = RawInputInterop.GetWindowLongPtr(source.Handle, RawInputInterop.GWL_EXSTYLE);
        var style = unchecked((int)stylePtr.ToInt64());
        style |= RawInputInterop.WS_EX_NOACTIVATE;
        style |= RawInputInterop.WS_EX_TOOLWINDOW;
        style |= RawInputInterop.WS_EX_TRANSPARENT;

        _ = RawInputInterop.SetWindowLongPtr(source.Handle, RawInputInterop.GWL_EXSTYLE, new IntPtr(style));
        RawInputInterop.ThrowLastErrorIf(System.Runtime.InteropServices.Marshal.GetLastPInvokeError() != 0 && stylePtr == IntPtr.Zero, "SetWindowLongPtr");

        _nativeStylesApplied = true;
    }

    internal void StartFadeOut(Action onCompleted)
    {
        var animation = new DoubleAnimation(1d, 0d, FadeOutDuration)
        {
            FillBehavior = FillBehavior.Stop
        };

        animation.Completed += (_, _) =>
        {
            onCompleted();
        };

        BeginAnimation(OpacityProperty, animation, HandoffBehavior.SnapshotAndReplace);
    }

    internal void HideOverlayWindow()
    {
        BeginAnimation(OpacityProperty, null);
        Opacity = 1d;

        if (PresentationSource.FromVisual(this) is not HwndSource source || source.Handle == IntPtr.Zero)
        {
            Hide();
            return;
        }

        _ = RawInputInterop.ShowWindow(source.Handle, RawInputInterop.SW_HIDE);
        Hide();
    }
}
