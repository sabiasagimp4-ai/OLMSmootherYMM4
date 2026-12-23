// 形の判定と混合（MLAA）。入力 0 = 色, 入力 1 = Reach.hlsl の出力。
//
// 輪郭を 1 本の直線区間とみなし、両端の段差の中点を頂点として、区間の中央で境界線と交わる折れ線を
// 本来の輪郭とする（Z 字・U 字・L 字のどれもこの 1 つの規則で表せる）。
// 折れ線と境界線に挟まれた面積のうち、この画素の側にあるぶんだけ隣の色を混ぜる。
#include "Common.hlsli"

// 1 本の境界について、この画素が隣の色をもらう量。
//   at   = 境界を受け持つ画素（自分か、右か下の隣）の位置
//   t    = 輪郭に沿う向き。vertical なら縦
//   code = at の Reach の値
//   mine = この画素の側にある段差の種類
//
// 折れ線は中央で境界線と交わるので、この画素に効くのは近いほうの端だけ（ちょうど中央なら両方）。
// 近い端の段差がこちら側に無ければ、遠い端を調べずに 0 と決まる。
float Coverage(float4 uv, float2 at, float2 t, bool vertical, float2 code, float mine)
{
    code = round(code * 255);
    float2 type = floor(code / 16);
    float2 d = code - type * 16; // 両端までの距離
    bool2 open = d == STRIDE;    // まだ端に着いていない向き。毎回どちらも STRIDE ずつ進む

    [loop]
    while (any(open))
    {
        if ((!open.x && type.x != mine) || (!open.y && type.y != mine))
            return 0;
        float4 v0 = Load1(uv, at - t * d.x);
        float4 v1 = Load1(uv, at + t * d.y);
        float2 next = round((vertical ? float2(v0.b, v1.a) : float2(v0.r, v1.g)) * 255);
        float2 nextType = floor(next / 16);
        next -= nextType * 16;
        type = open ? nextType : type;
        d = open ? d + next : d;
        open = open && next == STRIDE && d < MAX_SEARCH;
    }

    bool2 corner = type == mine;
    float near = min(d.x, d.y);
    if (d.x == d.y)
        return 0.0625 * dot(corner ? 1.0 : 0.0, 1) / (near + 0.5); // 端ごとに半画素ぶんの小さな三角形
    if (!(d.x < d.y ? corner.x : corner.y))
        return 0;
    // 端で高さ 0.5、中央で 0 になる直線の、[near, near + 1] の面積
    return 0.5 - (near + 0.5) / (d.x + d.y + 1);
}

float4 main(float4 pos : SV_POSITION, float4 posScene : SCENE_POSITION, float4 uv0 : TEXCOORD0, float4 uv1 : TEXCOORD1) : SV_Target
{
    // 出力は入力を Params.yz だけ平行移動したもの。以降は入力の座標で考える
    float2 p = posScene.xy - Params.yz;
    uv0.xy -= uv0.zw * Params.yz;
    uv1.xy -= uv1.zw * Params.yz;

    float4 c = Load0(uv0, 0);
    float2 after = RoomAfter(p);
    float4 own = Load1(uv1, 0);
    float2 right = after.x > 0 ? Load1(uv1, float2(1, 0)).ba : 0;
    float2 below = after.y > 0 ? Load1(uv1, float2(0, 1)).rg : 0;
    [branch]
    if (!any(own) && !any(right) && !any(below))
        return c;

    float4 w = 0; // 左, 上, 右, 下からもらう量
    [branch]
    if (any(own.ba))
        w.x = Coverage(uv1, 0, float2(0, 1), true, own.ba, 1);
    [branch]
    if (any(own.rg))
        w.y = Coverage(uv1, 0, float2(1, 0), false, own.rg, 1);
    [branch]
    if (any(right))
        w.z = Coverage(uv1, float2(1, 0), float2(0, 1), true, right, 2);
    [branch]
    if (any(below))
        w.w = Coverage(uv1, float2(0, 1), float2(1, 0), false, below, 2);

    // 方向ごとに混ぜた色を、その量で加重平均する（MLAA の Neighborhood Blending と同じ。
    // 量の合計が 1 を超えても色がはみ出さない）。Σ w・lerp(c, 隣, w) / Σ w を整理した形。
    // 色はプリマルチプライドのまま混ぜるので、キーで抜いた背景との境目は半透明になる。
    float sum = dot(w, 1);
    if (sum < 1e-5)
        return c;
    float4 w2 = w * w;
    return c + (w2.x * (Load0(uv0, float2(-1, 0)) - c)
              + w2.y * (Load0(uv0, float2(0, -1)) - c)
              + w2.z * (Load0(uv0, float2(1, 0)) - c)
              + w2.w * (Load0(uv0, float2(0, 1)) - c)) / sum;
}
