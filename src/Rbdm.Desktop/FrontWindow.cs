using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Rbdm.Desktop;

/// <summary>
/// Traz uma janela para frente a pedido do navegador. O Windows recusa a troca de foco de processos em segundo
/// plano e só pisca o ícone na barra de tarefas; ligar a entrada à da janela atual libera a troca.
/// </summary>
internal static class FrontWindow
{
    public static void Bring(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        var front = GetForegroundWindow();
        if (front != handle)
        {
            var mine = GetCurrentThreadId();
            var other = front == IntPtr.Zero ? 0 : GetWindowThreadProcessId(front, IntPtr.Zero);
            var attached = other != 0 && other != mine && !IsHungAppWindow(front) && AttachThreadInput(mine, other, true);
            try
            {
                BringWindowToTop(handle);
                SetForegroundWindow(handle);
            }
            finally { if (attached) AttachThreadInput(mine, other, false); }
        }
        if (GetForegroundWindow() == handle) window.Activate();
        // Uma tentativa recusada deixa o ícone piscando, mesmo com a janela já visível.
        var flash = new FlashInfo { Size = (uint)Marshal.SizeOf<FlashInfo>(), Window = handle };
        FlashWindowEx(ref flash);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public IntPtr Window;
        public uint Flags, Count, Timeout;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, IntPtr process);
    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr window);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool FlashWindowEx(ref FlashInfo info);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
}
