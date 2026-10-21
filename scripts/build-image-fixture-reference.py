#!/usr/bin/env python3
"""Independent explicit display expectations for the synthetic image RRD.
The packed-format samples originate from original pinned WGSL, not this app.
This reference supplements authentic Go2/TUM acceptance; it is not a real demo.
"""
import json
from pathlib import Path

repository = Path(__file__).resolve().parent.parent
folder = repository / "tests/fixtures/image-formats"
packed = json.loads((folder / "pinned-pixel-formats.json").read_text())
cases = []
models = [("L", [64, 64, 64, 255]), ("RGB", [16, 32, 64, 255]),
          ("RGBA", [16, 32, 64, 64]), ("BGR", [64, 32, 16, 255]),
          ("BGRA", [64, 32, 16, 64])]
for kind in ["U8", "I8", "U16", "I16", "U32", "I32", "U64", "I64", "F16", "F32", "F64"]:
    for model, rgba in models:
        cases.append(dict(path="/formats/numeric", timeline="frame", cursor=90+len(cases)*3,
                          datatype=kind, color_model=model, expected_rgba=rgba,
                          value_space="sRGB straight alpha", dimensions=[1, 1]))
for index, source in enumerate(packed["cases"]):
    rgba = []
    for channel, value in enumerate(source["rgba"]):
        value = min(1, max(0, value))
        if source["value_space"] == "linear" and channel % 4 != 3:
            value = value*12.92 if value <= .0031308 else 1.055*value**(1/2.4)-.055
        rgba.append(round(value*255))
    cases.append(dict(path="/packed/sample", timeline="frame", cursor=300+index*3,
                      pixel_format=source["format"], expected_rgba=rgba,
                      dimensions=[4, 4], value_space="sRGB straight alpha",
                      oracle="pinned-pixel-formats.json", original_value_space=source["value_space"]))
(folder / "fixture-cases.json").write_text(json.dumps(dict(
    synthetic=True, application="rerun_xr_complete_images", source="image_formats::fixture",
    raw_display_precision="Pinned GPU f32 narrowing; original integer datatype remains metadata",
    numeric_fixture_values="Integer channels16/32/64; floating channels divide by256",
    cases=cases, mixed_layers=dict(path="/camera/layers", cursors=[0,10,15,18,30],
        raster_archetypes=["Image", "EncodedImage", "SegmentationImage"],
        overlay_archetypes=["Points2D", "Boxes2D", "LineStrips2D", "Arrows2D", "Ellipses2D"],
        flat_raster_clear=15, descendant_points_clear=12, restore=18,
        segmentation_top_left=[0,0,0,0], segmentation_bottom_left=[255,0,0,128],
        segmentation_opacity=.5)), indent=2)+"\n")
