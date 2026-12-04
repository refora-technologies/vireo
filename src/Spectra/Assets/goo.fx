// The liquid's hard edge: what the blur under it made soft is cut back where its cover passes 40%, so shapes that come
// close join with a neck, as water does. WPF hands colours over premultiplied.
sampler2D input : register(s0);

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float4 c = tex2D(input, uv);
    float a = saturate(c.a * 20 - 8);
    float3 rgb = c.rgb / max(c.a, 0.0001);
    return float4(rgb * a, a);
}
