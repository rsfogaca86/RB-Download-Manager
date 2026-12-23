using System.Diagnostics;
using System.Runtime.InteropServices;
using Rbdm.Core;

namespace Rbdm.Desktop;

/// <summary>
/// Percebe Alt + clique num navegador. Consulta só o estado do Alt e do botão do mouse, sem gancho de teclado e
/// sem ler o que é digitado.
/// </summary>
internal static class AltClickWatcher
{
    private static readonly BypassClick Click = new();
    private static Timer? timer;
    private static int busy;
    private static bool held;

    public static void Start() => timer ??= new Timer(_ => Check(), null, 0, 40);

    public static bool Take(string? client) => BypassClick.AltDown || Click.Take(client, DateTimeOffset.UtcNow);

    private static void Check()
    {
        if (Interlocked.Exchange(ref busy, 1) != 0) return;
        try
        {
            if (!BypassClick.AltDown) { held = false; return; }
            var (down, since) = BypassClick.MouseButton();
            // A primeira leitura pode trazer um clique anterior ao Alt: nela só conta o botão ainda pressionado.
            var clicked = down || since && held;
            held = true;
            if (clicked && Browser() is { } client) Click.Note(client, DateTimeOffset.UtcNow);
        }
        finally { Volatile.Write(ref busy, 0); }
    }

    private static string? Browser()
    {
        if (GetWindowThreadProcessId(GetForegroundWindow(), out var id) == 0) return null;
        try
        {
            using var process = Process.GetProcessById((int)id);
            return process.ProcessName.ToLowerInvariant() switch
            {
                "chrome" => "chrome", "msedge" => "edge", "brave" => "brave", "opera" => "opera", "firefox" => "firefox",
                _ => null
            };
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return null; }
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
}
