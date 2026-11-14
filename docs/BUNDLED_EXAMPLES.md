# Bundled offline recordings

The target catalogue contains six source-verified recordings: Hong Kong Go2,
AIST towel folding, PandaSet street sensors, HO-Cap hand–object interaction,
OpenNeuro structural MRI and MASt3R-SLAM reconstruction. Mid360 is absent because
the publisher's actual source object is unavailable. The former ARKitScenes,
URDF, apartment Go2 and full-face MRI are retired from this catalogue.

The immutable source preparation remains under `Builds/selection-seven/handoff`.
App-ready bounded-checkpoint derivatives, canonical RXBA archives and verification
receipts are under `Builds/selection-six-integration`. Recheckpointing compares
all original boundary/adjacent states, source-step index bytes and retained
resources. It preserves original source hashes, clocks, provider omissions and
`complete=false`. Source RRDs are never included in the APK.

Run these worktree-aware commands through the configured environment:

```sh
python3 scripts/integrate-selection.py prepare
python3 scripts/integrate-selection.py archive
python3 scripts/prepare-selection-knowledge.py
python3 scripts/integrate-selection.py materialize
python3 scripts/integrate-selection.py verify-apk --apk /absolute/path/to/build.apk
```

The native `prepare` step uses the shared release `rerun_xr_package` recheckpoint
example, which invokes the same current implementation as the desktop preparer.
It never changes the original prepared package. Semantic specialists regenerate
their actual companions after recheckpointing, against the final manifest hashes.
`prepare-bundled-examples.py` remains a compatibility entrypoint; its old four-source
fetch/re-export implementation has been retired.

The index is mirrored in Resources and StreamingAssets and includes six canonical
`<id>.rxba.zst` archive names. Each archive is independently round-trip checked
against every manifest member. The existing one-delta reconstruction limit,
1 GiB uncompressed content, 4096-file count, safe paths and 8 MiB zstd-window
bounds remain enforced. The decimal APK cap is **599,000,000 bytes**. Final size
is checked from the actual APK, including intros, narration and local knowledge.

## Independent bundled qualification

An incomplete generic export does not become complete through successful app
integration. The signed application index carries an independent runtime receipt
bound to source, playback manifest, archive, semantic revision and portable
companion hashes. Each software qualification check defaults to false until its
matching proof is supplied through `--runtime-proof`. Public release requires all
runtime checks and a separately reviewed, source-bound redistribution clearance.
Normal imported/downloaded incomplete packages retain their original restrictions.

Publisher notices and their exact source evidence are copied to StreamingAssets
under `RerunXRExamples/notices`, with a hash-bound `data-notices.json` catalogue.
The authored changes describe calibrated HO-Cap depth/cloud/hand/object derivations,
AIST's nominal clock, sampled PandaSet points, MRI f16 narrowing and the bounded
MASt3R reconstruction accurately. Data retains its own licence, separately from
MIT application code.

AIST, PandaSet, HO-Cap and MRI have identified source grants and retained notices.
Hong Kong and MASt3R recording-specific redistribution grants remain unresolved.
They can be exercised in local/editor development qualification, but the single
six-recording public-release gate remains closed until clearance is documented.
No automatic private/public catalogue split is generated.

## Presentation

Hong Kong opens its late, mature-map excerpt. PandaSet begins 0.2 seconds after
its initial camera-only prefix. AIST uses its explicitly derived nominal clock;
HO-Cap retains original frame indices with presentation cadence. MRI is static
navigation with three independent slices. MASt3R retains original frame indices
without inventing capture FPS or metric scale. True-size controls are offered
only for source-verified metric recordings. Spatial-fit bounds are derived into
the application index without modifying source manifests or semantic bindings.

Only the current six archive inventory is accepted in final APK verification;
obsolete replay archives are rejected rather than silently carried forward.

## Installed cache retirement

Once all six runtime qualifications are supplied, the catalogue enables a narrow
app-owned cache migration. It waits for the replacement scene to become ready,
then retires only superseded hash directories under known bundled IDs. A source
request/generation change aborts migration. Current catalogue/active identities,
unknown IDs, custom imports, linked paths and active package readers are retained.
Package roots stay leased through disposal until borrowed read/verification jobs
finish, preventing cache deletion beneath those jobs.

After replacement qualification, materializing into a checkout that previously
contained the old generated recordings must use `materialize --retire-obsolete`.
Install the new six-entry AssistantKnowledge registry/resources first. The flag
validates all six archives, thumbnails, knowledge bindings, credits, notices and
optional anchors before preflighting any deletion. It removes only the known
retired ARKitScenes/URDF/old-MRI archives and knowledge JSON/meta files, plus the
old generated Go2 ZIP alias. Custom files, imports, source datasets, builds and
tracked presentation assets are preserved. The default remains non-deleting.
Retirement records removed paths, logical bytes and actual filesystem free-space
before/after; concurrent build activity can affect the measured free-space delta.

Readable data credits are mirrored into `RerunXR/Examples/DataCredits` for the
runtime credits view. The mirror retains exact publisher text where supplied,
including the full PandaSet Dataset Terms, with source credits and a separate
accurate description of the application-derived presentation changes.
