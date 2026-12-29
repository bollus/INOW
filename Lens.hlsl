// Distance near the edge in device-independent pixels. The outer meniscus bends the
// diffused scene inward, independent of aspect ratio. Text stays on a separate plane.
sampler2D scene : register(s0);
float4 metrics : register(c0); // width, height, corner reach in x and y
float4 profile : register(c1); // cubic axes, bevel, inverse nominal radius
float4 main(float2 uv : TEXCOORD) : COLOR {
    float2 size = metrics.xy;
    float2 p = (uv - .5) * size;
    // Match CornerProfile's x^3 + y^3 = 1, switching to a quadratic
    // term only on the round axis of a capsule. Its gradient is the normal.
    float2 r = max(metrics.zw, .001);
    float2 q = max(1 + (abs(p) - .5 * size) / r, 0);
    float2 n = q * lerp(1, q, profile.xy);
    float inside = saturate(1 - dot(q, n));
    float2 grad = (2 + profile.xy) * n / r;
    float len = max(length(grad), .0001);
    float d = inside / (len + inside * profile.w);
    float2 normal = grad * sign(p) / len;
    float t = saturate(1 - d / profile.z);
    float u = t * t;
    float2 offset = normal * (u * profile.z * 1.65) / size;
    float4 sample = tex2D(scene, uv - offset);
    float gloss = abs(dot(normal,float2(.64,.77)));
    float gleam = gloss * gloss * saturate(1.0 - abs(d - 1.1) * .65);
    sample.rgb = sample.rgb * (1 - u * .057) + gleam * .115 + u * .009;
    return sample;
}
