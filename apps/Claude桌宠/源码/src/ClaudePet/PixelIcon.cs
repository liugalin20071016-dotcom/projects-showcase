using System.Drawing.Imaging;

namespace ClaudePet;

/// <summary>16×16 的像素 Clawd，托盘图标和程序图标都用它（按整数倍放大，不插值）。</summary>
internal static class PixelIcon
{
    private static readonly string[] Rows =
    {
        "................",
        "................",
        "................",
        "..TTTTTTTTTTTT..",
        "..BBBBBBBBBBBB..",
        "..BBEBBBBBBEBB..",
        "..BBEBBBBBBEBB..",
        "BBBBBBBBBBBBBBBB",
        "BBBBBBBBBBBBBBBB",
        "..BBBBBBBBBBBB..",
        "..SSSSSSSSSSSS..",
        "...L.L....L.L...",
        "...D.D....D.D...",
        "................",
        "................",
        "................",
    };

    private static Color Map(char c) => c switch
    {
        'T' => ColorTranslator.FromHtml("#F3824F"),
        'B' => ColorTranslator.FromHtml("#E8673C"),
        'E' => ColorTranslator.FromHtml("#2A1611"),
        'S' => ColorTranslator.FromHtml("#BD4A26"),
        'L' => ColorTranslator.FromHtml("#E8673C"),
        'D' => ColorTranslator.FromHtml("#B04D2B"),
        _ => Color.Transparent,
    };

    public static Bitmap Render(int size)
    {
        int k = Math.Max(1, size / 16);
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        int off = (size - 16 * k) / 2;
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            for (int y = 0; y < 16; y++)
                for (int x = 0; x < 16; x++)
                {
                    var c = Map(Rows[y][x]);
                    if (c.A == 0) continue;
                    using var b = new SolidBrush(c);
                    g.FillRectangle(b, off + x * k, off + y * k, k, k);
                }
        }
        return bmp;
    }

    public static Icon CreateIcon(int size)
    {
        using var bmp = Render(size);
        var h = bmp.GetHicon();
        var icon = (Icon)Icon.FromHandle(h).Clone();
        Native.DestroyIcon(h);
        return icon;
    }

    /// <summary>写出多尺寸 .ico（PNG 编码），构建脚本用：ClaudePet.exe --make-icon 路径</summary>
    public static void WriteIco(string path)
    {
        int[] sizes = { 16, 24, 32, 48, 64, 128, 256 };
        var pngs = sizes.Select(s => { using var b = Render(s); using var ms = new MemoryStream(); b.Save(ms, ImageFormat.Png); return ms.ToArray(); }).ToList();
        using var fs = File.Create(path);
        using var w = new BinaryWriter(fs);
        w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)0); w.Write((byte)0);
            w.Write((short)1); w.Write((short)32);
            w.Write(pngs[i].Length); w.Write(offset);
            offset += pngs[i].Length;
        }
        foreach (var p in pngs) w.Write(p);
    }
}
