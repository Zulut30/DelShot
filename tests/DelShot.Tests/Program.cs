using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using DelShot;

internal static class TestRunner
{
    [STAThread]
    private static int Main(string[] args)
    {
        int failed = 0;
        void Assert(bool cond, string msg)
        {
            if (!cond)
            {
                Console.Error.WriteLine($"FAIL: {msg}");
                failed++;
            }
            else
            {
                Console.WriteLine($"PASS: {msg}");
            }
        }

        // 1. Arrow geometry (including very short drags!) & 45-degree snap
        foreach (float len in new[] { 0.5f, 1.5f, 5f, 10f, 18f, 25f, 100f, 500f })
        {
            var p = Annotation.BuildArrowPolygon(new PointF(10, 10), new PointF(10 + len, 10), 4f);
            if (len < 1f)
                Assert(p.Length == 0, $"Sub-pixel arrow ({len}px) returns empty safely");
            else
                Assert(p.Length == 7, $"Arrow ({len}px) polygon builds 7 vertices cleanly");
        }
        var poly = Annotation.BuildArrowPolygon(new PointF(10, 10), new PointF(110, 10), 4f);
        Assert(Math.Abs(poly[0].X - 110f) < 0.01f && Math.Abs(poly[0].Y - 10f) < 0.01f, "Arrow tip matches end point");

        var snapped = Annotation.SnapAngle45(new PointF(0, 0), new PointF(100, 15));
        Assert(Math.Abs(snapped.Y) < 0.01f, "SnapAngle45 snaps near-horizontal to 0 degrees");
        var snapped45 = Annotation.SnapAngle45(new PointF(0, 0), new PointF(100, 92));
        Assert(Math.Abs(snapped45.X - snapped45.Y) < 0.1f, "SnapAngle45 snaps near-diagonal to 45 degrees");

        // 2. Dimming + Format32bppPArgb draw speed benchmark on real 5760x2160 dual-monitor size
        using (var big = new Bitmap(5760, 2160, PixelFormat.Format32bppPArgb))
        using (var target = new Bitmap(1600, 1200, PixelFormat.Format32bppPArgb))
        {
            using (var g = Graphics.FromImage(big)) g.Clear(Color.FromArgb(200, 160, 120));
            var sw = Stopwatch.StartNew();
            using var dimmed = ScreenCapture.CreateDimmedCopyAndNormalizeAlpha(big, 112, normalizeSourceAlpha: true);
            sw.Stop();
            Color px = dimmed.GetPixel(100, 100);
            Assert(px.A == 255 && px.R < 100 && px.R > 75 && px.G < 80 && px.G > 60, $"Dimmed PArgb pixel accurate ({px.A},{px.R},{px.G},{px.B})");
            Assert(big.GetPixel(100, 100).A == 255, "Raw PArgb alpha normalized to 255");
            Console.WriteLine($"INFO: 5760x2160 CreateDimmedCopyAndNormalizeAlpha elapsed = {sw.ElapsedMilliseconds} ms");
            Assert(sw.ElapsedMilliseconds < 250, $"5760x2160 dim speed fast ({sw.ElapsedMilliseconds} ms < 250 ms)");

            // Paint frame speed check
            using var tg = Graphics.FromImage(target);
            tg.CompositingMode = CompositingMode.SourceCopy;
            tg.InterpolationMode = InterpolationMode.NearestNeighbor;
            var srcRect = new Rectangle(1920, 200, 1600, 1200);
            var dstRect = new Rectangle(0, 0, 1600, 1200);
            tg.DrawImage(dimmed, dstRect, srcRect, GraphicsUnit.Pixel); // warmup
            sw.Restart();
            for (int i = 0; i < 20; i++) tg.DrawImage(dimmed, dstRect, srcRect, GraphicsUnit.Pixel);
            sw.Stop();
            double avgPaintMs = sw.Elapsed.TotalMilliseconds / 20.0;
            Console.WriteLine($"INFO: 1600x1200 PArgb paint avg = {avgPaintMs:F2} ms");
            Assert(avgPaintMs < 4.0, $"Fast 4K paint path ({avgPaintMs:F2} ms < 4.0 ms)");
        }

        // 3. Multi-monitor mixed-DPI toolbar layout clamping tests
        var virtualBounds = new Rectangle(-1920, 0, 5760, 2160);
        var mon1Client = new Rectangle(0, 366, 1920, 1080);      // 1080p @ 100%
        var mon2Client = new Rectangle(1920, 0, 3840, 2160);     // 4K @ 175%

        Rectangle[] mon1Cases =
        [
            new(100, 500, 500, 300),          // normal
            new(1700, 1300, 200, 140),        // bottom-right corner of Display 1
            new(0, 366, 1920, 1080),          // fullscreen Display 1
            new(5, 370, 60, 40)               // top-left tiny selection
        ];
        foreach (var sel in mon1Cases)
        {
            var layout = ToolbarRenderer.ComputeLayout(sel, virtualBounds, mon1Client, 1.0f);
            Assert(mon1Client.Contains(layout.BarBounds), $"Display 1 (100%) toolbar fits inside monitor for {sel} -> {layout.BarBounds}");
        }

        Rectangle[] mon2Cases =
        [
            new(2200, 300, 900, 550),         // normal on 4K
            new(5500, 2000, 240, 150),        // bottom-right corner on 4K
            new(1920, 0, 3840, 2160),         // fullscreen 4K
            new(1925, 5, 100, 60)             // top-left tiny on 4K
        ];
        foreach (var sel in mon2Cases)
        {
            var layout = ToolbarRenderer.ComputeLayout(sel, virtualBounds, mon2Client, 1.75f);
            Assert(mon2Client.Contains(layout.BarBounds), $"Display 2 (175% 4K) toolbar fits inside monitor for {sel} -> {layout.BarBounds}");
        }

        // 4. Annotation rendering + RenderFinalImage + Clipboard round-trip
        using (var canvas = new Bitmap(1400, 860, PixelFormat.Format32bppRgb))
        {
            using (var g = Graphics.FromImage(canvas))
            {
                // Clean mock UI backdrop (light panel + dark code card)
                g.Clear(Color.FromArgb(242, 245, 249));
                using var headerBrush = new SolidBrush(Color.FromArgb(30, 34, 44));
                g.FillRectangle(headerBrush, 0, 0, 1400, 70);
                using var cardBrush = new SolidBrush(Color.White);
                g.FillRectangle(cardBrush, 120, 120, 540, 520);
                using var darkCardBrush = new SolidBrush(Color.FromArgb(22, 25, 33));
                g.FillRectangle(darkCardBrush, 720, 120, 540, 520);

                using var uiFont = new Font("Segoe UI", 22f, FontStyle.Bold, GraphicsUnit.Pixel);
                using var subFont = new Font("Consolas", 18f, FontStyle.Regular, GraphicsUnit.Pixel);
                g.DrawString("DelShot Visual Verification", uiFont, Brushes.White, 30, 20);
                g.DrawString("Light background area", uiFont, Brushes.Black, 150, 150);
                g.DrawString("SECRET_API_KEY=sk-1234567890", subFont, Brushes.Crimson, 150, 480);
                g.DrawString("Dark editor background", uiFont, Brushes.White, 750, 150);
                g.DrawString("Click here -> arrow target", subFont, Brushes.LightSkyBlue, 750, 320);
            }

            var sel = new Rectangle(100, 100, 1180, 560);
            var annotations = new List<Annotation>
            {
                new ArrowAnnotation(new PointF(340, 290), new PointF(740, 330), Color.FromArgb(0xFF, 0x3B, 0x30), 5f),
                new ArrowAnnotation(new PointF(1080, 540), new PointF(920, 360), Color.FromArgb(0xFF, 0xCC, 0x00), 6f),
                new RectAnnotation(new PointF(738, 308), new PointF(1055, 355), Color.FromArgb(0x34, 0xC7, 0x59), 4f),
                new HighlightAnnotation(new PointF(145, 162), Color.FromArgb(0xFF, 0xCC, 0x00), 5f),
                new TextAnnotation(new PointF(310, 235), "Смотри сюда!", Color.FromArgb(0xFF, 0x3B, 0x30), 5f, 1.0f),
                new BlurAnnotation(new PointF(145, 470), new PointF(490, 515), 5f)
            };
            ((HighlightAnnotation)annotations[3]).AddPoint(new PointF(400, 162));

            using var finalImg = Annotation.RenderFinalImage(canvas, sel, annotations);
            Assert(finalImg.Width == sel.Width && finalImg.Height == sel.Height, $"RenderFinalImage exact size ({finalImg.Width}x{finalImg.Height})");

            // Verify red arrow painted onto final image
            Color arrowPixel = finalImg.GetPixel(540 - sel.X, 310 - sel.Y);
            Assert(arrowPixel.R > 220 && arrowPixel.G < 90, $"Red arrow rendered cleanly ({arrowPixel.R},{arrowPixel.G},{arrowPixel.B})");

            // Verify clipboard copy round-trip
            bool copied = OverlayForm.TryCopyBitmapToClipboard(finalImg);
            Assert(copied, "Clipboard copy succeeded");
            Assert(Clipboard.ContainsImage(), "Clipboard contains image");
            using var fromClip = Clipboard.GetImage();
            Assert(fromClip is not null && fromClip.Width == sel.Width && fromClip.Height == sel.Height, "Clipboard.GetImage matches exact cropped dimensions");
            bool hasPng = Clipboard.ContainsData("PNG");
            Assert(hasPng, "Clipboard also provides lossless PNG stream");

            // Render full overlay preview image for visual inspection if path passed
            if (args.Length > 0)
            {
                string outPath = args[0];
                using var dimmed = ScreenCapture.CreateDimmedCopy(canvas, 112);
                using var preview = (Bitmap)dimmed.Clone();
                using (var g = Graphics.FromImage(preview))
                {
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.DrawImage(canvas, sel, sel, GraphicsUnit.Pixel);

                    g.CompositingMode = CompositingMode.SourceOver;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                    g.SetClip(sel);
                    foreach (var a in annotations) a.Render(g, canvas);
                    g.ResetClip();

                    // Frame + handles
                    using var darkPen = new Pen(Color.FromArgb(165, 0, 0, 0), 2.5f);
                    using var accentPen = new Pen(Color.FromArgb(245, 72, 168, 255), 1.5f);
                    g.DrawRectangle(darkPen, sel.X - 0.5f, sel.Y - 0.5f, sel.Width + 1f, sel.Height + 1f);
                    g.DrawRectangle(accentPen, sel.X - 0.5f, sel.Y - 0.5f, sel.Width + 1f, sel.Height + 1f);

                    var layout = ToolbarRenderer.ComputeLayout(sel, new Rectangle(0, 0, 1400, 860), new Rectangle(0, 0, 1400, 860), 1.25f);
                    ToolbarRenderer.DrawToolbar(g, layout, DrawingTool.Arrow, Color.FromArgb(0xFF, 0x3B, 0x30), canUndo: true, hoveredItem: layout.Items[0]);
                }
                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                preview.Save(outPath, ImageFormat.Png);
                Console.WriteLine($"SAVED PREVIEW: {outPath}");
            }

            foreach (var a in annotations) a.Dispose();
        }

        // 5. Settings serialization round-trip
        var s1 = new AppSettings { Hotkey = HotkeyPreset.Delete, ColorHex = "#FFCC00", StrokeWidth = 6f };
        Assert(s1.ActiveColor.R == 0xFF && s1.ActiveColor.G == 0xCC && s1.ActiveColor.B == 0x00, "AppSettings color parsing works");

        // 6. Active & paused tray icon generation
        using (var activeIco = AppIcon.Create(paused: false))
        using (var pausedIco = AppIcon.Create(paused: true))
        {
            Assert(activeIco.Width == 32 && activeIco.Height == 32, $"Active tray icon created cleanly ({activeIco.Width}x{activeIco.Height})");
            Assert(pausedIco.Width == 32 && pausedIco.Height == 32, $"Paused tray icon created cleanly ({pausedIco.Width}x{pausedIco.Height})");
        }
        using (var trayIco = AppIcon.Create(paused: false, size: 28))
        {
            Assert(trayIco.Width == 28 && trayIco.Height == 28, $"Tray icon renders at DPI size ({trayIco.Width}x{trayIco.Height})");
        }

        // 7. SIMD dimming is bit-exact with the scalar formula (odd width exercises the scalar tail)
        using (var src = new Bitmap(37, 5, PixelFormat.Format32bppPArgb))
        {
            var rnd = new Random(42);
            var data = src.LockBits(new Rectangle(0, 0, 37, 5), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            var raw = new byte[data.Stride * 5];
            rnd.NextBytes(raw);
            for (int i = 3; i < raw.Length; i += 4) raw[i] = 0; // like a fresh BitBlt: alpha 0
            var expected = (byte[])raw.Clone();
            System.Runtime.InteropServices.Marshal.Copy(raw, 0, data.Scan0, raw.Length);
            src.UnlockBits(data);

            using var dst = new Bitmap(37, 5, PixelFormat.Format32bppPArgb);
            ScreenCapture.DimInto(src, dst, 112, normalizeSourceAlpha: true);

            var sd = src.LockBits(new Rectangle(0, 0, 37, 5), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            var dd = dst.LockBits(new Rectangle(0, 0, 37, 5), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            var srcAfter = new byte[raw.Length];
            var dimmed = new byte[raw.Length];
            System.Runtime.InteropServices.Marshal.Copy(sd.Scan0, srcAfter, 0, raw.Length);
            System.Runtime.InteropServices.Marshal.Copy(dd.Scan0, dimmed, 0, raw.Length);
            src.UnlockBits(sd);
            dst.UnlockBits(dd);

            bool exact = true;
            for (int i = 0; i < raw.Length; i += 4)
            {
                for (int c = 0; c < 3; c++)
                {
                    exact &= dimmed[i + c] == (byte)((expected[i + c] * 112) >> 8);
                    exact &= srcAfter[i + c] == expected[i + c];
                }
                exact &= dimmed[i + 3] == 255 && srcAfter[i + 3] == 255;
            }
            Assert(exact, "SIMD dimming matches scalar formula and normalizes source alpha");
        }

        // 8. Magnifier never leaves the monitor, even at its corners
        var loupeMonitors = new[] { (mon1Client, 1.0f), (mon2Client, 1.75f) };
        bool loupeInside = true;
        foreach (var (mon, scale) in loupeMonitors)
        {
            foreach (var p in new[] { new Point(mon.Left + 2, mon.Top + 2), new Point(mon.Right - 3, mon.Bottom - 3), new Point(mon.Left + mon.Width / 2, mon.Bottom - 3), new Point(mon.Right - 3, mon.Top + 2) })
            {
                var card = ToolbarRenderer.GetLoupeBounds(p, mon, scale);
                int shadow = (int)Math.Ceiling(11 * scale) + 2;
                card.Inflate(-shadow, -shadow);
                loupeInside &= mon.Contains(card);
            }
        }
        Assert(loupeInside, "Loupe card stays inside the monitor at every corner");

        // 9. Tooltips/HUD open on the side of the toolbar facing away from the selection
        var below = ToolbarRenderer.ComputeLayout(new Rectangle(200, 500, 600, 300), virtualBounds, mon1Client, 1f);
        var above = ToolbarRenderer.ComputeLayout(new Rectangle(200, 900, 600, 520), virtualBounds, mon1Client, 1f);
        Assert(below.PopupsBelow && below.BarBounds.Top >= 800, "Toolbar under the selection shows popups below it");
        Assert(!above.PopupsBelow && above.BarBounds.Bottom <= 900, "Toolbar above the selection shows popups above it");

        // 10. Toast text splits into title and subtitle
        Assert(ToastForm.SplitMessage("Скопировано  •  10 × 20 px") == ("Скопировано", "10 × 20 px"), "Toast message splits on the bullet");
        Assert(ToastForm.SplitMessage("Готово") == ("Готово", (string?)null), "Toast message without bullet has no subtitle");

        Console.WriteLine(failed == 0 ? "ALL TESTS PASSED!" : $"FAILED: {failed}");
        return failed;
    }
}
