using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace IconGenerator;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("Usage: IconGenerator <output-ico-path>");
            return 1;
        }

        var outputPath = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);

        var sizes = new[] { 16, 24, 32, 48, 64, 128, 256 };
        var frames = sizes.Select(RenderPng).ToList();
        WriteIco(outputPath, sizes, frames);
        return 0;
    }

    private static Color Srgb(double r, double g, double b, double a = 1.0)
    {
        return Color.FromArgb(
            (byte)Math.Clamp(Math.Round(a * 255), 0, 255),
            (byte)Math.Clamp(Math.Round(r * 255), 0, 255),
            (byte)Math.Clamp(Math.Round(g * 255), 0, 255),
            (byte)Math.Clamp(Math.Round(b * 255), 0, 255));
    }

    private static byte[] RenderPng(int pixels)
    {
        // Render at 1024x1024 when pixels >= 128, or direct scaled DrawingVisual with exact Assets.swift geometry.
        // Note: CoreGraphics origin is bottom-left (y' = 1024 - y).
        var visual = new DrawingVisual();
        var scale = pixels / 1024.0;

        using (var ctx = visual.RenderOpen())
        {
            ctx.PushTransform(new ScaleTransform(scale, scale));

            var bounds = new Rect(98, 98, 828, 828);
            var tile = new RectangleGeometry(bounds, 185, 185);
            tile.Freeze();

            // Base fill behind gradient
            ctx.DrawRoundedRectangle(new SolidColorBrush(Srgb(0.06, 0.12, 0.11)), null, bounds, 185, 185);

            // Gradient fill clipped to rounded tile
            // CG: start (192, 990) -> top-down (192, 34); end (768, 210) -> top-down (768, 814)
            ctx.PushClip(tile);
            var gradient = new LinearGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                StartPoint = new Point(192, 1024 - 990),
                EndPoint = new Point(768, 1024 - 210),
                GradientStops =
                {
                    new GradientStop(Srgb(0.21, 0.37, 0.33), 0.0),
                    new GradientStop(Srgb(0.065, 0.12, 0.12), 1.0)
                }
            };
            ctx.DrawRectangle(gradient, null, bounds);
            ctx.Pop();

            // Subtle border stroke
            var borderPen = new Pen(new SolidColorBrush(Srgb(0.67, 0.95, 0.87, 0.23)), 6);
            ctx.DrawGeometry(null, borderPen, tile);

            // Faint background ring: center (512, 512), rect (265, 265, 494, 494), radius 247
            var ringPen = new Pen(new SolidColorBrush(Srgb(0.57, 0.85, 0.77, 0.24)), 15);
            ctx.DrawEllipse(null, ringPen, new Point(512, 512), 247, 247);

            // Progress arc:
            // CG: startAngle = pi * 0.52 (top-left of 12 o'clock), endAngle = -pi * 0.96 (just below 9 o'clock), clockwise: true
            // In top-down coords: x = 512 + R*cos(a), y = 512 - R*sin(a)
            double r = 247;
            double aStart = Math.PI * 0.52;
            double aEnd = -Math.PI * 0.96;
            var pStart = new Point(512 + r * Math.Cos(aStart), 512 - r * Math.Sin(aStart));
            var pEnd = new Point(512 + r * Math.Cos(aEnd), 512 - r * Math.Sin(aEnd));

            var arcGeom = new PathGeometry();
            var arcFig = new PathFigure { StartPoint = pStart, IsClosed = false };
            arcFig.Segments.Add(new ArcSegment(
                pEnd,
                new Size(r, r),
                0,
                isLargeArc: true,
                SweepDirection.Clockwise,
                isStroked: true));
            arcGeom.Figures.Add(arcFig);

            var arcPen = new Pen(new SolidColorBrush(Srgb(0.45, 0.9, 0.75)), 17)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            ctx.DrawGeometry(null, arcPen, arcGeom);

            // Download arrow & tray bar (y' = 1024 - y)
            var arrowGeom = new PathGeometry();
            // Vertical shaft: (512, 677) -> (512, 460) => top-down (512, 347) -> (512, 564)
            var shaft = new PathFigure { StartPoint = new Point(512, 1024 - 677), IsClosed = false };
            shaft.Segments.Add(new LineSegment(new Point(512, 1024 - 460), true));
            arrowGeom.Figures.Add(shaft);

            // Arrowhead: (430, 527) -> (512, 444) -> (594, 527)
            var head = new PathFigure { StartPoint = new Point(430, 1024 - 527), IsClosed = false };
            head.Segments.Add(new LineSegment(new Point(512, 1024 - 444), true));
            head.Segments.Add(new LineSegment(new Point(594, 1024 - 527), true));
            arrowGeom.Figures.Add(head);

            // Bottom tray bar: (422, 390) -> (602, 390)
            var bar = new PathFigure { StartPoint = new Point(422, 1024 - 390), IsClosed = false };
            bar.Segments.Add(new LineSegment(new Point(602, 1024 - 390), true));
            arrowGeom.Figures.Add(bar);

            var arrowPen = new Pen(new SolidColorBrush(Srgb(0.75, 0.98, 0.9)), 35)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            ctx.DrawGeometry(null, arrowPen, arrowGeom);

            ctx.Pop();
        }

        // Apply drop shadow to the tile using a parent DrawingVisual
        var finalVisual = new DrawingVisual();
        if (pixels >= 32)
        {
            visual.Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                Opacity = 0.4,
                Direction = 270,
                ShadowDepth = Math.Max(1, 22 * scale),
                BlurRadius = Math.Max(1, 35 * scale)
            };
        }
        using (var fctx = finalVisual.RenderOpen())
        {
            fctx.DrawRectangle(new VisualBrush(visual) { Stretch = Stretch.None }, null, new Rect(0, 0, pixels, pixels));
        }

        var rtb = new RenderTargetBitmap(pixels, pixels, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(finalVisual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private static void WriteIco(string path, int[] sizes, List<byte[]> pngFrames)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var bw = new BinaryWriter(fs);

        // ICONDIR header: reserved (0), type (1 = ICO), count
        bw.Write((ushort)0);
        bw.Write((ushort)1);
        bw.Write((ushort)sizes.Length);

        var offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            byte dim = sizes[i] >= 256 ? (byte)0 : (byte)sizes[i];
            bw.Write(dim); // width
            bw.Write(dim); // height
            bw.Write((byte)0); // color count
            bw.Write((byte)0); // reserved
            bw.Write((ushort)1); // planes
            bw.Write((ushort)32); // bit count
            bw.Write((uint)pngFrames[i].Length); // bytes in res
            bw.Write((uint)offset); // image offset
            offset += pngFrames[i].Length;
        }

        foreach (var frame in pngFrames)
        {
            bw.Write(frame);
        }
    }
}
