using System.Numerics;
using Vortice.Direct2D1;
using Vortice.DXGI;
using Vortice.Mathematics;
using YukkuriMovieMaker.Commons;

namespace OLMSmootherYMM4;

/// <summary>
/// 入力を 1 枚のビットマップに描いておく。
///
/// 図形・文字・立ち絵や手前のエフェクトの出力を、近傍を読むエフェクトに直接つなぐと、Direct2D は
/// 描画をタイル（1024px）に分けて、タイルとその余白ごと、さらに入力を読むパスごとに上流を描き直す。
/// 先に 1 回だけ描いておけば、上流は 1 フレームに 1 回しか描かれない。
/// </summary>
internal sealed class InputBitmap(IGraphicsDevicesAndContext devices) : IDisposable
{
    // これより大きい入力（無限に広がる画像など）はビットマップにせず、そのままつなぐ
    const long MaxPixels = 8192L * 4096L;

    // 上流が何 bit で描いているかは調べられないので、常に 16bit 浮動小数で受ける。8bit にすると、
    // 1 を超える明るさが失われるうえ、細かい階調が 8bit の段差になって輪郭として拾われてしまう
    static readonly BitmapProperties1 Properties = new(
        new Vortice.DCommon.PixelFormat(Format.R16G16B16A16_Float, Vortice.DCommon.AlphaMode.Premultiplied), 96, 96, BitmapOptions.Target);

    // ビットマップの大きさの刻み。入力の大きさが毎フレーム変わっても、作り直さずに使い回せるようにする
    const int Step = 256;

    ID2D1Bitmap1? bitmap;
    SizeI size;

    /// <summary>
    /// image を描いたビットマップと、image の左上の位置、ビットマップの左上から使っている範囲の大きさを返す。
    /// ビットマップにできないときは image をそのまま返す（大きさは 0）。
    /// </summary>
    public (ID2D1Image Image, Vector2 Origin, Vector2 Size) Render(ID2D1Image image)
    {
        // もともとビットマップなら（画像・動画アイテムなど）描き直されないので、写す必要はない
        using (var source = image.QueryInterfaceOrNull<ID2D1Bitmap>())
        {
            if (source is not null)
                return Direct(image);
        }

        var dc = devices.DeviceContext;
        var bounds = dc.GetImageLocalBounds(image);
        // 計算誤差で 1 画素広がると、画像の縁が輪郭になってしまうので、わずかなはみ出しは無視する
        const float Epsilon = 1f / 256;
        double left = Math.Floor(bounds.Left + Epsilon), top = Math.Floor(bounds.Top + Epsilon);
        double width = Math.Ceiling(bounds.Right - Epsilon) - left, height = Math.Ceiling(bounds.Bottom - Epsilon) - top;
        var limit = dc.MaximumBitmapSize;
        if (!(width >= 1 && height >= 1 && width <= limit && height <= limit && width * height <= MaxPixels))
            return Direct(image);

        int RoundUp(double v) => Math.Min(((int)v + Step - 1) / Step * Step, limit);
        var required = new SizeI(RoundUp(width), RoundUp(height));
        // 足りなければ作り直す。1/4 より小さくて済むようになったら、メモリを返すためにも作り直す
        if (bitmap is null || size.Width < required.Width || size.Height < required.Height
            || (long)size.Width * size.Height > 4L * required.Width * required.Height)
        {
            Release();
            bitmap = dc.CreateBitmap(required, IntPtr.Zero, 0, Properties);
            size = required;
        }

        var origin = new Vector2((float)left, (float)top);
        var transform = dc.Transform;
        dc.Target = bitmap;
        dc.BeginDraw();
        try
        {
            dc.Transform = Matrix3x2.Identity;
            dc.Clear(new Color4(0, 0, 0, 0));
            dc.DrawImage(image, -origin);
        }
        finally
        {
            dc.Transform = transform;
            dc.EndDraw();
            dc.Target = null; // Target は必ず null に戻す（YMM4 の約束）
        }
        return (bitmap, origin, new Vector2((float)width, (float)height));
    }

    (ID2D1Image, Vector2, Vector2) Direct(ID2D1Image image)
    {
        Release();
        return (image, Vector2.Zero, Vector2.Zero);
    }

    void Release()
    {
        bitmap?.Dispose();
        bitmap = null;
    }

    public void Dispose() => Release();
}
