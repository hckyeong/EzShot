// 원본 ShareX 효과의 IntSlider·IntNumeric 선언을 보존한 정수 입력 규칙입니다.
// 원본: third_party/sharex-image-editor/Core/ImageEffects 및 EffectParameters.cs.
use serde_json::Value;

// 정수 슬라이더는 짝수 반올림하고 정수 입력란은 중간값을 0에서 먼 쪽으로 반올림합니다.
pub(super) fn normalize(id: &str, key: &str, value: &Value) -> Value {
    let Some(number) = value.as_f64() else {
        return value.clone();
    };
    let integer = match (id, key) {
        ("levels", "input_black" | "input_white" | "output_black" | "output_white")
        | ("posterize", "levels")
        | ("solarize", "threshold")
        | ("threshold", "value")
        | ("confetti", "count" | "min_size" | "max_size")
        | ("draw_image", "opacity")
        | ("fake_cursor", "count")
        | ("gradient_overlay", "angle")
        | ("snowflakes", "count" | "min_size" | "max_size")
        | ("anaglyph_3d", "separation_x" | "separation_y")
        | ("art_deco_border", "fan_rays")
        | ("ascii_art", "cell_size")
        | ("bevel", "size")
        | ("block_glitch", "block_count" | "min_block_width" | "max_block_width" | "min_block_height" | "max_block_height" | "max_displacement" | "channel_shift")
        | ("blur", "radius")
        | ("border", "size")
        | ("candy_cane_border", "border_width")
        | ("cartoon_sticker_cutout", "colorLevels" | "edgeThreshold" | "stickerBorder")
        | ("claymation_texture", "chunkSize")
        | ("color_depth", "bitsPerChannel")
        | ("color_halftone", "size")
        | ("color_splash", "hue" | "tolerance")
        | ("crimson_border", "size")
        | ("crosshatch", "lineSpacing" | "layerCount")
        | ("crt", "rgbShift")
        | ("crystalize_shards", "shardSize")
        | ("crystal_prism", "facetSize")
        | ("datamosh_smear", "block_size")
        | ("diamond_pixelate", "size")
        | ("dot_matrix", "cell_size")
        | ("dream_glow", "radius")
        | ("embroidery", "stitch_size" | "color_count")
        | ("fake_hair", "count")
        | ("film_grain", "amount")
        | ("film_strip_frame", "border_size")
        | ("frosted_glass_ice_edges", "edge_threshold")
        | ("frosted_glass", "radius")
        | ("gaussian_blur", "radius")
        | ("ghost_trail", "copies" | "offset_x" | "offset_y")
        | ("glare", "ray_count")
        | ("glitch_shift", "intensity" | "bands")
        | ("glow", "size" | "offset_x" | "offset_y")
        | ("golden_border", "size")
        | ("halftone", "cell_size")
        | ("hexagonal_pixelate", "size")
        | ("hologram_scan", "chroma_shift")
        | ("inner_shadow", "size")
        | ("jpeg_artifact", "block_size")
        | ("lens_blur", "radius")
        | ("liquid_glass", "chroma_shift")
        | ("luminance_contour_lines", "levels")
        | ("macos_window", "corner_radius" | "shadow_size" | "padding")
        | ("matrix_digital_rain", "cell_size" | "trail_length")
        | ("median_filter", "radius")
        | ("minecraft_grass", "block_size" | "grass_rows" | "dirt_rows" | "overlap")
        | ("miniature", "blur_radius")
        | ("mosaic_polygon", "cell_size")
        | ("motion_blur", "distance")
        | ("neon_edge_glow", "threshold")
        | ("oil_paint", "radius" | "levels")
        | ("outline", "size" | "padding")
        | ("palette_map", "levels")
        | ("pencil_sketch", "blur_radius")
        | ("perlin_noise", "octaves")
        | ("pixelate", "size")
        | ("pixel_sorting", "min_span_length" | "max_span_length")
        | ("pointillism", "dot_size")
        | ("polaroid_frame", "border_size" | "bottom_size" | "shadow_size")
        | ("radial_rainbow", "rotations")
        | ("reflection", "percentage" | "max_alpha" | "min_alpha" | "offset" | "skew_size")
        | ("rgb_split", "offset_red_x" | "offset_red_y" | "offset_green_x" | "offset_green_y" | "offset_blue_x" | "offset_blue_y")
        | ("scanline", "spacing")
        | ("shadow", "size")
        | ("sharpen", "strength")
        | ("slice", "min_height" | "max_height" | "min_shift" | "max_shift")
        | ("sobel_edge", "threshold")
        | ("spin_blur", "samples")
        | ("stained_glass", "tile_size")
        | ("stripe_overlay", "width" | "gap" | "angle")
        | ("surface_blur", "radius" | "threshold")
        | ("thermal_vision", "levels")
        | ("torn_edge", "depth" | "range")
        | ("triangle_pixelate", "size")
        | ("unsharp_mask", "threshold")
        | ("voronoi_mosaic", "cell_count")
        | ("watercolor_kuwahara", "radius")
        | ("wave_edge", "depth" | "range")
        | ("windows11_window", "corner_radius" | "shadow_size" | "padding")
        | ("wind_streaks", "length" | "threshold")
        | ("zoom_blur", "samples")
        | ("auto_crop_image", "tolerance")
        | ("fold_crease_warp", "fold_count")
        | ("kaleidoscope", "segments")
        | ("mirror_tiles", "columns" | "rows")
        | ("rounded_corners", "corner_radius")
        | ("tile_repeat", "columns" | "rows")
        | ("tile_shuffle", "columns" | "rows")
        | ("wave_distortion", "amplitude" | "wavelength") => number.round_ties_even(),
        ("draw_checkerboard", "size")
        | ("draw_image", "offset_x" | "offset_y" | "size_width" | "size_height")
        | ("draw_line", "start_x" | "start_y" | "end_x" | "end_y")
        | ("draw_particles", "image_count" | "random_size_min" | "random_size_max" | "random_angle_min" | "random_angle_max" | "random_opacity_min" | "random_opacity_max" | "no_overlap_offset")
        | ("draw_shape", "offset_x" | "offset_y" | "size_width" | "size_height")
        | ("draw_text", "offset_x" | "offset_y" | "angle" | "outline_size" | "shadow_offset_x" | "shadow_offset_y")
        | ("fake_cursor", "random_angle_min" | "random_angle_max")
        | ("text_watermark", "offset_x" | "offset_y" | "text_shadow_offset_x" | "text_shadow_offset_y" | "corner_radius" | "padding_left" | "padding_top" | "padding_right" | "padding_bottom" | "border_size")
        | ("art_deco_border", "border_size")
        | ("brick_wall_border", "border_size")
        | ("celtic_knot_border", "border_size")
        | ("chain_link_border", "border_size")
        | ("chrome_metallic_border", "border_size")
        | ("circuit_board_border", "border_size")
        | ("convolution_matrix", "x0y0" | "x1y0" | "x2y0" | "x0y1" | "x1y1" | "x2y1" | "x0y2" | "x1y2" | "x2y2" | "offset")
        | ("double_exposure", "offset_x" | "offset_y")
        | ("frost_ice_border", "border_size")
        | ("gradient_fade_border", "border_size")
        | ("inner_shadow", "offset_x" | "offset_y")
        | ("lava_molten_border", "border_size")
        | ("marble_border", "border_size")
        | ("mosaic_tile_border", "border_size")
        | ("neon_glow_border", "border_size")
        | ("ornate_scroll_border", "border_size")
        | ("rainbow_border", "border_size")
        | ("rope_border", "border_size")
        | ("shadow", "offset_x" | "offset_y")
        | ("stained_glass_border", "border_size")
        | ("starfield_border", "border_size")
        | ("watercolor_border", "border_size")
        | ("wooden_frame", "frame_width")
        | ("zigzag_border", "border_size")
        | ("crop_image", "x" | "y" | "width" | "height")
        | ("perspective_warp", "top_left_x" | "top_left_y" | "top_right_x" | "top_right_y" | "bottom_right_x" | "bottom_right_y" | "bottom_left_x" | "bottom_left_y")
        | ("resize_canvas", "top" | "right" | "bottom" | "left")
        | ("resize_image", "width" | "height") => number.round(),
        _ => return value.clone(),
    };
    Value::from(integer as i64)
}

#[cfg(test)]
mod tests {
    use super::normalize;
    use serde_json::json;

    // 정수 슬라이더의 실수 표현과 두 중간값 반올림을 이전 규칙으로 확인합니다.
    #[test]
    fn shadow_size_accepts_fractional_json() {
        assert_eq!(normalize("shadow", "size", &json!(8.0)), json!(8));
        assert_eq!(normalize("shadow", "size", &json!(8.5)), json!(8));
        assert_eq!(normalize("shadow", "size", &json!(9.5)), json!(10));
    }

    // 정수 입력란은 양수와 음수 중간값을 모두 원래 방향으로 반올림합니다.
    #[test]
    fn shadow_offset_preserves_numeric_rounding() {
        assert_eq!(normalize("shadow", "offset_x", &json!(8.5)), json!(9));
        assert_eq!(normalize("shadow", "offset_y", &json!(-8.5)), json!(-9));
    }

    // 실수 슬라이더와 문자열·불리언 값은 원래 값을 유지합니다.
    #[test]
    fn floating_and_non_numeric_options_stay_intact() {
        assert_eq!(normalize("shadow", "opacity", &json!(8.5)), json!(8.5));
        assert_eq!(normalize("remove_background", "edge_feather", &json!(2.5)), json!(2.5));
        assert_eq!(normalize("shadow", "auto_resize", &json!(true)), json!(true));
    }
}
