using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Application = System.Windows.Application;

namespace Rbdm.Desktop;

/// <summary>Menu do ícone perto do relógio, com as cores do tema. Lê a cor a cada desenho, então acompanha a troca.</summary>
internal sealed class TrayMenu : ContextMenuStrip
{
    public TrayMenu()
    {
        Renderer = new Painter();
        ShowImageMargin = false;
        Font = new Font("Segoe UI", 10f);
        Padding = new Padding(5);
    }

    protected override void OnItemAdded(ToolStripItemEventArgs e)
    {
        base.OnItemAdded(e);
        e.Item!.Padding = new Padding(4, 6, 24, 6);
    }

    protected override void OnOpening(System.ComponentModel.CancelEventArgs e)
    {
        BackColor = Shade("Field");
        base.OnOpening(e);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Cantos arredondados do Windows 11. Versões anteriores ignoram.
        var round = 3;
        _ = DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
    }

    private static Color Shade(string key) => Application.Current?.TryFindResource(key) is System.Windows.Media.SolidColorBrush { Color: var color }
        ? Color.FromArgb(color.R, color.G, color.B) : SystemColors.Control;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    private sealed class Painter : ToolStripRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) => e.Graphics.Clear(Shade("Field"));

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using var pen = new Pen(Shade("Track"));
            e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            const int size = 10;
            var area = new Rectangle(2, 0, e.Item.Width - 5, e.Item.Height - 1);
            using var shape = new GraphicsPath();
            shape.AddArc(area.X, area.Y, size, size, 180, 90);
            shape.AddArc(area.Right - size, area.Y, size, size, 270, 90);
            shape.AddArc(area.Right - size, area.Bottom - size, size, size, 0, 90);
            shape.AddArc(area.X, area.Bottom - size, size, size, 90, 90);
            shape.CloseFigure();
            using var brush = new SolidBrush(Shade("Mint"));
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.FillPath(brush, shape);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = Shade(e.Item.Enabled ? "Ink" : "Muted");
            base.OnRenderItemText(e);
        }
    }
}
