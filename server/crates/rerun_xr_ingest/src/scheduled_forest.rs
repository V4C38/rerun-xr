//! Source-clock-aware copy of the pinned Rerun transform forest.
//! Copyright Rerun Technologies AB; SPDX-License-Identifier: MIT OR Apache-2.0.
//! Origin: rerun da3164fcb09437b5b32375460a8626cd3f960ddd, re_tf/src/transform_forest.rs.
//! Original SHA256: 8688107bc6f73956ee07bf1a0a6fb6c49f065cb4f83f64490492d16efe375266
//! Modification: each cached direct edge queries its own source clock; graph traversal,
//! pinhole projection, implicit parents and affine composition retain the pinned algorithm.
//! Memory instrumentation/tracing removed; standard hash maps replace nohash maps.
//! The default canonical target follows pinned SpatialInformation CoordinateFrame root consensus; traversal is unchanged.
#![allow(dead_code)]
use std::collections::{HashMap as IntMap, HashSet as IntSet};

use re_chunk_store::{LatestAtQuery, MissingChunkReporter};
use re_entity_db::EntityDb;

use re_tf::FrameIdRegistry;
#[derive(Clone, Debug)]
struct ParentFromChildTransform {
    parent: TransformFrameIdHash,
    transform: glam::DAffine3,
}
use re_tf::{
    CachedTransformsForTimeline, ResolvedPinholeProjection, TransformFrameIdHash,
    TransformResolutionCache, image_view_coordinates,
};

/// Details on how to transform from a source to a target frame.
#[derive(Clone, Debug, PartialEq)]
pub struct TreeTransform {
    /// Root frame this transform belongs to.
    ///
    /// ⚠️ This is the root of the tree this transform belongs to,
    /// not necessarily what the transform transforms into.
    ///
    /// Implementation note:
    /// We could add target and maybe even source to this, but we want to keep this struct small'ish.
    /// On that note, it may be good to split this in the future, as most of the time we're only interested in the
    /// source->target affine transform.
    pub root: TransformFrameIdHash,

    /// The transform from this frame to the target's space.
    ///
    /// Include 3D-from-2D / 2D-from-3D pinhole transform if present.
    pub target_from_source: glam::DAffine3,
}

impl TreeTransform {
    fn new_root(root: TransformFrameIdHash) -> Self {
        Self {
            root,
            target_from_source: glam::DAffine3::IDENTITY,
        }
    }

    /// Multiplies the transform from the left by `target_from_reference`
    ///
    /// Or in other words:
    /// `reference_from_source = self`
    /// `target_from_source = target_from_reference * reference_from_source`
    fn left_multiply(&self, target_from_reference: glam::DAffine3) -> Self {
        let Self {
            root,
            target_from_source: reference_from_source,
        } = self;

        let target_from_source = target_from_reference * reference_from_source;

        Self {
            root: *root,
            target_from_source,
        }
    }
}

#[derive(Clone, Debug, thiserror::Error, PartialEq, Eq)]
pub enum TransformFromToError {
    #[error("No transform relationships about the target frame {0:?} are known")]
    UnknownTargetFrame(TransformFrameIdHash),

    #[error("No transform relationships about the source frame {0:?} are known")]
    UnknownSourceFrame(TransformFrameIdHash),

    #[error(
        "There's no path between {target:?} and {src:?}. The target's root is {target_root:?}, the source's root is {source_root:?}"
    )]
    NoPathBetweenFrames {
        target: TransformFrameIdHash,
        src: TransformFrameIdHash, // Can't name this `source` for some strange procmacro reasons
        target_root: TransformFrameIdHash,
        source_root: TransformFrameIdHash,
    },
}

impl TransformFromToError {
    fn no_path_between_target_and_source(target: &TargetInfo, source: &SourceInfo<'_>) -> Self {
        Self::NoPathBetweenFrames {
            target: target.id,
            src: source.id,
            target_root: target.root,
            source_root: source.root,
        }
    }
}

/// Private utility struct for working with a target frame.
struct TargetInfo {
    id: TransformFrameIdHash,
    root: TransformFrameIdHash,
    target_from_root: glam::DAffine3,
}

/// Private utility struct for working with a source frame.
struct SourceInfo<'a> {
    id: TransformFrameIdHash,
    root: TransformFrameIdHash,
    root_from_source: &'a TreeTransform,
}

/// Properties of a pinhole transform tree root.
///
/// Each pinhole forms its own subtree which may be embedded into a 3D space.
/// Everything at and below the pinhole tree root is considered to be 2D,
/// everything above is considered to be 3D.
#[derive(Clone, Debug, PartialEq)]
pub struct PinholeTreeRoot {
    /// The tree root of the parent of this pinhole.
    pub parent_tree_root: TransformFrameIdHash,

    /// Pinhole projection that defines how 2D objects are transformed in this space.
    pub pinhole_projection: ResolvedPinholeProjection,

    /// Transforms the 2D subtree into its parent 3D space.
    ///
    /// Keep in mind that even if you're in a 3D target space, this may not be the final 3D transform
    /// of the pinhole since the target may be a child for the pinhole's parent tree root.
    /// (i.e. your target space may not be the root of the 3D tree!)
    pub parent_root_from_pinhole_root: glam::DAffine3,
}

/// Properties of a transform root.
///
/// [`TransformForest`] tries to identify all roots.
#[derive(Clone, Debug, PartialEq)]
pub enum TransformTreeRootInfo {
    /// Regular root without any extra meta information.
    TransformFrameRoot,

    /// The tree root is an entity path with a pinhole transformation,
    /// thus marking a 3D to 2D transition.
    Pinhole(PinholeTreeRoot),
}

/// Analyzes & propagates the transform graph of a recording at a given time & timeline.
///
/// Identifies different transform trees present in the recording and computes transforms relative to their roots,
/// such that arbitrary transforms within the tree can be resolved (relatively) quickly.
#[derive(Default, Clone)]
pub(crate) struct TransformForest {
    /// Are there any chunks missing from the chunk store,
    /// leading to an incomplete forest?
    missing_chunk_reporter: MissingChunkReporter,

    /// All known tree roots.
    roots: IntMap<TransformFrameIdHash, TransformTreeRootInfo>,

    /// All frames reachable from one of the tree roots.
    ///
    /// Roots are also contained, targeting themselves with identity.
    /// This simplifies lookups.
    root_from_frame: IntMap<TransformFrameIdHash, TreeTransform>,
    direct_sources: IntMap<TransformFrameIdHash, re_log_types::EntityPath>,
    direct_parents: IntMap<TransformFrameIdHash, TransformFrameIdHash>,
    canonical_target: Option<TransformFrameIdHash>,
    //
    // TODO(RR-2667): Store errors that occur during the graph walk
}

impl TransformForest {
    /// Computes a forest (several trees) of all transforms for a given point in time.
    pub fn new(
        entity_db: &EntityDb,
        transform_cache: &TransformResolutionCache,
        query: &LatestAtQuery,
    ) -> Self {
        let source_query =
            &|path: &re_log_types::EntityPath| crate::transform_clock::query_for(query, path);

        // Algorithm overview:
        //
        // We're using a dynamic programming approach that minimizes queries into the transform cache.
        //
        // 1) `walk_towards_parent`:
        // For a given unprocessed frame, we walk towards their parents until there's either no more connection or we hit a frame
        // that we already visited. As we walk, we collect all the encountered transforms into a "transform stack" and mark visited frames as processed.
        // 2) `add_stack_of_transforms`:
        // Then, apply this transform stack to the existing datastructures.
        // First, we figure out which root this stack belongs to, then we walk the stack backwards,
        // computing the respective transforms to the root as we go.
        //
        // Repeat steps 1) & 2) until we've processed all frames.

        let transforms = transform_cache.transforms_for_timeline(query.timeline());
        let frame_id_registry = transform_cache.frame_id_registry();
        let mut unprocessed_frames: IntSet<_> = frame_id_registry.iter_frame_id_hashes().collect();
        let mut transform_stack = Vec::new(); // Keep pushing & draining from the same vector as a simple performance optimization.

        let mut forest = Self::default();

        // Pop an arbitrary source frame from the list of unprocessed frames.
        while let Some(current_frame) = unprocessed_frames.iter().next().copied() {
            // Walk as long as we can until we hit something we already processed or end up in a dead end.
            walk_towards_parent(
                entity_db,
                &forest.missing_chunk_reporter,
                query,
                current_frame,
                &frame_id_registry,
                &transforms,
                source_query,
                &mut unprocessed_frames,
                &mut transform_stack,
            );

            // Process the stack we accumulated.
            debug_assert!(
                !transform_stack.is_empty(),
                "There should be at least one element in the transform stack since we know we had at least one unprocessed element to start with."
            );
            forest.add_stack_of_transforms(transform_cache, &mut transform_stack);
            debug_assert!(
                transform_stack.is_empty(),
                "Expected add_stack_of_transforms to consume an entire transform stack."
            );
        }

        forest.canonical_target = Some(crate::robotics::default_target_frame(
            entity_db, query, &forest,
        ));
        forest
    }

    /// Pinned SpatialInformation fallback for the canonical recording-wide world.
    pub fn default_target_frame(&self) -> TransformFrameIdHash {
        self.canonical_target.unwrap_or_else(|| {
            TransformFrameIdHash::from_entity_path(&re_log_types::EntityPath::root())
        })
    }

    /// CoordinateFrame alone registers a name, but cannot prove a recorded TF tree.
    pub fn has_recorded_transform_tree(&self, root: TransformFrameIdHash) -> bool {
        self.direct_sources.keys().any(|frame| {
            self.root_from_frame(*frame)
                .is_some_and(|info| info.root == root)
        })
    }

    /// Were there any chunks missing from the chunk store,
    /// leading to an incomplete forest?
    pub fn any_missing_chunks(&self) -> bool {
        self.missing_chunk_reporter.any_missing()
    }

    /// Adds a stack of transforms produced by [`walk_towards_parent`] to the forest.
    ///
    /// Each stack in the transform is a parent item of the item before it.
    fn add_stack_of_transforms(
        &mut self,
        cache: &TransformResolutionCache,
        transform_stack: &mut Vec<ParentChildTransforms>,
    ) {
        let Some(top_of_stack) = transform_stack.last() else {
            // Should never happen in regular operation.
            return;
        };

        // Figure out the root frame for this entire stack.
        let (mut root_frame, mut root_from_target) = if let Some(parent_frame) =
            top_of_stack.parent_frame
        {
            // We have a connection further up the stack. That means we must have stopped because we already know that target!
            if let Some(root_from_frame) = self.root_from_frame.get(&parent_frame) {
                // Yes, we can short-circuit to a known root!
                debug_assert!(
                    self.roots.contains_key(&root_from_frame.root),
                    "Known root must be registered as such"
                );
                (root_from_frame.root, root_from_frame.target_from_source)
            } else {
                // We didn't know the target. Must mean that the target is a new root!
                let previous_root = self.roots.insert(
                    parent_frame,
                    // There's apparently no information about this root, so it can't be a pinhole!
                    TransformTreeRootInfo::TransformFrameRoot,
                );
                debug_assert!(previous_root.is_none(), "Root was added already"); // TODO(RR-2667): Build out into cycle detection

                // That parent apparently won't show up in any transform stack (we didn't walk there because there was no information about it!)
                // So if we don't add this root now to our `root_from_frame` map, we'd never fill out the required self-reference!
                self.root_from_frame
                    .insert(parent_frame, TreeTransform::new_root(parent_frame));

                (parent_frame, glam::DAffine3::IDENTITY)
            }
        } else {
            // We're not pointing at a new root. So we ourselves must be a root!
            let previous_root = if let Some(pinhole_projection) = &top_of_stack.pinhole_projection {
                // We're a (lonely) pinhole with no 3D parent.
                // Usually pinholes are embedded into a 3D space, but this one doesn't have any more parents,
                // meaning that everything in this entire tree is 2D.
                let new_root_info = TransformTreeRootInfo::Pinhole(PinholeTreeRoot {
                    parent_tree_root: top_of_stack.child_frame,
                    pinhole_projection: pinhole_projection.clone(),
                    parent_root_from_pinhole_root: glam::DAffine3::IDENTITY,
                });
                self.roots.insert(top_of_stack.child_frame, new_root_info)
            } else {
                self.roots.insert(
                    top_of_stack.child_frame,
                    TransformTreeRootInfo::TransformFrameRoot,
                )
            };
            debug_assert!(previous_root.is_none(), "Root was added already"); // TODO(RR-2667): Build out into cycle detection

            (top_of_stack.child_frame, glam::DAffine3::IDENTITY)
        };

        // Walk the stack backwards, collecting transforms as we go.
        while let Some(transforms) = transform_stack.pop() {
            if let Some(source) = &transforms.source_entity {
                self.direct_sources
                    .insert(transforms.child_frame, source.clone());
            }
            if let Some(parent) = transforms.parent_frame {
                self.direct_parents.insert(transforms.child_frame, parent);
            }
            let mut root_from_current_frame = root_from_target
                * transforms
                    .parent_from_child
                    // Identity here means we're self-referencing. That's fine since we want roots to refer to themselves in our look-up table.
                    .map_or(glam::DAffine3::IDENTITY, |target_from_source| {
                        target_from_source.transform
                    });

            // Did we encounter a pinhole and need to create a new subspace?
            if let Some(pinhole_projection) = transforms.pinhole_projection {
                let new_root_info = TransformTreeRootInfo::Pinhole(PinholeTreeRoot {
                    parent_tree_root: root_frame,
                    pinhole_projection: pinhole_projection.clone(),
                    parent_root_from_pinhole_root: root_from_current_frame,
                });
                root_frame = transforms.child_frame;

                let previous_root = self.roots.insert(root_frame, new_root_info);
                debug_assert!(
                    previous_root.is_none(),
                    "Root was added already at {:?} as {previous_root:?}",
                    cache.frame_id_registry().lookup_frame_id(root_frame)
                ); // TODO(RR-2667): Build out into cycle detection

                root_from_current_frame = glam::DAffine3::IDENTITY;
            }

            let transform_root_from_current = TreeTransform {
                root: root_frame,
                target_from_source: root_from_current_frame,
            };

            let _previous_transform = self
                .root_from_frame
                .insert(transforms.child_frame, transform_root_from_current);

            // TODO(RR-2667): Build out into cycle detection
            #[cfg(debug_assertions)]
            {
                let frame_id_registry = cache.frame_id_registry();
                debug_assert!(
                    _previous_transform.is_none(),
                    "Root from frame relationship was added already for {:?}. Now targeting {:?}, previously {:?}",
                    frame_id_registry.lookup_frame_id(transforms.child_frame),
                    frame_id_registry.lookup_frame_id(root_frame),
                    _previous_transform.and_then(|f| frame_id_registry.lookup_frame_id(f.root))
                );
            }

            root_from_target = root_from_current_frame;
        }
    }
}

/// Starting from a `current_frame`, walks towards the parent and accumulates transforms into `transform_stack`.
/// Stops until not more connection is found or an already processed `frame_id` is hit.
#[allow(clippy::too_many_arguments)] // Preserve the pinned transform traversal signature.
fn walk_towards_parent(
    entity_db: &EntityDb,
    missing_chunk_reporter: &MissingChunkReporter,
    query: &LatestAtQuery,
    current_frame: TransformFrameIdHash,
    id_registry: &FrameIdRegistry,
    transforms: &CachedTransformsForTimeline,
    source_query: &dyn Fn(&re_log_types::EntityPath) -> LatestAtQuery,
    unprocessed_frames: &mut IntSet<TransformFrameIdHash>,
    transform_stack: &mut Vec<ParentChildTransforms>,
) {
    debug_assert!(
        transform_stack.is_empty(),
        "Didn't process the last transform stack fully."
    );

    let mut next_frame = Some(current_frame);
    while let Some(current_frame) = next_frame
        && unprocessed_frames.remove(&current_frame)
    {
        // We either already processed this frame, or we reached the end of our path if this source is not in the list of unprocessed frames.
        let transforms = transforms_at(
            entity_db,
            missing_chunk_reporter,
            current_frame,
            query,
            id_registry,
            transforms,
            source_query,
        );
        next_frame = transforms.parent_frame;

        // No matter whether there's a next frame or not, we push the transform information we got about this frame onto the stack
        // since we expect an entry for every source we process.
        transform_stack.push(transforms);
    }
}

/// If `frame` is an implicit transform frame and has a parent, return said parent.
fn implicit_transform_parent(
    frame: TransformFrameIdHash,
    id_registry: &FrameIdRegistry,
) -> Option<TransformFrameIdHash> {
    debug_assert!(
        &id_registry.lookup_frame_id(frame).is_some(),
        "Frame id hash {frame:?} is not known to the cache at all."
    );

    Some(TransformFrameIdHash::from_entity_path(
        &id_registry
            .lookup_frame_id(frame)?
            .as_entity_path()?
            .parent()?,
    ))
}

impl TransformForest {
    pub(crate) fn source_paths(
        &self,
        mut frame: TransformFrameIdHash,
    ) -> std::collections::BTreeSet<re_log_types::EntityPath> {
        let mut result = std::collections::BTreeSet::new();
        let mut seen: IntSet<TransformFrameIdHash> = IntSet::default();
        while seen.len() < 65536 && seen.insert(frame) {
            if let Some(path) = self.direct_sources.get(&frame) {
                result.insert(path.clone());
            }
            let Some(parent) = self.direct_parents.get(&frame) else {
                break;
            };
            frame = *parent;
        }
        result
    }
    /// An arbitrarily ordered iterator of all transform frame roots.
    pub fn transform_frame_roots(&self) -> impl Iterator<Item = TransformFrameIdHash> {
        self.roots
            .iter()
            .filter(|(_, info)| matches!(info, TransformTreeRootInfo::TransformFrameRoot))
            .map(|(id, _)| *id)
    }

    /// Returns the properties of the transform tree root at the given frame.
    ///
    /// If frame is not known as a transform tree root, returns [`None`].
    #[inline]
    pub fn root_info(&self, root_frame: TransformFrameIdHash) -> Option<&TransformTreeRootInfo> {
        self.roots.get(&root_frame)
    }

    /// Returns the properties of the pinhole tree root at the given frame if the frame's root is a pinhole tree root.
    #[inline]
    pub fn pinhole_tree_root_info(
        &self,
        root_frame: TransformFrameIdHash,
    ) -> Option<&PinholeTreeRoot> {
        if let TransformTreeRootInfo::Pinhole(pinhole_tree_root) = self.roots.get(&root_frame)? {
            Some(pinhole_tree_root)
        } else {
            None
        }
    }

    /// Returns the transform information of how to get from a given frame to its tree root.
    #[inline]
    pub fn root_from_frame(&self, frame: TransformFrameIdHash) -> Option<&TreeTransform> {
        self.root_from_frame.get(&frame)
    }

    /// Computes the transform from one frame to another if there is a path between them.
    ///
    /// This function computes all T, such that for each source `p_target = T * p_source`
    ///
    /// `target`: The frame into which to transform.
    /// `sources`: The frames from which to transform.
    ///
    /// If the target's root & sources are connected with a pinhole camera,
    /// we'll transform it according to the image plane distance.
    ///
    /// Returns an iterator of results, one for each source.
    /// If the target frame is not known at all, returns [`TransformFromToError::UnknownTargetFrame`] for every source.
    pub fn transform_from_to(
        &self,
        target: TransformFrameIdHash,
        sources: impl Iterator<Item = TransformFrameIdHash>,
        lookup_image_plane_distance: &dyn Fn(TransformFrameIdHash) -> f64,
    ) -> impl Iterator<
        Item = (
            TransformFrameIdHash,
            Result<TreeTransform, TransformFromToError>,
        ),
    > {
        // We're looking for a common root between source and target.
        // We start by looking up the target's tree root.

        let Some(root_from_target) = self.root_from_frame.get(&target) else {
            return itertools::Either::Left(sources.map(move |source| {
                (
                    source,
                    Err(TransformFromToError::UnknownTargetFrame(target)),
                )
            }));
        };

        // Invert `root_from_target` to get `target.from_root`.
        let target = {
            let TreeTransform {
                root: target_root,
                target_from_source: root_from_entity,
            } = &root_from_target;

            TargetInfo {
                id: target,
                root: *target_root,
                target_from_root: root_from_entity.inverse(),
            }
        };

        // Query type of target's root for later.
        let target_root_info = self.roots.get(&target.root);

        // Local cache for connecting pinhole spaces with their parent 3D space.
        let mut pinhole_tree_connector_cache = IntMap::default();

        itertools::Either::Right(sources.map(move |source| {
            let Some(root_from_source) = self.root_from_frame.get(&source) else {
                return (
                    source,
                    Err(TransformFromToError::UnknownSourceFrame(source)),
                );
            };

            let source = SourceInfo {
                id: source,
                root: root_from_source.root,
                root_from_source,
            };

            // Common case: both source & target share the same root.
            let result = if source.root == target.root {
                if source.root == target.id {
                    // Fast track for source's root being the target.
                    Ok(source.root_from_source.clone())
                } else {
                    // target_from_source = target_from_reference * root_from_source
                    Ok(root_from_source.left_multiply(target.target_from_root))
                }
            }
            // There might be a connection via a pinhole making this 3D in 2D.
            else if let Some(TransformTreeRootInfo::Pinhole(pinhole_tree_root)) = target_root_info
            {
                from_3d_source_to_2d_target(
                    &target,
                    &source,
                    pinhole_tree_root,
                    &mut pinhole_tree_connector_cache,
                )
            }
            // There might be a connection via a pinhole making this 2D in 3D.
            else if let Some(TransformTreeRootInfo::Pinhole(pinhole_tree_root)) =
                self.roots.get(&source.root)
            {
                from_2d_source_to_3d_target(
                    &target,
                    &source,
                    pinhole_tree_root,
                    lookup_image_plane_distance,
                    &mut pinhole_tree_connector_cache,
                )
            }
            // Disconnected, we can't transform into the target space.
            else {
                Err(TransformFromToError::no_path_between_target_and_source(
                    &target, &source,
                ))
            };

            (source.id, result)
        }))
    }
}

fn from_2d_source_to_3d_target(
    target: &TargetInfo,
    source: &SourceInfo<'_>,
    source_pinhole_tree_root: &PinholeTreeRoot,
    lookup_image_plane_distance: &dyn Fn(TransformFrameIdHash) -> f64,
    target_from_image_plane_cache: &mut IntMap<TransformFrameIdHash, glam::DAffine3>,
) -> Result<TreeTransform, TransformFromToError> {
    let PinholeTreeRoot {
        parent_tree_root,
        pinhole_projection,
        parent_root_from_pinhole_root: root_from_pinhole3d,
    } = source_pinhole_tree_root;

    // `root` here is the target's root!
    // We call the source's root `pinhole3d` to distinguish it.
    if *parent_tree_root != target.root {
        return Err(TransformFromToError::no_path_between_target_and_source(
            target, source,
        ));
    }

    // Rename for clarification:
    let image_plane_from_source = source.root_from_source;

    let target_from_image_plane = target_from_image_plane_cache
        .entry(source.root)
        .or_insert_with(|| {
            let pinhole_image_plane_distance = lookup_image_plane_distance(source.root);
            let pinhole3d_from_image_plane =
                pinhole3d_from_image_plane(pinhole_projection, pinhole_image_plane_distance);
            target.target_from_root * root_from_pinhole3d * pinhole3d_from_image_plane
        });

    // target_from_source = target_from_image_plane * image_plane_from_source
    Ok(image_plane_from_source.left_multiply(*target_from_image_plane))
}

fn from_3d_source_to_2d_target(
    target: &TargetInfo,
    source: &SourceInfo<'_>,
    target_pinhole_tree_root: &PinholeTreeRoot,
    target_from_source_root_cache: &mut IntMap<TransformFrameIdHash, glam::DAffine3>,
) -> Result<TreeTransform, TransformFromToError> {
    let PinholeTreeRoot {
        parent_tree_root,
        pinhole_projection,
        parent_root_from_pinhole_root: root_from_pinhole3d,
    } = target_pinhole_tree_root;

    // `root` here is the source's root!
    // We call the target's root `pinhole3d` to distinguish it.
    if *parent_tree_root != source.root {
        return Err(TransformFromToError::no_path_between_target_and_source(
            target, source,
        ));
    }

    // Rename for clarification:
    let target_from_image_plane = target.target_from_root;

    let target_from_root = target_from_source_root_cache
        .entry(source.root)
        .or_insert_with(|| {
            // TODO(#1025):
            // There's no meaningful image plane distance for 3D->2D views.
            let pinhole_image_plane_distance = 500.0;
            // Currently our 2D views require us to invert the `pinhole2d_image_plane_from_pinhole3d` matrix.
            // This builds a relationship between the 2D plane and the 3D world, when actually the 2D plane
            // should have infinite depth!
            // The inverse of this matrix *is* working for this, but quickly runs into precision issues.
            // See also `ui_2d.rs#setup_target_config`

            let pinhole3d_from_image_plane =
                pinhole3d_from_image_plane(pinhole_projection, pinhole_image_plane_distance);
            let image_plane_from_pinhole3d = pinhole3d_from_image_plane.inverse();
            let pinhole3d_from_root = root_from_pinhole3d.inverse();
            target_from_image_plane * image_plane_from_pinhole3d * pinhole3d_from_root
        });

    // target_from_source = target_from_root * root_from_source
    Ok(source.root_from_source.left_multiply(*target_from_root))
}

fn pinhole3d_from_image_plane(
    resolved_pinhole_projection: &ResolvedPinholeProjection,
    pinhole_image_plane_distance: f64,
) -> glam::DAffine3 {
    let image_from_camera = resolved_pinhole_projection.image_from_camera;
    let view_coordinates = resolved_pinhole_projection.view_coordinates;

    // Everything under a pinhole camera is a 2D projection, thus doesn't actually have a proper 3D representation.
    // Our visualization interprets this as looking at a 2D image plane from a single point (the pinhole).

    // Center the image plane and move it along z, scaling the further the image plane is.
    let focal_length = image_from_camera.focal_length_in_pixels();
    let focal_length = glam::dvec2(focal_length.x() as f64, focal_length.y() as f64);
    let scale = pinhole_image_plane_distance / focal_length;
    let translation = (glam::DVec2::from(-image_from_camera.principal_point()) * scale)
        .extend(pinhole_image_plane_distance);

    let image_plane3d_from_2d_content = glam::DAffine3::from_translation(translation)
            // We want to preserve any depth that might be on the pinhole image.
            // Use harmonic mean of x/y scale for those.
            * glam::DAffine3::from_scale(
                scale.extend(2.0 / (1.0 / scale.x + 1.0 / scale.y)),
            );

    // The pinhole's orientation convention determines how its image plane is oriented.
    // (see also `CamerasPart` where the frustum lines are set up)
    let obj_from_image_plane3d = glam::DMat3::from_cols_array(
        &view_coordinates
            .from_other(&image_view_coordinates())
            .to_cols_array()
            .map(|x| x as f64),
    );

    glam::DAffine3::from_mat3(obj_from_image_plane3d) * image_plane3d_from_2d_content

    // Above calculation is nice for a certain kind of visualizing a projected image plane,
    // but the image plane distance is arbitrary and there might be other, better visualizations!
}

struct ParentChildTransforms {
    source_entity: Option<re_log_types::EntityPath>,
    parent_frame: Option<TransformFrameIdHash>,
    child_frame: TransformFrameIdHash,
    parent_from_child: Option<ParentFromChildTransform>,
    pinhole_projection: Option<ResolvedPinholeProjection>,
}

fn transforms_at(
    entity_db: &EntityDb,
    missing_chunk_reporter: &MissingChunkReporter,
    child_frame: TransformFrameIdHash,
    query: &LatestAtQuery,
    id_registry: &FrameIdRegistry,
    transforms_for_timeline: &CachedTransformsForTimeline,
    source_query: &dyn Fn(&re_log_types::EntityPath) -> LatestAtQuery,
) -> ParentChildTransforms {
    let mut parent_from_child;
    let pinhole_projection;
    let mut source_entity = None;

    if let Some(source_transforms) = transforms_for_timeline.frame_transforms(child_frame) {
        let path = source_transforms.associated_entity_path(query.at());
        source_entity = Some(path.clone());
        let sampled_query = source_query(path);
        let query = &sampled_query;
        parent_from_child = source_transforms
            .latest_at_transform(entity_db, missing_chunk_reporter, query)
            .map(|value| ParentFromChildTransform {
                parent: value.parent,
                transform: value.transform,
            });
        pinhole_projection =
            source_transforms.latest_at_pinhole(entity_db, missing_chunk_reporter, query);
    } else {
        parent_from_child = None;
        pinhole_projection = None;
    }

    // Parent frame may be defined on either the pinhole projection or `parent_from_child`, or implicitly via entity derived transform frames.
    let parent_frame = if let Some(transform) = parent_from_child.as_ref() {
        // If there's a pinhole AND a regular transform, they need to have the same target.
        if let Some(pinhole_projection) = pinhole_projection.as_ref()
            && pinhole_projection.parent != transform.parent
        {
            let transform_frame = id_registry.lookup_frame_id(child_frame);
            let pinhole_parent_frame = id_registry.lookup_frame_id(pinhole_projection.parent);
            let transform_parent_frame = id_registry.lookup_frame_id(transform.parent);

            // If any of the frames ids can't be resolved to a string, we're in bigger trouble and can't show a useful error
            // as this implies that the registry is in an invalid state.
            if let Some(transform_frame) = transform_frame
                && let Some(pinhole_parent_frame) = pinhole_parent_frame
                && let Some(transform_parent_frame) = transform_parent_frame
            {
                eprintln!(
                    "The transform frame {transform_frame:?} is connected to {pinhole_parent_frame:?} via a pinhole but also connected to {transform_parent_frame:?} via a transform. Any frame is only ever allowed to have a single parent at any given time.",
                );
            } else {
                for frame in [
                    transform_frame,
                    pinhole_parent_frame,
                    transform_parent_frame,
                ] {
                    if frame.is_none() {
                        debug_assert!(
                            false,
                            "Couldn't resolve frame id for {frame:?} in the registry, even though it was present in the transforms for timeline.",
                        );
                    }
                }
            }
        }

        Some(transform.parent)
    } else if let Some(pinhole_projection) = pinhole_projection.as_ref() {
        // If there's no regular transform, maybe the Pinhole has a connection to offer.
        Some(pinhole_projection.parent)
    } else if let Some(parent) = implicit_transform_parent(child_frame, id_registry) {
        // Maybe there's an implicit connection that we have to fill in?
        // Implicit connections are identity connections!
        parent_from_child = Some(ParentFromChildTransform {
            parent,
            transform: glam::DAffine3::IDENTITY,
        });
        Some(parent)
    } else {
        None
    };

    ParentChildTransforms {
        source_entity,
        parent_frame,
        child_frame,
        parent_from_child,
        pinhole_projection,
    }
}
