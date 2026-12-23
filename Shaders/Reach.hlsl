// 輪郭検出と、輪郭の端までの距離。各画素が「上隣との境界」と「左隣との境界」を受け持つ。
//
// 隣との色の差が Params.x を超える境界を輪郭とし、輪郭に沿って両側へ STRIDE 画素まで辿る。
//   r, g = 上の境界（横向きの輪郭）を 左, 右 へ辿った結果
//   b, a = 左の境界（縦向きの輪郭）を 上, 下 へ辿った結果
// 値は「端までの距離 + 16 × 端の段差の種類」を 255 で割ったもの。距離が STRIDE なら、まだ続いている。
//   種類: 0 = 段差なし（十字路・途切れ・画像の端）, 1 = この画素の側だけ, 2 = 隣の側だけ
// 輪郭でない境界は 0。「距離 0 で段差なし」と同じ値だが、どちらも混ぜる量が 0 なので区別は要らない。
#include "Common.hlsli"

// 差が Params.x 以下なら同じ色とみなす（スムース範囲）。グラデーションの段差を輪郭として拾わないため。
bool Differs(float4 a, float4 b)
{
    return any(abs(a - b) > Params.x);
}

// n = 隣の向き, dir = 辿る向き, c / cn = この画素と隣の色, room = 画像の端までに進める画素数
float Walk(float4 uv, float2 n, float2 dir, float4 c, float4 cn, float room)
{
    float result = STRIDE;
    [loop]
    for (float k = 0; k < STRIDE; k += 1)
    {
        if (k >= room)
        {
            result = k;
            break;
        }
        float4 a = Load0(uv, dir * (k + 1));
        float4 b = Load0(uv, dir * (k + 1) + n);
        bool own = Differs(c, a);
        bool other = Differs(cn, b);
        if (own || other || !Differs(a, b))
        {
            result = k + (own == other ? 0 : own ? 16 : 32);
            break;
        }
        c = a;
        cn = b;
    }
    return result;
}

float4 main(float4 pos : SV_POSITION, float4 posScene : SCENE_POSITION, float4 uv0 : TEXCOORD0) : SV_Target
{
    float2 before = RoomBefore(posScene.xy);
    float2 after = RoomAfter(posScene.xy);
    float4 c = Load0(uv0, 0);
    float4 u = Load0(uv0, float2(0, -1));
    float4 l = Load0(uv0, float2(-1, 0));

    // アイテムの矩形の縁は線画の輪郭ではないので、輪郭として扱わない（写真などの角が欠けないように）
    float4 result = 0;
    [branch]
    if (before.y > 0 && Differs(c, u))
    {
        result.r = Walk(uv0, float2(0, -1), float2(-1, 0), c, u, before.x);
        result.g = Walk(uv0, float2(0, -1), float2(1, 0), c, u, after.x);
    }
    [branch]
    if (before.x > 0 && Differs(c, l))
    {
        result.b = Walk(uv0, float2(-1, 0), float2(0, -1), c, l, before.y);
        result.a = Walk(uv0, float2(-1, 0), float2(0, 1), c, l, after.y);
    }
    return result / 255;
}
