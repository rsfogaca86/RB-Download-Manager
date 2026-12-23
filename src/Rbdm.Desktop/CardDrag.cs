using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Rbdm.Desktop;

/// <summary>
/// Arrastar um cartão da lista com o mouse. O cartão acompanha o ponteiro, os vizinhos abrem espaço e a lista rola perto
/// das bordas. A ordem só é gravada ao soltar; Esc ou a perda do mouse devolvem a ordem anterior.
/// </summary>
internal sealed class CardDrag
{
    private readonly ListBox list;
    private readonly FrameworkElement surface;
    private readonly ObservableCollection<TransferRow> cards;
    private readonly Action<TransferRow?> ended;
    private TransferRow? pressed;
    private double start, grab, pointer;

    /// <summary>Cartão sendo arrastado. Enquanto existir, a lista não deve ser reordenada por fora.</summary>
    public TransferRow? Card { get; private set; }

    /// <param name="ended">Recebe o cartão solto na nova posição, ou nulo se a pessoa desistiu.</param>
    public CardDrag(ListBox list, ObservableCollection<TransferRow> cards, Action<TransferRow?> ended)
    {
        (this.list, this.cards, this.ended) = (list, cards, ended);
        // A própria ListBox, quando prende o mouse, rola e muda a seleção sozinha. Por isso quem prende é o elemento de fora.
        surface = (FrameworkElement)list.Parent;
        surface.PreviewMouseLeftButtonDown += (_, e) =>
        {
            pressed = null;
            if (cards.Count < 2 || Dashboard.OnControl(e.OriginalSource) || e.OriginalSource is Thumb or TextBoxBase) return;
            if (ItemsControl.ContainerFromElement(list, (DependencyObject)e.OriginalSource) is not ListBoxItem { DataContext: TransferRow row }) return;
            (pressed, start) = (row, e.GetPosition(list).Y);
        };
        surface.PreviewMouseMove += (_, e) =>
        {
            var y = e.GetPosition(list).Y;
            if (Card != null) { pointer = y; return; }
            if (pressed == null) return;
            if (e.LeftButton != MouseButtonState.Pressed) { pressed = null; return; }
            if (Math.Abs(y - start) < Math.Max(6, SystemParameters.MinimumVerticalDragDistance)) return;
            if (Begin(pressed, start) && !Mouse.Capture(surface)) End(false);
            else pointer = y;
        };
        surface.PreviewMouseLeftButtonUp += (_, e) =>
        {
            pressed = null;
            if (Card == null) return;
            e.Handled = true;
            End(true);
        };
        surface.LostMouseCapture += (_, _) => { if (Card != null && Mouse.Captured != surface) End(false); };
        surface.Unloaded += (_, _) => End(false);
    }

    public bool Begin(TransferRow row, double y)
    {
        if (Card != null || Item(row) is not { } item) return false;
        Card = row;
        grab = y - Top(item);
        pointer = y;
        surface.Cursor = Cursors.SizeNS;
        CompositionTarget.Rendering += OnFrame;
        return true;
    }

    private void OnFrame(object? sender, EventArgs e) => Follow(pointer);

    /// <summary>Leva o cartão até a altura do ponteiro e troca de lugar com os vizinhos que ele já ultrapassou.</summary>
    public void Follow(double y)
    {
        if (Card is not { } row) return;
        pointer = y;
        if (Scroller(list) is { } scroll)
        {
            const double edge = 44;
            var pull = y < edge ? y - edge : y > list.ActualHeight - edge ? y - list.ActualHeight + edge : 0;
            if (pull != 0) { scroll.ScrollToVerticalOffset(scroll.VerticalOffset + Math.Clamp(pull / 3, -16, 16)); list.UpdateLayout(); }
        }
        if (Item(row) is not { } item) return;
        // Vale a borda que vai à frente: um cartão alto troca com um baixo sem precisar de um movimento longo.
        double head = y - grab, foot = head + item.ActualHeight;
        for (var at = cards.IndexOf(row); at >= 0;)
        {
            var next = at + 1 < cards.Count && Item(cards[at + 1]) is { } below && foot > Top(below) + below.ActualHeight / 2 ? at + 1
                : at > 0 && Item(cards[at - 1]) is { } above && head < Top(above) + above.ActualHeight / 2 ? at - 1 : at;
            if (next == at) break;
            var other = cards[next];
            var was = Seen(Item(other)!);
            cards.Move(at, next);
            list.UpdateLayout();
            if (Item(other) is { } neighbor) Slide(neighbor, was - Top(neighbor));
            at = next;
        }
        if (Item(row) is not { } card) return;
        Panel.SetZIndex(card, 1);
        card.RenderTransform = new TranslateTransform(0, y - grab - Top(card));
    }

    public void End(bool keep)
    {
        if (Card is not { } row) return;
        if (keep) Follow(pointer);
        CompositionTarget.Rendering -= OnFrame;
        Card = pressed = null;
        surface.ClearValue(FrameworkElement.CursorProperty);
        if (Mouse.Captured == surface) surface.ReleaseMouseCapture();
        var was = Item(row) is { } card ? Seen(card) : (double?)null;
        ended(keep ? row : null);
        list.UpdateLayout();
        if (Item(row) is not { } item) return;
        Panel.SetZIndex(item, 0);
        Slide(item, was is { } from ? from - Top(item) : 0);
    }

    private ListBoxItem? Item(TransferRow row) => list.ItemContainerGenerator.ContainerFromItem(row) as ListBoxItem;

    /// <summary>Lugar do cartão na lista, sem o deslocamento da animação, que o WPF só aplica na próxima passada de layout.</summary>
    private double Top(Visual item) => VisualTreeHelper.GetOffset(item).Y +
        (VisualTreeHelper.GetParent(item) is UIElement panel ? panel.TranslatePoint(default, list).Y : 0);

    private double Seen(UIElement item) => Top(item) + ((item.RenderTransform as TranslateTransform)?.Y ?? 0);

    private static void Slide(UIElement item, double from)
    {
        var move = new TranslateTransform();
        item.RenderTransform = move;
        if (Motion.On && Math.Abs(from) > .5)
            move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(180))
                { EasingFunction = new ExponentialEase { Exponent = 5, EasingMode = EasingMode.EaseOut } });
    }

    private static ScrollViewer? Scroller(DependencyObject part)
    {
        while (part is not ScrollViewer)
        {
            if (VisualTreeHelper.GetChildrenCount(part) == 0) return null;
            part = VisualTreeHelper.GetChild(part, 0);
        }
        return (ScrollViewer)part;
    }
}
