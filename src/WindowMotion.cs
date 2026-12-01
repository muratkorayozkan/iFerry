using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

internal partial class TransferWindow
{
    void ConfigureMotion()
    {
        var source = DependencyPropertyDescriptor.FromProperty(Image.SourceProperty, typeof(Image));
        foreach (var qr in new[] { accessQr, browserQr, centerQr, sendQr, folderQr })
        {
            void SourceChanged(object? sender, EventArgs args)
            {
                if (qr.IsVisible && qr.Source is not null) Reveal(qr);
            }
            source.AddValueChanged(qr, SourceChanged);
            qr.IsVisibleChanged += (_, _) => SourceChanged(qr, EventArgs.Empty);
            Closed += (_, _) => source.RemoveValueChanged(qr, SourceChanged);
        }
        messagePanel.IsVisibleChanged += (_, _) => { if (messagePanel.IsVisible) Reveal(messagePanel); };
        ContentRendered += (_, _) => { if (IsVisible) Reveal(methodPanel, slide: false); };
    }

    void MotionEnter(object sender, MouseEventArgs args) =>
        MoveButton((FrameworkElement)sender, -.8, 120);

    void MotionLeave(object sender, MouseEventArgs args) =>
        MoveButton((FrameworkElement)sender, 0, 150);

    void MotionClick(object sender, RoutedEventArgs args)
    {
        if (ReferenceEquals(sender, args.Source))
            MoveButton((FrameworkElement)sender, ((FrameworkElement)sender).IsMouseOver ? -.8 : 0, 130, from: 1.5);
    }

    static void MoveButton(FrameworkElement button, double target, int milliseconds, double? from = null)
    {
        if (!SystemParameters.ClientAreaAnimation || !button.IsEnabled || !button.IsVisible) return;
        if (button.RenderTransform is not TranslateTransform shift)
        {
            shift = new TranslateTransform();
            button.RenderTransform = shift;
        }
        var previous = from ?? shift.Y;
        shift.Y = target;
        AnimateMotion(shift, TranslateTransform.YProperty, previous, target, TimeSpan.FromMilliseconds(milliseconds));
    }

    static void Reveal(FrameworkElement element, bool slide = true)
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        var duration = TimeSpan.FromMilliseconds(220);
        AnimateMotion(element, OpacityProperty, .55, 1, duration);
        if (!slide) return;
        if (element.RenderTransform is not TranslateTransform shift)
        {
            shift = new TranslateTransform();
            element.RenderTransform = shift;
        }
        AnimateMotion(shift, TranslateTransform.YProperty, 5, 0, duration);
    }

    static void AnimateMotion(IAnimatable element, DependencyProperty property, double from, double to, TimeSpan duration)
    {
        element.BeginAnimation(property, new DoubleAnimation(from, to, duration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        }, HandoffBehavior.SnapshotAndReplace);
    }
}
