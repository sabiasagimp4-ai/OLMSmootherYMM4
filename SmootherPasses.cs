using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using Vortice;
using Vortice.Direct2D1;
using YukkuriMovieMaker.Commons;
using YukkuriMovieMaker.Player.Video;

namespace OLMSmootherYMM4;

/// <summary>全パス共通の定数バッファ。Shaders/Common.hlsli の cbuffer と 1:1。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct PassConstants
{
    public Vector4 Rect0;
    public Vector4 Key;
    public Vector4 Params;
}

/// <summary>1 本のピクセルシェーダを包むエフェクト。定数は Params, Bounds, Key だけを外から渡す。</summary>
internal sealed class Pass<TImpl>(IGraphicsDevicesAndContext devices)
    : D2D1CustomShaderEffectBase(Create<TImpl>(devices))
    where TImpl : ID2D1EffectImpl, new()
{
    public Vector4 Params { set => SetValue(PassImpl.ParamsIndex, value); }

    /// <summary>入力のうち実際に絵がある範囲 (left, top, right, bottom)。0 なら入力の全体。</summary>
    public Vector4 Bounds { set => SetValue(PassImpl.BoundsIndex, value); }

    /// <summary>KeyImpl だけが持つ。</summary>
    public Vector4 Key { set => SetValue(PassImpl.KeyIndex, value); }
}

internal static class PassImpl
{
    public const int ParamsIndex = 0;
    public const int BoundsIndex = 1;
    public const int KeyIndex = 2;

    /// <summary>輪郭の端を探す最大距離 [px]。Shaders/Common.hlsli の MAX_SEARCH と一致させること。</summary>
    public const int MaxSearch = 64;

    /// <summary>Reach が 1 回で調べる距離 [px]。Shaders/Common.hlsli の STRIDE と一致させること。</summary>
    public const int Stride = 8;
}

/// <param name="margins">入力ごとの、近傍として読む距離 [px]</param>
internal abstract class PassImpl<T>(string shaderName, params int[] margins)
    : D2D1CustomShaderEffectImplBase<T>(LoadShader(shaderName))
    where T : PassImpl<T>
{
    // 入力範囲が届く前に描かれても真っ黒にならないよう、初期値は「どこでも範囲内」にしておく。
    static readonly Vector4 Unbounded = new(-1e9f, -1e9f, 1e9f, 1e9f);

    protected PassConstants constants = new() { Rect0 = Unbounded };

    protected Vector4 bounds;

    /// <summary>出力を入力から平行移動する量 [px]。</summary>
    protected virtual (int X, int Y) Offset => default;

    protected override void UpdateConstants() => drawInformation?.SetPixelShaderConstantBuffer(constants);

    public override void MapInputRectsToOutputRect(RawRect[] inputRects, RawRect[] inputOpaqueSubRects, out RawRect outputRect, out RawRect outputOpaqueSubRect)
    {
        // シェーダは入力の外の値を使わない。そのために入力の範囲をここで渡す。
        var r = bounds == Vector4.Zero ? inputRects[0] : new RawRect((int)bounds.X, (int)bounds.Y, (int)bounds.Z, (int)bounds.W);
        constants.Rect0 = ToVector(r);
        UpdateConstants();

        // 画像の縁は輪郭として扱わないので、どのパスも出力は入力と同じ大きさになる
        var (x, y) = Offset;
        outputRect = new RawRect(Shift(r.Left, x), Shift(r.Top, y), Shift(r.Right, x), Shift(r.Bottom, y));
        outputOpaqueSubRect = default;
    }

    public override void MapOutputRectToInputRects(RawRect outputRect, RawRect[] inputRects)
    {
        // 近傍として読む距離だけ広げる
        var (x, y) = Offset;
        for (var i = 0; i < inputRects.Length; i++)
        {
            var margin = margins[i];
            inputRects[i] = new RawRect(Shift(outputRect.Left, -x - margin), Shift(outputRect.Top, -y - margin), Shift(outputRect.Right, -x + margin), Shift(outputRect.Bottom, -y + margin));
        }
    }

    // 無限大の矩形でも桁あふれしないようにする
    static int Shift(int value, long delta) => (int)Math.Clamp(value + delta, int.MinValue / 2, int.MaxValue / 2);

    static Vector4 ToVector(RawRect r) => new(r.Left, r.Top, r.Right, r.Bottom);

    static byte[] LoadShader(string name)
    {
        using var stream = typeof(PassImpl).Assembly.GetManifestResourceStream($"OLMSmootherYMM4.{name}.cso")
            ?? throw new InvalidOperationException($"シェーダー リソースがありません: {name}");
        using var output = new MemoryStream();
        stream.CopyTo(output);
        return output.ToArray();
    }
}

// D2D のプロパティは具象クラスに宣言する。Vortice の登録は DeclaredProperties しか見ないので、
// 基底クラスに置いたプロパティは存在しない扱いになり SetValue が失敗する。

/// <summary>カラーキー。</summary>
[CustomEffect(1)]
internal sealed class KeyImpl() : PassImpl<KeyImpl>("Key", 0)
{
    [CustomEffectProperty(PropertyType.Vector4, PassImpl.ParamsIndex)]
    public Vector4 Params { get => constants.Params; set { constants.Params = value; UpdateConstants(); } }

    [CustomEffectProperty(PropertyType.Vector4, PassImpl.BoundsIndex)]
    public Vector4 Bounds { get => bounds; set => bounds = value; }

    [CustomEffectProperty(PropertyType.Vector4, PassImpl.KeyIndex)]
    public Vector4 Key { get => constants.Key; set { constants.Key = value; UpdateConstants(); } }
}

/// <summary>輪郭検出と、輪郭の端までの距離。上下左右を Stride 画素まで読む。</summary>
[CustomEffect(1)]
internal sealed class ReachImpl() : PassImpl<ReachImpl>("Reach", PassImpl.Stride)
{
    [CustomEffectProperty(PropertyType.Vector4, PassImpl.ParamsIndex)]
    public Vector4 Params { get => constants.Params; set { constants.Params = value; UpdateConstants(); } }

    [CustomEffectProperty(PropertyType.Vector4, PassImpl.BoundsIndex)]
    public Vector4 Bounds { get => bounds; set => bounds = value; }
}

/// <summary>形の判定と混合。色は隣だけ、Reach の結果は MaxSearch 画素先まで読む。Params.YZ だけ平行移動して出す。</summary>
[CustomEffect(2)]
internal sealed class SmoothImpl() : PassImpl<SmoothImpl>("Smooth", 1, PassImpl.MaxSearch + 1)
{
    protected override (int X, int Y) Offset => ((int)constants.Params.Y, (int)constants.Params.Z);

    [CustomEffectProperty(PropertyType.Vector4, PassImpl.ParamsIndex)]
    public Vector4 Params { get => constants.Params; set { constants.Params = value; UpdateConstants(); } }

    [CustomEffectProperty(PropertyType.Vector4, PassImpl.BoundsIndex)]
    public Vector4 Bounds { get => bounds; set => bounds = value; }
}
