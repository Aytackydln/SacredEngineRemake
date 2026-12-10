// #pragma hlsl profile ps_6_6
#pragma vertex vs_main
#pragma fragment ps_sdr

cbuffer ModelConstants : register(b0)
{
    row_major float4x4 world_view_projection;
    row_major float4x4 world;
    float4 model_color;
    float4 texture_flags; // x: texture mode, y: packed overlay animation, z: painter depth/mode, w: animation time scale
}

cbuffer SceneConstants : register(b1)
{
    float4 light_direction_and_specular_strength;
    float4 camera_position_and_shininess;
    float4 ambient_color_and_intensity;
    float4 light_color_and_diffuse_intensity;
    float4 hdr_display; // x: scene paper white, y: surface-light influence, z: particle RGB gain, w: unlit RGB gain
    float scene_elapsed_seconds;
}

Texture2D model_texture : register(t0);
Texture2D model_overlay_texture : register(t1);
Texture2D<float> surface_light_map : register(t2);
SamplerState model_sampler : register(s0);

static const float texture_mode_has_texture_threshold = 0.5f;
static const float hdr_texture_mode_has_texture_threshold = 0.15f;
static const float texture_mode_multitexture_fill_threshold = 2.5f;
static const float texture_animation_scroll_mode_threshold = 0.25f;
static const float texture_animation_radial_sweep_mode_threshold = 0.60f;
static const float texture_animation_black_key_threshold = 0.03f;
static const float texture_animation_black_key_scale = 12.0f;
static const float effect_alpha_cutoff = 0.015f;
static const float multitexture_fill_alpha_threshold = 0.85f;
static const float multitexture_fill_alpha_scale = 8.0f;
static const float multitexture_fill_red_threshold = 0.08f;
static const float multitexture_fill_red_scale = 8.0f;
static const float multitexture_fill_brightness_threshold = 0.20f;
static const float multitexture_fill_brightness_scale = 5.0f;

struct vs_input
{
    float3 position : POSITION;
    float3 normal : NORMAL;
    float2 tex_coord : TEXCOORD;
};

struct vs_output
{
    float4 position : SV_position;
    float2 tex_coord : TEXCOORD0;
    float3 world_position : TEXCOORD1;
    float3 normal : TEXCOORD2;
    float3 local_position : TEXCOORD3;
    nointerpolation float aura_distance : TEXCOORD4;
};

float3 safe_normalize(float3 value, float3 fallback)
{
    float length_squared = dot(value, value);
    return length_squared > 0.000001f ? value * rsqrt(length_squared) : fallback;
}

float surface_light_at(float2 pixel_position)
{
    return surface_light_map.Load(int3(int2(pixel_position), 0)) * hdr_display.y;
}

float3 model_surface_lighting(float2 pixel_position)
{
    float3 ambient = ambient_color_and_intensity.rgb * ambient_color_and_intensity.w;
    return min((ambient + surface_light_at(pixel_position)) *
        world_focus_light_scale(texture_flags.x, scene_elapsed_seconds), max(ambient, 1.0f));
}

float3 compose_sdr_model_lighting(float3 base_color, float3 surface_lighting, float3 diffuse, float3 specular)
{
    float3 lit_color = base_color * surface_lighting;
    lit_color += saturate(base_color * diffuse) * max(1.0f - lit_color, 0.0f);
    lit_color += saturate(specular) * max(1.0f - lit_color, 0.0f);
    return lit_color;
}

bool has_texture()
{
    return focused_texture_mode(texture_flags.x) > texture_mode_has_texture_threshold;
}

bool has_hdr_texture()
{
    return focused_texture_mode(texture_flags.x) > hdr_texture_mode_has_texture_threshold;
}

bool has_effect_overlay_texture()
{
    return focused_texture_mode(texture_flags.x) > texture_mode_multitexture_fill_threshold;
}

float texture_animation_value()
{
    return abs(texture_flags.y);
}

bool uses_scroll_black_key_animation()
{
    return frac(texture_animation_value()) > texture_animation_scroll_mode_threshold;
}

bool uses_radial_sweep_animation()
{
    return frac(texture_animation_value()) > texture_animation_radial_sweep_mode_threshold;
}

float2 animated_tex_coord(float2 tex_coord)
{
    if (texture_animation_value() >= native_item_transform_encoding_offset)
        return native_item_tex_coord(tex_coord, scene_elapsed_seconds, (uint)(texture_animation_value() - native_item_transform_encoding_offset));
    if (uses_scroll_black_key_animation())
    {
        float y = tex_coord.y + scene_elapsed_seconds * texture_flags.w;
        return float2(saturate(tex_coord.x), frac(y));
    }

    return tex_coord;
}

float4 sample_animated_overlay(float2 tex_coord)
{
    if (uses_radial_sweep_animation())
        return model_overlay_texture.Sample(model_sampler, tex_coord);

    float4 color = model_overlay_texture.Sample(model_sampler, animated_tex_coord(tex_coord));
    if (uses_scroll_black_key_animation())
    {
        float brightness = max(max(color.r, color.g), color.b);
        color.a *= saturate((brightness - texture_animation_black_key_threshold) * texture_animation_black_key_scale);
    }

    if (texture_animation_value() == native_item_transform_encoding_offset + 1.0f)
    {
        color.rgb = saturate(color.rgb + native_secondary_item_glow(
            tex_coord, scene_elapsed_seconds, model_color.w, model_sampler));
        color.a = 1.0f;
    }
    return color;
}

float4 spatial_sweep_effect(float4 effect_color, float3 local_position)
{
    float radial_progress = saturate(
        length(local_position.xz - model_color.xy) * model_color.z);
    float sweep_position = frac(scene_elapsed_seconds * texture_flags.w);
    float glow = 1.0f - smoothstep(0.07f, 0.19f, abs(radial_progress - sweep_position));
    float alpha = saturate(effect_color.a + glow * 0.38f);
    float3 color = saturate(effect_color.rgb * (1.0f + glow * 1.9f));
    return float4(color, alpha);
}

bool uses_dual_glow()
{
    return texture_animation_value() == native_item_transform_encoding_offset + 1.0f;
}

float4 compose_dual_glow(float3 lit_base, float base_alpha, float4 glow)
{
    return float4(lit_base * base_alpha + glow.rgb * (1.0f - base_alpha), 1.0f);
}

float4 visible_effect_color(float4 color)
{
    return float4(color.rgb * color.a, color.a);
}

float4 hdr_spatial_sweep_effect(float4 effect_color, float3 local_position)
{
    float4 color = visible_effect_color(spatial_sweep_effect(effect_color, local_position));
    return float4(color.rgb * hdr_display.w, color.a);
}

float4 hdr_premultiplied_effect_color(float4 color)
{
    float4 output = visible_effect_color(color);
    return float4(output.rgb * hdr_display.w, output.a);
}

float multitexture_fill_mask(float4 base_color)
{
    float red_dominance = base_color.r - max(base_color.g, base_color.b);
    float red_mask = saturate((red_dominance - multitexture_fill_red_threshold) * multitexture_fill_red_scale) *
        saturate((base_color.r - multitexture_fill_brightness_threshold) * multitexture_fill_brightness_scale);
    float alpha_mask = saturate((multitexture_fill_alpha_threshold - base_color.a) * multitexture_fill_alpha_scale);
    return saturate(max(red_mask, alpha_mask));
}

vs_output vs_main(vs_input input, uint instance_id : SV_InstanceID
#ifdef SACRED_SKINNING
    , uint vertex_id : SV_VertexID
#endif
)
{
#ifdef SACRED_SKINNING
    skin_vertex(vertex_id, input.position, input.normal, input.tex_coord);
#endif
    vs_output output;
    float4 world_position = mul(float4(input.position, 1.0f), world);
    float4 projected_position = mul(float4(input.position, 1.0f), world_view_projection);
    output.position = projected_position;
    if (texture_flags.z >= 1.0f)
    {
        const float local_depth_per_model_unit = 1.0f / (24.0f * 1.41421356237f * 4096.0f);
        float4 world_origin = mul(float4(0.0f, 0.0f, 0.0f, 1.0f), world);
        float local_depth = ((world_position.y - world_origin.y) -
                             (world_position.z - world_origin.z) * 0.25f) * local_depth_per_model_unit;
        output.position.z = output.position.w * saturate(texture_flags.z - 2.0f + local_depth);
    }
    else if (texture_flags.z >= 0.0f)
    {
        const float local_depth_scale = 0.08f;
        float4 projected_origin = mul(float4(0.0f, 0.0f, 0.0f, 1.0f), world_view_projection);
        float vertex_depth = projected_position.z / max(projected_position.w, 0.000001f);
        float origin_depth = projected_origin.z / max(projected_origin.w, 0.000001f);
        output.position.z = output.position.w * saturate(texture_flags.z + (vertex_depth - origin_depth) * local_depth_scale);
    }
    output.aura_distance = 0.0f;
    if (is_resistance_aura_shell(texture_flags.x))
    {
        // Match ModelShaderVariables.ResistanceAuraShellLayers. Draw from
        // the widest shell inward so the near-rim layers build up the glow.
        output.aura_distance = 1.0f - instance_id / 6.0f;
        float4 clip_normal = mul(float4(input.normal, 0.0f), world_view_projection);
        float2 offset = clip_normal.xy * rsqrt(max(dot(clip_normal.xy, clip_normal.xy), 0.000001f));
        float zoom = resistance_aura_zoom(texture_flags.x);
        output.position.xy += offset * (0.011f * output.aura_distance * zoom) * output.position.w;
        // Put the expanded layer behind the base model and keep the scene depth test.
        output.position.z += 0.00006f * output.position.w;
    }

    output.tex_coord = input.tex_coord;
    output.world_position = world_position.xyz;
    output.normal = safe_normalize(mul(float4(input.normal, 0.0f), world).xyz, float3(0.0f, 0.0f, 1.0f));
    output.local_position = input.position;
    return output;
}

float4 resistance_aura_shell(vs_output input)
{
    if (has_texture() && model_texture.Sample(model_sampler, input.tex_coord).a < 0.10f)
        discard;

    uint mask = ((uint)texture_flags.x >> 4) & 15;
    float3 color = resistance_colors(mask);
    color /= max(255.0f, max(color.r, max(color.g, color.b)));
    float3 view = safe_normalize(camera_position_and_shininess.xyz - input.world_position, input.normal);
    float3 normal = safe_normalize(input.normal, view);
    float edge = 1.0f - saturate(abs(dot(normal, view)));
    float falloff = 1.0f - smoothstep(0.0f, 1.0f, input.aura_distance);
    float zoom = resistance_aura_zoom(texture_flags.x);
    float alpha = (0.19f + 0.05f * sin(scene_elapsed_seconds * 3.2f)) * edge * falloff * zoom * zoom;
    return float4(color * alpha, alpha);
}

float4 ps_sdr(vs_output input) : SV_Target
{
    if (is_resistance_aura_shell(texture_flags.x))
        return resistance_aura_shell(input);
    float4 base_color = model_color;
    if (has_texture())
    {
        base_color = model_texture.Sample(model_sampler, input.tex_coord);
    }

    // "glow" effects should not be affected by light, immediately return
    if (base_color.a < effect_alpha_cutoff && !uses_dual_glow())
    {
        float4 effect_color = sample_animated_overlay(input.tex_coord);
        return uses_radial_sweep_animation()
            ? spatial_sweep_effect(effect_color, input.local_position)
            : visible_effect_color(effect_color);
    }

    float3 normal = safe_normalize(input.normal, float3(0.0f, 0.0f, 1.0f));
    float3 camera_position = camera_position_and_shininess.xyz;
    float3 view_vector = camera_position - input.world_position;
    float3 light_direction = safe_normalize(
        light_direction_and_specular_strength.xyz,
        float3(0.0f, -0.7071f, 0.7071f));
    float3 view_direction = safe_normalize(view_vector, float3(0.0f, -0.7071f, 0.7071f));

    float diffuse_amount = saturate(dot(normal, light_direction));
    float3 reflection_direction = reflect(-light_direction, normal);
    float specular_amount = diffuse_amount > 0.0f
        ? pow(saturate(dot(reflection_direction, view_direction)), max(camera_position_and_shininess.w, 1.0f))
        : 0.0f;

    float3 surface_lighting = model_surface_lighting(input.position.xy);
    float3 diffuse = light_color_and_diffuse_intensity.rgb * (diffuse_amount * light_color_and_diffuse_intensity.w);
    float specular_surface_light = max(surface_lighting.r, max(surface_lighting.g, surface_lighting.b));
    float3 specular = light_color_and_diffuse_intensity.rgb *
        (specular_amount * light_direction_and_specular_strength.w * specular_surface_light);
    float3 lit_color = compose_sdr_model_lighting(base_color.rgb, surface_lighting, diffuse, specular);

    lit_color += resistance_glow(texture_flags.x, scene_elapsed_seconds, input.tex_coord, model_sampler,
        camera_position_and_shininess.xyz - input.world_position, input.normal);
    if (uses_dual_glow())
        return compose_dual_glow(lit_color, base_color.a, sample_animated_overlay(input.tex_coord));
    return float4(lit_color * base_color.a, base_color.a);
}

float4 ps_hdr(vs_output input) : SV_Target
{
    if (is_resistance_aura_shell(texture_flags.x))
        return resistance_aura_shell(input);
    float4 base_color = model_color;
    if (has_hdr_texture())
        base_color = model_texture.Sample(model_sampler, input.tex_coord);

    float4 animated_overlay = sample_animated_overlay(input.tex_coord);
    // Glow effects are emissive and should not be affected by scene lighting.
    if (base_color.a < effect_alpha_cutoff && !uses_dual_glow())
    {
        return uses_radial_sweep_animation()
            ? hdr_spatial_sweep_effect(animated_overlay, input.local_position)
            : hdr_premultiplied_effect_color(animated_overlay);
    }

    animated_overlay.rgb *= hdr_display.w;

    float3 normal = safe_normalize(input.normal, float3(0.0f, 0.0f, 1.0f));
    float3 light_direction = safe_normalize(
        light_direction_and_specular_strength.xyz,
        float3(0.0f, -0.7071f, 0.7071f));
    float3 view_direction = safe_normalize(
        camera_position_and_shininess.xyz - input.world_position,
        float3(0.0f, -0.7071f, 0.7071f));
    float diffuse_amount = saturate(dot(normal, light_direction));
    float3 reflection_direction = reflect(-light_direction, normal);
    float specular_amount = diffuse_amount > 0.0f
        ? pow(saturate(dot(reflection_direction, view_direction)), max(camera_position_and_shininess.w, 1.0f))
        : 0.0f;

    float4 lerped = lerp(animated_overlay, base_color, base_color.a) * base_color.a;
    bool dual_glow = uses_dual_glow();
    if (dual_glow) lerped = float4(base_color.rgb, base_color.a);
    float3 ambient = model_surface_lighting(input.position.xy);
    float3 diffuse = light_color_and_diffuse_intensity.rgb *
        (diffuse_amount * max(light_color_and_diffuse_intensity.w, 0.0f));
    float specular_surface_light = max(ambient.r, max(ambient.g, ambient.b));
    float3 specular = light_color_and_diffuse_intensity.rgb *
        (specular_amount * max(light_direction_and_specular_strength.w, 0.0f) * specular_surface_light);
    float3 hdr = compose_sdr_model_lighting(lerped.rgb, ambient, diffuse, specular);
    hdr += resistance_glow(texture_flags.x, scene_elapsed_seconds, input.tex_coord, model_sampler,
        camera_position_and_shininess.xyz - input.world_position, input.normal);
    if (dual_glow)
        return compose_dual_glow(hdr, base_color.a, animated_overlay);
    return float4(hdr, base_color.a);
}
