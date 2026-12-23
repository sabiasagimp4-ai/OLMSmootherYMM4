using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using OLMSmootherYMM4;
using Vortice.Direct2D1;
using Vortice.DXGI;
using Vortice.Mathematics;
using YukkuriMovieMaker.Commons;
using YukkuriMovieMaker.Player.Video;

namespace RenderCheck;

/// <summary>
/// 処理時間の計測。1 フレームごとに Update → 描画 → GPU の完了待ちまでを測り、中央値を出す。
/// 「なし」は同じ入力をエフェクト無しで描いたときの時間で、差がエフェクトの重さになる。
/// </summary>
static class Bench
{
    static readonly Vortice.DCommon.PixelFormat Format8 = new(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied);

    public static int Run()
    {
        using var graphics = new GraphicsDevices();
        using var devices = graphics.CreateContext();
        var dc = devices.DeviceContext;

        Console.WriteLine("1 フレームの時間 [ms]。「連続」は休みなく描いたとき、「再生」は 60fps の間隔をあけて描いたとき（GPU のクロックが下がる）");
        Console.WriteLine($"{"入力",-34}{"なし 連続",10}{"再生",8}{"  あり 連続",10}{"再生",8}{"  うちCPU",9}");
        foreach (var (w, h) in new[] { (1920, 1080), (3840, 2160) })
        {
            Console.WriteLine($"-- {w}x{h}");
            using var lineArt = Bitmap(dc, w, h, LineArt(w, h));
            Measure(devices, "画像: 線画", w, h, _ => lineArt);
            Measure(devices, "画像: 線画 3 個重ねがけ", w, h, _ => lineArt, 3);

            using var shapes = Shapes(dc, w, h);
            Measure(devices, "図形: 楕円の線 300 本", w, h, _ => shapes);

            // 手前に別のエフェクトがあり、毎フレーム動いている（位置と大きさが変わる）
            using var rotate = new Vortice.Direct2D1.Effects.AffineTransform2D(dc);
            rotate.SetInput(0, lineArt, true);
            using var rotated = rotate.Output;
            Measure(devices, "回転しながら動く線画", w, h, i =>
            {
                rotate.TransformMatrix = Matrix3x2.CreateRotation(0.1f * MathF.Sin(i * 0.05f)) * Matrix3x2.CreateTranslation(i % 50, 0);
                return rotated;
            });

            using var blur = new Vortice.Direct2D1.Effects.GaussianBlur(dc) { StandardDeviation = 60f };
            blur.SetInput(0, lineArt, true);
            using var blurred = blur.Output;
            Measure(devices, "ぼかしのあと", w, h, _ => blurred);

            foreach (var (name, pixels) in new[]
            {
                ("画像: 長い直線", Boxes(w, h)),
                ("画像: グラデーション", Fill(w, h, (x, y) => Gray((int)(x * 0.05 + y * 0.12)))),
                ("画像: ノイズ", Noise(w, h)),
                ("画像: 横縞（最悪の場合）", Fill(w, h, (_, y) => Gray((y & 1) * 255))),
            })
            {
                using var image = Bitmap(dc, w, h, pixels);
                Measure(devices, name, w, h, _ => image);
            }
        }
        return 0;
    }

    static ID2D1Bitmap1 Bitmap(ID2D1DeviceContext dc, int w, int h, uint[] pixels)
    {
        var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            return dc.CreateBitmap(new SizeI(w, h), pin.AddrOfPinnedObject(), w * 4, new BitmapProperties1(Format8));
        }
        finally
        {
            pin.Free();
        }
    }

    /// <summary>YMM4 の図形・文字・立ち絵アイテムと同じ、コマンドリストの画像。</summary>
    static ID2D1CommandList Shapes(ID2D1DeviceContext dc, int w, int h)
    {
        var list = dc.CreateCommandList();
        var random = new Random(3);
        using var brush = dc.CreateSolidColorBrush(new Color4(0, 0, 0, 1));
        dc.Target = list;
        dc.BeginDraw();
        for (var i = 0; i < 300; i++)
            dc.DrawEllipse(new Ellipse(new Vector2(random.Next(w), random.Next(h)), 20 + random.Next(100), 20 + random.Next(60)), brush, 3);
        dc.EndDraw();
        dc.Target = null;
        list.Close();
        return list;
    }

    static void Measure(IGraphicsDevicesAndContext devices, string name, int w, int h, Func<int, ID2D1Image> source, int count = 1)
    {
        var dc = devices.DeviceContext;
        using var target = dc.CreateBitmap(new SizeI(w, h), IntPtr.Zero, 0, new BitmapProperties1(Format8, 96, 96, BitmapOptions.Target | BitmapOptions.CannotDraw));
        using var readback = dc.CreateBitmap(new SizeI(1, 1), IntPtr.Zero, 0, new BitmapProperties1(Format8, 96, 96, BitmapOptions.CpuRead | BitmapOptions.CannotDraw));
        var processors = Enumerable.Range(0, count).Select(_ => new OLMSmootherEffect().CreateVideoEffect(devices)).ToArray();

        ID2D1Image Apply(int frame)
        {
            var image = source(frame);
            foreach (var processor in processors)
            {
                processor.SetInput(image);
                processor.Update(Gpu.Description());
                image = processor.Output;
            }
            return image;
        }

        var off = Time(source, 0);
        var offPaced = Time(source, 15);
        var on = Time(Apply, 0);
        var onPaced = Time(Apply, 15);
        foreach (var processor in processors.Reverse())
        {
            processor.ClearInput();
            processor.Dispose();
        }
        Console.WriteLine($"{name,-34}{off.Total,10:F2}{offPaced.Total,10:F2}{on.Total,10:F2}{onPaced.Total,10:F2}{on.Cpu,10:F2}");

        (double Total, double Cpu) Time(Func<int, ID2D1Image> prepare, int sleep)
        {
            var total = new List<double>();
            var cpu = new List<double>();
            var all = Stopwatch.StartNew();
            for (var i = 0; i < 20 || all.ElapsedMilliseconds < 1000; i++)
            {
                if (sleep > 0)
                    Thread.Sleep(sleep);
                var start = Stopwatch.GetTimestamp();
                var image = prepare(i);
                dc.Target = target;
                dc.BeginDraw();
                dc.Transform = Matrix3x2.Identity;
                dc.Clear(new Color4(0, 0, 0, 0));
                dc.DrawImage(image, Vector2.Zero);
                dc.EndDraw();
                dc.Target = null;
                cpu.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                // 1 画素を読み戻して、GPU が描き終わるのを待つ
                readback.CopyFromBitmap(new Int2(0, 0), target, new RectI(0, 0, 1, 1));
                readback.Map(MapOptions.Read);
                readback.Unmap();
                total.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }
            // 前半はクロックが落ち着いていないので捨てる
            return (Median(total), Median(cpu));
        }

        static double Median(List<double> v)
        {
            var tail = v.Skip(v.Count / 2).Order().ToArray();
            return tail[tail.Length / 2];
        }
    }

    const uint White = 0xFFFFFFFF, Black = 0xFF000000;

    static uint Gray(int v) => 0xFF000000u | (uint)(v & 255) * 0x010101u;

    static uint[] Fill(int w, int h, Func<int, int, uint> f)
    {
        var p = new uint[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                p[y * w + x] = f(x, y);
        return p;
    }

    static uint[] Noise(int w, int h)
    {
        var random = new Random(1);
        return Fill(w, h, (_, _) => Gray(random.Next(256)));
    }

    /// <summary>二値の線画。円・波線・斜めの線を太さ 3px 前後で描く。</summary>
    static uint[] LineArt(int w, int h)
    {
        var p = new uint[w * h];
        Array.Fill(p, White);
        void Dot(double cx, double cy)
        {
            for (var y = (int)cy - 1; y <= (int)cy + 1; y++)
                for (var x = (int)cx - 1; x <= (int)cx + 1; x++)
                    if (x >= 0 && y >= 0 && x < w && y < h)
                        p[y * w + x] = Black;
        }
        var random = new Random(2);
        for (var i = 0; i < 60; i++)
        {
            double cx = random.Next(w), cy = random.Next(h), r = 20 + random.Next(h / 3), squash = 0.3 + random.NextDouble();
            for (double a = 0; a < Math.Tau; a += 0.5 / r)
                Dot(cx + r * Math.Cos(a), cy + r * squash * Math.Sin(a));
            double x0 = random.Next(w), y0 = random.Next(h), dx = random.NextDouble() * 2 - 1, dy = random.NextDouble() * 0.6 - 0.3;
            for (double t = 0; t < h / 2; t += 0.5)
                Dot(x0 + dx * t, y0 + dy * t + 8 * Math.Sin(t / 40));
        }
        return p;
    }

    /// <summary>大きな長方形と、水平・垂直に近い長い線。輪郭を遠くまで辿る。</summary>
    static uint[] Boxes(int w, int h) => Fill(w, h, (x, y) =>
        (x / 150 + y / 90) % 2 == 0 || (y + x / 70) % 45 < 3 || (x + y / 70) % 75 < 3 ? Black : White);
}
