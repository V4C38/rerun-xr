#!/usr/bin/env python3
"""Fail-closed audit of external seven-recording handoffs; never install/publish.

Required artifact roles: source, replay_manifest, replay_archive,
semantic_manifest, portable_knowledge, license_evidence. All paths are relative
regular files beneath each recording directory. Large original sources may be
hard-linked into that directory; external paths and symlinks are not admitted.
The replay archive requires separate native qualification, which this auditor
currently cannot establish. It therefore never claims build-ready content.
"""
import argparse
from contextlib import contextmanager
import hashlib
import json
from pathlib import Path
import re
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from assistant.semantic.package import VerifiedPackage, canonical
from assistant.semantic.bundle import SemanticStore
from assistant.semantic.mobile import recording_document, MAX_BYTES

REQUIRED = {'source','replay_manifest','replay_archive','semantic_manifest','portable_knowledge','license_evidence'}
RUNTIME = {'replay_archive','portable_knowledge','presentation','thumbnail','license_evidence'}
ROLES = REQUIRED | RUNTIME



@contextmanager
def verified_semantic_store(bundle, package):
    """Own resources even when upstream validation fails during construction."""
    store = SemanticStore.__new__(SemanticStore)
    try:
        SemanticStore.__init__(store, bundle, package)
        yield store
    finally:
        database = getattr(store, 'db', None)
        if database is not None:
            database.close()


def digest(p):
    h=hashlib.sha256()
    with Path(p).open('rb') as stream:
        for b in iter(lambda:stream.read(1024*1024),b''):h.update(b)
    return h.hexdigest()


def load(path, maximum=MAX_BYTES):
    if path.stat().st_size > maximum:raise ValueError('JSON exceeds admitted limit')
    def pairs(items):
        out={}
        for k,v in items:
            if k in out:raise ValueError('Duplicate JSON member')
            out[k]=v
        return out
    return json.loads(path.read_bytes(),object_pairs_hook=pairs,parse_constant=lambda _:(_ for _ in ()).throw(ValueError('Nonfinite JSON')))


def safe_file(base, relative):
    if not isinstance(relative,str) or not relative or any(x in relative for x in ['\\',':','\x00']) or relative.startswith('/') or any(x in ('','.','..') for x in relative.split('/')):
        raise ValueError('Artifact escapes recording directory')
    p=base
    if p.is_symlink():raise ValueError('Symlink in artifact path')
    for part in relative.split('/'):
        p=p/part
        if p.is_symlink():raise ValueError('Symlink in artifact path')
    if not p.resolve().is_relative_to(base.resolve()):raise ValueError('Artifact escapes recording directory')
    if not p.is_file():raise ValueError('Missing artifact '+relative)
    return p


def audit_one(spec, root):
    result=dict(id=spec['id'],ready=False,blockers=[],complete_size_measurement=False)
    blockers=result['blockers'];base=root/spec['id']
    if not (base/'handoff.json').exists():
        blockers.append('No prepared handoff supplied');return result
    try:
        if root.is_symlink() or base.is_symlink():raise ValueError('Symlink in recording root')
        v=load(safe_file(base,'handoff.json'));result['supplied']=v
        if not isinstance(v,dict):raise ValueError('Handoff must be an object')
        for key in ['source_sha256','replay_manifest_sha256','semantic_revision']:
            if not isinstance(v.get(key),str) or not re.fullmatch('[0-9a-f]{64}',v[key]):blockers.append('Invalid '+key)
        if v.get('distribution_cleared') is not True:blockers.append('Distribution rights unresolved')
        if not isinstance(v.get('source_license'),str) or not v['source_license'].strip():blockers.append('Missing source license')
        artifacts=v.get('artifacts')
        if not isinstance(artifacts,list) or not 1<=len(artifacts)<=64:raise ValueError('Invalid artifact inventory')
        roles={};paths=set();total=0
        for a in artifacts:
            if not isinstance(a,dict) or a.get('role') not in ROLES:raise ValueError('Unknown/missing artifact role')
            p=safe_file(base,a.get('path'));rel=a['path']
            if rel in paths:raise ValueError('Duplicate artifact path')
            paths.add(rel)
            if type(a.get('bytes')) is not int or a['bytes']<0 or p.stat().st_size!=a['bytes'] or digest(p)!=a.get('sha256'):
                raise ValueError('Artifact binding mismatch '+rel)
            if a['role'] in REQUIRED and a['role'] in roles:raise ValueError('Duplicate required artifact role')
            roles[a['role']]=p
            if a['role'] in RUNTIME:total+=p.stat().st_size
        missing=REQUIRED-set(roles)
        if missing:raise ValueError('Missing required artifact roles: '+','.join(sorted(missing)))
        result['measured_bundle_bytes']=total;result['complete_size_measurement']=True
        if total>spec['budget_bytes']:blockers.append('Recording exceeds allocated budget')
        if roles['license_evidence'].stat().st_size==0:blockers.append('Empty license evidence')
        if digest(roles['source'])!=v.get('source_sha256'):blockers.append('Actual source hash differs')
        if roles['replay_manifest'].name!='manifest.json' or roles['semantic_manifest'].name!='manifest.json':raise ValueError('Manifest role must name actual manifest.json')
        package=VerifiedPackage(roles['replay_manifest'].parent)
        if package.identity!=v.get('replay_manifest_sha256') or package.source_sha!=v.get('source_sha256'):blockers.append('Replay source binding differs')
        if package.manifest.get('complete') is not True:blockers.append('Replay is incomplete')
        if len(package.files)>4096 or sum(x['length'] for x in package.files.values())>1024**3:blockers.append('Replay extraction limits exceeded')
        with verified_semantic_store(roles['semantic_manifest'].parent,package.root) as store:
            if store.identity!=v.get('semantic_revision'):blockers.append('Semantic identity differs')
            if not isinstance(v.get('capabilities'),dict) or not v['capabilities']:blockers.append('Missing capability inventory')
        raw=roles['portable_knowledge'].read_bytes()
        if len(raw)>MAX_BYTES:raise ValueError('Portable knowledge exceeds 16 MiB')
        portable=load(roles['portable_knowledge'])
        if portable.get('format')!='rerun-xr-local-recording/1':raise ValueError('Not an actual portable companion')
        expected=recording_document(roles['semantic_manifest'].parent,package.root)
        if raw!=canonical(expected):raise ValueError('Portable companion differs from actual compiler output')
        if portable.get('binding')!={'source_sha256':package.source_sha,'replay_manifest_sha256':package.identity,'store_id':package.store_id} or portable.get('semantic_revision')!=v.get('semantic_revision'):raise ValueError('Portable binding differs')
        labels=v.get('labels')
        if not isinstance(labels,list) or not labels:raise ValueError('No source-bound labels')
        for label in labels:
            if label.get('review')!='passed' or label.get('reference') not in portable.get('inspect',{}):raise ValueError('Unqualified or absent label reference')
            anchor=label.get('anchor',{});valid=label.get('validity',{})
            if not isinstance(anchor,dict) or anchor.get('space') not in ['image','recording_root']:raise ValueError('Invalid label anchor')
            if not any(t.get('name')==valid.get('timeline') and t.get('range')==[valid.get('start'),valid.get('end')] for t in package.timelines):raise ValueError('Label interval needs exact source timeline binding')
            # Target-specific geometric validation belongs to the presentation validator.
        blockers.append('Native replay archive and label-anchor qualification not implemented; readiness withheld')
    except Exception as error:  # malformed bundles/SQLite are data failures, not an audit-wide crash
        blockers.append(str(error))
    return result


def audit(recipe,root):
    root=Path(root);rows=[audit_one(spec,root) for spec in recipe['recordings']]
    total=recipe['baseline_apk_bytes']+sum(x.get('measured_bundle_bytes',0) for x in rows)
    return dict(schema=1,recordings=rows,ready=False,measured_baseline_plus_supplied_content_bytes=total,complete_size_measurement=all(x['complete_size_measurement'] for x in rows),within_hard_limit=total<recipe['hard_apk_limit_bytes'],hard_apk_limit_bytes=recipe['hard_apk_limit_bytes'],actual_apk_verified=False,old_content_retirement='pending_later_integration',application_modified=False)


def main():
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('--recipe',type=Path,default=Path(__file__).resolve().parents[1]/'preparation/selection-seven/selection.json');p.add_argument('--staging',type=Path,required=True);p.add_argument('--output',type=Path,required=True);a=p.parse_args()
    r=audit(load(a.recipe),a.staging);a.output.parent.mkdir(parents=True,exist_ok=True);a.output.write_text(json.dumps(r,indent=2)+'\n');print(json.dumps(r,indent=2))
if __name__=='__main__':main()
