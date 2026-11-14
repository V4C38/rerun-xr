#!/usr/bin/env python3
"""Materialize six immutable, source-verified recordings; never invent release qualification."""
from __future__ import annotations
import argparse, hashlib, importlib.util, itertools, json, math, os, shutil, struct, subprocess, sys, zipfile
from pathlib import Path
from decimal import Decimal

ROOT=Path(__file__).resolve().parents[1]
sys.path.insert(0,str(ROOT));sys.path.insert(0,str(ROOT/'scripts'))
from assistant.semantic.package import VerifiedPackage
from assistant.semantic.mobile import recording_document
from selection_mri import archive_prepared
from selection_panda import verify_archive
CHECKS=('archive_integrity','bounded_replay','providers','replay','rendering','source_switching','cancellation','assistant_binding')
IDS=('go2-moving','aist','pandaset','hocap','openneuro-mri','mast3r-slam')

def digest(path):
 with Path(path).open('rb') as s:return hashlib.file_digest(s,'sha256').hexdigest()
def read(path):return json.loads(Path(path).read_text())
def write(path,value):
 path=Path(path);path.parent.mkdir(parents=True,exist_ok=True);path.write_text(json.dumps(value,ensure_ascii=False,indent=2,allow_nan=False)+'\n')
def module(name,path):
 s=importlib.util.spec_from_file_location(name,path);m=importlib.util.module_from_spec(s);s.loader.exec_module(m);return m

def recipe(path):
 v=read(path)
 if v.get('schema')!=1 or tuple(r['id'] for r in v['recordings'])!=IDS:raise ValueError('Unexpected six-recording selection')
 if v.get('apk_limit_bytes')!=599000000:raise ValueError('Expected decimal 599000000-byte cap')
 return v

def bounded(package):
 m=module('bundled_legacy',ROOT/'scripts/prepare-bundled-examples.py')
 m.assert_bounded_replay(package,read(package/'manifest.json'))

def prepare(args):
 v=recipe(args.recipe);args.output.mkdir(parents=True,exist_ok=True);rows=[]
 prior=read(args.output/'packages.json') if (args.output/'packages.json').exists() else {}
 previous={r['id']:r for r in prior.get('recordings',[])}
 code_hash=digest(ROOT/'server/crates/rerun_xr_package/src/recheckpoint.rs')
 for row in v['recordings']:
  source=args.handoff/row['handoff']/'replay';original=VerifiedPackage(source)
  if original.identity!=row['source_manifest_sha256'] or original.source_sha!=row['source_sha256']:raise ValueError('Original handoff binding changed: '+row['id'])
  dest=args.output/'packages'/row['id'];dest.parent.mkdir(exist_ok=True)
  if dest.exists():
   proof=previous.get(row['id'],{})
   if prior.get('recheckpoint_source_sha256')!=code_hash or proof.get('native_recheckpoint_verified') is not True or proof.get('manifest_sha256')!=digest(dest/'manifest.json') or proof.get('source_manifest_sha256')!=original.identity:raise ValueError('Existing derivative lacks its exact native source-equivalence receipt; regenerate into a new output directory')
  else:
   if shutil.disk_usage(args.output).free<30*1024**3:raise ValueError('Restore 30 GiB free before recheckpointing')
   subprocess.run([str(args.recheckpoint),str(source),str(dest)],check=True)
  package=VerifiedPackage(dest);bounded(dest)
  if package.source_sha!=original.source_sha or package.manifest['complete']!=original.manifest['complete']:raise ValueError('Source/status changed')
  # All non-timeline bytes, including original queries and provenance, are unchanged.
  before={r['path']:(r['length'],r['sha256']) for r in original.manifest['files'] if not r['path'].startswith('timelines/')}
  after={r['path']:(r['length'],r['sha256']) for r in package.manifest['files'] if not r['path'].startswith('timelines/')}
  if before!=after:raise ValueError('Recheckpoint changed source resources or queries')
  rows.append(dict(id=row['id'],package=str(dest),source_package=str(source),source_sha256=package.source_sha,source_manifest_sha256=original.identity,manifest_sha256=package.identity,complete=package.manifest['complete'],native_recheckpoint_verified=True,bounded_replay=True))
 write(args.output/'packages.json',dict(schema=1,recheckpoint_binary_sha256=digest(args.recheckpoint),recheckpoint_source_sha256=digest(ROOT/'server/crates/rerun_xr_package/src/recheckpoint.rs'),recordings=rows))
 return rows

def archive(args):
 v=recipe(args.recipe);out=args.output/'archives';out.mkdir(parents=True,exist_ok=True);rows=[]
 for row in v['recordings']:
  p=args.output/'packages'/row['id'];VerifiedPackage(p);bounded(p);a=out/(row['id']+'.rxba.zst')
  if not a.exists():archive_prepared(p,a)
  proof=out/(row['id']+'-roundtrip.json');verify_archive(a,p,proof)
  rows.append(dict(id=row['id'],archive_file=a.name,archive_bytes=a.stat().st_size,archive_sha256=digest(a),manifest_sha256=digest(p/'manifest.json')))
 write(args.output/'archives.json',dict(schema=1,recordings=rows));return rows

def spatial_fit(package,source_sha):
 """Read original PNTS bounds/placements without touching immutable package bytes."""
 manifest=read(package/'manifest.json');files={f['id']:package/f['path'] for f in manifest['files']};blobs={};cache={};low=[math.inf]*3;high=[-math.inf]*3;count=0
 for page in read(package/'blobs/directory.json')['pages']:
  raw=files[page['file_id']].read_bytes()
  for off in range(32,len(raw),64):
   bid,fid,n,pos=struct.unpack_from('<QIIQ',raw,off);blobs[bid]=(fid,n,pos)
 for path in sorted((package/'timelines/0000').glob('state-*.pack')):
  raw=path.read_text();offset=0;decoder=json.JSONDecoder()
  while offset<len(raw):
   while offset<len(raw) and raw[offset].isspace():offset+=1
   if offset==len(raw):break
   state,offset=decoder.raw_decode(raw,offset)
   for entity in state.get('scene',{}).get('entities',state.get('replace_entities',[])):
    if entity['kind']!='points':continue
    par=entity['params'];matrix=par.get('root_from_geometry') or [1,0,0,0,1,0,0,0,1,0,0,0]
    for bid in entity['blob_ids']:
     if bid not in cache:
      fid,n,pos=blobs[bid]
      with files[fid].open('rb') as stream:stream.seek(pos);header=stream.read(48)
      cache[bid]=(struct.unpack_from('<3f',header,24),struct.unpack_from('<3f',header,36)) if header[:4]==b'PNTS' else None
     box=cache[bid]
     if box is None:continue
     for xyz in itertools.product(*[(box[0][axis],box[1][axis]) for axis in range(3)]):
      for axis in range(3):
       val=sum(xyz[j]*matrix[j*3+axis] for j in range(3))+matrix[9+axis]
       low[axis]=min(low[axis],val);high[axis]=max(high[axis],val)
     count+=1
 if not count:return None
 if not all(math.isfinite(x) for x in low+high) or any(a>=b for a,b in zip(low,high)):raise ValueError('Invalid source point extent')
 return dict(schema=1,source_sha256=source_sha,coordinate_frame='recording_root',frame_description='Bounds after root_from_geometry, before view_from_root and recorded axis conversion; no gravity or axis orientation is inferred',bounds_min=low,bounds_max=high,placements=count)

def qualification(entry,proof,rights,portable):
 """Only exact matching software proof plus separately reviewed rights can admit release."""
 binding=dict(source_sha256=entry['source_sha256'],replay_manifest_sha256=entry['manifest_sha256'],archive_sha256=entry['archive_sha256'],semantic_revision=entry['semantic_manifest_sha256'],portable_sha256=portable['sha256'])
 valid=bool(proof) and all(proof.get(k)==v for k,v in binding.items())
 checks={key:valid and proof.get('checks',{}).get(key) is True for key in CHECKS}
 # Merely finding a licence is insufficient: consume the reviewed source-bound rights ledger.
 evidence=rights.get('evidence_sha256');evidence_valid=isinstance(evidence,str) and len(evidence)==64 and all(c in '0123456789abcdef' for c in evidence)
 cleared=rights.get('distribution_cleared') is True and rights.get('source_sha256')==entry['source_sha256'] and evidence_valid
 return dict(schema=1,**binding,checks=checks,runtime_qualified=all(checks.values()),distribution_cleared=cleared,rights_evidence_sha256=rights.get('evidence_sha256'),limitations=['Original offline manifest remains incomplete; bundle admission is independently qualified'])

def initial_cursor(start,end,clock,seconds):
 if clock.get('time_type')!='temporal' or isinstance(seconds,bool) or not isinstance(seconds,(int,float)):raise ValueError('Initial offset requires numeric seconds on a temporal timeline')
 ticks=Decimal(str(seconds))*Decimal(1000000000)
 if not ticks.is_finite() or ticks!=ticks.to_integral_value() or ticks<0:raise ValueError('Initial offset must be finite nonnegative whole nanoseconds')
 target=start+int(ticks)
 if target<start or target>end:raise ValueError('Initial offset lies outside unchanged source bounds')
 return str(target)

def anchor_descriptor(resources,entry,store_id):
 path=resources/(entry['id']+'-anchors.json')
 if not path.exists():return {}
 if path.is_symlink() or path.stat().st_size>1024*1024:raise ValueError('Source anchor resource exceeds safe bounds')
 value=read(path);binding=value.get('binding',{})
 if value.get('format')!='rerun-xr-source-pose-anchors/1' or binding.get('source_sha256')!=entry['source_sha256'] or binding.get('replay_manifest_sha256')!=entry['manifest_sha256'] or binding.get('store_id')!=store_id:raise ValueError('Source anchor binding differs from final recording')
 return dict(source_anchor_resource='RerunXR/Examples/'+entry['id']+'-anchors',source_anchor_sha256=digest(path))

def regular_beneath(repository,path):
 """Resolve no symlinks when validating/pruning app-owned generated files."""
 root=Path(os.path.abspath(repository));target=Path(os.path.abspath(path));relative=target.relative_to(root)
 current=root
 if current.is_symlink():raise ValueError('Linked repository is not a safe retirement root')
 for part in relative.parts:
  current=current/part
  if current.is_symlink():raise ValueError('Linked generated asset cannot be retired or validated')
 if not target.is_file():raise ValueError('Expected regular generated asset: '+str(target))
 return target

def retire_generated(repository,entries,semantics,*,enabled=False):
 if not enabled:return dict(requested=False,removed=[])
 repository=Path(repository);ids=[e['id'] for e in entries]
 if len(ids)!=6 or set(ids)!=set(IDS):raise ValueError('Retirement requires all six replacement recordings')
 resources=repository/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Examples'
 assets=repository/'clients/unity/Assets/StreamingAssets/RerunXRExamples'
 knowledge=repository/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/AssistantKnowledge'
 index=regular_beneath(repository,resources/'index.json');mirror=regular_beneath(repository,assets/'index.json')
 if index.read_bytes()!=mirror.read_bytes() or read(index).get('recordings')!=entries:raise ValueError('Replacement catalogue mirrors differ')
 notices=regular_beneath(repository,assets/'data-notices.json');credits=regular_beneath(repository,resources/'DataCredits.json')
 if notices.read_bytes()!=credits.read_bytes() or digest(notices)!=read(index).get('data_notices_sha256'):raise ValueError('Replacement credits mirrors differ')
 notice_catalogue=read(notices)
 if len(notice_catalogue.get('recordings',[]))!=6 or {r['id'] for r in notice_catalogue['recordings']}!=set(IDS):raise ValueError('Replacement credits coverage differs')
 for record in notice_catalogue.get('files',[]):
  rel=Path(record['path'])
  if rel.is_absolute() or '..' in rel.parts:raise ValueError('Unsafe replacement notice path')
  notice=regular_beneath(repository,assets/rel)
  if notice.stat().st_size!=record['bytes'] or digest(notice)!=record['sha256']:raise ValueError('Replacement publisher notice differs')
 registry=read(regular_beneath(repository,knowledge/'Registry.json'))
 rows=registry.get('recordings',[])
 if registry.get('format')!='rerun-xr-local-knowledge/1' or len(rows)!=6 or {r.get('example_id') for r in rows}!=set(IDS):raise ValueError('All six replacement knowledge resources must be installed before retirement')
 registered={r['example_id']:r for r in rows}
 # Finish EVERY replacement check and every deletion-path check before touching any obsolete file.
 for entry in entries:
  ident=entry['id'];expected=semantics[ident];row=registered[ident]
  if entry['archive_file']!=ident+'.rxba.zst':raise ValueError('Replacement archive name differs')
  archive=regular_beneath(repository,assets/entry['archive_file']);thumb=regular_beneath(repository,resources/(ident+'.png'))
  with thumb.open('rb') as stream:
   if stream.read(8)!=b'\x89PNG\r\n\x1a\n':raise ValueError('Replacement thumbnail is not PNG')
  if entry.get('source_anchor_resource'):
   if entry['source_anchor_resource']!='RerunXR/Examples/'+ident+'-anchors':raise ValueError('Replacement anchor resource differs')
   anchor=regular_beneath(repository,resources/(ident+'-anchors.json'))
   if digest(anchor)!=entry.get('source_anchor_sha256'):raise ValueError('Replacement anchor checksum differs')
  if archive.stat().st_size!=entry['archive_bytes'] or digest(archive)!=entry['archive_sha256']:raise ValueError('Replacement archive is incomplete or changed')
  for field in ('recording_id','binding','semantic_revision','sha256','bytes'):
   if row.get(field)!=expected[field]:raise ValueError('Replacement knowledge identity differs')
  if row.get('resource')!='RerunXR/AssistantKnowledge/'+ident:raise ValueError('Replacement knowledge resource differs')
  portable=regular_beneath(repository,knowledge/(ident+'.json'))
  if portable.stat().st_size!=expected['bytes'] or digest(portable)!=expected['sha256']:raise ValueError('Replacement knowledge bytes differ')
 candidates=[]
 for ident in ('arkit-scenes','urdf','dicom-mri'):
  for extension in ('.rxba.zst','.zip','.rxr'):
   for suffix in ('','.meta'):candidates.append(assets/(ident+extension+suffix))
  for suffix in ('.json','.json.meta'):candidates.append(knowledge/(ident+suffix))
 # This exact predecessor was produced by the old four-source ZIP bundler.
 candidates.extend(assets/('go2-moving.zip'+suffix) for suffix in ('','.meta'))
 existing=[regular_beneath(repository,p) for p in candidates if p.exists() or p.is_symlink()]
 before=shutil.disk_usage(repository).free;logical=sum(p.stat().st_size for p in existing)
 removed=[]
 for path in existing:path.unlink();removed.append(str(path.relative_to(repository)))
 after=shutil.disk_usage(repository).free
 return dict(requested=True,removed=removed,removed_logical_bytes=logical,free_bytes_before=before,free_bytes_after=after,measured_free_change_bytes=after-before)

def materialize(args):
 v=recipe(args.recipe);packages={r['id']:r for r in read(args.output/'packages.json')['recordings']};arcs={r['id']:r for r in read(args.output/'archives.json')['recordings']}
 semantic_recipe=read(args.semantic_recipe);semantics={r['example_id']:r for r in semantic_recipe['recordings']}
 rights=read(args.rights)['recordings'];proofs=read(args.runtime_proof)['recordings'] if args.runtime_proof and args.runtime_proof.exists() else {}
 if isinstance(proofs,list):proofs={r['id']:r for r in proofs}
 resources=args.repository/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Examples';assets=args.repository/'clients/unity/Assets/StreamingAssets/RerunXRExamples'
 resources.mkdir(parents=True,exist_ok=True);assets.mkdir(parents=True,exist_ok=True)
 meta=module('bundled_metadata',ROOT/'scripts/prepare-bundled-examples.py').metadata
 entries=[];notices=[];notice_files=[]
 for order,row in enumerate(v['recordings']):
  ident=row['id'];package=Path(packages[ident]['package']);verified=VerifiedPackage(package);m=verified.manifest;a=arcs[ident]
  if verified.identity!=a['manifest_sha256']:raise ValueError('Archive/package mismatch')
  semantic=semantics[ident];builds=args.output.parent;bundle=builds/semantic['semantic_bundle']
  from assistant.semantic.package import canonical
  actual=canonical(recording_document(bundle,package))
  if digest(bundle/'manifest.json')!=semantic['semantic_revision'] or hashlib.sha256(actual).hexdigest()!=semantic['sha256'] or len(actual)!=semantic['bytes']:raise ValueError('Semantic/mobile binding differs')
  if semantic['binding']['replay_manifest_sha256']!=verified.identity or semantic['binding']['source_sha256']!=verified.source_sha:raise ValueError('Stale source semantic companion')
  timeline=read(package/'timelines/0000/directory.json');recording=read(package/'metadata/recording.json');clock=next(t for t in recording['timelines'] if t['name']==timeline['timeline_id']);lo,hi=map(int,timeline['range']);rate=1e9 if clock['time_type']=='temporal' else clock['playback_rate'];duration=(hi-lo)/rate
  entry=dict(id=ident,title=row['title'],description=row['description'],display_order=order,thumbnail_resource='RerunXR/Examples/'+ident,archive_file=a['archive_file'],archive_bytes=a['archive_bytes'],archive_sha256=a['archive_sha256'],unpacked_bytes=sum(f['length'] for f in m['files'])+(package/'manifest.json').stat().st_size,manifest_sha256=verified.identity,source_sha256=verified.source_sha,duration_seconds=duration,preview=not m['complete'],true_size_metres=row['metric'],semantic_manifest_sha256=semantic['semantic_revision'],portable_sha256=semantic['sha256'],required_features=m['required_features'])
  state,_=verified.first_state(verified.timelines[0]);primary=int(row['primary_view_id'])
  if not any(view['view_id']==primary and view['class'] in {'Spatial2D','Tensor'} for view in state['blueprint']['views']):raise ValueError('Primary presentation view is not recorded image/slice: '+ident)
  entry['primary_view_id']=primary
  entry['spatial_fit']=spatial_fit(package,verified.source_sha)
  if row.get('initial_offset_seconds') is not None:entry['initial_cursor']=initial_cursor(lo,hi,clock,row['initial_offset_seconds'])
  entry['runtime_qualification']=qualification(entry,proofs.get(ident),rights[ident],semantic)
  target=assets/a['archive_file'];source=args.output/'archives'/a['archive_file']
  if not target.exists() or digest(target)!=a['archive_sha256']:
   temp=target.with_suffix('.part');shutil.copyfile(source,temp);temp.replace(target)
  meta(target)
  thumb=resources/(ident+'.png')
  if not thumb.exists():raise ValueError('Required source thumbnail missing: '+str(thumb))
  for f in (thumb,):meta(f)
  entry.update(anchor_descriptor(resources,entry,verified.store_id))
  entry['credits_id']=ident;entries.append(entry)
  grant=rights[ident]
  evidence=[dict(file=grant['notice_file'],sha256=grant['evidence_sha256'])]+grant.get('publisher_evidence',[])
  copied=[]
  for evidence_file in evidence:
   rel=Path(evidence_file['file'])
   if rel.is_absolute() or '..' in rel.parts:raise ValueError('Unsafe rights evidence path')
   original=args.handoff/rel
   if digest(original)!=evidence_file['sha256']:raise ValueError('Pinned copyright evidence changed')
   target=assets/'notices'/ident/rel.name;target.parent.mkdir(parents=True,exist_ok=True);shutil.copyfile(original,target);meta(target)
   record=dict(path=str(target.relative_to(assets)),bytes=target.stat().st_size,sha256=evidence_file['sha256']);notice_files.append(record);copied.append(record['path'])
  original_notice=read(args.handoff/grant['notice_file'])
  def text(value,fallback=''):
   if value is None:return fallback
   if isinstance(value,str):return value
   if isinstance(value,list):return ', '.join(text(v) for v in value)
   return json.dumps(value,ensure_ascii=False)
  notices.append(dict(id=ident,title=row['title'],creator=text(original_notice.get('creator'),'Creator attribution unresolved'),source_url=text(original_notice.get('source_url') or grant.get('source_url') or row['source_url']),license=text(original_notice.get('license') or grant.get('source_license'),'Recording-specific grant unresolved'),license_url=text(original_notice.get('license_url') or grant.get('license_url')),original_notice_text=text(original_notice.get('original_publisher_notice')),source_sha256=verified.source_sha,changes=row['changes']+' Lossless bounded-checkpoint re-encoding for app replay.',rights=grant,original_notice_files=copied))
 write(assets/'data-notices.json',dict(schema=1,format='rerun-xr-data-credits/1',recordings=notices,files=notice_files))
 (resources/'DataCredits.json').write_bytes((assets/'data-notices.json').read_bytes())
 write(resources/'index.json',dict(schema=1,recordings=entries,data_notices_sha256=digest(assets/'data-notices.json'),retire_obsolete_content=all(e['runtime_qualification']['runtime_qualified'] for e in entries)));(assets/'index.json').write_bytes((resources/'index.json').read_bytes())
 for p in (resources,assets):meta(p,True)
 for p in (resources/'index.json',resources/'DataCredits.json',assets/'index.json',assets/'data-notices.json'):meta(p,scope='selection-six:'+str(p.relative_to(args.repository)))
 report=dict(schema=1,recordings=entries,estimated_base_and_runtime_bytes=v['baseline_recording_free_bytes']+sum(r['archive_bytes'] for r in entries)+sum(s['bytes'] for s in semantic_recipe['recordings']),hard_apk_limit_bytes=v['apk_limit_bytes'],actual_apk_verified=False,release_ready=all(e['runtime_qualification']['runtime_qualified'] and e['runtime_qualification']['distribution_cleared'] for e in entries))
 report['retirement']=retire_generated(args.repository,entries,semantics,enabled=getattr(args,'retire_obsolete',False))
 write(args.output/'materialization.json',report);return report

def verify_apk(args):
 v=recipe(args.recipe);p=args.repository/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Examples/index.json';raw=p.read_bytes();index=json.loads(raw);ids={r['id'] for r in index['recordings']}
 if ids!=set(IDS):raise ValueError('APK selection must contain exactly six recordings')
 if args.apk.stat().st_size>v['apk_limit_bytes']:raise ValueError('APK exceeds decimal size cap')
 with zipfile.ZipFile(args.apk) as z:
  if z.read('assets/RerunXRExamples/index.json')!=raw:raise ValueError('APK index differs from Resources index')
  notices=z.read('assets/RerunXRExamples/data-notices.json')
  if hashlib.sha256(notices).hexdigest()!=index['data_notices_sha256']:raise ValueError('APK data notices differ')
  for f in json.loads(notices)['files']:
   data=z.read('assets/RerunXRExamples/'+f['path'])
   if len(data)!=f['bytes'] or hashlib.sha256(data).hexdigest()!=f['sha256']:raise ValueError('APK publisher notice differs')
  actual={n for n in z.namelist() if n.startswith('assets/RerunXRExamples/') and n.endswith(('.zip','.rxba.zst','.rxr'))}
  expected={'assets/RerunXRExamples/'+r['archive_file'] for r in index['recordings']}
  if actual!=expected:raise ValueError('APK contains missing or obsolete replay archives')
  nested=[n for n in z.namelist() if n.startswith('assets/RerunXRExamples/') and not n.endswith('/')]
  allowed=expected|{'assets/RerunXRExamples/index.json','assets/RerunXRExamples/data-notices.json'}|{'assets/RerunXRExamples/'+f['path'] for f in json.loads(notices)['files']}
  if len(nested)!=len(set(nested)) or set(nested)!=allowed:raise ValueError('APK contains undeclared or duplicate bundled data')
  for row in index['recordings']:
   name='assets/RerunXRExamples/'+row['archive_file']
   if z.getinfo(name).file_size!=row['archive_bytes']:raise ValueError('APK archive length differs')
   with z.open(name) as s:
    if hashlib.file_digest(s,'sha256').hexdigest()!=row['archive_sha256']:raise ValueError('APK archive checksum differs')
   if args.public_release and not(row['runtime_qualification']['runtime_qualified'] is True and row['runtime_qualification']['distribution_cleared'] is True):raise ValueError('Public release lacks runtime or rights qualification: '+row['id'])
 return dict(result='passed',apk_bytes=args.apk.stat().st_size,apk_sha256=digest(args.apk),public_release_qualified=args.public_release,recordings=list(IDS))

def main():
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('action',choices=['prepare','archive','materialize','verify-apk']);p.add_argument('--repository',type=Path,default=ROOT);p.add_argument('--recipe',type=Path,default=ROOT/'preparation/selection-six/catalogue.json');p.add_argument('--rights',type=Path,default=ROOT/'preparation/selection-six/rights.json');p.add_argument('--handoff',type=Path,default=Path('/Volumes/M2_EXT_1/Development/Builds/selection-seven/handoff'));p.add_argument('--output',type=Path,default=Path('/Volumes/M2_EXT_1/Development/Builds/selection-six-integration'));p.add_argument('--recheckpoint',type=Path,default=Path('/Volumes/M2_EXT_1/Development/Builds/cargo/release/examples/recheckpoint'));p.add_argument('--semantic-recipe',type=Path,default=ROOT/'assistant/semantic/bundled-local-inputs.json');p.add_argument('--runtime-proof',type=Path);p.add_argument('--apk',type=Path);p.add_argument('--public-release',action='store_true');p.add_argument('--retire-obsolete',action='store_true',help='After replacement qualification, prune only known retired generated archives and knowledge assets');a=p.parse_args();result=globals()[a.action.replace('-','_')](a);print(json.dumps(result,ensure_ascii=False,indent=2))
if __name__=='__main__':main()
