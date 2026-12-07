using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DeckOS.Server.Desktop;

/// <summary>
/// Tepsi menüsünün görünümü: DeckOS paneliyle aynı koyu tema, yuvarlak köşeler (Windows 11),
/// Windows'un kendi ikon yazı tipinden (Segoe Fluent Icons / MDL2) ikonlar, sağda soluk ikinci metin.
/// </summary>
internal static class TrayMenu
{
    public static readonly Color Back = Color.FromArgb(0x16, 0x1a, 0x23);
    public static readonly Color Border = Color.FromArgb(0x2a, 0x30, 0x3d);
    public static readonly Color Hover = Color.FromArgb(0x24, 0x2a, 0x37);
    public static readonly Color Text = Color.FromArgb(0xee, 0xf2, 0xf8);
    public static readonly Color Dim = Color.FromArgb(0x7d, 0x86, 0x99);
    public static readonly Color Accent = Color.FromArgb(0x4f, 0x8c, 0xff);
    public static readonly Color Ok = Color.FromArgb(0x3e, 0xcf, 0x8e);
    public static readonly Color Danger = Color.FromArgb(0xff, 0x6b, 0x75);

    // Segoe MDL2 / Fluent Icons kod noktaları.
    public const char GlyphHome = '';
    public const char GlyphSettings = '';
    public const char GlyphDevices = '';
    public const char GlyphPhone = '';
    public const char GlyphCopy = '';
    public const char GlyphUpdate = '';
    public const char GlyphDownload = '';
    public const char GlyphFolder = '';
    public const char GlyphPower = '';
    public const char GlyphTablet = '';
    public const char GlyphPc = '';

    private static readonly string IconFont =
        new InstalledFontCollection().Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

    public static ContextMenuStrip Create()
    {
        var menu = new ContextMenuStrip
        {
            Renderer = new Renderer(),
            ShowImageMargin = true,
            ShowCheckMargin = false,
            BackColor = Back,
            ForeColor = Text,
            Font = new Font("Segoe UI", 9.75f),
            Padding = new Padding(4, 6, 4, 6),
        };
        Round(menu);
        return menu;
    }

    /// <summary>Menü (ve alt menü) penceresi oluşunca köşeleri yuvarla. Windows 10'da etkisiz.</summary>
    public static void Round(ToolStripDropDown dropDown)
    {
        dropDown.HandleCreated += (_, _) =>
        {
            var round = 2; // DWMWCP_ROUND
            _ = DwmSetWindowAttribute(dropDown.Handle, 33, ref round, sizeof(int));
        };
    }

    public static ToolStripMenuItem Item(string text, char glyph, EventHandler? onClick = null, Color? glyphColor = null)
    {
        var item = new ToolStripMenuItem(text, Glyph(glyph, glyphColor ?? Color.FromArgb(0xa9, 0xb1, 0xc2)), onClick)
        {
            ForeColor = Text,
            Padding = new Padding(2, 5, 2, 5),
            ImageScaling = ToolStripItemImageScaling.None,
        };
        return item;
    }

    /// <summary>İkon yazı tipinden 16 px (DPI'ya göre büyütülmüş) bitmap.</summary>
    public static Bitmap Glyph(char glyph, Color color)
    {
        var scale = Math.Max(1f, ScreenDpi() / 96f);
        var size = (int)Math.Round(16 * scale);
        var bitmap = new Bitmap(size, size);
        using var g = Graphics.FromImage(bitmap);
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var font = new Font(IconFont, 11f * scale, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);
        var text = glyph.ToString();
        var measured = g.MeasureString(text, font, PointF.Empty, StringFormat.GenericTypographic);
        g.DrawString(text, font, brush, (size - measured.Width) / 2f, (size - measured.Height) / 2f, StringFormat.GenericTypographic);
        return bitmap;
    }

    private static int ScreenDpi()
    {
        using var g = Graphics.FromHwnd(IntPtr.Zero);
        return (int)g.DpiX;
    }

    /// <summary>En üstte: DeckOS simgesi, sürüm ve durum satırı (yeşil nokta + bağlı cihaz sayısı + adres).</summary>
    public sealed class Header : ToolStripItem
    {
        private readonly Icon? _icon;

        public Header(Icon? icon)
        {
            _icon = icon;
            Enabled = true;
            AutoSize = true;
            Margin = new Padding(0, 0, 0, 4);
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string Title { get; set; } = "DeckOS";

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string Status { get; set; } = "";

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool Online { get; set; } = true;

        public override Size GetPreferredSize(Size constrainingSize)
        {
            var scale = (Owner?.DeviceDpi ?? 96) / 96f;
            using var bold = new Font(Font.FontFamily, 10.5f, FontStyle.Bold);
            var width = Math.Max(TextRenderer.MeasureText(Title, bold).Width, TextRenderer.MeasureText(Status, Font).Width + (int)(14 * scale));
            return new Size((int)(56 * scale) + width + (int)(28 * scale), (int)(52 * scale));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            var scale = (Owner?.DeviceDpi ?? 96) / 96f;
            var iconSize = (int)(32 * scale);
            var x = (int)(12 * scale);
            var y = (Height - iconSize) / 2;
            if (_icon is not null)
            {
                using var big = new Icon(_icon, iconSize, iconSize);
                g.DrawIcon(big, new Rectangle(x, y, iconSize, iconSize));
            }

            var textX = x + iconSize + (int)(12 * scale);
            using var bold = new Font(Font.FontFamily, 10.5f, FontStyle.Bold);
            using var textBrush = new SolidBrush(TrayMenu.Text);
            using var dimBrush = new SolidBrush(Dim);
            using var dotBrush = new SolidBrush(Online ? Ok : Dim);
            g.DrawString(Title, bold, textBrush, textX, (int)(8 * scale));
            var dot = 7 * scale;
            var statusY = (int)(28 * scale);
            g.FillEllipse(dotBrush, textX + 1, statusY + (Font.Height - dot) / 2f, dot, dot);
            g.DrawString(Status, Font, dimBrush, textX + dot + 6 * scale, statusY);
        }
    }

    private sealed class Renderer : ToolStripRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using var brush = new SolidBrush(Back);
            e.Graphics.FillRectangle(brush, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using var pen = new Pen(Border);
            var r = e.AffectedBounds;
            e.Graphics.DrawRectangle(pen, 0, 0, r.Width - 1, r.Height - 1);
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
        {
            // İkon sütunu menüyle aynı renk: ayrı şerit yok.
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            var item = e.Item;
            var accent = item.Tag as string == "accent";
            if (!accent && (!item.Selected || !item.Enabled))
            {
                return;
            }

            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var scale = (item.Owner?.DeviceDpi ?? 96) / 96f;
            var rect = new RectangleF(4 * scale, 1, item.Width - 8 * scale, item.Height - 2);
            using var path = RoundRect(rect, 6 * scale);
            var color = accent
                ? (item.Selected ? Color.FromArgb(0x3d, 0x78, 0xf0) : Accent)
                : item.Tag as string == "danger" ? Color.FromArgb(0x3a, 0x1f, 0x26) : Hover;
            using var brush = new SolidBrush(color);
            g.FillPath(brush, path);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            var accent = e.Item.Tag as string == "accent";
            var isShortcut = e.Text == (e.Item as ToolStripMenuItem)?.ShortcutKeyDisplayString && e.Text != e.Item.Text;
            e.TextColor = !e.Item.Enabled ? Dim
                : accent ? Color.White
                : isShortcut ? Dim
                : e.Item.Tag as string == "danger" && e.Item.Selected ? Danger
                : Text;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            var scale = (e.Item.Owner?.DeviceDpi ?? 96) / 96f;
            var y = e.Item.Height / 2;
            using var pen = new Pen(Border);
            e.Graphics.DrawLine(pen, 10 * scale, y, e.Item.Width - 10 * scale, y);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Dim;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemImage(ToolStripItemImageRenderEventArgs e)
        {
            if (e.Image is not null)
            {
                e.Graphics.DrawImage(e.Image, e.ImageRectangle);
            }
        }

        private static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            var d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
