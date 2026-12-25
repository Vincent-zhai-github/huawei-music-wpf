using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

string outDir = Path.Combine(Directory.GetCurrentDirectory(), "build", "assets");
Directory.CreateDirectory(outDir);

Color redDark = Color.FromArgb(0xB3, 0x00, 0x10);
Color red = Color.FromArgb(0xE2, 0x23, 0x1A);

Save(BuildBanner(), Path.Combine(outDir, "hm_banner.bmp"));
Save(BuildDialog(), Path.Combine(outDir, "hm_dialog.bmp"));
Save(BuildInnoWizard(), Path.Combine(outDir, "hm_inno_wizard.bmp"));
Save(BuildInnoSmall(), Path.Combine(outDir, "hm_inno_small.bmp"));
Console.WriteLine("generated: " + outDir);

Bitmap BuildBanner()
{
    var bmp = new Bitmap(493, 58);
    using var g = Graphics.FromImage(bmp);
    g.SmoothingMode = SmoothingMode.AntiAlias;
    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
    g.Clear(Color.White);

    var block = new Rectangle(445, 9, 40, 40);
    using (var path = RoundedRect(block, 9))
    using (var lg = new LinearGradientBrush(block, redDark, red, 90f))
    {
        g.FillPath(lg, path);
    }
    using (var f = new Font("Segoe UI Symbol", 24f, FontStyle.Regular, GraphicsUnit.Pixel))
    {
        DrawCentered(g, "\u266A", f, new RectangleF(block.X, block.Y, block.Width, block.Height), Brushes.White);
    }
    return bmp;
}

Bitmap BuildDialog()
{
    var bmp = new Bitmap(493, 312);
    using var g = Graphics.FromImage(bmp);
    g.SmoothingMode = SmoothingMode.AntiAlias;
    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
    g.Clear(Color.White);

    var panel = new Rectangle(0, 0, 175, 312);
    using (var lg = new LinearGradientBrush(panel, redDark, red, 90f))
    {
        g.FillRectangle(lg, panel);
    }

    using (var noteFont = new Font("Segoe UI Symbol", 96f, FontStyle.Regular, GraphicsUnit.Pixel))
    {
        DrawCentered(g, "\u266A", noteFont, new RectangleF(0, 70, 175, 120), Brushes.White);
    }
    using (var nameFont = new Font("Microsoft YaHei UI", 22f, FontStyle.Bold, GraphicsUnit.Pixel))
    {
        DrawCentered(g, "\u534E\u4E3A\u97F3\u4E50", nameFont, new RectangleF(0, 200, 175, 40), Brushes.White);
    }
    return bmp;
}

Bitmap BuildInnoWizard()
{
    var bmp = new Bitmap(164, 314);
    using var g = Graphics.FromImage(bmp);
    g.SmoothingMode = SmoothingMode.AntiAlias;
    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

    var panel = new Rectangle(0, 0, 164, 314);
    using (var lg = new LinearGradientBrush(panel, redDark, red, 90f))
    {
        g.FillRectangle(lg, panel);
    }

    using (var noteFont = new Font("Segoe UI Symbol", 88f, FontStyle.Regular, GraphicsUnit.Pixel))
    {
        DrawCentered(g, "\u266A", noteFont, new RectangleF(0, 72, 164, 116), Brushes.White);
    }
    using (var nameFont = new Font("Microsoft YaHei UI", 21f, FontStyle.Bold, GraphicsUnit.Pixel))
    {
        DrawCentered(g, "\u534E\u4E3A\u97F3\u4E50", nameFont, new RectangleF(0, 198, 164, 40), Brushes.White);
    }
    return bmp;
}

Bitmap BuildInnoSmall()
{
    var bmp = new Bitmap(55, 58);
    using var g = Graphics.FromImage(bmp);
    g.SmoothingMode = SmoothingMode.AntiAlias;
    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
    g.Clear(Color.White);

    var block = new Rectangle(7, 9, 40, 40);
    using (var path = RoundedRect(block, 9))
    using (var lg = new LinearGradientBrush(block, redDark, red, 90f))
    {
        g.FillPath(lg, path);
    }
    using (var f = new Font("Segoe UI Symbol", 24f, FontStyle.Regular, GraphicsUnit.Pixel))
    {
        DrawCentered(g, "\u266A", f, new RectangleF(block.X, block.Y, block.Width, block.Height), Brushes.White);
    }
    return bmp;
}

void DrawCentered(Graphics g, string text, Font font, RectangleF rect, Brush brush)
{
    var sf = new StringFormat
    {
        Alignment = StringAlignment.Center,
        LineAlignment = StringAlignment.Center
    };
    g.DrawString(text, font, brush, rect, sf);
}

GraphicsPath RoundedRect(Rectangle r, int radius)
{
    var p = new GraphicsPath();
    int d = radius * 2;
    p.AddArc(r.X, r.Y, d, d, 180, 90);
    p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
    p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
    p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
    p.CloseFigure();
    return p;
}

void Save(Bitmap bmp, string path)
{
    var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
    using var b24 = bmp.Clone(rect, PixelFormat.Format24bppRgb);
    b24.Save(path, System.Drawing.Imaging.ImageFormat.Bmp);
    bmp.Dispose();
}
