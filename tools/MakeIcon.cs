using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace MakeIcon
{
    /// <summary>
    /// 生成 src\app.ico（多尺寸）和一张预览 PNG。
    /// 设计跟托盘图标一致：圆角渐变方块 + 白色对勾。
    /// </summary>
    public static class Program
    {
        static readonly int[] Sizes = new int[] { 256, 128, 64, 48, 32, 16 };

        public static int Main(string[] args)
        {
            string icoPath = args.Length > 0 ? args[0] : "app.ico";
            string previewPath = args.Length > 1 ? args[1] : null;

            byte[][] pngs = new byte[Sizes.Length][];
            for (int i = 0; i < Sizes.Length; i++)
            {
                using (Bitmap bmp = Draw(Sizes[i]))
                using (MemoryStream ms = new MemoryStream())
                {
                    bmp.Save(ms, ImageFormat.Png);
                    pngs[i] = ms.ToArray();
                }
            }

            using (FileStream fs = new FileStream(icoPath, FileMode.Create, FileAccess.Write))
            using (BinaryWriter w = new BinaryWriter(fs))
            {
                int count = Sizes.Length;
                w.Write((ushort)0);      // reserved
                w.Write((ushort)1);      // type = icon
                w.Write((ushort)count);

                int offset = 6 + 16 * count;
                for (int i = 0; i < count; i++)
                {
                    int s = Sizes[i];
                    w.Write((byte)(s >= 256 ? 0 : s));   // width（256 记作 0）
                    w.Write((byte)(s >= 256 ? 0 : s));   // height
                    w.Write((byte)0);                    // 调色板数
                    w.Write((byte)0);                    // reserved
                    w.Write((ushort)1);                  // planes
                    w.Write((ushort)32);                 // bpp
                    w.Write((uint)pngs[i].Length);
                    w.Write((uint)offset);
                    offset += pngs[i].Length;
                }
                for (int i = 0; i < count; i++) w.Write(pngs[i]);
            }

            if (!string.IsNullOrEmpty(previewPath))
            {
                using (Bitmap big = Draw(256))
                {
                    big.Save(previewPath, ImageFormat.Png);
                }
            }

            Console.WriteLine("icon -> " + icoPath);
            return 0;
        }

        static Bitmap Draw(int size)
        {
            Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                float f = size / 32f;                     // 以 32px 为基准等比缩放
                float inset = 2f * f;
                RectangleF rect = new RectangleF(inset, inset, size - inset * 2, size - inset * 2);

                using (GraphicsPath path = RoundedRect(rect, 8f * f))
                using (LinearGradientBrush brush = new LinearGradientBrush(
                    new PointF(rect.Left, rect.Top), new PointF(rect.Right, rect.Bottom),
                    Color.FromArgb(255, 0x5B, 0x8C, 0xFF),
                    Color.FromArgb(255, 0x7C, 0x6C, 0xFF)))
                {
                    g.FillPath(brush, path);
                }

                using (Pen pen = new Pen(Color.White, 3.2f * f))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;
                    g.DrawLines(pen, new PointF[]
                    {
                        new PointF(9.5f * f, 16.5f * f),
                        new PointF(14f * f, 21f * f),
                        new PointF(22.5f * f, 11.5f * f)
                    });
                }
            }
            return bmp;
        }

        static GraphicsPath RoundedRect(RectangleF r, float radius)
        {
            GraphicsPath p = new GraphicsPath();
            float d = radius * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }
}
