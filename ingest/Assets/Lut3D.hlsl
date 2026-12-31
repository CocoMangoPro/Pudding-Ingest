// Pudding Ingest GPU 3D LUT Pixel Shader (ps_2_0)
// Texture layout: 8 x 5 tile atlas of 33x33x33 LUT slices, each padded with a 1px clamped gutter
// (35x35 per tile -> total 280x175). 8 columns allows exact IEEE-754 * 0.125 division in ps_2_0.
//
// Compile with D3DCompile(..., "main", "ps_2_0") -> Assets\Lut3D.ps

sampler2D input : register(s0);
sampler2D lutTex : register(s1);
float strength : register(c0);
float splitPos : register(c1);

float3 SampleSlice(float sliceIdx, float r, float g)
{
    float ty = floor((sliceIdx + 0.5) * 0.125);
    float tx = sliceIdx - ty * 8.0;
    float u = (tx * 35.0 + 1.5 + r * 32.0) / 280.0;
    float v = (ty * 35.0 + 1.5 + g * 32.0) / 175.0;
    return tex2D(lutTex, float2(u, v)).rgb;
}

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float4 src = tex2D(input, uv);
    float a = max(src.a, 0.0001);
    float3 c = saturate(src.rgb / a);

    float bScaled = c.b * 32.0;
    float s0 = floor(bScaled);
    float s1 = min(s0 + 1.0, 32.0);
    float fb = bScaled - s0;

    float3 col0 = SampleSlice(s0, c.r, c.g);
    float3 col1 = SampleSlice(s1, c.r, c.g);
    float3 lutRgb = lerp(col0, col1, fb);

    float3 outRgb = lerp(c, lutRgb, saturate(strength));
    if (splitPos > 0.001 && uv.x < splitPos)
    {
        outRgb = c;
    }
    return float4(outRgb * src.a, src.a);
}
