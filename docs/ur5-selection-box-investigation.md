# UR5e floating selection box

The UR5e replay contains registered depth and two image panels, with no authored
3D robot box. The candidate's runtime thumbnail therefore correctly has no box.
No camera-to-robot registration or replacement robot geometry was introduced.

This investigation records the pre-loading-derivative package below. The
[current delivery](EXAMPLE_LOADING.md) has a new replay manifest while preserving
source identity and the selection eligibility rule.

The investigated package manifest is
`2bff207210c35a978c04e75073de0bfbcf6c958aed5b1894662b3a9191ebc719`, bound to
source `2e6d40ac15c80e6ceb3ae78788f34df10ea159c5608669b9c08410bb90c60ec0`.
Reading checkpoint 16 on its `recording_time` timeline shows:

- `/world/cameras/side/depth`, entity 17 in view 0, is the actual depth geometry.
- `/world/cameras/side/rgb`, entity 18 in view 2, is the Workbench camera panel.
  It retains four original `image_plane` corners but has `plane_visible: false`.
- `/panels/wrist/rgb`, entity 0 in view 1, is another standalone image panel.

The floating wire box's producer was the application selection overlay.
`WorkspacePresenter.TryGetSourceBounds` includes retained `image_plane` corners;
`UpdatePresentation` previously passed these bounds to `SelectionBoundsRenderer`
for every selected source. That renderer draws twelve AABB edges through the
workspace's hero transform. Selecting the Workbench camera could consequently
show a world box for an image plane that was not rendered at all.

The presentation eligibility check now requires an actual 3D draw in the hero
view. A panel-only image keeps its panel selection feedback and source identity,
without an unrelated world box. Images with a visible world plane and actual
3D sources retain world selection boxes. The six-recording runtime regression
selects the authentic UR5e Workbench camera, verifies the retained hidden-plane
descriptor and checks that the real selection renderer stays hidden; it saves
`ur5-hanoi-camera-selected-no-world-box.png` for inspection.
