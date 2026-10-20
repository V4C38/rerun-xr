// Ported from pinned Rerun da3164fcb09437b5b32375460a8626cd3f960ddd.
// Sources: re_renderer/shader/colormap.wgsl and utils/srgb.wgsl.
// Rerun MIT OR Apache-2.0; upstream palette-specific notices retained below.
#ifndef RERUN_XR_PINNED_COLORMAPS
#define RERUN_XR_PINNED_COLORMAPS
// Converts a color from 0-1 sRGB to 0-1 linear
float3 linear_from_srgb(float3 srgb);
float4 linear_from_srgba_unmultiplied(float4 srgb_a);
float4 linear_from_srgba_premultiplied(float4 srgba_premultiplied);
float3 srgb_from_linear(float3 color_linear);
float4 srgba_from_linear(float4 srgb_a);
float4 colormap_srgba(uint which, float t_unsaturated);
float4 colormap_linear(uint which, float t);
float4 colormap_turbo_srgba(float t);
float4 colormap_viridis_srgba(float t);
float4 colormap_plasma_srgba(float t);
float4 colormap_magma_srgba(float t);
float4 colormap_inferno_srgba(float t);
float4 colormap_cyan_to_yellow_srgba(float t);
float4 colormap_spectral_srgba(float t);
float4 colormap_twilight_srgba(float t);
float4 colormap_rviz_map_srgba(float t);
float4 colormap_rviz_costmap_srgba(float t);
float4 colormap_costmap_srgba(float t);
float3 linear_from_srgb(float3 srgb) {
    const float3 cutoff = ceil(srgb - 0.04045);
    const float3 under = srgb / 12.92;
    const float3 over = pow((srgb + 0.055) / 1.055,  float3(2.4,2.4,2.4));
    return lerp(under, over, cutoff);
}

// Converts a color from 0-1 sRGB to 0-1 linear, assuming no alpha pre-multiplication.
// Returns a linear color *without* alpha pre-multiplication.
float4 linear_from_srgba_unmultiplied(float4 srgb_a) {
    return float4(linear_from_srgb(srgb_a.rgb), srgb_a.a);
}

// Converts a color from 0-1 sRGB to 0-1 linear, assuming pre-multiplied alpha.
// Returns a linear color with alpha pre-multiplication.
float4 linear_from_srgba_premultiplied(float4 srgba_premultiplied) {
    // Make sure we stay in the 0-1 range, otherwise successive operations may yield incorrect results.
    const float3 srgb_a = saturate(srgba_premultiplied.rgb / max(srgba_premultiplied.a, 1e-6));
    return float4(linear_from_srgb(srgb_a.rgb) * srgba_premultiplied.a, srgba_premultiplied.a);
}

// Converts a color from 0-1 linear to 0-1 sRGB
float3 srgb_from_linear(float3 color_linear) {
    const float3 selector = ceil(color_linear - 0.0031308);
    const float3 under = 12.92 * color_linear;
    const float3 over = 1.055 * pow(color_linear, float3(0.41666,0.41666,0.41666)) - 0.055;
    return lerp(under, over, selector);
}

// Converts a color from 0-1 sRGB to 0-1 linear, leaves alpha untouched
float4 srgba_from_linear(float4 srgb_a) {
    return float4(srgb_from_linear(srgb_a.rgb), srgb_a.a);
}


// NOTE: Keep in sync with `colormap.rs`!
static const uint COLORMAP_GRAYSCALE = 1u; // sRGB gradient = perceptually even
static const uint COLORMAP_INFERNO = 2u;
static const uint COLORMAP_MAGMA = 3u;
static const uint COLORMAP_PLASMA = 4u;
static const uint COLORMAP_TURBO = 5u;
static const uint COLORMAP_VIRIDIS = 6u;
static const uint COLORMAP_CYAN_TO_YELLOW = 7u;
static const uint COLORMAP_SPECTRAL = 8u;
static const uint COLORMAP_TWILIGHT = 9u;
static const uint COLORMAP_RVIZ_MAP = 10u;
static const uint COLORMAP_RVIZ_COSTMAP = 11u;
static const uint COLORMAP_COSTMAP = 12u;

/// Returns a gamma-space sRGBA in 0-1 range.
///
/// The input will be saturated to [0, 1] range.
float4 colormap_srgba(uint which, float t_unsaturated) {
    // Original pinned WGSL Metal oracle maps NaN normalization to palette origin.
    const float t = isnan(t_unsaturated) ? 0.0 : saturate(t_unsaturated);
    if (which == COLORMAP_GRAYSCALE) {
        // A linear gray gradient in sRGB gamma space is supposed to be perceptually even as-is!
        // Easy to get confused: A linear gradient in sRGB linear space is *not* perceptually even.
        return float4(float3(t,t,t), 1.0);
    } else if (which == COLORMAP_INFERNO) {
        return colormap_inferno_srgba(t);
    } else if (which == COLORMAP_MAGMA) {
        return colormap_magma_srgba(t);
    } else if (which == COLORMAP_PLASMA) {
        return colormap_plasma_srgba(t);
    } else if (which == COLORMAP_TURBO) {
        return colormap_turbo_srgba(t);
    } else if (which == COLORMAP_VIRIDIS) {
        return colormap_viridis_srgba(t);
    } else if (which == COLORMAP_CYAN_TO_YELLOW) {
        return colormap_cyan_to_yellow_srgba(t);
    } else if (which == COLORMAP_SPECTRAL) {
        return colormap_spectral_srgba(t);
    } else if (which == COLORMAP_TWILIGHT) {
        return colormap_twilight_srgba(t);
    } else if (which == COLORMAP_RVIZ_MAP) {
        return colormap_rviz_map_srgba(t);
    } else if (which == COLORMAP_RVIZ_COSTMAP) {
        return colormap_rviz_costmap_srgba(t);
    } else if (which == COLORMAP_COSTMAP) {
        return colormap_costmap_srgba(t);
    } else {
        return float4(1,0,1,1);
    }
}

/// Returns a linear-space RGBA in 0-1 range.
///
/// The input will be saturated to [0, 1] range.
float4 colormap_linear(uint which, float t) {
    const float4 color = colormap_srgba(which, t);
    return float4(linear_from_srgb(color.rgb), color.a);
}

// --- Turbo color map ---

// Polynomial approximation in GLSL for the Turbo colormap.
// Taken from https://gist.github.com/mikhailov-work/0d177465a8151eb6ede1768d51d476c7.
// Original LUT: https://gist.github.com/mikhailov-work/ee72ba4191942acecc03fe6da94fc73f.
//
// Copyright 2019 Google LLC.
// SPDX-License-Identifier: Apache-2.0
//
// Authors:
//   Colormap Design: Anton Mikhailov (mikhailov@google.com)
//   GLSL Approximation: Ruofei Du (ruofei@google.com)

/// Returns a gamma-space sRGBA in 0-1 range.
/// This is a polynomial approximation from Turbo color map, assuming `t` is
/// normalized (it will be saturated no matter what).
float4 colormap_turbo_srgba(float t) {
    const float4 r4 = float4(0.13572138, 4.61539260, -42.66032258, 132.13108234);
    const float4 g4 = float4(0.09140261, 2.19418839, 4.84296658, -14.18503333);
    const float4 b4 = float4(0.10667330, 12.64194608, -60.58204836, 110.36276771);
    const float2 r2 = float2(-152.94239396, 59.28637943);
    const float2 g2 = float2(4.27729857, 2.82956604);
    const float2 b2 = float2(-89.90310912, 27.34824973);

    const float4 v4 = float4(1.0, t, t * t, t * t * t);
    const float2 v2 = v4.zw * v4.z;

    return float4(float3(
        dot(v4, r4) + dot(v2, r2),
        dot(v4, g4) + dot(v2, g2),
        dot(v4, b4) + dot(v2, b2)
    ), 1.0);
}

// --- Matplotlib color maps ---

// Polynomials fitted to matplotlib colormaps, taken from https://www.shadertoy.com/view/WlfXRN.
//
// License CC0 (public domain)
//   https://creativecommons.org/share-your-work/public-domain/cc0/
//
// Similar to https://www.shadertoy.com/view/XtGGzG but with a couple small differences:
//  - use degree 6 instead of degree 5 polynomials
//  - use nested horner representation for polynomials
//  - polynomials were fitted to minimize maximum error (as opposed to least squares)
//
// Data fitted from https://github.com/BIDS/colormap/blob/bc549477db0c12b54a5928087552ad2cf274980f/colormaps.py (CC0).

/// Returns a gamma-space sRGBA in 0-1 range.
/// This is a polynomial approximation from Viridis color map, assuming `t` is
/// normalized (it will be saturated no matter what).
float4 colormap_viridis_srgba(float t) {
    const float3 c0 = float3(0.2777273272234177, 0.005407344544966578, 0.3340998053353061);
    const float3 c1 = float3(0.1050930431085774, 1.404613529898575, 1.384590162594685);
    const float3 c2 = float3(-0.3308618287255563, 0.214847559468213, 0.09509516302823659);
    const float3 c3 = float3(-4.634230498983486, -5.799100973351585, -19.33244095627987);
    const float3 c4 = float3(6.228269936347081, 14.17993336680509, 56.69055260068105);
    const float3 c5 = float3(4.776384997670288, -13.74514537774601, -65.35303263337234);
    const float3 c6 = float3(-5.435455855934631, 4.645852612178535, 26.3124352495832);
    return float4(c0 + t * (c1 + t * (c2 + t * (c3 + t * (c4 + t * (c5 + t * c6))))), 1.0);
}

/// Returns a gamma-space sRGBA in 0-1 range.
/// This is a polynomial approximation from Plasma color map, assuming `t` is
/// normalized (it will be saturated no matter what).
float4 colormap_plasma_srgba(float t) {
    const float3 c0 = float3(0.05873234392399702, 0.02333670892565664, 0.5433401826748754);
    const float3 c1 = float3(2.176514634195958, 0.2383834171260182, 0.7539604599784036);
    const float3 c2 = float3(-2.689460476458034, -7.455851135738909, 3.110799939717086);
    const float3 c3 = float3(6.130348345893603, 42.3461881477227, -28.51885465332158);
    const float3 c4 = float3(-11.10743619062271, -82.66631109428045, 60.13984767418263);
    const float3 c5 = float3(10.02306557647065, 71.41361770095349, -54.07218655560067);
    const float3 c6 = float3(-3.658713842777788, -22.93153465461149, 18.19190778539828);
    return float4(c0 + t * (c1 + t * (c2 + t * (c3 + t * (c4 + t * (c5 + t * c6))))), 1.0);
}

/// Returns a gamma-space sRGBA in 0-1 range.
/// This is a polynomial approximation from Magma color map, assuming `t` is
/// normalized (it will be saturated no matter what).
float4 colormap_magma_srgba(float t) {
    const float3 c0 = float3(-0.002136485053939582, -0.000749655052795221, -0.005386127855323933);
    const float3 c1 = float3(0.2516605407371642, 0.6775232436837668, 2.494026599312351);
    const float3 c2 = float3(8.353717279216625, -3.577719514958484, 0.3144679030132573);
    const float3 c3 = float3(-27.66873308576866, 14.26473078096533, -13.64921318813922);
    const float3 c4 = float3(52.17613981234068, -27.94360607168351, 12.94416944238394);
    const float3 c5 = float3(-50.76852536473588, 29.04658282127291, 4.23415299384598);
    const float3 c6 = float3(18.65570506591883, -11.48977351997711, -5.601961508734096);
    return float4(c0 + t * (c1 + t * (c2 + t * (c3 + t * (c4 + t * (c5 + t * c6))))), 1.0);
}

/// Returns a gamma-space sRGBA in 0-1 range.
/// This is a polynomial approximation from Inferno color map, assuming `t` is
/// normalized (it will be saturated no matter what).
float4 colormap_inferno_srgba(float t) {
    const float3 c0 = float3(0.0002189403691192265, 0.001651004631001012, -0.01948089843709184);
    const float3 c1 = float3(0.1065134194856116, 0.5639564367884091, 3.932712388889277);
    const float3 c2 = float3(11.60249308247187, -3.972853965665698, -15.9423941062914);
    const float3 c3 = float3(-41.70399613139459, 17.43639888205313, 44.35414519872813);
    const float3 c4 = float3(77.162935699427, -33.40235894210092, -81.80730925738993);
    const float3 c5 = float3(-71.31942824499214, 32.62606426397723, 73.20951985803202);
    const float3 c6 = float3(25.13112622477341, -12.24266895238567, -23.07032500287172);
    return float4(c0 + t * (c1 + t * (c2 + t * (c3 + t * (c4 + t * (c5 + t * c6))))), 1.0);
}

// --- rasmusgo's color maps ---

// Designed by Rasmus Brönnegård (rasmusgo) adapted from https://www.shadertoy.com/view/lfByRh.
//
// License CC0 (public domain)
//   https://creativecommons.org/share-your-work/public-domain/cc0/

/// Returns a gamma-space sRGBA in 0-1 range.
/// This is a perceptually uniform colormap which is robust to color blindness.
/// It is especially suited for visualizing signed values.
/// It interpolates from cyan to blue to dark gray to brass to yellow.
float4 colormap_cyan_to_yellow_srgba(float t) {
    const float u = t * 2. - 1.;
    return float4(saturate(float3(1. + 3. * u, (1. + 3. * u * u) , 1. - 3. * u) / 4.), 1.0);
}

/// Returns a gamma-space sRGBA in 0-1 range.
/// The input (`t`) must be in the 0-1 range.
/// This is a polynomial approximation from Spectral color map.
float4 colormap_spectral_srgba(float t) {
    const float3 c0 = float3(0.584384543712538, 0.006424432561482, 0.231061410304836);
    const float3 c1 = float3(3.768572852617221, 2.487082885717158, 2.821174312084977);
    const float3 c2 = float3(-16.262574054760623, -6.243215992229093, -37.292187460541960);
    const float3 c3 = float3(39.821464952234010, 39.932449794574126, 186.340471613899751);
    const float3 c4 = float3(-46.140976850412727, -99.423798167148249, -388.532539629914481);
    const float3 c5 = float3(12.716626092708825, 96.954180217298671, 360.627239851094203);
    const float3 c6 = float3(5.942343111972585, -33.440386037285862, -123.635206049211334);
    return float4(c0 + t * (c1 + t * (c2 + t * (c3 + t * (c4 + t * (c5 + t * c6))))), 1.0);
}

/// Returns a gamma-space sRGBA in 0-1 range.
/// The input (`t`) must be in the 0-1 range.
/// This is a polynomial approximation from Twilight color map.
/// This is a perceptually uniform cyclic colormap from Matplotlib.
/// It is useful for visualizing periodic or cyclic data such as phase angles or time of day.
/// It interpolates from light purple through blue to black, then through red back to light purple.
/// Data from https://github.com/matplotlib/matplotlib (matplotlib's twilight colormap).
float4 colormap_twilight_srgba(float t) {
    const float3 c0 = float3(0.99435322698120177, 0.85170793387210064, 0.93942033498486266);
    const float3 c1 = float3(-6.61774273956635106, -0.23133259259568750, -3.96704343424284378);
    const float3 c2 = float3(41.78124131041812461, -7.61851602599826982, 38.98566990464263426);
    const float3 c3 = float3(-158.29764239605322018, 3.73408709288658525, -170.02538195370874519);
    const float3 c4 = float3(301.70954078396789555, 25.04157831823896174, 319.73628266524258379);
    const float3 c5 = float3(-265.16454480601146315, -30.83148395246298179, -271.62226902484138691);
    // Adjusted c6 to ensure f(0) = f(1) for true cyclicity
    const float3 c6 = float3(86.58914784721200531, 9.90660484718943267, 86.89294583380010456);
    return float4(c0 + t * (c1 + t * (c2 + t * (c3 + t * (c4 + t * (c5 + t * c6))))), 1.0);
}

/// Reimplements the "Map" color palette from `RViz`.
///
/// An occupancy grid stores signed-char cell values that `RViz` interprets as:
/// - `0..=100`: occupancy probability in percent, mapped to grayscale (`0` free -> white, `100` occupied -> black).
/// - `101..=127`: illegal positive values, drawn bright green to flag bad data.
/// - `128..=254`: illegal values (a signed `-128..=-2` reinterpreted as `u8`), on a red -> yellow ramp.
/// - `255`: the legal `-1` value ("unknown"), drawn teal-gray.
///
/// `t` is the normalized cell value, i.e. `raw_value / 255`.
///
/// Reference: <https://github.com/ros-visualization/rviz/blob/26bbf0a1819253d7515c096a71f1f5cd58f88748/src/rviz/default_plugin/map_display.cpp#L285>
float4 colormap_rviz_map_srgba(float t) {
    const float value = floor((saturate(t) * 255.0) + 0.5);

    if (value <= 100.0) {
        // Occupancy probability: white (free) -> black (occupied).
        const float x = (255.0 - (value * 255.0) / 100.0) / 255.0;
        return float4(float3(x,x,x), 1.0);
    } else if (value < 128.0) {
        // 101..=127: illegal positive values.
        return float4(0.0, 1.0, 0.0, 1.0);
    } else if (value < 255.0) {
        // 128..=254: illegal (negative) values, on a red -> yellow ramp.
        const float x = ((255.0 * (value - 128.0)) / (254.0 - 128.0)) / 255.0;
        return float4(1.0, x, 0.0, 1.0);
    } else {
        // 255 == -1: unknown.
        return float4(112.0 / 255.0, 137.0 / 255.0, 134.0 / 255.0, 1.0);
    }
}

/// Reimplements the "Costmap" color palette from `RViz`.
///
/// A costmap stores signed-char cell values that `RViz` interprets as:
/// - `0`: free space (zero cost), drawn fully transparent.
/// - `1..=98`: increasing cost, on a blue (low) -> red (high) ramp.
/// - `99`: inscribed obstacle (the robot's footprint would collide), drawn cyan.
/// - `100`: lethal obstacle (definitely occupied), drawn magenta.
/// - `101..=127`: illegal positive values, drawn bright green to flag bad data.
/// - `128..=254`: illegal values (a signed `-128..=-2` reinterpreted as `u8`), on a red -> yellow ramp.
/// - `255`: the legal `-1` value ("unknown"), drawn teal-gray.
///
/// `t` is the normalized cell value, i.e. `raw_value / 255`.
///
/// Reference: <https://github.com/ros-visualization/rviz/blob/26bbf0a1819253d7515c096a71f1f5cd58f88748/src/rviz/default_plugin/map_display.cpp#L323>
float4 colormap_rviz_costmap_srgba(float t) {
    const float value = floor((saturate(t) * 255.0) + 0.5);

    if (value == 0.0) {
        // Free space (zero cost).
        return float4(0.0, 0.0, 0.0, 0.0);
    } else if (value < 99.0) {
        // 1..=98: cost ramp from blue (low) to red (high).
        const float x = (value * 255.0 / 100.0) / 255.0;
        return float4(x, 0.0, 1.0 - x, 1.0);
    } else if (value == 99.0) {
        // Inscribed obstacle.
        return float4(0.0, 1.0, 1.0, 1.0);
    } else if (value == 100.0) {
        // Lethal obstacle.
        return float4(1.0, 0.0, 1.0, 1.0);
    } else if (value < 128.0) {
        // 101..=127: illegal positive values.
        return float4(0.0, 1.0, 0.0, 1.0);
    } else if (value < 255.0) {
        // 128..=254: illegal (negative) values, on a red -> yellow ramp.
        const float x = ((255.0 * (value - 128.0)) / (254.0 - 128.0)) / 255.0;
        return float4(1.0, x, 0.0, 1.0);
    } else {
        // 255 == -1: unknown.
        return float4(112.0 / 255.0, 137.0 / 255.0, 134.0 / 255.0, 1.0);
    }
}

static const float3 RERUN_RED = float3(215.0, 47.0, 33.0) / 255.0; // #D72F21
static const float3 RERUN_BLUE = float3(24.0, 106.0, 221.0) / 255.0; // #186ADD
static const float3 RERUN_GREEN = float3(134.0, 217.0, 166.0) / 255.0; // #86D9A6
static const float3 RERUN_YELLOW = float3(246.0, 218.0, 117.0) / 255.0; // #F6DA75

/// Semantically equivalent to the `RViz` cost map but with a more pleasing color palette.
///
/// See `colormap_rviz_costmap_srgba` for the meaning of each value range.
///
/// We use selected colors from the Rerun gradient palette here, see also: https://rerun.io/media
float4 colormap_costmap_srgba(float t) {
    const float value = floor((saturate(t) * 255.0) + 0.5);

    // Values 101+ are illegal/unknown and rare in practice, but we still map them to match RViz semantics.
    if (value == 0.0) {
        return float4(0.0, 0.0, 0.0, 0.0); // free space (zero cost)
    } else if (value < 99.0) {
        return float4(lerp(RERUN_GREEN, RERUN_YELLOW, value / 98.0), 1.0); // 1-98: cost ramp
    } else if (value == 99.0) {
        return float4(RERUN_RED, 1.0); // inscribed obstacle
    } else if (value == 100.0) {
        return float4(RERUN_BLUE, 1.0); // lethal obstacle
    } else if (value < 128.0) {
        return float4(RERUN_GREEN, 1.0); // 101-127 (illegal positive)
    } else if (value < 255.0) {
        // 128-254 (illegal negative): red -> ramp yellow
        return float4(lerp(RERUN_RED, RERUN_YELLOW, (value - 128.0) / (254.0 - 128.0)), 1.0);
    } else {
        return float4(112.0 / 255.0, 137.0 / 255.0, 134.0 / 255.0, 1.0); // 255 == -1: teal-gray (unknown, matches RViz)
    }
}
#endif
