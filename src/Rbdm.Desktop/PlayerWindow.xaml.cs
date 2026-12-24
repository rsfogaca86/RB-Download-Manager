using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using Vlc = LibVLCSharp.Shared.MediaPlayer;

namespace Rbdm.Desktop;

/// <summary>Player de vídeo, áudio e imagem aberto direto da lista. Os codecs vão dentro do RBDM.</summary>
public partial class PlayerWindow : Window
{
    private const string PlayMark = "M9,6.5 L18.5,12 9,17.5 Z", PauseMark = "M7.5,6.5 H9.5 V17.5 H7.5 Z M14.5,6.5 H16.5 V17.5 H14.5 Z", CheckMark = "M2,8 L6,12 14,4",
        LoudMark = "M2,7 V11 H5 L9,14.5 V3.5 L5,7 Z M12,6.5 A4,4 0 0 1 12,11.5 M14,4 A7,7 0 0 1 14,14", MuteMark = "M2,7 V11 H5 L9,14.5 V3.5 L5,7 Z M12,7 L16,11 M16,7 L12,11",
        FullMark = "M11,3 H15 V7 M7,15 H3 V11 M15,3 L10.5,7.5 M3,15 L7.5,10.5", SmallMark = "M15,7.5 H10.5 V3 M3,10.5 H7.5 V15 M10.5,7.5 L15,3 M7.5,10.5 L3,15";
    private static double loudness = 80;

    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly VideoHost host = new();
    private IReadOnlyList<PlayItem> items = [];
    private int index;
    /// <summary>Muda a cada item aberto: avisos atrasados do motor, de um item anterior, são ignorados.</summary>
    private int turn;
    private Vlc? player;
    // Trocas de mídia fora da interface e uma por vez: o motor espera a janela de vídeo, que espera a interface.
    private Task work = Task.CompletedTask;
    private bool syncing, ended, repeat, released;
    /// <summary>O motor achou som ou imagem no arquivo. Um arquivo quebrado "termina" sem nada disso.</summary>
    private volatile bool alive;

    /// <summary>Envia o item atual ao celular; quem abre a janela do QR Code é a janela principal.</summary>
    internal Action<PlayItem>? SendToPhone { get; set; }
    /// <summary>Abre em outro programa um torrent que ainda está baixando.</summary>
    internal Action<string>? OpenLive { get; set; }

    public PlayerWindow()
    {
        InitializeComponent();
        Screen.Child = host;
        host.Clicked += () => { if (Item.Kind != MediaKind.Image) Toggle(); };
        host.DoubleClicked += () => { FullScreen(!IsFull); if (Item.Kind != MediaKind.Image) Toggle(); };
        host.MenuAsked += () => MoreClick(this, new RoutedEventArgs());
        host.Wheeled += delta => { if (Item.Kind == MediaKind.Video) Volume.Value += delta > 0 ? 5 : -5; };
        Volume.Value = loudness;
        foreach (var (button, text) in new (Button, string)[] { (Previous, "Anterior (P)"), (Next, "Próximo (N)"), (Speed, "Velocidade"), (Tracks, "Áudio e legendas"), (Rotate, "Girar (R)"),
            (Fit, "Ajustar à janela ou tamanho real (Z)"), (Full, "Tela cheia (F)"), (More, "Mais opções"), (Mute, "Sem som (M)"), (Play, "Reproduzir ou pausar (Espaço)"),
            (Back, "Voltar 10 segundos (←)"), (Ahead, "Avançar 10 segundos (→)") }) Label(button, Ui.T(text));
        System.Windows.Automation.AutomationProperties.SetName(Position, Ui.T("Posição"));
        System.Windows.Automation.AutomationProperties.SetName(Volume, Ui.T("Volume"));
        Outside.Content = Ui.T("Abrir em outro programa");
        ShowVolume();
        timer.Tick += (_, _) => Tick();
        timer.Start();
        ShowPlay();
        PeekTip.CustomPopupPlacementCallback = (tip, bar, _) => [new(new Point(bar.Width * peeked - tip.Width / 2, -tip.Height - 6), System.Windows.Controls.Primitives.PopupPrimaryAxis.Horizontal)];
        Theater.SizeChanged += (_, _) => { if (IsFull) PlaceBar(); else Arrange(Theater.ActualWidth); };
    }

    /// <summary>Distribui os controles pela largura. O que não cabe sai por ordem de importância; velocidade e faixas passam para o menu, nada fica espremido.</summary>
    private void Arrange(double width)
    {
        if (items.Count == 0 || width <= 0) return;
        var image = Item.Kind == MediaKind.Image;
        bool wide = width >= 980, roomy = width >= 680, medium = width >= 530, shallow = ActualHeight < 460;
        static Visibility Show(bool on) => on ? Visibility.Visible : Visibility.Collapsed;
        // Sem espaço para o nome, que já está no título da janela, o volume ocupa o lado esquerdo.
        Names.Visibility = Show(wide || image);
        // No áudio, o nome já aparece grande sob o mostrador.
        Caption.Visibility = Show(Item.Kind != MediaKind.Audio);
        var home = wide ? (Panel)Tools : LeftSide;
        if (LoudRow.Parent != home)
        {
            ((Panel)LoudRow.Parent).Children.Remove(LoudRow);
            home.Children.Insert(0, LoudRow);
            // O ícone alinha com o tempo logo acima.
            LoudRow.Margin = wide ? new Thickness(0, 0, 8, 0) : new Thickness(-9, 0, 0, 0);
        }
        Volume.Visibility = Show(medium);
        Volume.Width = roomy ? 96 : 72;
        Back.Visibility = Ahead.Visibility = Show(!image && medium);
        Speed.Visibility = Tracks.Visibility = Show(!image && roomy);
        Play.Width = Play.Height = shallow ? 44 : 54;
        Bar.Padding = shallow ? new Thickness(14, 6, 14, 8) : new Thickness(20, 10, 20, 12);
        // O mostrador de áudio acompanha a janela; em janela baixa, o nome vai para o lado.
        double height = Theater.ActualHeight, across = Theater.ActualWidth;
        var beside = height < 300;
        Sound.Orientation = beside ? Orientation.Horizontal : Orientation.Vertical;
        Dial.Width = Dial.Height = Math.Round(beside ? Math.Clamp(height - 32, 84, across * .34) : Math.Clamp(height - 150, 150, Math.Min(380, across * .6)));
        SoundTitle.FontSize = beside ? 17 : Math.Clamp(across / 50, 19, 28);
        SoundTitle.MaxHeight = SoundTitle.FontSize * 2.9;
        SoundTitle.MaxWidth = beside ? Math.Max(120, across - Dial.Width - 96) : Math.Min(720, across - 48);
        SoundTitle.TextAlignment = beside ? TextAlignment.Left : TextAlignment.Center;
        SoundTitle.Margin = beside ? new Thickness(24, 0, 0, 0) : new Thickness(24, 24, 24, 0);
    }

    private static void Label(Button button, string text)
    {
        button.ToolTip = text;
        System.Windows.Automation.AutomationProperties.SetName(button, text);
    }

    private PlayItem Item => items[index];
    private bool IsFull => WindowStyle == WindowStyle.None;
    /// <summary>O que o motor mostra agora; usado pelos testes.</summary>
    internal (VLCState State, long Time, long Length, uint Width) Report()
    {
        uint width = 0, height = 0;
        return player is null ? default : (player.State, player.Time, player.Length, player.Size(0, ref width, ref height) ? width : 0);
    }
    internal bool ShowsPicture => Gallery.IsVisible && Picture.Source is not null;
    internal bool HasTrouble => Trouble.IsVisible;
    internal Vlc? Engine => player;

    public void Open(IReadOnlyList<PlayItem> list, int start)
    {
        if (items.Count > 0) Remember();
        items = list;
        Show(start);
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        base.Show();
        Activate();
    }

    private async void Show(int position)
    {
        index = position;
        var current = ++turn;
        var item = Item;
        ended = false;
        Title = item.Title;
        Caption.Text = item.Title;
        Order.Text = items.Count > 1 ? string.Format(Ui.T("{0} de {1}"), index + 1, items.Count) : "";
        Order.Visibility = items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        Caption.ToolTip = item.Title;
        SoundTitle.Text = item.Title;
        Previous.IsEnabled = index > 0;
        Next.IsEnabled = index < items.Count - 1;
        Previous.Visibility = Next.Visibility = items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        var image = item.Kind == MediaKind.Image;
        TimeRow.Visibility = Play.Visibility = LoudRow.Visibility = image ? Visibility.Collapsed : Visibility.Visible;
        Rotate.Visibility = Fit.Visibility = image ? Visibility.Visible : Visibility.Collapsed;
        if (IsFull) PlaceBar(); else Arrange(Theater.ActualWidth);
        Wait.Text = Ui.T(item.IsLive ? "Aguardando os primeiros trechos do torrent…" : "Abrindo…");
        Layer(Wait);
        Sync(0, 0);
        if (image)
        {
            _ = Queue(() => player?.Stop());
            Picture.Source = null;
            (zoom, angle, shift) = (1, 0, default);
            Place();
            try
            {
                var picture = await Task.Run(() => Decode(item.Location) ?? (Animated(item) ? null : Convert(item.Location)));
                if (current != turn) return;
                if (picture is not null)
                {
                    Picture.Source = picture;
                    Layer(Gallery);
                    return;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (current == turn) Fail(ex.Message);
                return;
            }
            // Animações e formatos que o Windows não abre: quem mostra é o motor de vídeo.
            Rotate.Visibility = Fit.Visibility = Visibility.Collapsed;
        }
        try
        {
            var library = await PlayerEngine.GetAsync();
            if (current != turn || released) return;
            player ??= Create(library);
            if (item.Kind != MediaKind.Audio)
            {
                Layer(Screen);
                UpdateLayout();
                player.Hwnd = host.Handle;
            }
            else Layer(Sound);
            var time = PlayerMemory.Find(item);
            await Queue(() =>
            {
                if (current != turn) return;
                (alive, opened) = (false, 0);
                using var media = new Media(library, item.Location, item.IsLive ? FromType.FromLocation : FromType.FromPath);
                // Capa embutida no áudio não abre janela de vídeo.
                if (item.Kind == MediaKind.Audio) media.AddOption(":no-video");
                if (image)
                {
                    // Animação repete; imagem parada fica no primeiro quadro.
                    media.AddOption(":image-duration=-1");
                    media.AddOption(Animated(item) ? ":input-repeat=65535" : ":play-and-pause");
                }
                // Som sem contêiner: por este leitor o motor informa a duração e o tempo.
                if (Path.GetExtension(item.Location).ToLowerInvariant() is ".ac3" or ".eac3" or ".dts") media.AddOption(":demux=avformat");
                if (time > 0) media.AddOption(FormattableString.Invariant($":start-time={time / 1000d:0.0}"));
                if (!player.Play(media)) throw new IOException();
            });
        }
        catch (Exception ex) when (ex is IOException or VLCException or DllNotFoundException or BadImageFormatException)
        { if (current == turn) Fail(null); }
    }

    private static bool Animated(PlayItem item) => item.Location.EndsWith(".gif", StringComparison.OrdinalIgnoreCase);

    private Vlc Create(LibVLC library)
    {
        // Sem capturar mouse e teclado: os atalhos e os cliques são desta janela.
        var made = new Vlc(library) { EnableMouseInput = false, EnableKeyInput = false, EnableHardwareDecoding = true, Volume = (int)loudness };
        void On(Action act) { var current = turn; Dispatcher.BeginInvoke(() => { if (current == turn && !released) act(); }); }
        made.ESAdded += (_, _) => alive = true;
        made.EndReached += (_, _) => On(End);
        made.EncounteredError += (_, _) => On(() => Fail(null));
        made.Playing += (_, _) => On(Started);
        made.Paused += (_, _) => On(ShowPlay);
        return made;
    }

    private Task Queue(Action act) => work = work.ContinueWith(_ => act(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);

    private int opened;

    private void Started()
    {
        opened = turn;
        // Um arquivo de vídeo só com som (comum em .webm e .mp4) ganha o mostrador de áudio.
        if (Item.Kind == MediaKind.Video && player!.VideoTrackCount == 0 && player.AudioTrackCount > 0) Layer(Sound);
        player!.Volume = (int)Volume.Value;
        ShowPlay();
    }

    private void Layer(UIElement shown)
    {
        foreach (UIElement layer in new UIElement[] { Screen, Gallery, Sound, Trouble, Wait }) layer.Visibility = layer == shown ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Fail(string? reason)
    {
        TroubleText.Text = reason ?? Ui.T(Item.IsLive ? "Ainda não deu para abrir este vídeo. Espere baixar mais um pouco e tente de novo." : "Não foi possível reproduzir este arquivo. Ele pode estar incompleto ou protegido.");
        Layer(Trouble);
        ShowPlay();
    }

    private void End()
    {
        if (!alive) { Fail(null); return; }
        PlayerMemory.Keep(Item, 0, 0);
        if (Item.Kind == MediaKind.Image && !Animated(Item)) return;
        if (repeat || Item.Kind == MediaKind.Image) { Show(index); return; }
        if (index < items.Count - 1) { Show(index + 1); return; }
        ended = true;
        Sync(1000, player!.Length);
        ShowPlay();
    }

    private void Remember()
    {
        if (player is { Length: > 0 } && !ended) PlayerMemory.Keep(Item, player.Time, player.Length);
    }

    // ---- Tempo -----------------------------------------------------------------------------------------------

    private void Tick()
    {
        HideWhenIdle();
        if (player is null || ended || Item.Kind == MediaKind.Image || !player.IsPlaying) return;
        // Tela e computador ficam acordados enquanto algo toca.
        SetThreadExecutionState(Item.Kind == MediaKind.Audio ? 1u : 3u);
        if (Mouse.LeftButton == MouseButtonState.Pressed && Position.IsMouseOver) return;
        Sync(player.Position * 1000, player.Length);
    }

    private void Sync(double position, long length)
    {
        syncing = true;
        Position.Value = Math.Clamp(position, 0, 1000);
        syncing = false;
        Position.Tag = Dial.Percent = Position.Value / 10;
        Position.IsEnabled = length > 0;
        Now.Text = Clock((long)(length * Position.Value / 1000));
        Whole.Text = Clock(length);
    }

    internal static string Clock(long milliseconds) => TimeSpan.FromMilliseconds(Math.Max(0, milliseconds)) is var time && time.TotalHours >= 1
        ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}" : $"{time.Minutes}:{time.Seconds:00}";

    private void Sought(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (syncing || player is null) return;
        Position.Tag = Dial.Percent = e.NewValue / 10;
        Now.Text = Clock((long)(player.Length * e.NewValue / 1000));
        Seek((long)(player.Length * e.NewValue / 1000));
    }

    private double peeked;

    /// <summary>O tempo sob o mouse, antes de clicar.</summary>
    private void Peek(object sender, MouseEventArgs e)
    {
        if (player is not { Length: > 0 } made || Position.Template.FindName("PART_Track", Position) is not System.Windows.Controls.Primitives.Track track) return;
        PeekTime.Text = Clock((long)(made.Length * Math.Clamp(track.ValueFromPoint(e.GetPosition(track)), 0, 1000) / 1000));
        peeked = Math.Clamp(e.GetPosition(Position).X / Position.ActualWidth, 0, 1);
        PeekTip.IsOpen = true;
        // Mudar o deslocamento é o que faz a etiqueta se reposicionar.
        PeekTip.HorizontalOffset = peeked;
    }

    private void PeekEnd(object sender, MouseEventArgs e) => PeekTip.IsOpen = false;

    private void Seek(long time)
    {
        if (player is not { Length: > 0 } made) return;
        time = Math.Clamp(time, 0, Math.Max(0, made.Length - 500));
        if (ended) { Restart(time); return; }
        made.Time = time;
        Sync(time * 1000d / made.Length, made.Length);
    }

    private void Restart(long time)
    {
        ended = false;
        var made = player!;
        _ = Queue(() => { made.Stop(); made.Play(); if (time > 0) made.Time = time; });
    }

    // ---- Controles -------------------------------------------------------------------------------------------

    private void Toggle()
    {
        if (player is null || Trouble.IsVisible) return;
        if (ended) Restart(0);
        else if (player.IsPlaying) player.SetPause(true);
        else player.SetPause(false);
    }

    private void ShowPlay() => Play.Tag = Geometry.Parse(player?.IsPlaying == true && !ended && !Trouble.IsVisible ? PauseMark : PlayMark);
    private void PlayClick(object sender, RoutedEventArgs e) => Toggle();
    private void BackClick(object sender, RoutedEventArgs e) => Seek((player?.Time ?? 0) - 10_000);
    private void AheadClick(object sender, RoutedEventArgs e) => Seek((player?.Time ?? 0) + 10_000);
    private void PreviousClick(object sender, RoutedEventArgs e) => Step(-1);
    private void NextClick(object sender, RoutedEventArgs e) => Step(1);

    private void Step(int by)
    {
        if (index + by < 0 || index + by >= items.Count) return;
        Remember();
        Show(index + by);
    }

    private void VolumeMoved(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsInitialized) return;
        loudness = Volume.Value;
        if (player is not null) { player.Volume = (int)loudness; if (loudness > 0) player.Mute = false; }
        ShowVolume();
    }

    private void MuteClick(object sender, RoutedEventArgs e)
    {
        if (player is null) return;
        player.Mute = !player.Mute;
        ShowVolume(player.Mute);
    }

    private void ShowVolume(bool muted = false) => Mute.Tag = Geometry.Parse(muted || Volume.Value == 0 ? MuteMark : LoudMark);

    private ContextMenu Menu(Button from)
    {
        // Em janela estreita o botão está recolhido e quem abre é o Mais opções.
        if (!from.IsVisible) from = More;
        var menu = new ContextMenu { PlacementTarget = from, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        return menu;
    }

    private static void Add(ContextMenu menu, string text, Action act, bool on = false)
    {
        var entry = new MenuItem { Header = new TextBlock { Text = text }, Tag = on ? Geometry.Parse(CheckMark) : null };
        entry.Click += (_, _) => act();
        menu.Items.Add(entry);
    }

    private static void Head(ContextMenu menu, string text) => menu.Items.Add(new MenuItem { Header = text, IsEnabled = false, FontWeight = FontWeights.SemiBold });

    private void SpeedClick(object sender, RoutedEventArgs e)
    {
        if (player is null) return;
        var menu = Menu(Speed);
        foreach (var rate in new[] { 2f, 1.5f, 1.25f, 1f, .75f, .5f })
            Add(menu, $"{rate:0.##}×", () => { player.SetRate(rate); Speed.Content = $"{rate:0.##}×"; }, Math.Abs(player.Rate - rate) < .01);
        menu.IsOpen = true;
    }

    private void TracksClick(object sender, RoutedEventArgs e)
    {
        if (player is null) return;
        var menu = Menu(Tracks);
        Head(menu, Ui.T("Áudio"));
        var sounds = player.AudioTrackDescription.Where(track => track.Id >= 0).ToArray();
        foreach (var track in sounds) Add(menu, track.Name ?? "", () => player.SetAudioTrack(track.Id), track.Id == player.AudioTrack);
        if (sounds.Length == 0) Add(menu, Ui.T("Sem áudio"), () => { });
        if (Item.Kind == MediaKind.Video)
        {
            menu.Items.Add(new Separator());
            Head(menu, Ui.T("Legendas"));
            Add(menu, Ui.T("Desligadas"), () => player.SetSpu(-1), player.Spu < 0);
            foreach (var track in player.SpuDescription.Where(track => track.Id >= 0)) Add(menu, track.Name ?? "", () => player.SetSpu(track.Id), track.Id == player.Spu);
            Add(menu, Ui.T("Abrir arquivo de legenda…"), LoadSubtitle);
        }
        menu.IsOpen = true;
    }

    private void LoadSubtitle()
    {
        var picker = new Microsoft.Win32.OpenFileDialog { Filter = Ui.T("Legendas") + "|*.srt;*.ass;*.ssa;*.vtt;*.sub", Title = Ui.T("Abrir arquivo de legenda…") };
        if (!Item.IsLive) picker.InitialDirectory = Path.GetDirectoryName(Item.Location);
        if (picker.ShowDialog(this) == true) player?.AddSlave(MediaSlaveType.Subtitle, new Uri(picker.FileName).AbsoluteUri, true);
    }

    internal ContextMenu MoreMenu()
    {
        var menu = Menu(More);
        if (Item.Kind != MediaKind.Image && Speed.Visibility != Visibility.Visible)
        {
            Add(menu, Ui.T("Velocidade"), () => SpeedClick(this, new RoutedEventArgs()));
            Add(menu, Ui.T("Áudio e legendas"), () => TracksClick(this, new RoutedEventArgs()));
        }
        if (Item.Kind != MediaKind.Image) Add(menu, Ui.T("Repetir"), () => repeat = !repeat, repeat);
        Add(menu, Ui.T("Manter sobre as outras janelas"), () => Topmost = !Topmost, Topmost);
        menu.Items.Add(new Separator());
        if (!Item.IsLive)
        {
            if (SendToPhone is { } send) Add(menu, Ui.T("Enviar para o celular…"), () => { FullScreen(false); send(Item); });
            Add(menu, Ui.T("Mostrar arquivo"), () => Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{Item.Location}\"") { UseShellExecute = true })?.Dispose());
        }
        Add(menu, Ui.T("Abrir em outro programa"), OpenOutside);
        return menu;
    }

    private void MoreClick(object sender, RoutedEventArgs e) => MoreMenu().IsOpen = true;
    private void OutsideClick(object sender, RoutedEventArgs e) => OpenOutside();

    private void OpenOutside()
    {
        if (player?.IsPlaying == true) player.SetPause(true);
        try
        {
            if (Item.IsLive) OpenLive?.Invoke(Item.Location);
            else Process.Start(new ProcessStartInfo(Item.Location) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is Win32Exception or IOException) { Fail(ex.Message); }
    }

    private void Keys(object sender, KeyEventArgs e)
    {
        if (items.Count == 0 || Keyboard.Modifiers != ModifierKeys.None) return;
        var image = Item.Kind == MediaKind.Image;
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Space or Key.MediaPlayPause when !image: Toggle(); break;
            case Key.Left when image: case Key.P: case Key.PageUp: case Key.MediaPreviousTrack: Step(-1); break;
            case Key.Right when image: case Key.N: case Key.PageDown: case Key.MediaNextTrack: Step(1); break;
            case Key.Left: Seek((player?.Time ?? 0) - 10_000); break;
            case Key.Right: Seek((player?.Time ?? 0) + 10_000); break;
            case Key.Up when !image: Volume.Value += 5; break;
            case Key.Down when !image: Volume.Value -= 5; break;
            case Key.M when !image: MuteClick(this, e); break;
            case Key.R when image: RotateClick(this, e); break;
            case Key.Z when image: FitClick(this, e); break;
            case Key.F: case Key.F11: FullScreen(!IsFull); break;
            case Key.Escape: if (IsFull) FullScreen(false); else Close(); break;
            default: e.Handled = false; break;
        }
    }

    private void Wheel(object sender, MouseWheelEventArgs e)
    {
        if (items.Count == 0) return;
        if (Item.Kind != MediaKind.Image) Volume.Value += e.Delta > 0 ? 5 : -5;
        else if (Gallery.IsVisible) Zoom(e.Delta > 0 ? 1.2 : 1 / 1.2, e.GetPosition(Picture));
    }

    // ---- Tela cheia ------------------------------------------------------------------------------------------

    private WindowState before;
    private Point cursor;
    private DateTime moved;

    private void FullClick(object sender, RoutedEventArgs e) => FullScreen(!IsFull);

    internal void FullScreen(bool on)
    {
        if (on == IsFull) return;
        if (on)
        {
            before = WindowState;
            // Passa por Normal: uma janela já maximizada não cobriria a barra de tarefas.
            WindowState = WindowState.Normal;
            (WindowStyle, ResizeMode) = (WindowStyle.None, ResizeMode.NoResize);
            WindowState = WindowState.Maximized;
            BarPlace.Children.Remove(Bar);
            Float.Child = Bar;
            // Solta sobre o vídeo, a barra vira um painel com cantos.
            (Bar.CornerRadius, Bar.BorderThickness) = (new CornerRadius(16), new Thickness(1));
            moved = DateTime.UtcNow;
        }
        else
        {
            Float.IsOpen = false;
            Float.Child = null;
            Bar.Width = double.NaN;
            (Bar.CornerRadius, Bar.BorderThickness) = (default, new Thickness(0, 1, 0, 0));
            BarPlace.Children.Add(Bar);
            (WindowStyle, ResizeMode) = (WindowStyle.SingleBorderWindow, ResizeMode.CanResize);
            WindowState = before;
            host.HideCursor = false;
            Theater.Cursor = null;
        }
        Full.Tag = Geometry.Parse(on ? SmallMark : FullMark);
        Dispatcher.BeginInvoke(() => { if (IsFull) PlaceBar(); else Arrange(Theater.ActualWidth); }, DispatcherPriority.Loaded);
        Focus();
    }

    private void PlaceBar()
    {
        if (!IsFull) return;
        Bar.Width = Math.Min(1180, Theater.ActualWidth - 48);
        Arrange(Bar.Width);
        Bar.Measure(new Size(Bar.Width, double.PositiveInfinity));
        Float.VerticalOffset = (Theater.ActualHeight - Bar.DesiredSize.Height) / 2 - 24;
        Float.IsOpen = IsActive;
    }

    /// <summary>Em tela cheia, os controles e o cursor somem depois de um tempo parado e voltam ao mexer o mouse.</summary>
    private void HideWhenIdle()
    {
        if (!IsFull || !GetCursorPos(out var place)) return;
        var now = new Point(place.X, place.Y);
        if (now != cursor || Bar.IsMouseOver || Bar.IsKeyboardFocusWithin && player?.IsPlaying != true) (cursor, moved) = (now, DateTime.UtcNow);
        var show = IsActive && DateTime.UtcNow - moved < TimeSpan.FromSeconds(2.5);
        if (Float.IsOpen != show) { Float.IsOpen = show; if (show) PlaceBar(); else PeekTip.IsOpen = false; }
        host.HideCursor = !show && IsActive;
        Theater.Cursor = host.HideCursor ? Cursors.None : null;
    }

    private void LostFront(object? sender, EventArgs e) => Float.IsOpen = PeekTip.IsOpen = false;

    // ---- Imagem ----------------------------------------------------------------------------------------------

    /// <summary>Abre pelo Windows, já na orientação da foto. Nulo para animações e formatos que só o motor de vídeo abre.</summary>
    private static BitmapSource? Convert(string path)
    {
        try
        {
            if (Rbdm.Core.YouTube.PictureAsPng(path) is not { } png) return null;
            var picture = BitmapFrame.Create(new MemoryStream(png), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            picture.Freeze();
            return picture;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or NotSupportedException or FileFormatException or InvalidOperationException) { return null; }
    }

    private static BitmapSource? Decode(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        try
        {
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count > 1 && decoder is GifBitmapDecoder) return null;
            BitmapSource frame = decoder.Frames.MaxBy(part => part.PixelWidth)!;
            var turn = 0;
            try
            {
                turn = (frame.Metadata as BitmapMetadata)?.GetQuery("System.Photo.Orientation") switch { (ushort)3 => 180, (ushort)6 => 90, (ushort)8 => 270, _ => 0 };
            }
            catch (Exception ex) when (ex is NotSupportedException or ArgumentException or InvalidOperationException or COMException) { }
            if (turn != 0) frame = new TransformedBitmap(frame, new RotateTransform(turn));
            // Cópia em memória: a imagem não depende mais do arquivo nem da thread que a abriu.
            var copy = new CachedBitmap(frame, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            copy.Freeze();
            return copy;
        }
        // Cada decodificador do Windows falha de um jeito. O arquivo já abriu: quem tenta em seguida é o FFmpeg.
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    private double zoom = 1, angle;
    private Vector shift;
    private Point? grabbed;

    private void Place()
    {
        var all = new TransformGroup();
        all.Children.Add(new RotateTransform(angle));
        // Deitada, a foto precisa caber na outra medida da janela.
        var turned = angle % 180 != 0 && Picture.ActualWidth > 0 ? Math.Min(1, Math.Min((Gallery.ActualWidth - 32) / Picture.ActualHeight, (Gallery.ActualHeight - 32) / Picture.ActualWidth)) : 1;
        all.Children.Add(new ScaleTransform(zoom * turned, zoom * turned));
        all.Children.Add(new TranslateTransform(shift.X, shift.Y));
        Picture.RenderTransform = all;
        Gallery.Cursor = zoom > 1 ? Cursors.SizeAll : null;
    }

    private void Zoom(double by, Point around)
    {
        var next = Math.Clamp(zoom * by, 1, 16);
        if (next == 1) shift = default;
        else if (angle % 360 == 0) shift -= (around - new Point(Picture.ActualWidth / 2, Picture.ActualHeight / 2)) * (next - zoom);
        zoom = next;
        Place();
    }

    private void RotateClick(object sender, RoutedEventArgs e) { angle = (angle + 90) % 360; (zoom, shift) = (1, default); Place(); }

    private void FitClick(object sender, RoutedEventArgs e)
    {
        if (Picture.Source is not BitmapSource source || Picture.ActualWidth == 0) return;
        var real = source.PixelWidth / VisualTreeHelper.GetDpi(this).DpiScaleX / Picture.ActualWidth;
        (zoom, shift) = (zoom == 1 && real > 1.01 ? real : 1, default);
        Place();
    }

    private void GrabPicture(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) { FullScreen(!IsFull); return; }
        grabbed = e.GetPosition(Gallery);
        Gallery.CaptureMouse();
    }

    private void DragPicture(object sender, MouseEventArgs e)
    {
        if (grabbed is not { } from || zoom <= 1) return;
        var to = e.GetPosition(Gallery);
        shift += to - from;
        grabbed = to;
        Place();
    }

    private void DropPicture(object sender, MouseButtonEventArgs e) { grabbed = null; Gallery.ReleaseMouseCapture(); }

    // ---- Fim -------------------------------------------------------------------------------------------------

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (released) return;
        // O motor solta o arquivo e a área de vídeo antes de a janela deixar de existir.
        e.Cancel = true;
        Hide();
        await FinishAsync();
        Close();
    }

    /// <summary>Para a reprodução e solta o arquivo.</summary>
    internal async Task FinishAsync()
    {
        if (released) { await work; return; }
        if (items.Count > 0) Remember();
        released = true;
        turn++;
        timer.Stop();
        Float.IsOpen = false;
        await Queue(() => { player?.Stop(); player?.Dispose(); });
    }

    [StructLayout(LayoutKind.Sequential)] private struct Place32 { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Place32 place);
    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);
}
