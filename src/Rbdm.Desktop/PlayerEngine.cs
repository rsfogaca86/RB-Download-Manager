using System.Collections;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using LibVLCSharp.Shared;

namespace Rbdm.Desktop;

public enum MediaKind { None, Video, Audio, Image }

/// <summary>Um item do player. Location é um arquivo ou o endereço local de um torrent ainda baixando.</summary>
/// <param name="Private">Veio de um download oculto: o ponto em que parou não é guardado.</param>
public sealed record PlayItem(string Title, string Location, MediaKind Kind, bool Private = false)
{
    public bool IsLive => Location.StartsWith("http://127.0.0.1:", StringComparison.Ordinal);
}

/// <summary>Reconhece o que o player abre, pela extensão.</summary>
internal static class MediaFiles
{
    private static readonly HashSet<string> Videos = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".mkv", ".webm", ".avi", ".mov", ".m4v", ".mpg", ".mpeg", ".mpe", ".m2v",
        ".wmv", ".asf", ".flv", ".f4v", ".ts", ".m2ts", ".mts", ".3gp", ".3g2", ".ogv", ".ogm", ".vob", ".divx", ".rm", ".rmvb", ".mxf", ".dv", ".y4m", ".hevc", ".h264", ".h265" };
    private static readonly HashSet<string> Sounds = new(StringComparer.OrdinalIgnoreCase) { ".mp3", ".m4a", ".m4b", ".aac", ".flac", ".wav", ".ogg", ".oga", ".opus", ".wma", ".aiff", ".aif",
        ".alac", ".ac3", ".eac3", ".dts", ".amr", ".ape", ".mka", ".mpc", ".tta", ".wv", ".au", ".caf", ".spx" };
    private static readonly HashSet<string> Pictures = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".jfif", ".gif", ".webp", ".bmp", ".tif", ".tiff", ".ico", ".avif", ".heic", ".heif" };

    public static MediaKind Kind(string name) => Path.GetExtension(name) is var type && Videos.Contains(type) ? MediaKind.Video :
        Sounds.Contains(type) ? MediaKind.Audio : Pictures.Contains(type) ? MediaKind.Image : MediaKind.None;

    /// <summary>O que dá para reproduzir em um arquivo ou, em um torrent, na pasta: na ordem dos nomes, com 2 antes de 10.</summary>
    public static List<PlayItem> In(string path, bool hidden = false)
    {
        if (!Directory.Exists(path)) return Kind(path) is var kind and not MediaKind.None ? [new(Path.GetFileName(path), path, kind, hidden)] : [];
        var files = new DirectoryInfo(path).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true })
            .Select(file => new PlayItem(file.Name, file.FullName, Kind(file.Name), hidden)).Where(item => item.Kind != MediaKind.None)
            .OrderBy(item => item.Location, StringComparer.Create(CultureInfo.CurrentCulture, CompareOptions.NumericOrdering | CompareOptions.IgnoreCase)).ToList();
        // Capas e fotos de divulgação não entram no meio dos episódios.
        return files.Any(item => item.Kind != MediaKind.Image) ? files.FindAll(item => item.Kind != MediaKind.Image) : files;
    }

    /// <summary>Tipo de mídia de um download concluído. Lê a pasta: chame fora da interface.</summary>
    public static MediaKind Of(string path)
    {
        try { return Directory.Exists(path) ? In(path).FirstOrDefault()?.Kind ?? MediaKind.None : Kind(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return MediaKind.None; }
    }
}

/// <summary>Motor de reprodução com os codecs do RBDM. Um por processo, criado no primeiro uso.</summary>
internal static class PlayerEngine
{
    /// <summary>Usado pelos testes: reproduz sem som.</summary>
    internal static bool Silent { get; set; }

    private static readonly Lazy<LibVLC> Instance = new(() =>
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "libvlc", RuntimeInformation.ProcessArchitecture switch
            { Architecture.X86 => "win-x86", Architecture.Arm64 => "win-arm64", _ => "win-x64" });
        LibVLCSharp.Shared.Core.Initialize(folder);
        string[] options = ["--quiet", "--no-video-title-show", "--no-stats", "--no-snapshot-preview", "--no-osd", "--no-metadata-network-access", "--sub-autodetect-file", "--freetype-rel-fontsize=18"];
        return new LibVLC(Silent ? [.. options, "--aout=adummy"] : options);
    });

    public static Task<LibVLC> GetAsync() => Task.Run(() => Instance.Value);
}

/// <summary>Lembra onde cada vídeo ou áudio longo parou. Guarda só um código do caminho, nunca o nome do arquivo.</summary>
internal static class PlayerMemory
{
    private const int Most = 200;
    private static string FilePath => Path.Combine(UserSettings.StateFolder, "player.json");
    private static string Key(string path) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToLowerInvariant())))[..32];

    private static List<Spot> Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<List<Spot>>(File.ReadAllText(FilePath)) ?? [] : []; }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return []; }
    }

    public static long Find(PlayItem item) => item.IsLive || item.Private ? 0 : Load().Find(spot => spot.Key == Key(item.Location))?.Time ?? 0;

    public static void Keep(PlayItem item, long time, long length)
    {
        if (item.IsLive || item.Kind == MediaKind.Image) return;
        var all = Load();
        var known = all.RemoveAll(spot => spot.Key == Key(item.Location)) > 0;
        // Só vale a pena voltar em algo longo, passado do começo e antes do fim. Itens ocultos não deixam rastro.
        var worth = !item.Private && length > 300_000 && time > 15_000 && time < length * .97;
        if (worth) all.Add(new(Key(item.Location), time));
        if (!worth && !known) return;
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(all.TakeLast(Most))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private sealed record Spot(string Key, long Time);
}

/// <summary>Área do Windows em que o motor desenha o vídeo. Repassa cliques e roda do mouse à janela.</summary>
internal sealed class VideoHost : HwndHost
{
    public event Action? Clicked, DoubleClicked, MenuAsked;
    public event Action<int>? Wheeled;
    public bool HideCursor { get; set; }
    private IntPtr child;

    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        // WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN | WS_CLIPSIBLINGS | SS_BLACKRECT | SS_NOTIFY
        child = CreateWindowEx(0, "static", "", 0x40000000 | 0x10000000 | 0x02000000 | 0x04000000 | 0x4 | 0x100, 0, 0, 10, 10, parent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        return new HandleRef(this, child);
    }

    protected override void DestroyWindowCore(HandleRef window) => DestroyWindow(window.Handle);

    protected override IntPtr WndProc(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (message)
        {
            case 0x0201: Clicked?.Invoke(); break;
            case 0x0203: DoubleClicked?.Invoke(); break;
            case 0x0205: MenuAsked?.Invoke(); break;
            case 0x020A: Wheeled?.Invoke((short)(wParam.ToInt64() >> 16)); handled = true; break;
            case 0x0020 when HideCursor: SetCursor(IntPtr.Zero); handled = true; return 1;
        }
        return base.WndProc(window, message, wParam, lParam, ref handled);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateWindowExW")]
    private static extern IntPtr CreateWindowEx(int extended, string type, string name, int style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr data);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr SetCursor(IntPtr cursor);
}

/// <summary>Mostrador redondo da reprodução de áudio: sessenta traços, os já tocados em latão, e o ponteiro na posição atual.</summary>
public sealed class RoundDial : FrameworkElement
{
    public static readonly DependencyProperty PercentProperty = DependencyProperty.Register("Percent", typeof(double), typeof(RoundDial),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    public double Percent { get => (double)GetValue(PercentProperty); set => SetValue(PercentProperty, value); }

    protected override void OnRender(DrawingContext drawing)
    {
        var radius = Math.Min(ActualWidth, ActualHeight) / 2;
        if (radius < 20) return;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        var played = (Brush)FindResource("Thumb");
        var ahead = (Brush)FindResource("RailSelected");
        var done = Math.Clamp(Percent, 0, 100) / 100;
        drawing.DrawEllipse((Brush)FindResource("Rail"), new Pen(ahead, 1), center, radius * .8, radius * .8);
        for (var i = 0; i < 60; i++)
        {
            var tall = i % 5 == 0;
            drawing.PushTransform(new RotateTransform(i * 6, center.X, center.Y));
            drawing.DrawRoundedRectangle(i < done * 60 ? played : ahead, null, new Rect(center.X - (tall ? 1.75 : 1), center.Y - radius, tall ? 3.5 : 2, radius * (tall ? .13 : .085)), 1, 1);
            drawing.Pop();
        }
        drawing.PushTransform(new RotateTransform(done * 360, center.X, center.Y));
        drawing.DrawRoundedRectangle(played, null, new Rect(center.X - 1.5, center.Y - radius * .7, 3, radius * .7), 1.5, 1.5);
        drawing.Pop();
        drawing.DrawEllipse(played, null, center, Math.Max(4, radius * .06), Math.Max(4, radius * .06));
    }
}
