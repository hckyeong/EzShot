// 화면 영역·홀수 패딩·커서를 GPU에서 합성합니다.
Texture2D<float4> desktop : register(t0);
Texture2D<uint4> pointerImage : register(t1);
cbuffer Parameters : register(b0) {
    int4 crop;
    int4 pointerBounds;
    int4 mode;
};
// 정점 버퍼 없이 화면을 덮는 삼각형을 만듭니다.
float4 vertex(uint id : SV_VertexID) : SV_POSITION {
    float2 p = float2((id << 1) & 2, id & 2);
    return float4(p * float2(2, -2) + float2(-1, 1), 0, 1);
}
// 색상·단색·반전 커서를 원본 화면 위에 합성합니다.
float4 pixel(float4 position : SV_POSITION) : SV_TARGET {
    int2 local = int2(position.xy);
    if (any(local >= crop.zw)) return float4(0, 0, 0, 1);
    int2 sourcePosition = local + crop.xy;
    float3 bg = desktop.Load(int3(sourcePosition, 0)).rgb;
    int2 cursor = sourcePosition - pointerBounds.xy;
    if (mode.x != 0 && all(cursor >= 0) && all(cursor < pointerBounds.zw)) {
        uint4 p = pointerImage.Load(int3(cursor, 0));
        uint3 base = uint3(round(saturate(bg) * 255));
        if (mode.y == 1) bg = float3((base & p.xxx) ^ p.yyy) / 255.0;
        else if (mode.y == 4) bg = float3(p.a == 255 ? (base ^ p.rgb) : p.rgb) / 255.0;
        else bg = float3(p.rgb) / 255.0 * (p.a / 255.0) + bg * (1.0 - p.a / 255.0);
    }
    return float4(saturate(bg), 1);
}
