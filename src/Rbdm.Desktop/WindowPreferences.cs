using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Rbdm.Desktop;

internal sealed class WindowPreferences
{
    private sealed record Settings(int Left, int Top, int Right, int Bottom, bool Maximized, string? Speed);
    private readonly Window window;
    private readonly string path;
    private readonly Func<string?> speed;
    private readonly Action<string> onError;
    private readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private Settings? saved;
    private bool ready;
    private bool maximized;

    public WindowPreferences(Window window, string folder, Func<string?> speed, Action<string> onError)
    {
        this.window = window;
        this.speed = speed;
        this.onError = onError;
        path = Path.Combine(folder, "preferences.json");
        try
        {
            if (File.Exists(path))
                saved = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            onError("Preferências indisponíveis. O RBDM usará os valores padrão.");
        }

        saveTimer.Tick += (_, _) => Save();
        window.Loaded += (_, _) => Restore();
        window.LocationChanged += (_, _) => Schedule();
        window.SizeChanged += (_, _) => Schedule();
        window.StateChanged += (_, _) =>
        {
            if (!ready || !window.IsVisible || window.WindowState == WindowState.Minimized) return;
            maximized = window.WindowState == WindowState.Maximized;
            Schedule();
        };
        window.Closed += (_, _) => saveTimer.Stop();
    }

    public string? Speed => saved?.Speed;
    public WindowState VisibleState => maximized ? WindowState.Maximized : WindowState.Normal;

    private void Restore()
    {
        if (ready) return;
        // Windows uses workspace coordinates and adjusts placements when a monitor disappears.
        if (UserSettings.Current.RememberWindow && saved is { } s && (long)s.Right - s.Left is > 0 and <= 65536 &&
            (long)s.Bottom - s.Top is > 0 and <= 65536)
        {
            var placement = new Placement
            {
                Length = Marshal.SizeOf<Placement>(), Show = s.Maximized ? 3 : 1,
                Left = s.Left, Top = s.Top, Right = s.Right, Bottom = s.Bottom,
                MinX = -1, MinY = -1, MaxX = -1, MaxY = -1
            };
            SetWindowPlacement(new WindowInteropHelper(window).Handle, ref placement);
        }
        maximized = window.WindowState == WindowState.Maximized;
        ready = true;
    }

    public void Schedule()
    {
        if (!ready || !window.IsVisible) return;
        saveTimer.Stop();
        saveTimer.Start();
    }

    public void Save()
    {
        saveTimer.Stop();
        if (!ready || !window.IsVisible) return;
        var placement = new Placement { Length = Marshal.SizeOf<Placement>() };
        if (!GetWindowPlacement(new WindowInteropHelper(window).Handle, ref placement)) return;
        if (window.WindowState != WindowState.Minimized)
            maximized = window.WindowState == WindowState.Maximized;
        var next = new Settings(placement.Left, placement.Top, placement.Right, placement.Bottom, maximized, speed());
        if (!UserSettings.Current.RememberWindow) next = new Settings(0, 0, 0, 0, false, speed());
        if (next == saved) return;
        try
        {
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(next));
            File.Move(path + ".tmp", path, true);
            saved = next;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            onError("Não foi possível salvar as preferências. " + ex.Message);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Placement
    {
        public int Length, Flags, Show, MinX, MinY, MaxX, MaxY, Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowPlacement(IntPtr handle, ref Placement placement);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPlacement(IntPtr handle, ref Placement placement);
}
