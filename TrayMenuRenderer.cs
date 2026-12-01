using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace EnigmaControl;

internal sealed class TrayMenuRenderer(Icon brandIcon) : ToolStripProfessionalRenderer
{
    private static readonly Color Surface = Color.FromArgb(33, 31, 29);
    private static readonly Color Border = Color.FromArgb(48, 45, 43);
    private static readonly Color Ink = Color.FromArgb(240, 239, 237);
    private static readonly Color Gold = Color.FromArgb(244, 204, 12);
    private static readonly Color Quiet = Color.FromArgb(163, 157, 153);

    internal static void StylePopup(ToolStripDropDownMenu popup, ToolStripRenderer renderer)
    {
        popup.Renderer = renderer;
        popup.ShowImageMargin = false;
        popup.ShowCheckMargin = false;
        popup.BackColor = Surface;
        popup.ForeColor = Ink;
        popup.Padding = new Padding(5, 5, 5, 5);
        popup.DropShadowEnabled = true;
    }

    private static int Scale(ToolStripItem item, int pixels) =>
        (int)Math.Round(pixels * (item.Owner?.DeviceDpi ?? 96) / 96d);

    internal sealed class Command(string label, string glyph = "", bool featured = false, bool exit = false)
        : ToolStripMenuItem(label)
    {
        internal string Glyph { get; } = glyph;
        internal bool Featured { get; } = featured;
        internal bool Exit { get; } = exit;

        public override Size GetPreferredSize(Size constrainingSize)
        {
            var size = base.GetPreferredSize(constrainingSize);
            return new Size(Math.Max(Scale(this, 205), size.Width + Scale(this, 41)), Math.Max(size.Height, Scale(this, 29)));
        }
    }

    internal sealed class Brand : ToolStripLabel
    {
        public Brand() : base("Enigma Control") { Enabled = false; }

        public override Size GetPreferredSize(Size constrainingSize) => new(Scale(this, 205), Scale(this, 42));
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using var background = new SolidBrush(Surface);
        e.Graphics.FillRectangle(background, e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        using var pen = new Pen(Border);
        e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Enabled || (!e.Item.Selected && !e.Item.Pressed)) return;
        var inset = Scale(e.Item, 1);
        var box = new Rectangle(inset, inset, e.Item.Width - 2 * inset, e.Item.Height - 2 * inset);
        if (box.Width < 4 || box.Height < 4) return;
        var radius = Math.Min(Scale(e.Item, 6), box.Height / 2);
        using var path = new GraphicsPath();
        var diameter = radius * 2;
        path.AddArc(box.Left, box.Top, diameter, diameter, 180, 90);
        path.AddArc(box.Right - diameter, box.Top, diameter, diameter, 270, 90);
        path.AddArc(box.Right - diameter, box.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(box.Left, box.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        var smoothing = e.Graphics.SmoothingMode;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var fill = new SolidBrush(Color.FromArgb(53, 44, 7));
        e.Graphics.FillPath(fill, path);
        e.Graphics.SmoothingMode = smoothing;
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        var item = e.Item;
        const TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        if (item is Brand)
        {
            var side = Scale(item, 26);
            e.Graphics.DrawIcon(brandIcon, new Rectangle(Scale(item, 8), (item.Height - side) / 2, side, side));
            using var titleFont = new Font(e.TextFont ?? SystemFonts.MenuFont ?? SystemFonts.DefaultFont, FontStyle.Bold);
            TextRenderer.DrawText(e.Graphics, item.Text, titleFont, new Rectangle(Scale(item, 43), 0, item.Width - Scale(item, 52), item.Height), Ink, flags);
            return;
        }

        if (item is not Command command)
        {
            base.OnRenderItemText(e);
            return;
        }

        var current = !item.Enabled ? Quiet : item.Selected || item.Pressed || command.Featured ? Gold : command.Exit ? Gold : Ink;
        if (command.Glyph.Length > 0)
        {
            using var glyphFont = new Font("Segoe MDL2 Assets", 10.5f);
            TextRenderer.DrawText(e.Graphics, command.Glyph, glyphFont, new Rectangle(Scale(item, 10), 0, Scale(item, 20), item.Height),
                !item.Enabled ? Quiet : command.Exit ? current : Gold, flags | TextFormatFlags.HorizontalCenter);
        }
        var left = Scale(item, 38);
        TextRenderer.DrawText(e.Graphics, (item.Text ?? string.Empty).Replace("&&", "&"), e.TextFont,
            new Rectangle(left, 0, Math.Max(1, item.Width - left - Scale(item, 22)), item.Height), current, flags);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = e.Item is { Enabled: false } ? Quiet : e.Item?.Selected == true ? Gold : Color.FromArgb(176, 169, 152);
        base.OnRenderArrow(e);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        using var pen = new Pen(Border);
        if (e.Item is not { } item) return;
        var y = item.Height / 2;
        var inset = Scale(item, 8);
        e.Graphics.DrawLine(pen, inset, y, Math.Max(inset, item.Width - inset), y);
    }
}
