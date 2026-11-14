#!/usr/bin/env python3
"""Recompile six genuine source specialists against the final integrated replay manifests."""
import argparse
import importlib
import json
import os
from pathlib import Path
import sys

ROOT=Path(__file__).resolve().parents[1]
sys.path[:0]=[str(ROOT),str(ROOT/'scripts')]
from assistant.semantic.bundle import prepare_semantics,SemanticStore
from assistant.semantic.preparation_specialists import SpecialistRegistry
from assistant.semantic.mobile import export_recording
from assistant.semantic.package import digest,VerifiedPackage

IDS=('go2-moving','ur5-hanoi','nuscenes','hocap','openneuro-mri','mast3r-slam')
INPUTS={
    'go2-moving':('selection_hongkong_semantics',('provenance','gate')),
    'ur5-hanoi':('selection_hanoi_semantics',('episode_root','provenance')),
    'nuscenes':('selection_nuscenes_semantics',('source_root','provenance')),
    'hocap':('selection_hocap_semantics',('variant','rawroot','archive')),
    'mast3r-slam':('selection_mast3r_semantics',()),
    'openneuro-mri':(None,()),
}

def source_recipe(path,builds,package_root,only=None):
    """Validate every requested source before starting any specialist mutation."""
    value=json.loads(Path(path).read_text())
    rows=value.get('recordings',[])
    if value.get('schema')!=1 or not isinstance(rows,list) or tuple(row.get('id') for row in rows)!=IDS:
        raise ValueError('Expected ordered six-recording semantic source recipe')
    result={}
    for row in rows:
        identity=row['id']
        if only and identity!=only:continue
        package=VerifiedPackage(package_root/identity)
        binding=dict(source_sha256=package.source_sha,replay_manifest_sha256=package.identity,store_id=package.store_id)
        if row.get('binding')!=binding:raise ValueError('Semantic source recipe binding differs: '+identity)
        def location(raw):
            if not isinstance(raw,str) or not raw:raise ValueError('Missing semantic source path: '+identity)
            path=Path(raw);path=path if path.is_absolute() else builds/path
            if path.is_symlink() or not path.exists():raise ValueError('Absent or linked semantic source input: '+str(path))
            return path
        source=location(row.get('source'))
        if not source.is_file() or digest(source)!=package.source_sha:raise ValueError('Semantic original source hash differs: '+identity)
        inputs=row.get('inputs',{})
        names=INPUTS[identity][1]
        if not isinstance(inputs,dict) or set(inputs)!=set(names):raise ValueError('Semantic specialist inputs differ: '+identity)
        result[identity]=(source,[location(inputs[name]) for name in names])
    return result

def prepare(builds,datasets,output,only=None,recipe=None,development=False):
    builds,datasets,output=map(Path,(builds,datasets,output))
    package_root=output/'packages';semantic_root=output/'semantic';semantic_root.mkdir(parents=True,exist_ok=True)
    sources=source_recipe(recipe or output/'semantic-sources.json',builds,package_root,only)
    qualification_path=output/'packages.json'
    qualifications={row['id']:row for row in json.loads(qualification_path.read_text())['recordings']} if qualification_path.is_file() else {}
    rows=[]
    for identity in IDS:
        if only and identity!=only:continue
        package=package_root/identity;target=semantic_root/identity;source,inputs=sources[identity]
        verified=VerifiedPackage(package);qualified=qualifications.get(identity,{})
        external_qualified=(qualified.get('manifest_sha256')==verified.identity and qualified.get('source_sha256')==verified.source_sha and qualified.get('source_reference_qualified') is True and qualified.get('package_equivalence_verified') is True)
        native_report=package/'metadata/report.json'
        originally_qualified=native_report.is_file() and json.loads(native_report.read_text()).get('reference_verified') is True
        if not development and not (external_qualified or originally_qualified):raise ValueError('Source reference qualification is pending; use explicit --development to stage knowledge: '+identity)
        if not target.exists():
            module=INPUTS[identity][0]
            if module:
                if identity=='hocap':importlib.import_module(module).prepare(source,package,*inputs,target,development=development,source_reference_qualified=external_qualified)
                else:importlib.import_module(module).prepare(source,package,*inputs,target)
            else:
                class StructuralMri:
                    name='structural_mri_names'
                    def prepare(self,context,input_artifact):
                        ref=context.entity_refs['/mri/t1']
                        for text in ['Structural MRI','Defaced T1 MRI','结构磁共振影像','磁共振']:
                            context.database.execute('INSERT OR IGNORE INTO aliases VALUES(?,?)',(ref,text))
                            context.database.execute('INSERT INTO search_index VALUES(?,?)',(ref,text))
                prepare_semantics(package,target,profile='generic',source_path=source,allow_preview=True,specialist_registry=SpecialistRegistry((StructuralMri(),),revision='structural-mri-names/1'),specialist_inputs={'structural_mri_names':str(source)})
        # Existing immutable output is reusable only with the exact new source/package binding.
        with SemanticStore(target,package) as store:
            if store.manifest['source_sha256']!=digest(source):raise ValueError('Stale source semantic output: '+identity)
            if identity=='go2-moving':
                capabilities={row['capability']:row['status'] for row in store.coverage()['capabilities']}
                if capabilities.get('camera_intrinsics')!='unavailable' or capabilities.get('camera_lidar_registration')!='unavailable' or capabilities.get('authored_camera_projection')!='available':raise ValueError('Stale Hong Kong camera presentation provenance; prepare a new semantic output')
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
    parser.add_argument('--recipe',type=Path,help='Source/package-bound semantic input recipe; defaults to OUTPUT/semantic-sources.json')
    parser.add_argument('--development',action='store_true',help='Compile source-bound observations before final native reference qualification; does not qualify the package')
    a=parser.parse_args();prepare(a.builds,a.datasets,a.output or a.builds/'recording-corrections',a.only,a.recipe,a.development)
if __name__=='__main__':main()
