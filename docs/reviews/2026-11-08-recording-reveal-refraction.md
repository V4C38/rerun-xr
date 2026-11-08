# Recording reveal and swoosh refraction — 8 November 2026

Opening recording panels snap to their resolved column pose while their reveal
animation runs. Snapping preserves the animation clock; it does not restart or
stall the appear animation. The layout rig also initializes its heading and
radius immediately before panel admission. Normal following resumes once a
panel is fully shown.

Recorded subject annotations now require a requested, ready, unheld workspace
outside source opening and main-menu suspension. They retain the last valid
anchor in workspace coordinates through buffering and missing calibration
frames; pending presentation work does not hide them. Go2 and ARKit playback
and seek regressions check visible labels, not merely component existence. Source disposal hides their graphics
immediately. Disabling a feature annotation also disables its world-space lines
and label canvas, rather than leaving the last rendered graphics in place.

The original five-layer colored swoosh volume retains its geometry, procedural
shape and opacity. A shared stroke-field include drives the matching refraction
underneath it. Refraction samples a complete scene copy, including transparent
recording panels, before narration is drawn. Refraction replaces sampled scene
RGBA rather than painting an opaque alpha mask, preserving passthrough alpha. A filtered mip chain supplies
stronger blur as stroke density increases, including the thin visible parts;
areas outside the stroke are unchanged. The refraction material explicitly
registers its seed and progress properties, matching the colored volume.

Narration uses reserved render layer 30. The URP feature draws its refraction,
original colored strokes and sharp UI after capturing the ordinary world. Its
scene texture and mip chain are managed by RenderGraph, including XR texture
array slices, and are needed only while narration backdrops are visible.

Following user review, the separate dark backing was removed. The remaining
shadow is a feathered falloff near the text with a 12% peak linear darkening.
The startup logo uses the same refraction volume, with synchronized animated
stroke progress; its LiDAR backdrop remains in the world pass behind it.
The shared purple accent is now RGB 198/164/255 across text, outlines, circles
and leaders. The silhouette shader default matches the theme.

The user requested fresh recordings before tests. Review captures use real Unity
rendering with scripted gestures; the paced playthrough retains startup and the
complete tutorial, briefly visits ARKit and omits the editor recovery Menu HUD.
No physical-headset verification or installation is part of this milestone.

Verification on the recorded runtime:

- The short playthrough was captured first (101.87 seconds), then the full
  walkthrough (196.5 seconds), before the software checks. Both include startup,
  tutorial and normal menu; the short playthrough also visits ARKit.
- Python, managed client/preferences/network/audio and Rust workspace unit tests
  passed. Rust reported 698 passed and 22 ignored across 14 targets.
- Portable replay and source-switching checks passed against the unchanged
  qualified native host.
- Production UI renders, panel/window controls, menu depth, layout, all three
  onboarding paths, MRI GPU/local replay and bundled Go2/ARKit/URDF checks passed.
  After the edit-mode lifecycle harness correction, the render suite was rerun.
  After moving isolated GPU fixtures away from narration's reserved layer 30,
  MRI and its original-example dependent were rerun; earlier valid suites were
  preserved. Android packaging is qualified separately with `--package-only`.
- Video frame metadata verifies persistent labels through pending presentation
  work: 455 matching short-capture frames and 203 full-capture frames. Selected
  screenshots and both encoded videos were inspected; both videos decoded fully.

Review media and detailed software receipts live directly in
`/Volumes/M2_EXT_1/Development/Review Data`. The final commit is bound to the
existing videos and qualified APK without recording after commit.
