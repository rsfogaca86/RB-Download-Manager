using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace Rbdm.Desktop;

/// <summary>Tema claro ou escuro. A troca é imediata: todas as cores são recursos dinâmicos de um único dicionário.</summary>
internal static class Theme
{
    public const string Light = "light", Dark = "dark", System = "system";
    private static ResourceDictionary? current;
    public static bool IsDark { get; private set; }
    public static event Action? Changing, Changed;

    public static void Start()
    {
        // Toda janela recebe a barra de título do tema antes de aparecer.
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.SizeChangedEvent,
            new SizeChangedEventHandler((sender, e) =>
            {
                if (sender is not Window window) return;
                PaintTitle(window);
                // Primeira medida: a janela acabou de abrir.
                if (e.PreviousSize.Width == 0 && window is not (Dashboard or PlayerWindow) && window.Content is UIElement content) Motion.Arrive(content, 10, 220);
            }));
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == UserPreferenceCategory.General)
                Application.Current?.Dispatcher.InvokeAsync(() => Apply(UserSettings.Current.Theme));
        };
    }

    public static void Apply(string mode)
    {
        var dark = mode == Dark || mode == System && WindowsIsDark();
        if (current is not null && dark == IsDark) return;
        Changing?.Invoke();
        IsDark = dark;
        var next = new ResourceDictionary { Source = new Uri($"pack://application:,,,/RBDM;component/Themes/{(dark ? "Dark" : "Light")}.xaml") };
        var all = Application.Current.Resources.MergedDictionaries;
        // Entra antes de o anterior sair: nenhuma cor fica sem valor no meio da troca.
        all.Add(next);
        all.Remove(current ?? all[0]);
        current = next;
        foreach (Window window in Application.Current.Windows) PaintTitle(window);
        Changed?.Invoke();
    }

    /// <summary>Cor do tema em um elemento criado por código, que acompanha a troca.</summary>
    public static T Paint<T>(this T element, DependencyProperty property, string key) where T : FrameworkElement
    {
        element.SetResourceReference(property, key);
        return element;
    }

    private static bool WindowsIsDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is 0;
        }
        catch (Exception ex) when (ex is global::System.IO.IOException or UnauthorizedAccessException or global::System.Security.SecurityException) { return false; }
    }

    private static void PaintTitle(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        // Na janela principal e no player, a barra de título continua azul-noite; nas demais, a cor da própria janela.
        var main = window is Dashboard or PlayerWindow;
        var mode = main || IsDark ? 1 : 0;
        _ = DwmSetWindowAttribute(handle, 20, ref mode, sizeof(int));
        // Cor da barra e do texto: Windows 11. Versões anteriores ignoram e ficam com o modo claro ou escuro.
        Paint(35, main ? "Rail" : "Surface");
        Paint(36, main ? "RailInk" : "Ink");
        void Paint(int attribute, string key)
        {
            if (Application.Current.TryFindResource(key) is not SolidColorBrush { Color: var color }) return;
            var value = color.R | color.G << 8 | color.B << 16;
            _ = DwmSetWindowAttribute(handle, attribute, ref value, sizeof(int));
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
