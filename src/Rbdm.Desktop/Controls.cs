using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Rbdm.Desktop;

/// <summary>
/// Progresso desenhado como a minuteria de um relógio: um traço por 1% e um mais alto a cada 10%.
/// O ponteiro marca onde o download está.
/// </summary>
public sealed class DialBar : FrameworkElement
{
    private static DependencyProperty Add<T>(string name, T value) => DependencyProperty.Register(name, typeof(T), typeof(DialBar),
        new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty PercentProperty = Add("Percent", 0d);
    public static readonly DependencyProperty FillProperty = Add<Brush?>("Fill", null);
    public static readonly DependencyProperty TrackProperty = Add<Brush?>("Track", null);
    public static readonly DependencyProperty HandProperty = Add<Brush?>("Hand", null);
    /// <summary>Uma luz percorre os traços já baixados. Ligada só enquanto o download anda.</summary>
    public static readonly DependencyProperty ActiveProperty = DependencyProperty.Register("Active", typeof(bool), typeof(DialBar),
        new FrameworkPropertyMetadata(false, (bar, e) => ((DialBar)bar).Run((bool)e.OldValue && !(bool)e.NewValue)));
    // O valor desenhado persegue o real: a lista só recebe números novos a cada 0,6 s.
    private static readonly DependencyProperty ShownProperty = Add("Shown", 0d);
    public double Percent { get => (double)GetValue(PercentProperty); set => SetValue(PercentProperty, value); }
    public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public Brush? Track { get => (Brush?)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    /// <summary>Sem ponteiro quando o download já terminou.</summary>
    public Brush? Hand { get => (Brush?)GetValue(HandProperty); set => SetValue(HandProperty, value); }
    public bool Active { get => (bool)GetValue(ActiveProperty); set => SetValue(ActiveProperty, value); }

    private readonly DrawingVisual shine = new();
    private readonly TranslateTransform beam = new(-1, 0);
    private bool moving;

    public DialBar()
    {
        AddVisualChild(shine);
        shine.OpacityMask = new LinearGradientBrush([new(Colors.Transparent, 0), new(Colors.White, .5), new(Colors.Transparent, 1)], new Point(0, 0), new Point(.45, 0))
            { RelativeTransform = beam };
        IsVisibleChanged += (_, _) => Run(false);
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => shine;

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property != PercentProperty) return;
        double from = (double)GetValue(ShownProperty), to = (double)e.NewValue;
        BeginAnimation(ShownProperty, null);
        SetValue(ShownProperty, to);
        // Anda um pouco: desliza. Salto grande, recuo ou linha reaproveitada pela rolagem: vai direto.
        if (!Active || !IsVisible || !SystemParameters.ClientAreaAnimation || to <= from || to - from > 12) return;
        var slide = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(560)) { FillBehavior = FillBehavior.Stop };
        Timeline.SetDesiredFrameRate(slide, 24);
        BeginAnimation(ShownProperty, slide);
    }

    private void Run(bool finished)
    {
        var on = Active && IsVisible && SystemParameters.ClientAreaAnimation;
        if (finished && Percent >= 100 && IsVisible && SystemParameters.ClientAreaAnimation)
        {
            // Terminou: a luz cruza a régua inteira uma última vez.
            moving = false;
            Beam(new DoubleAnimation(-.5, 1.1, TimeSpan.FromMilliseconds(1100)) { FillBehavior = FillBehavior.Stop, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
            return;
        }
        if (on == moving) return;
        moving = on;
        Beam(on ? new DoubleAnimation(-.5, 1.4, TimeSpan.FromSeconds(2.6)) { RepeatBehavior = RepeatBehavior.Forever } : null);
    }

    private void Beam(DoubleAnimation? pass)
    {
        beam.X = -1;
        // Um traço por quadro: mais que isso não se nota e gasta processador.
        if (pass is not null) Timeline.SetDesiredFrameRate(pass, 20);
        beam.BeginAnimation(TranslateTransform.XProperty, pass);
    }

    protected override void OnRender(DrawingContext drawing)
    {
        double width = ActualWidth, height = ActualHeight;
        if (width < 20 || height <= 0) return;
        // Medidas presas à grade de pixels, para todos os traços terem a mesma espessura.
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        double Snap(double value) => Math.Round(value * dpi) / dpi;
        // Em régua estreita, um traço a cada 2%.
        var count = width >= 640 ? 200 : width >= 250 ? 100 : 50;
        // Régua larga: traços dobrados e um alto a cada 5%, para continuarem finos.
        var major = count == 50 ? 5 : 10;
        var thick = Math.Max(1, Math.Floor(width / count * dpi * .45)) / dpi;
        var small = Snap(height * .7);
        var done = Math.Clamp((double)GetValue(ShownProperty), 0, 100) / 100;
        using var light = shine.RenderOpen();
        // A máscara da luz se mede pela régua toda, não só pelos traços acesos.
        light.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height));
        for (var i = 0; i < count; i++)
        {
            var tall = i % major == 0;
            var mark = new Rect(Snap(i * (width - thick) / (count - 1)), tall ? 0 : height - small, thick, tall ? height : small);
            var on = i < done * count;
            drawing.DrawRectangle(on ? Fill : Track, null, mark);
            if (on) light.DrawRectangle(Glint, null, mark);
        }
        if (Hand is not null && done is > 0 and < 1)
            drawing.DrawRectangle(Hand, null, new Rect(Snap(done * (width - thick * 2)), 0, Snap(Math.Max(2, thick * 1.6)), height));
    }

    private static readonly Brush Glint = Freeze(new SolidColorBrush(Color.FromArgb(0xC8, 0xFF, 0xFF, 0xFF)));
    private static Brush Freeze(Brush brush) { brush.Freeze(); return brush; }
}

/// <summary>Aro de traços em volta do botão de reproduzir da lista: aceso até onde o arquivo já chegou.</summary>
public sealed class TickRing : FrameworkElement
{
    private static DependencyProperty Add<T>(string name, T value) => DependencyProperty.Register(name, typeof(T), typeof(TickRing),
        new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty PercentProperty = Add("Percent", 0d);
    public static readonly DependencyProperty FillProperty = Add<Brush?>("Fill", null);
    public static readonly DependencyProperty TrackProperty = Add<Brush?>("Track", null);
    public double Percent { get => (double)GetValue(PercentProperty); set => SetValue(PercentProperty, value); }
    public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public Brush? Track { get => (Brush?)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }

    protected override void OnRender(DrawingContext drawing)
    {
        const int count = 48;
        var radius = Math.Min(ActualWidth, ActualHeight) / 2;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        for (var i = 0; i < count; i++)
        {
            drawing.PushTransform(new RotateTransform(i * 360d / count, center.X, center.Y));
            drawing.DrawRectangle(i < Percent / 100 * count ? Fill : Track, null, new Rect(center.X - .6, center.Y - radius, 1.2, 4));
            drawing.Pop();
        }
    }
}

/// <summary>Metade de uma medida: o símbolo ocupa metade do disco em qualquer tamanho.</summary>
public sealed class Half : System.Windows.Data.IValueConverter
{
    public static readonly Half Of = new();
    public object Convert(object value, Type type, object parameter, System.Globalization.CultureInfo culture) => (double)value / 2;
    public object ConvertBack(object value, Type type, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Marca uma lista como estreita, para os cartões se reorganizarem em vez de espremer o conteúdo.</summary>
public static class Narrow
{
    public static readonly DependencyProperty BelowProperty = DependencyProperty.RegisterAttached("Below", typeof(double), typeof(Narrow), new PropertyMetadata(0d, (target, e) =>
    {
        if (target is FrameworkElement element) element.SizeChanged += (_, _) => element.SetValue(OnProperty, element.ActualWidth < (double)element.GetValue(BelowProperty));
    }));
    public static readonly DependencyProperty OnProperty = DependencyProperty.RegisterAttached("On", typeof(bool), typeof(Narrow), new PropertyMetadata(false));
    public static void SetBelow(DependencyObject target, double value) => target.SetValue(BelowProperty, value);
    public static double GetBelow(DependencyObject target) => (double)target.GetValue(BelowProperty);
    public static bool GetOn(DependencyObject target) => (bool)target.GetValue(OnProperty);
}

/// <summary>Chave liga e desliga. Só anima quando as animações do Windows estão ativas.</summary>
public sealed class SwitchButton : ToggleButton
{
    private TranslateTransform? knob;

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        knob = GetTemplateChild("Knob") is FrameworkElement part ? (TranslateTransform)(part.RenderTransform = new TranslateTransform()) : null;
        Move(false);
    }

    protected override void OnChecked(RoutedEventArgs e) { base.OnChecked(e); Move(IsMouseOver || IsKeyboardFocused); }
    protected override void OnUnchecked(RoutedEventArgs e) { base.OnUnchecked(e); Move(IsMouseOver || IsKeyboardFocused); }

    private void Move(bool animate)
    {
        var target = IsChecked == true ? 14d : 0;
        if (knob is null) return;
        knob.BeginAnimation(TranslateTransform.XProperty, null);
        if (animate && SystemParameters.ClientAreaAnimation)
            knob.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(14 - target, target, TimeSpan.FromMilliseconds(160))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        else knob.X = target;
    }
}

/// <summary>Luz suave que acompanha o mouse sobre um cartão. Só existe enquanto o mouse está em cima.</summary>
public static class Spotlight
{
    public static readonly DependencyProperty OnProperty = DependencyProperty.RegisterAttached("On", typeof(bool), typeof(Spotlight), new PropertyMetadata(false, (target, e) =>
    {
        if (target is not System.Windows.Controls.Border light || e.NewValue is not true) return;
        light.Loaded += (_, _) =>
        {
            if (light.Tag is not null || VisualTreeHelper.GetParent(light) is not FrameworkElement card) return;
            light.Tag = card;
            card.MouseEnter += (_, _) =>
            {
                if (light.TryFindResource("Spot") is RadialGradientBrush spot) light.Background = spot.Clone();
                Fade(light, 1, 160);
            };
            card.MouseLeave += (_, _) => Fade(light, 0, 260);
            card.MouseMove += (_, move) =>
            {
                if (light.Background is not RadialGradientBrush { IsFrozen: false } spot || light.ActualWidth <= 0 || light.ActualHeight <= 0) return;
                var at = move.GetPosition(light);
                spot.Center = spot.GradientOrigin = new Point(at.X / light.ActualWidth, at.Y / light.ActualHeight);
                (spot.RadiusX, spot.RadiusY) = (300 / light.ActualWidth, 190 / light.ActualHeight);
            };
        };
    }));
    public static void SetOn(DependencyObject target, bool value) => target.SetValue(OnProperty, value);
    public static bool GetOn(DependencyObject target) => (bool)target.GetValue(OnProperty);

    private static void Fade(UIElement light, double to, int time) =>
        light.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? time : 0)));
}

/// <summary>Entradas curtas de janelas e de itens novos. Respeita a opção do Windows que desliga animações.</summary>
internal static class Motion
{
    public static bool On => SystemParameters.ClientAreaAnimation;

    /// <summary>Chega deslizando alguns pontos, já legível desde o primeiro instante.</summary>
    public static void Arrive(UIElement element, double from, int time)
    {
        if (!On) return;
        var ease = new ExponentialEase { Exponent = 5, EasingMode = EasingMode.EaseOut };
        var span = TimeSpan.FromMilliseconds(time);
        var move = new TranslateTransform();
        element.RenderTransform = move;
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(from, 0, span) { EasingFunction = ease });
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(.35, 1, span) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
    }
}
