"""Isolated optional CPU worker for the pinned official SynthSeg 1.0 model."""
import importlib
import os
from pathlib import Path
import sys


def main():
    if len(sys.argv) != 3:
        raise SystemExit("Expected MRI input directory and pinned SynthSeg source directory")
    root, source = map(Path, sys.argv[1:])
    import numpy as np
    # Upstream v1 predates NumPy 1.24's removal of builtin aliases. Restore only
    # their documented builtin meanings inside this isolated compatibility worker.
    np.int, np.float, np.bool, np.complex = int, float, bool, complex
    # Upstream imports standalone Keras 2. TensorFlow 2.16 offers that exact API
    # through its official tf_keras distribution. No upstream/model files change.
    import tf_keras
    sys.modules["keras"] = tf_keras
    for name in ("layers", "backend", "models", "activations", "initializers", "regularizers", "constraints", "utils"):
        sys.modules["keras." + name] = importlib.import_module("tf_keras." + name)
    sys.path.insert(0, str(source))
    from SynthSeg.predict import predict
    labels = source / "data/labels_classes_priors"
    predict(path_images=str(root / "source.nii.gz"),
            path_segmentations=str(root / "segmentation.nii.gz"),
            path_model=str(source / "models/synthseg_1.0.h5"),
            labels_segmentation=str(labels / "synthseg_segmentation_labels.npy"),
            names_segmentation=str(labels / "synthseg_segmentation_names.npy"),
            topology_classes=str(labels / "synthseg_topological_classes.npy"),
            n_neutral_labels=18, flip=False, verbose=True)


if __name__ == "__main__":
    main()
