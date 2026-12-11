bool is_resistance_aura_shell(float packed_mode)
{
    return (((uint)packed_mode >> 4) & (1u << 18)) != 0;
}

float resistance_aura_zoom(float packed_mode)
{
    return (((uint)packed_mode >> 8) & 255) / 255.0f;
}

float3 resistance_colors(uint mask)
{
    float3 color = 0.0f;
    if (mask & 1) color += float3(192, 192, 255);
    if (mask & 2) color += float3(255, 96, 64);
    if (mask & 4) color += float3(96, 64, 255);
    if (mask & 8) color += float3(64, 255, 64);
    return color;
}

// Gold 0x44B2C3..0x44B382 selects one FX_RESSKIN overlay per active element.
// The two scrolling samples and pulse rates follow 0x40D816..0x40D965.
float3 resistance_glow(float packed_mode, float elapsed_seconds, float2 uv, SamplerState glow_sampler, float3 view_direction, float3 surface_normal)
{
    uint glow = (uint)packed_mode >> 4;
    uint mask = glow & 15;
    if (mask == 0) return 0.0f;

    float3 color = resistance_colors(mask);

    if (glow & (1u << 19))
    {
        // Fresnel-style emission follows the geometric silhouette. Two falloffs
        // produce a narrow bright edge over a broader, pulsing colored rim.
        float3 normal = normalize(surface_normal);
        float3 view = normalize(view_direction);
        float edge = 1.0f - saturate(abs(dot(normal, view)));
        float pulse = 0.88f + 0.12f * sin(elapsed_seconds * 3.2f);
        float broad_rim = pow(edge, 2.0f) * 0.58f;
        float bright_rim = pow(edge, 7.0f) * 0.62f;
        float strongest = max(255.0f, max(color.r, max(color.g, color.b)));
        float zoom = resistance_aura_zoom(packed_mode);
        return (color / strongest) * (broad_rim + bright_rim) * pulse * zoom * zoom;
    }

    float ms = fmod(floor(elapsed_seconds * 1000.0f), 65536.0f);
    float2 offset = ms * float2(-0.000030517578125f, 0.00006103515625f);
    float first = 0.30f + 0.15f * sin(ms * 0.00153398083f);
    float second = 0.20f + 0.10f * sin(ms * 0.00076699042f);
    float3 textureLight = (first + second) * 0.35f;
    // WebGPU previews do not supply a resistance skin descriptor.
#ifndef SACRED_WEBGPU
    if (glow >> 4)
    {
        Texture2D<float4> skin = ResourceDescriptorHeap[(glow >> 4) - 1];
        textureLight = skin.Sample(glow_sampler, frac(uv + offset)).rgb * first +
                       skin.Sample(glow_sampler, frac(uv + offset.yx)).rgb * second;
    }
#endif
    return (color / 255.0f) * textureLight;
}


