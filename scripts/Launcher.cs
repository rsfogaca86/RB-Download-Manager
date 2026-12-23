using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("RB Download Manager")]

internal static class Launcher
{
    internal static string Architecture(bool is64Bit)
    {
        return is64Bit ? "x64" : "x86";
    }

    // Enquanto o atualizador do RBDM roda, a trava guarda o PID do PowerShell que faz a troca de arquivos.
    internal static bool Updating()
    {
        try
        {
            string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                @"RBDM\atualizando.lock");
            if (!File.Exists(file) || DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > TimeSpan.FromMinutes(20)) return false;
            int pid;
            if (!int.TryParse(File.ReadAllText(file).Trim(), out pid)) return false;
            using (Process process = Process.GetProcessById(pid))
                return !process.HasExited && process.ProcessName.Equals("powershell", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception) { return false; }
    }

    /// <summary>Texto no idioma do Windows. Fora de português e espanhol, inglês.</summary>
    internal static string Say(string portuguese, string english, string spanish)
    {
        string code = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        return code == "pt" ? portuguese : code == "es" ? spanish : english;
    }

    [STAThread]
    private static int Main(string[] args)
    {
        string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "app",
            Architecture(Environment.Is64BitOperatingSystem));
        string command = args.Length == 1 ? args[0] : "";
        // Link magnet ou arquivo .torrent (ex.: solto sobre o atalho): segue para o aplicativo como veio.
        bool torrent = command.IndexOf('"') < 0 && (command.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) ||
            command.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase));
        bool quiet = command == "--register" || command == "--unregister";
        if (torrent) command = "\"" + command + "\"";
        else if (!quiet && command != "--background" && command != "--startup") command = "";
        if (!quiet && Updating())
        {
            if (command == "")
                Notice.Tell(Say("Atualizando o RBDM", "Updating RBDM", "Actualizando RBDM"),
                    Say("Aguarde: ele abre sozinho quando terminar.", "Please wait: it opens by itself when done.", "Espere: se abre solo al terminar."));
            return 0;
        }
        try
        {
            using (Process child = Process.Start(new ProcessStartInfo(Path.Combine(folder, "RBDM.exe"), command)
            {
                WorkingDirectory = folder, UseShellExecute = false
            }))
            {
                if (!quiet) return 0;
                child.WaitForExit();
                return child.ExitCode;
            }
        }
        catch (Exception error)
        {
            if (command == "")
                Notice.Tell(Say("O RBDM não abriu", "RBDM did not open", "RBDM no se abrió"),
                    Say("Extraia a pasta completa do ZIP antes de abrir o RBDM.", "Extract the whole ZIP folder before opening RBDM.", "Extraiga la carpeta completa del ZIP antes de abrir RBDM.") + "\n\n" + error.Message);
            return 1;
        }
    }
}

/// <summary>Aviso com o visual do aplicativo, claro ou escuro conforme o Windows. Só usa o que já existe no .NET do sistema.</summary>
internal sealed class Notice : Form
{
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int PrivateExtractIcons(string file, int index, int width, int height, IntPtr[] icons, int[] ids, int count, int flags);

    private readonly bool dark;
    private readonly float scale;
    private int S(int value) { return (int)Math.Round(value * scale); }

    internal static void Tell(string title, string text)
    {
        SetProcessDPIAware();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using (Notice window = new Notice(title, text)) Application.Run(window);
    }

    private static bool IsDark()
    {
        try
        {
            object light = Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
            return light is int && (int)light == 0;
        }
        catch (Exception) { return false; }
    }

    private Notice(string title, string text)
    {
        dark = IsDark();
        // As fontes já crescem com a escala da tela; as medidas acompanham por aqui.
        AutoScaleMode = AutoScaleMode.None;
        using (Graphics g = CreateGraphics()) scale = g.DpiX / 96f;
        Text = "RB Download Manager";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = dark ? Color.FromArgb(0x12, 0x1C, 0x33) : Color.FromArgb(0xFC, 0xFD, 0xFE);
        ForeColor = dark ? Color.FromArgb(0xEC, 0xF1, 0xFB) : Color.FromArgb(0x0F, 0x1B, 0x33);
        Font = new Font("Segoe UI", 10f);
        Icon own = null;
        try { own = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }
        if (own != null) Icon = own;

        Label head = new Label { Text = title, Font = new Font("Segoe UI Semibold", 15f), AutoSize = true, Location = new Point(S(84), S(22)), UseMnemonic = false };
        Label body = new Label { Text = text, Font = Font, AutoSize = true, MaximumSize = new Size(S(330), 0), Location = new Point(S(86), S(58)), UseMnemonic = false,
            ForeColor = dark ? Color.FromArgb(0x9D, 0xAC, 0xC9) : Color.FromArgb(0x4F, 0x5D, 0x78) };
        PictureBox mark = new PictureBox { Location = new Point(S(24), S(24)), Size = new Size(S(44), S(44)), SizeMode = PictureBoxSizeMode.Zoom };
        if (own != null) mark.Image = Large();
        int foot = S(58) + body.GetPreferredSize(new Size(S(330), 0)).Height + S(24);
        Panel bar = new Panel { Location = new Point(0, foot), Size = new Size(S(440), S(64)), BackColor = dark ? Color.FromArgb(0x0A, 0x11, 0x22) : Color.FromArgb(0xE9, 0xED, 0xF4) };
        Button close = new PrimaryButton(dark) { Text = Launcher.Say("Fechar", "Close", "Cerrar"), Size = new Size(S(104), S(36)), Location = new Point(S(316), S(14)), DialogResult = DialogResult.OK };
        close.Click += delegate { Close(); };
        bar.Controls.Add(close);
        ClientSize = new Size(S(440), foot + S(64));
        Controls.AddRange(new Control[] { mark, head, body, bar });
        AcceptButton = CancelButton = close;
    }

    // O ícone do próprio executável no maior tamanho disponível até 128.
    private static Image Large()
    {
        IntPtr[] found = new IntPtr[1];
        int[] id = new int[1];
        if (PrivateExtractIcons(Application.ExecutablePath, 0, 128, 128, found, id, 1, 0) < 1 || found[0] == IntPtr.Zero) return null;
        using (Icon icon = Icon.FromHandle(found[0])) return icon.ToBitmap();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int on = dark ? 1 : 0;
        // Barra de título escura; o Windows antigo ignora.
        try { DwmSetWindowAttribute(Handle, 20, ref on, 4); } catch (Exception) { }
    }

    private sealed class PrimaryButton : Button
    {
        private readonly bool dark;
        private bool over;
        internal PrimaryButton(bool dark) { this.dark = dark; SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true); Cursor = Cursors.Hand; }
        protected override void OnMouseEnter(EventArgs e) { over = true; base.OnMouseEnter(e); Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { over = false; base.OnMouseLeave(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent.BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int r = Height / 3;
            Rectangle box = new Rectangle(1, 1, Width - 3, Height - 3);
            using (GraphicsPath shape = new GraphicsPath())
            {
                shape.AddArc(box.X, box.Y, r, r, 180, 90);
                shape.AddArc(box.Right - r, box.Y, r, r, 270, 90);
                shape.AddArc(box.Right - r, box.Bottom - r, r, r, 0, 90);
                shape.AddArc(box.X, box.Bottom - r, r, r, 90, 90);
                shape.CloseFigure();
                Color top = dark ? Color.FromArgb(0xEB, 0xD2, 0x93) : Color.FromArgb(0x2A, 0x5E, 0xE4), low = dark ? Color.FromArgb(0xCF, 0xAC, 0x5B) : Color.FromArgb(0x17, 0x42, 0xB8);
                using (Brush fill = new LinearGradientBrush(ClientRectangle, over ? ControlPaint.Light(top, .25f) : top, low, 90f)) g.FillPath(fill, shape);
                if (Focused && ShowFocusCues) using (Pen ring = new Pen(dark ? Color.White : Color.FromArgb(0x0F, 0x1B, 0x33), 2)) g.DrawPath(ring, shape);
            }
            using (Font bold = new Font("Segoe UI Semibold", 10f))
                TextRenderer.DrawText(g, Text, bold, ClientRectangle, dark ? Color.FromArgb(0x22, 0x1A, 0x03) : Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }
}
