using System.Numerics;
using Vortice.Direct2D1;
using YukkuriMovieMaker.Commons;
using YukkuriMovieMaker.Player.Video;

namespace OLMSmootherYMM4;

/// <summary>
/// 処理の構成（MLAA）
///
///   InputBitmap  入力を 1 回だけビットマップに描く（元からビットマップなら何もしない）
///   Key          カラーキー（オフのときは通さない）
///   Reach        隣との色の差から輪郭を出し、輪郭の端までの距離と段差の向きを求める
///   Smooth       Reach を辿って形を判定し、上下左右の色を混ぜる
/// </summary>
internal sealed class OLMSmootherProcessor : IVideoEffectProcessor
{
    readonly OLMSmootherEffect item;
    readonly InputBitmap inputBitmap;
    readonly Pass<KeyImpl> key;
    readonly Pass<ReachImpl> reach;
    readonly Pass<SmoothImpl> smooth;
    readonly ID2D1Image? keyOut, reachOut, smoothOut;
    readonly bool enabled;

    ID2D1Image? input;

    public OLMSmootherProcessor(IGraphicsDevicesAndContext devices, OLMSmootherEffect item)
    {
        this.item = item;
        inputBitmap = new(devices);
        key = new(devices);
        reach = new(devices);
        smooth = new(devices);

        // シェーダを読めない環境ではパススルーする
        enabled = key.IsEnabled && reach.IsEnabled && smooth.IsEnabled;
        if (!enabled)
            return;

        keyOut = key.Output;
        reachOut = reach.Output;
        smoothOut = smooth.Output;
        smooth.SetInput(1, reachOut, true);
    }

    public ID2D1Image Output => (enabled && input is not null ? smoothOut : input)
        ?? throw new InvalidOperationException("入力が未設定です。");

    public void SetInput(ID2D1Image? image)
    {
        input = image;
        if (!enabled)
            return;
        // 実際の入力は Update でつなぐ。前の入力をつかんだままにしないよう、ここで外しておく
        key.SetInput(0, null, true);
        SetColor(image);
    }

    public void ClearInput() => SetInput(null);

    void SetColor(ID2D1Image? color)
    {
        reach.SetInput(0, color, true);
        smooth.SetInput(0, color, true);
    }

    public DrawDescription Update(EffectDescription effectDescription)
    {
        if (!enabled || input is null)
            return effectDescription.DrawDescription;

        var frame = effectDescription.ItemPosition.Frame;
        var length = effectDescription.ItemDuration.Frame;
        var fps = effectDescription.FPS;

        var (color, origin, size) = inputBitmap.Render(input);

        // スムース範囲は 8bit の階調で指定する。+0.5 は 8bit 由来の値の丸め誤差を同じ色に含めるため。
        var range = Math.Clamp(item.SmoothRange.GetValue(frame, length, fps), 0d, 255d);
        var threshold = (float)((range + 0.5) / 255d);
        reach.Params = new Vector4(threshold, 0, 0, 0);
        smooth.Params = new Vector4(threshold, origin.X, origin.Y, 0);
        key.Bounds = reach.Bounds = smooth.Bounds = new Vector4(0, 0, size.X, size.Y);

        if (item.UseColorKey)
        {
            var k = item.KeyColor;
            key.Key = new Vector4(k.R / 255f, k.G / 255f, k.B / 255f, 1f);
            key.Params = new Vector4(threshold, 0, 0, 0);
            key.SetInput(0, color, true);
            color = keyOut!;
        }
        SetColor(color);

        return effectDescription.DrawDescription;
    }

    public void Dispose()
    {
        ClearInput();
        if (enabled)
            smooth.SetInput(1, null, true);
        smoothOut?.Dispose();
        reachOut?.Dispose();
        keyOut?.Dispose();
        smooth.Dispose();
        reach.Dispose();
        key.Dispose();
        inputBitmap.Dispose();
    }
}
