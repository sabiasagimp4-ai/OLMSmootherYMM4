// 全パス共通の定数と読み出し。C# 側 PassConstants（SmootherPasses.cs）と 1:1 で対応する。

#ifndef OLM_SMOOTHER_COMMON
#define OLM_SMOOTHER_COMMON

// 輪郭の端を探す最大距離 [px]。STRIDE の倍数にすること。SmootherPasses.cs の MaxSearch と一致させること。
#define MAX_SEARCH 64
// Reach が 1 回で調べる距離 [px]。Smooth はこの間隔で飛びながら辿る。SmootherPasses.cs の Stride と一致させること。
#define STRIDE 8

cbuffer Constants : register(b0)
{
    float4 Rect0;   // 入力 0 の有効範囲 (left, top, right, bottom)
    float4 Key;     // rgb = キーの色（ストレートアルファ）
    float4 Params;  // x = 同じ色とみなす差の上限 (0..1), yz = 出力を平行移動する量 [px]
};

Texture2D<float4> Input0 : register(t0);
SamplerState Sampler0 : register(s0);
Texture2D<float4> Input1 : register(t1);
SamplerState Sampler1 : register(s1);

// uv.zw は 1 画素ぶんのテクスチャ座標（d2d1effecthelpers.hlsli の D2DSampleInputAtOffset と同じ）。
// ループの中で使うので Sample ではなく SampleLevel で読む。
float4 Load0(float4 uv, float2 offset)
{
    return Input0.SampleLevel(Sampler0, uv.xy + uv.zw * offset, 0);
}

float4 Load1(float4 uv, float2 offset)
{
    return Input1.SampleLevel(Sampler1, uv.xy + uv.zw * offset, 0);
}

// 画像の端までに左・上 / 右・下へ進める画素数。外は D2D が何を返すか保証されないので使わない。
float2 RoomBefore(float2 pos) { return floor(pos - Rect0.xy); }
float2 RoomAfter(float2 pos) { return ceil(Rect0.zw - pos) - 1; }

#endif
