# Release qualification

Current release work is qualified by source-file and artifact hashes, because the user owns the next commit. No commit, push, release upload, registry publication or store submission is performed by this task.

Device qualification is owned by the user.

## Qualification evidence

Current local receipts are under `Development/Builds/release-qualification-current`. Historical host distribution receipts remain under `Builds/distribution-expanded-next`; they qualify their recorded source hashes, not the current tree.

## External release operations

Native Linux x86-64 and ARM64 qualification must run through the existing host-distribution workflow against the user-created commit. GitHub CLI is currently unauthenticated. macOS Developer ID signing and notarization require a signing identity; none is currently available. Store publication requires publisher identity, privacy/legal URLs and production signing. Never invent these inputs or label an unsigned local artifact notarized.

## Technical backlog

The transform forest retains upstream TODOs for reporting graph-walk errors/cycles and the 3D-to-2D image-plane convention. These are engineering limitations, not release acceptance requirements; changing projection semantics requires independent regression evidence.

## Branch reconciliation

All four side worktrees were clean. The six commits without exact cherry-pick equivalence have their implementation in main: end-of-playback intent reconciliation and public GPU examples; bounded TimelineCursor verification; offline archive preparation and budget checks; original viewer thumbnails/provenance; faithful bundled archives; and menu placement with user-placement preservation. Main subsequently evolved these implementations, including the deliberately revised 1.1 m menu distance and newer high-speed playback policy. No historical patch should be reapplied over them. Branch refs remain available as historical backups; no history was rewritten. The file-level audit is `branch-audit.json` in the evidence directory.

## Local results

The optimized macOS ARM64 release artifacts pass native, pip, Cargo and binstall clean-prefix installation, real sibling Audio worker decoding, authentication, original Go2 repeated/reverse replay and public-source equivalence. Native/source archives and wheels pass repeatability checks and include dependency/license inventories. Both repository and extracted-source packaging suites pass 12 tests. Rust passes 702 tests (22 ignored); managed/Python client checks, strict Clippy, formatting and local source-switching regressions pass.

Homebrew qualification is blocked: its sandbox rejects the isolated engine's build.rb on this machine. Both the original configuration and a narrowly scoped engine-read retry failed; the test-only edit was reverted. Four passing routes are not represented as a five-route pass. Logs and per-route receipts are retained.

Artifacts: `Builds/release-qualification-current/artifacts`; native executable: `Builds/release-qualification-current/installs/native/bin/rerun-xr-server`; overall receipt: `qualification.json`. The refreshed private store review is in `store-review`; its deterministic ZIP, integrity and private/key exclusion checks pass. Owner fields remain unset and publication remains rejected.
