using System.Drawing;
using System.Drawing.Drawing2D;
using Forms = System.Windows.Forms;

namespace TimeTrace.Desktop;

internal enum TrayItemRole { Status, Recording, Start, Pause, Recognize, Open, Exit }

internal sealed class TrayContextMenu : Forms.ContextMenuStrip
{
    internal void UpdateOutline()
    {
        var previous = Region;
        if (Renderer is TrayMenuRenderer && ClientSize.Width > 0 && ClientSize.Height > 0)
        {
            using var outline = TrayMenuRenderer.MenuOutline(ClientSize, DeviceDpi);
            Region = new Region(outline);
        }
        else
        {
            Region = null;
        }
        previous?.Dispose();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        UpdateOutline();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        UpdateOutline();
    }
}

internal sealed class TrayMenuRenderer : Forms.ToolStripProfessionalRenderer
{
    private static readonly Color Surface = Color.FromArgb(250, 252, 251);
    private static readonly Color Ink = Color.FromArgb(24, 45, 42);
    private static readonly Color Muted = Color.FromArgb(84, 103, 99);
    private static readonly Color Accent = Color.FromArgb(13, 101, 93);
    private static readonly Color Danger = Color.FromArgb(154, 53, 42);
    private static readonly Color Divider = Color.FromArgb(207, 219, 216);

    internal TrayMenuRenderer() : base(new MenuColors()) => RoundedEdges = false;

    internal static GraphicsPath MenuOutline(Size size, int dpi, float inset = 0)
    {
        var bounds = new RectangleF(inset, inset, size.Width - 2 * inset, size.Height - 2 * inset);
        return RoundedRectangle(bounds, Math.Min(20 * dpi / 96f, Math.Min(bounds.Width, bounds.Height)));
    }

    protected override void OnRenderToolStripBorder(Forms.ToolStripRenderEventArgs e)
    {
        if (e.ToolStrip is not TrayContextMenu menu || menu.ClientSize.Width <= 1 || menu.ClientSize.Height <= 1) return;
        using var outline = MenuOutline(menu.ClientSize, menu.DeviceDpi, inset: .5f);
        using var pen = new Pen(Divider);
        var oldMode = e.Graphics.SmoothingMode;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.DrawPath(pen, outline);
        e.Graphics.SmoothingMode = oldMode;
    }

    protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs e)
    {
        if (e.Item.Tag is not TrayItemRole role)
        {
            base.OnRenderMenuItemBackground(e);
            return;
        }
        var graphics = e.Graphics;
        var state = graphics.Save();
        try
        {
            var scale = (e.ToolStrip?.DeviceDpi ?? 96) / 96f;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.ScaleTransform(scale, scale);
            var width = e.Item.Width / scale;
            var height = e.Item.Height / scale;
            var status = role is TrayItemRole.Status or TrayItemRole.Recording;
            if (status || (e.Item.Selected && e.Item.Enabled))
            {
                var bounds = new RectangleF(1.5f, 2, width - 3, height - 4);
                using var shape = RoundedRectangle(bounds, 12);
                using var background = new SolidBrush(status ? Color.FromArgb(234, 241, 239) :
                    role == TrayItemRole.Exit ? Color.FromArgb(250, 239, 236) : Color.FromArgb(229, 241, 238));
                graphics.FillPath(background, shape);
                if (!status)
                {
                    using var border = new Pen(role == TrayItemRole.Exit ? Danger : Accent);
                    graphics.DrawPath(border, shape);
                }
            }

            graphics.TranslateTransform(12, (height - 14) / 2);
            DrawIcon(graphics, role, status || e.Item.Enabled);
        }
        finally
        {
            graphics.Restore(state);
        }
    }

    protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
    {
        if (e.Item.Tag is not TrayItemRole role)
        {
            base.OnRenderItemText(e);
            return;
        }
        var scale = (e.ToolStrip?.DeviceDpi ?? 96) / 96f;
        var inset = (int)Math.Round(35 * scale);
        var end = (int)Math.Round(10 * scale);
        var bounds = new Rectangle(inset, 0, Math.Max(0, e.Item.Width - inset - end), e.Item.Height);
        var color = role == TrayItemRole.Recording ? Accent : !e.Item.Enabled ? Muted :
            role == TrayItemRole.Exit ? Danger : Ink;
        Forms.TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, bounds, color,
            Forms.TextFormatFlags.VerticalCenter | Forms.TextFormatFlags.SingleLine |
            Forms.TextFormatFlags.NoPrefix | Forms.TextFormatFlags.EndEllipsis |
            Forms.TextFormatFlags.PreserveGraphicsClipping | Forms.TextFormatFlags.PreserveGraphicsTranslateTransform);
    }

    protected override void OnRenderSeparator(Forms.ToolStripSeparatorRenderEventArgs e)
    {
        var inset = (int)Math.Round(10 * (e.ToolStrip?.DeviceDpi ?? 96) / 96f);
        var y = e.Item.Height / 2;
        using var pen = new Pen(Divider);
        e.Graphics.DrawLine(pen, inset, y, e.Item.Width - inset, y);
    }

    private static void DrawIcon(Graphics graphics, TrayItemRole role, bool enabled)
    {
        var color = role is TrayItemRole.Status || !enabled ? Muted : role == TrayItemRole.Exit ? Danger : Accent;
        using var pen = new Pen(color, 1.35f)
        {
            LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round
        };
        switch (role)
        {
            case TrayItemRole.Status:
            case TrayItemRole.Recording:
                using (var dot = new SolidBrush(color)) graphics.FillEllipse(dot, 3, 3, 8, 8);
                break;
            case TrayItemRole.Start:
                graphics.DrawPolygon(pen, [new Point(4, 2), new Point(12, 7), new Point(4, 12)]);
                break;
            case TrayItemRole.Pause:
                graphics.DrawLine(pen, 4, 2, 4, 12);
                graphics.DrawLine(pen, 10, 2, 10, 12);
                break;
            case TrayItemRole.Recognize:
                graphics.DrawLines(pen, [new Point(1, 5), new Point(1, 1), new Point(5, 1)]);
                graphics.DrawLines(pen, [new Point(9, 1), new Point(13, 1), new Point(13, 5)]);
                graphics.DrawLines(pen, [new Point(13, 9), new Point(13, 13), new Point(9, 13)]);
                graphics.DrawLines(pen, [new Point(5, 13), new Point(1, 13), new Point(1, 9)]);
                graphics.DrawLine(pen, 4, 7, 10, 7);
                break;
            case TrayItemRole.Open:
                graphics.DrawRectangle(pen, 1, 2, 12, 10);
                graphics.DrawLine(pen, 1, 5, 13, 5);
                break;
            case TrayItemRole.Exit:
                graphics.DrawLines(pen, [new Point(7, 1), new Point(1, 1), new Point(1, 13), new Point(7, 13)]);
                graphics.DrawLine(pen, 5, 7, 13, 7);
                graphics.DrawLines(pen, [new Point(10, 4), new Point(13, 7), new Point(10, 10)]);
                break;
        }
    }

    private static GraphicsPath RoundedRectangle(RectangleF bounds, float diameter)
    {
        var path = new GraphicsPath();
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    private sealed class MenuColors : Forms.ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Surface;
        public override Color MenuBorder => Divider;
    }
}
