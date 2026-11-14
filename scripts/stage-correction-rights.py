#!/usr/bin/env python3
"""Stage bounded, source-bound data/model notices; never download pixels or grant pending rights."""
from __future__ import annotations
import argparse
import ast
import hashlib
import json
from pathlib import Path
import re
import shutil

ROOT=Path(__file__).resolve().parents[1]
HANOI_REVISION='25acbbffa280702cc321be51c965b847f0924b13'
HANOI_CARD_SHA='10b9870d041a824009449a46e7d2c2bb774b4f2426ba98292a4c529840be9964'
NUSCENES_TERMS_SHA='16004e67a806af07ef913d269de0f2a835476b25fa1c585642f1fa1fe1bfeedf'
HK_REVISION='85935339895e254088ff359e19d9e6713c9a9d9f'
HK_ARCHIVE_SHA='d1bb7de9a090b4053ba1ee4f36d776e439d970cba08ebb489f9311f26946f56c'
HK_LICENSE_SHA='ab463ad5ae0dcd7a4fc55871e64d061d6b40ceffe3faaa2b7037e08b2b28b21f'
HK_POINTER_SHA='4f76e8fab85e8faea50ac4e38e89ee3bcbf77041faa0f5df54ff51c11e3f5a6b'
IDS=('go2-moving','ur5-hanoi','nuscenes','hocap','openneuro-mri','mast3r-slam')

def digest(path):return hashlib.sha256(Path(path).read_bytes()).hexdigest()
def read(path):return json.loads(Path(path).read_text())
def write(path,value):
 path=Path(path);path.parent.mkdir(parents=True,exist_ok=True);path.write_text(json.dumps(value,ensure_ascii=False,indent=2)+'\n')
def pinned(path,expected):
 if digest(path)!=expected:raise ValueError('Pinned publisher evidence changed: '+str(path))
 return Path(path).read_bytes().decode('utf-8')

def readable_nuscenes_terms(source):
 """Extract static React leaf text without executing publisher JavaScript.

 Original JS remains byte-for-byte evidence. Dynamic email-link leaves are
 explicitly labelled, rather than guessing an address omitted by this chunk.
 """
 strings=re.compile(r'''"(?:[^"\\]|\\.)*"|'(?:[^'\\]|\\.)*' ''',re.X)
 events=[]
 for match in strings.finditer(source):
  before=source[:match.start()].rstrip();after=source[match.end():].lstrip()
  if re.search(r'children:\s*$',before) or (before.endswith(('[',',')) and not after.startswith(':')):
   value=ast.literal_eval(match.group());events.append((match.start(),value))
 for match in re.finditer(r'children:n\.d\b',source):events.append((match.start(),'[publisher email link: see official terms page]'))
 text='\n'.join(value for _,value in sorted(events) if value.strip())
 for required in ('Motional AD Inc.','CC BY-NC-SA 4.0','Exceptions for some third-party data','No endorsement','No association','Indemnification','Miscellaneous'):
  if required not in text:raise ValueError('Incomplete publisher terms extraction: '+required)
 return text

def hanoi_rights_notice(card):
 """Exact legal/attribution excerpts; the complete 108KB technical card is retained separately."""
 front=re.search(r'\A---\n.*?\n---',card,re.S)
 title=re.search(r'^# GNN Constraint-Aware World Model Dataset.*$',card,re.M)
 author=re.search(r'^- \*\*Author:\*\* Texas A&M University.*$',card,re.M)
 license_section=re.search(r'^## License\n.*',card,re.S|re.M)
 if not all((front,title,author,license_section)):raise ValueError('Incomplete Hanoi licence/attribution excerpt')
 return '\n\n'.join(match.group() for match in (front,title,author,license_section))

def source_binding(row,packages):
 manifest=packages/row['id']/'manifest.json'
 source=row.get('source_sha256');package_hash=None
 if manifest.exists():
  m=read(manifest);actual=m['source_sha256']
  if source is not None and source!=actual:raise ValueError('Catalogue/package source mismatch: '+row['id'])
  source=actual;package_hash=digest(manifest)
 if source is not None and not re.fullmatch('[0-9a-f]{64}',source):raise ValueError('Invalid source hash')
 return dict(source_sha256=source,replay_manifest_sha256=package_hash,binding_status='source_and_package_bound' if package_hash else 'source_bound_package_pending' if source else 'source_and_package_pending')

def metadata_rights_inventory(root):
 files=[];findings=[]
 def walk(value,path):
  if isinstance(value,dict):
   for key,item in value.items():
    if key.lower() in ('license','licence','copyright','rights','usage_restrictions','terms_of_use'):findings.append(dict(path=path+'/'+key,value=item))
    walk(item,path+'/'+key)
  elif isinstance(value,list):
   for index,item in enumerate(value):walk(item,path+'/'+str(index))
 for path in sorted(Path(root).glob('*.json')):
  if path.stat().st_size>32000000:raise ValueError('Metadata rights scan exceeds bounded input size')
  files.append(dict(file=path.name,sha256=digest(path),bytes=path.stat().st_size));walk(read(path),path.name)
 return dict(files=files,labelled_rights_or_exceptions=findings,scope='Original v1.0-mini metadata fields only; absence of labels is not a new grant',complete_source_metadata=len(files)==13)

def stage(args):
 repository=args.repository;handoff=args.handoff;raw=args.evidence
 old=args.old_handoff;builds=args.builds
 rows={r['id']:r for r in read(repository/'preparation/selection-six/catalogue.json')['recordings']}
 if set(rows)!=set(IDS):raise ValueError('Unexpected final six recording IDs')
 previous=read(repository/'preparation/selection-six/rights.json')
 brand=repository/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Brand'
 ledger=dict(schema=1,reviewed_on='2026-11-14',project_code_license='MIT',apk_limit_bytes=599000000,public_release_cleared=False,public_release_blockers=['mast3r-slam'],handoff_notice_root='RERUN_XR_BUILDS/recording-corrections/handoff',external_permission_requests_sent=False,decision_policy='Six targets remain one public-release gate. MIT covers project code, not data/model grants. nuScenes is noncommercial/sharealike; MASt recording rights remain unresolved. HK uses the repository Apache-2.0 grant for the exact versioned Git LFS content, supported by contributor licensing terms and no selected-asset exception.',recordings={},assets=[])
 def copy_evidence(source,relative):
  relative=Path(relative)
  if relative.is_absolute() or '..' in relative.parts:raise ValueError('Unsafe evidence path')
  target=handoff/relative;target.parent.mkdir(parents=True,exist_ok=True)
  if Path(source).resolve()!=target.resolve():shutil.copyfile(source,target)
  return dict(file=str(relative),sha256=digest(target))
 def record(ident,notice,grant,files):
  row=rows[ident];rel=row['handoff']+'/data-notice.json';write(handoff/rel,notice)
  binding=source_binding(row,args.packages)
  grant.update(binding,notice_file=rel,evidence_sha256=digest(handoff/rel),publisher_evidence=files,source_url=notice['source_url'],license_url=notice.get('license_url',''))
  grant['distribution_cleared']=grant['copyright_license_identified'] and binding['source_sha256'] is not None and not grant.get('additional_clearance_pending')
  ledger['recordings'][ident]=grant
 conditions=['Retain creator/title/source/licence credit, original supplied notices and accurate changes; no endorsement.','Keep data/model grants separate from the application MIT licence.']
 def grant(license,extra=()):return dict(copyright_license_identified=True,distribution_cleared=False,source_license=license,clearance_scope='Source-specific copyright grant identified for the stated noncommercial project. Source/package binding, notices, runtime and complete public release are separate checks.',notice_status='Staged; retain in assembled package and accessible credits',conditions=conditions+list(extra))
 def notice(creator,title,source,license,url,changes,original=''):
  return dict(creator=creator,title=title,source_url=source,license=license,license_url=url,changes=changes,application_code_license='MIT applies to app code; does not replace this data/model licence',endorsement='No publisher endorsement claimed',original_publisher_notice=original)
 # Previously audited publisher grants remain unchanged; changes/source bindings are updated.
 for ident in ('hocap','openneuro-mri'):
  old_key='hocap' if ident=='hocap' else 'mri';original=read(old/old_key/'data-notice.json');original['changes']=rows[ident]['changes']
  files=[]
  source_name='official-license-page.html' if ident=='hocap' else 'source-license.json'
  files.append(copy_evidence(old/old_key/source_name,old_key+'/'+source_name))
  record(ident,original,grant(original['license']),files)
 for ident in ('mast3r-slam',):
  key=rows[ident]['handoff'];original=read(old/key/'rights-pending.json')
  original.update(creator='Dimensional / DimOS' if ident=='go2-moving' else 'Uploader pablovela5620; original input creator unconfirmed',title=rows[ident]['title'],source_url=rows[ident]['source_url'],license='Recording-specific redistribution permission unresolved',license_url='',changes=rows[ident]['changes'])
  old_grant=previous['recordings'][ident]
  record(ident,original,dict(copyright_license_identified=False,distribution_cleared=False,source_license=old_grant['source_license'],clearance_scope='Public redistribution not cleared; local preparation is not a new grant.',notice_status='Grant unresolved',remaining_requirements=old_grant['remaining_requirements']),[])
 research=getattr(args,'blocker_evidence',builds/'rights-blocker-research')
 hk_license=pinned(research/'hk-exact-version-license.txt',HK_LICENSE_SHA)
 pointer=pinned(research/'hk-current-pointer-pinned.txt',HK_POINTER_SHA)
 if 'oid sha256:'+HK_ARCHIVE_SHA not in pointer or 'size 772688230' not in pointer:raise ValueError('HK recording archive identity changed')
 basis=read(research/'hk-recording-license-basis.json')
 if basis['source_revision']!=HK_REVISION or basis['archive_sha256']!=HK_ARCHIVE_SHA or basis['license']!='Apache-2.0' or basis['exception_search']['data_specific_notice_license_or_exception_found'] is not False:raise ValueError('HK repository licence basis changed')
 archive_url='https://github.com/dimensionalOS/dimos/blob/'+HK_REVISION+'/data/.lfs/go2_hongkong_office.db.tar.gz'
 apache=repository/'licenses/Apache-2.0.txt'
 h=notice('Dimensional Inc.; recording contributed by leshy','DimOS Hong Kong office Go2 recording',archive_url,'Apache-2.0','https://www.apache.org/licenses/LICENSE-2.0',rows['go2-moving']['changes'],hk_license+'\n\n'+apache.read_text())
 h.update(source_revision=HK_REVISION,source_archive_sha256=HK_ARCHIVE_SHA,original_db_sha256=basis['original_db_sha256'],license_basis=basis['license_basis'])
 files=[copy_evidence(research/'hk-exact-version-license.txt','hongkong/source-repository-LICENSE.txt'),copy_evidence(research/'hk-current-pointer-pinned.txt','hongkong/source-lfs-pointer.txt'),copy_evidence(research/'hk-recording-license-basis.json','hongkong/repository-license-basis.json'),copy_evidence(apache,'hongkong/Apache-2.0.txt')]
 g=grant('Apache-2.0, exact versioned repository recording',['Retain Copyright 2025 Dimensional Inc., the Apache-2.0 licence and the source revision/archive identity.','Prominently identify original-data selection, crop, colour mapping, pose conversion and illustrative image-plane/display changes.'])
 g['license_basis']=basis['license_basis'];g['source_revision']=HK_REVISION;g['source_archive_sha256']=HK_ARCHIVE_SHA
 record('go2-moving',h,g,files)
 # The original pinned card names the author; publisher handle is not substituted for it.
 hanoi_card=pinned(builds/'hanoi/source/README.md',HANOI_CARD_SHA)
 if 'license: cc-by-4.0' not in hanoi_card or '**Author:** Texas A&M University' not in hanoi_card:raise ValueError('Hanoi card grant/author missing')
 hanoi_notice=hanoi_rights_notice(hanoi_card)
 files=[copy_evidence(builds/'hanoi/source/README.md','hanoi/source-card.md')]
 h=notice('Texas A&M University; published by ChangChrisLiu','GNN Constraint-Aware World Model Dataset (v3)','https://huggingface.co/datasets/ChangChrisLiu/GNN_Disassembly_WorldModel/tree/'+HANOI_REVISION,'CC BY 4.0','https://creativecommons.org/licenses/by/4.0/',rows['ur5-hanoi']['changes'],hanoi_notice)
 h['original_notice_representation']='Exact pinned source-card frontmatter, title, author and complete License/Acknowledgements excerpt; full technical source card retained separately.'
 record('ur5-hanoi',h,grant('CC BY 4.0, pinned dataset card'),files)
 terms=pinned(raw/'nuscenes-terms.js',NUSCENES_TERMS_SHA)
 readable=readable_nuscenes_terms(terms)
 write(handoff/'nuscenes/terms-extraction.json',dict(method='Static React string-leaf extraction; raw publisher JS retained. Dynamic email links labelled explicitly.',source_sha256=NUSCENES_TERMS_SHA,text=readable))
 files=[copy_evidence(raw/'nuscenes-terms.js','nuscenes/official-terms.js'),dict(file='nuscenes/terms-extraction.json',sha256=digest(handoff/'nuscenes/terms-extraction.json'))]
 extra=['Noncommercial use only; no claim that data is MIT or unrestricted open-source.','To the extent app data/presentations are Adapted Material, project contributions to that nuScenes adaptation are CC BY-NC-SA 4.0.','Retain complete Dataset Terms, no-endorsement/no-association conditions, privacy obligations and labelled third-party exceptions.','No additional downstream restrictions or effective technological measures limiting licensed nuScenes rights.']
 n=notice('Motional AD Inc. and affiliates','nuScenes v1.0-mini, scene-0061','https://www.nuscenes.org/nuscenes','CC BY-NC-SA 4.0 plus publisher Dataset Terms','https://creativecommons.org/licenses/by-nc-sa/4.0/',rows['nuscenes']['changes'],readable)
 n['adapter_license']='CC BY-NC-SA 4.0 for project copyright in nuScenes Adapted Material, to the extent created; separate MIT app code.'
 n['original_notice_representation']='Readable static publisher text; dynamic email links labelled; byte-exact original publisher JS retained separately.'
 review=metadata_rights_inventory(builds/'nuscenes/source/v1.0-mini')
 write(handoff/'nuscenes/metadata-rights-review.json',review);files.append(dict(file='nuscenes/metadata-rights-review.json',sha256=digest(handoff/'nuscenes/metadata-rights-review.json')))
 n['metadata_rights_review']='Complete original metadata inspected; no separately labelled rights/exception fields found.' if review['complete_source_metadata'] and not review['labelled_rights_or_exceptions'] else 'Source metadata review incomplete or separately labelled rights require review.'
 g=grant(n['license'],extra)
 if not review['complete_source_metadata'] or review['labelled_rights_or_exceptions']:g['additional_clearance_pending']=['Complete source metadata and review any labelled third-party exceptions before distribution.']
 record('nuscenes',n,g,files)
 specs=[('hero-go2','Go2Robot',['go2-moving'],'HangZhou YuShu TECHNOLOGY CO., LTD. (Unitree Robotics)','Unitree Go2 standing-pose model','BSD-3-Clause','https://opensource.org/license/bsd-3-clause'),('hero-workbench','BimanualRig',['ur5-hanoi'],'Universal Robots/ROS-Industrial; Robotiq/ROS-Industrial and MuJoCo Menagerie contributors','UR5e with Robotiq 2F-85','BSD-3-Clause AND BSD-2-Clause','https://opensource.org/license/bsd-3-clause'),('hero-car','SensorVehicle',['nuscenes'],'Eric Chadwick; Darmstadt Graphics Group GmbH','Car Concept','CC BY 4.0','https://creativecommons.org/licenses/by/4.0/'),('hero-hand','HandCaptureRig',['hocap'],'Artec Group inc. / Artec 3D','Hand','CC BY 3.0 (archive-supplied grant)','https://creativecommons.org/licenses/by/3.0/'),('hero-mri','MriScanner',['openneuro-mri'],'Innerscene','MRI scanner','CC0-1.0','https://creativecommons.org/publicdomain/zero/1.0/'),('hero-camera','ReconstructionCamera',['mast3r-slam'],'Innerscene','Compact camera','CC0-1.0','https://creativecommons.org/publicdomain/zero/1.0/')]
 for ident,model,links,creator,title,license,license_url in specs:
  provenance_path=brand/(model+'-provenance.json');provenance=read(provenance_path);output=brand/(model+'.bytes')
  if digest(output)!=provenance['output_sha256']:raise ValueError('Model/provenance output mismatch: '+model)
  source=provenance['source_sha256'];source_files=None
  if isinstance(source,dict):source_files=source;source=source['robots/go2_description/urdf/go2_description.urdf']
  url=provenance.get('source_url') or provenance.get('repository') or provenance['source']
  original=(brand/(model+'-LICENSE.txt')).read_bytes().decode('utf-8')
  changes=provenance.get('changes') or provenance.get('presentation') or 'Original source geometry converted to bounded presentation mesh; authored illustrative scale.'
  asset_notice=notice(creator,title,url,license,license_url,changes,original)
  asset_notice.update(source_sha256=source,output_sha256=provenance['output_sha256'],source_archive_sha256=provenance.get('source_archive_sha256'),source_files_sha256=source_files)
  rel='assets/'+ident;write(handoff/rel/'data-notice.json',asset_notice)
  evidence=[copy_evidence(provenance_path,rel+'/source-provenance.json'),copy_evidence(brand/(model+'-LICENSE.txt'),rel+'/source-license.txt')]
  if ident=='hero-workbench':
   if provenance.get('license')!='BSD-3-Clause AND BSD-2-Clause':raise ValueError('Robot hero must retain both publisher grants')
   for group in ('ur5e','robotiq_2f85'):
    folder='ur5e-official' if group=='ur5e' else 'robotiq-2f85'
    pins=args.hero_evidence/folder/'source-pins.json'
    if digest(pins)!=provenance['source_indexes'][group]:raise ValueError('Robot source index mismatch: '+group)
    source_pins=read(pins);license_file=args.hero_evidence/folder/'LICENSE'
    expected=next(f['sha256'] for f in source_pins['files'] if f['path']=='LICENSE')
    license_text=pinned(license_file,expected)
    if license_text not in original:raise ValueError('Combined robot notice omitted publisher licence: '+group)
    evidence.append(copy_evidence(pins,rel+'/'+folder+'-source-pins.json'))
    evidence.append(copy_evidence(license_file,rel+'/'+folder+'-LICENSE.txt'))
   evidence.append(copy_evidence(args.hero_evidence/'robotiq-2f85/README.md',rel+'/robotiq-source-README.md'))
   asset_notice['source_indexes']=provenance['source_indexes']
   asset_notice['source_files']=provenance.get('source_files',{})
   asset_notice['additional_source_urls']=[provenance['gripper_source_url']]
   asset_notice['license_urls']=provenance['license_urls']
   asset_notice['original_publisher_notice']+='\n\nProject source credits (publisher notices above retained verbatim):\n'+provenance['source_url']+' at '+provenance['source_revision']+'\n'+provenance['gripper_source_url']+' at '+provenance['gripper_source_revision']+'\n'+'\n'.join(provenance['license_urls'])
   write(handoff/rel/'data-notice.json',asset_notice)
  if ident=='hero-hand':evidence.append(copy_evidence(args.hero_evidence/'Hand.ply/license.txt',rel+'/original-archive-license.txt'))
  if ident=='hero-camera':evidence.append(copy_evidence(args.hero_evidence/'camera-source.html',rel+'/official-source-page.html'))
  if ident=='hero-car':
   for name in ('CarConcept-LICENSE.md','CarConcept-trademark.txt'):evidence.append(copy_evidence(args.hero_evidence/name,rel+'/'+name))
   evidence.append(copy_evidence(raw/'CarConcept-metadata.json',rel+'/original-metadata.json'))
  ledger['assets'].append(dict(id=ident,resource='RerunXR/Brand/'+model,recording_ids=links,source_sha256=source,output_sha256=provenance['output_sha256'],source_archive_sha256=provenance.get('source_archive_sha256'),source_files_sha256=source_files,copyright_license_identified=True,distribution_cleared=True,source_license=license,notice_file=rel+'/data-notice.json',evidence_sha256=digest(handoff/rel/'data-notice.json'),publisher_evidence=evidence,conditions=conditions))
 write(args.ledger,ledger)
 write(handoff/'rights-staging-receipt.json',dict(schema=1,ledger_sha256=digest(args.ledger),recording_ids=list(ledger['recordings']),assets=len(ledger['assets']),public_release_cleared=False,source_and_package_pending=[key for key,row in ledger['recordings'].items() if row['binding_status']!='source_and_package_bound']))
 return ledger

def main():
 parser=argparse.ArgumentParser(description=__doc__);base=Path('/Volumes/M2_EXT_1/Development/Builds')
 parser.add_argument('--repository',type=Path,default=ROOT);parser.add_argument('--builds',type=Path,default=base/'recording-corrections');parser.add_argument('--old-handoff',type=Path,default=base/'selection-seven/handoff');parser.add_argument('--evidence',type=Path,default=base/'recording-corrections/rights-evidence');parser.add_argument('--blocker-evidence',type=Path,default=base/'recording-corrections/rights-blocker-research');parser.add_argument('--hero-evidence',type=Path,default=base/'selection-corrections-research/hero-assets');parser.add_argument('--handoff',type=Path,default=base/'recording-corrections/handoff');parser.add_argument('--packages',type=Path,default=base/'recording-corrections/packages');parser.add_argument('--ledger',type=Path,default=ROOT/'preparation/selection-six/rights.json')
 args=parser.parse_args();result=stage(args);print(json.dumps(dict(recordings=len(result['recordings']),assets=len(result['assets']),public_release_cleared=False)))
if __name__=='__main__':main()
