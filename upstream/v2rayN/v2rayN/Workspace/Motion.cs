#nullable enable
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
namespace v2rayN.Workspace;

// All animated transforms live inside fixed hit targets, never on a transparent input overlay.
public static class Motion
{
    public static readonly DependencyProperty WireProperty=DependencyProperty.RegisterAttached("Wire",typeof(bool),typeof(Motion),new PropertyMetadata(false,Attach));
    public static bool GetWire(DependencyObject o)=>(bool)o.GetValue(WireProperty);
    public static void SetWire(DependencyObject o,bool value)=>o.SetValue(WireProperty,value);
    public static readonly DependencyProperty ActiveProperty=DependencyProperty.RegisterAttached("Active",typeof(bool),typeof(Motion),new FrameworkPropertyMetadata(false,FrameworkPropertyMetadataOptions.Inherits));
    public static bool GetActive(DependencyObject o)=>(bool)o.GetValue(ActiveProperty);
    public static void SetActive(DependencyObject o,bool value)=>o.SetValue(ActiveProperty,value);
    static void Attach(DependencyObject o,DependencyPropertyChangedEventArgs e)
    {
        if(o is not Control c) return;
        c.PreviewMouseLeftButtonDown-=Press; c.PreviewMouseLeftButtonUp-=Release; c.LostMouseCapture-=Release;
        c.PreviewKeyDown-=KeyDown; c.PreviewKeyUp-=Release;
        if(c is CheckBox sw){sw.Checked-=Toggle;sw.Unchecked-=Toggle;}
        if(c is ComboBox cb){cb.DropDownOpened-=Turn;cb.DropDownClosed-=Turn;}
        if(!(bool)e.NewValue) return;
        c.PreviewMouseLeftButtonDown+=Press; c.PreviewMouseLeftButtonUp+=Release; c.LostMouseCapture+=Release;
        c.PreviewKeyDown+=KeyDown;c.PreviewKeyUp+=Release;
        if(c is CheckBox toggle){toggle.Checked+=Toggle;toggle.Unchecked+=Toggle;}
        if(c is ComboBox combo){combo.DropDownOpened+=Turn;combo.DropDownClosed+=Turn;}
    }
    static bool Play(Control c)=>c.IsLoaded && c.IsEnabled && GetActive(c) && SystemParameters.ClientAreaAnimation;
    static void Press(object sender,MouseButtonEventArgs e)=>Scale(sender,true);
    static void Release(object sender,RoutedEventArgs e)=>Scale(sender,false);
    static void KeyDown(object sender,KeyEventArgs e){if(!e.IsRepeat && e.Key is Key.Space or Key.Enter) Scale(sender,true);}
    static void Scale(object sender,bool down)
    {
        var c=(Control)sender;
        if(c is not Button || c.Template?.FindName("Face",c) is not Border b || b.Child is not FrameworkElement content) return;
        if(!Play(c)){content.ClearValue(UIElement.RenderTransformProperty); return;}
        content.RenderTransformOrigin=new Point(.5,.5);
        if(content.RenderTransform is not ScaleTransform zoom || zoom.IsFrozen) content.RenderTransform=zoom=new ScaleTransform();
        var a=new DoubleAnimation(down ? .97 : 1,TimeSpan.FromMilliseconds(down ? 70 : 125)){EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut}};
        zoom.BeginAnimation(ScaleTransform.ScaleXProperty,a);zoom.BeginAnimation(ScaleTransform.ScaleYProperty,a);
    }
    static void Toggle(object sender,RoutedEventArgs e)
    {
        var c=(CheckBox)sender; if(!Play(c) || c.Template?.FindName("Knob",c) is not Ellipse t)return;
        var travel=new TranslateTransform();t.RenderTransform=travel;
        travel.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(c.IsChecked==true?-19:19,0,TimeSpan.FromMilliseconds(200)){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}});
    }
    static void Turn(object? sender,EventArgs e)
    {
        if(sender is not ComboBox c || c.Template?.FindName("Chevron",c) is not TextBlock icon) return;
        var rotate=new RotateTransform();icon.RenderTransform=rotate;
        if(Play(c)) rotate.BeginAnimation(RotateTransform.AngleProperty,new DoubleAnimation(c.IsDropDownOpen?0:180,c.IsDropDownOpen?180:0,TimeSpan.FromMilliseconds(155)){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}});
    }
    // Mask the whole shaped line, not individual glyph runs. Mixed scripts share one pass.
    internal static AnimationClock? Sweep(TextBlock label, bool play)
    {
        if (!play)
        {
            if (label.OpacityMask?.RelativeTransform is TranslateTransform shift)
                shift.BeginAnimation(TranslateTransform.XProperty, null);
            label.ClearValue(UIElement.OpacityMaskProperty);
            return null;
        }

        // Only the mask moves. Its outer stops match so the reset occurs off the text.
        var offset = new TranslateTransform(-.5, 0);
        var mask = new LinearGradientBrush
        {
            StartPoint = new Point(-.45, .5), EndPoint = new Point(.45, .5),
            RelativeTransform = offset
        };
        void Stop(double at, byte opacity) =>
            mask.GradientStops.Add(new GradientStop(Color.FromArgb(opacity, 0, 0, 0), at));
        Stop(0, 180); Stop(.12, 185); Stop(.34, 235); Stop(.5, 255);
        Stop(.66, 235); Stop(.88, 185); Stop(1, 180);
        var clock = new DoubleAnimation(-.5, 2, TimeSpan.FromSeconds(4d / 3))
            { RepeatBehavior = RepeatBehavior.Forever }.CreateClock();
        offset.ApplyAnimationClock(TranslateTransform.XProperty, clock);
        label.OpacityMask = mask;
        return clock;
    }

    internal static Storyboard? Follow(Panel tabs, Line mark, Button target, bool animate)
    {
        if (target.ActualWidth <= 0) return null;
        var slide = animate ? new Storyboard { FillBehavior = FillBehavior.Stop } : null;
        void Move(DependencyProperty property, double to, EasingMode easing)
        {
            double from = (double)mark.GetValue(property);
            mark.BeginAnimation(property, null);
            mark.SetValue(property, to);
            if (slide == null || Math.Abs(to - from) < .01) return;
            var tween = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(300))
                { EasingFunction = new CubicEase { EasingMode = easing } };
            Storyboard.SetTarget(tween, mark);
            Storyboard.SetTargetProperty(tween, new PropertyPath(property));
            slide.Children.Add(tween);
        }
        // Move the leading edge first; the trailing edge catches up as the line settles.
        double x = target.TranslatePoint(new Point(), tabs).X;
        double left = x + target.Padding.Left, right = x + target.ActualWidth - target.Padding.Right;
        bool forward = left + right >= mark.X1 + mark.X2;
        Move(Line.X1Property, left, forward ? EasingMode.EaseInOut : EasingMode.EaseOut);
        Move(Line.X2Property, right, forward ? EasingMode.EaseOut : EasingMode.EaseInOut);
        return slide;
    }
    internal static void Enter(FrameworkElement page)
    {
        if(!page.IsLoaded || !GetActive(page)) return;
        page.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(.9,1,TimeSpan.FromMilliseconds(115)){FillBehavior=FillBehavior.Stop});
    }
}
