#!/usr/bin/env python3
"""Recompile six genuine source specialists against the final integrated replay manifests."""
import argparse
import json
import os
from pathlib import Path
import sys

ROOT=Path(__file__).resolve().parents[1]
sys.path[:0]=[str(ROOT),str(ROOT/'scripts')]
from assistant.semantic.bundle import prepare_semantics,SemanticStore
from assistant.semantic.preparation_specialists import SpecialistRegistry
from assistant.semantic.mobile import export_recording
from assistant.semantic.package import digest
import selection_aist_semantics as aist
import selection_hocap_semantics as hocap
import selection_hongkong_semantics as hongkong
import selection_mast3r_semantics as mast3r
import selection_semantics as publisher

IDS=('go2-moving','aist','pandaset','hocap','openneuro-mri','mast3r-slam')

def prepare(builds,datasets,output,only=None):
    builds,datasets,output=map(Path,(builds,datasets,output));staged=builds/'selection-seven'
    package_root=output/'packages';semantic_root=output/'semantic';semantic_root.mkdir(parents=True,exist_ok=True)
    source={
      'go2-moving':datasets/'dimos/hongkong-late30.rrd',
      'aist':staged/'manipulation/aist/aist-cloth-folding-showcase.rrd',
      'pandaset':staged/'vision/pandaset/pandaset-001.rrd',
      'hocap':staged/'manipulation/hocap/hocap-annotated-rgb-only.rrd',
      'openneuro-mri':staged/'handoff/mri/source.rrd',
      'mast3r-slam':staged/'vision/mast3r/mast3r-native-layout.rrd'}
    rows=[]
    for identity in IDS:
        if only and identity!=only:continue
        package=package_root/identity;target=semantic_root/identity
        if not target.exists():
            if identity=='go2-moving':hongkong.prepare(source[identity],package,datasets/'dimos/hongkong-late30.provenance.json',staged/'dimos/hongkong-source-gate.json',target)
            elif identity=='aist':aist.prepare(source[identity],package,staged/'manipulation/aist/source/episode_23.hdf5',staged/'manipulation/aist/showcase-fidelity.json',staged/'manipulation/aist/enrichment/parent-review.json',staged/'manipulation/aist/enrichment/enrichment.json',target)
            elif identity=='pandaset':publisher.panda_prepare(source[identity],package/'manifest.json',staged/'vision/pandaset/preview/source-object-bindings.json',target)
            elif identity=='hocap':hocap.prepare(source[identity],package,staged/'manipulation/hocap/hocap-annotated-rgb-only.variant.json',staged/'manipulation/hocap/raw',staged/'manipulation/hocap/artifacts/subject_5-20231027_113202.tar',target)
            elif identity=='mast3r-slam':mast3r.prepare(source[identity],package,target)
            else:
                class StructuralMri:
                    name='structural_mri_names'
                    def prepare(self,context,input_artifact):
                        ref=context.entity_refs['/mri/t1']
                        for text in ['Structural MRI','Defaced T1 MRI','结构磁共振影像','磁共振']:
                            context.database.execute('INSERT OR IGNORE INTO aliases VALUES(?,?)',(ref,text))
                            context.database.execute('INSERT INTO search_index VALUES(?,?)',(ref,text))
                prepare_semantics(package,target,profile='generic',source_path=source[identity],allow_preview=True,specialist_registry=SpecialistRegistry((StructuralMri(),),revision='structural-mri-names/1'),specialist_inputs={'structural_mri_names':str(source[identity])})
        # Existing immutable output is reusable only with the exact new source/package binding.
        with SemanticStore(target,package) as store:
            if store.manifest['source_sha256']!=digest(source[identity]):raise ValueError('Stale source semantic output: '+identity)
        mobile=target.with_name(target.name+'.local.json')
        row=export_recording(target,package,mobile,replace=True)
        row.update(example_id=identity,semantic_bundle=str(target.relative_to(builds)),playback_package=str(package.relative_to(builds)))
        row.pop('resource',None)
        rows.append(row)
        print(identity,row['bytes'],'portable bytes',flush=True)
    if only:return rows
    recipe=dict(format='rerun-xr-bundled-local-inputs/1',recordings=rows)
    (ROOT/'assistant/semantic/bundled-local-inputs.json').write_text(json.dumps(recipe,ensure_ascii=False,indent=2)+'\n')
    return rows

def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--builds',type=Path,default=Path(os.environ.get('RERUN_XR_BUILDS','/Volumes/M2_EXT_1/Development/Builds')))
    parser.add_argument('--datasets',type=Path,default=Path('/Volumes/M2_EXT_1/Development/Datasets/selection-seven'))
    parser.add_argument('--output',type=Path)
    parser.add_argument('--only',choices=IDS)
    a=parser.parse_args();prepare(a.builds,a.datasets,a.output or a.builds/'selection-six-integration',a.only)
if __name__=='__main__':main()
