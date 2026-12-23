using System.Runtime.InteropServices;

namespace Rbdm.Core;

/// <summary>
/// Alt + clique num link: o download fica no navegador. O pedido chega só depois da resposta do servidor, quando a
/// tecla já pode ter sido solta; por isso o clique é lembrado por alguns segundos e vale para um download.
/// </summary>
public sealed class BypassClick
{
    private static readonly TimeSpan Life = TimeSpan.FromSeconds(15);
    private readonly Lock gate = new();
    private string? client;
    private DateTimeOffset at;

    public void Note(string browser, DateTimeOffset now)
    {
        lock (gate) (client, at) = (browser, now);
    }

    public bool Take(string? browser, DateTimeOffset now)
    {
        lock (gate)
        {
            if (client is null || client != browser || now - at is var age && (age < TimeSpan.Zero || age > Life)) return false;
            client = null;
            return true;
        }
    }

    /// <summary>Alt esquerdo ou direito pressionado neste instante.</summary>
    public static bool AltDown => (GetAsyncKeyState(0x12) & 0x8000) != 0;

    /// <summary>Botão principal: pressionado agora e pressionado desde a consulta anterior.</summary>
    public static (bool Down, bool Since) MouseButton()
    {
        // O Windows informa os botões físicos: com o mouse invertido, o principal é o direito.
        var state = GetAsyncKeyState(GetSystemMetrics(23) != 0 ? 0x02 : 0x01);
        return ((state & 0x8000) != 0, (state & 1) != 0);
    }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
}
