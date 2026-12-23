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
    const long MaxPixels = 8192L * 8192L;

    // OLM Smoother は 8bit の画像を前提にしたエフェクトなので、8bit で受ける
    static readonly BitmapProperties1 Properties = new(
        new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied), 96, 96, BitmapOptions.Target);

    ID2D1Bitmap1? bitmap;
    SizeI size;

    /// <summary>image を描いたビットマップと、その左上の位置を返す。ビットマップにできないときは image をそのまま返す。</summary>
    public (ID2D1Image Image, Vector2 Origin) Render(ID2D1Image image)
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

        var required = new SizeI((int)width, (int)height);
        if (bitmap is null || size != required)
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
        return (bitmap, origin);
    }

    (ID2D1Image, Vector2) Direct(ID2D1Image image)
    {
        Release();
        return (image, Vector2.Zero);
    }

    void Release()
    {
        bitmap?.Dispose();
        bitmap = null;
    }

    public void Dispose() => Release();
}
