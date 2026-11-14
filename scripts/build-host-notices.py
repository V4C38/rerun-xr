#!/usr/bin/env python3
"""Bundle exact host dependency notices and the explicit project-owned MIT grant."""
import argparse,hashlib,json,shutil,tomllib
from pathlib import Path

def license_roots(pkg, root):
 # A registry crate is a complete published archive: an unrelated parent cache
 # license is never evidence for it. Git/workspace crates may inherit from the
 # nearest actual workspace or checkout boundary.
 if str(pkg.get('source') or '').startswith('registry+'):
  return [root]
 candidates=[root,*list(root.parents)[:5]]
 for index,parent in enumerate(candidates):
  manifest=parent/'Cargo.toml'
  if (parent/'.git').exists() or (manifest.is_file() and 'workspace' in tomllib.loads(manifest.read_text())):
   return candidates[:index+1]
 return [root]

def project_owned(pkg, metadata, project_root):
 # Source-less path dependencies can still be third-party patches. Ownership is
 # restricted to this repository's actual Cargo workspace members and locations.
 if pkg.get('source') is not None or pkg['id'] not in metadata.get('workspace_members',[]):return False
 try:relative=Path(pkg['manifest_path']).resolve().relative_to(project_root.resolve()/'server')
 except ValueError:return False
 return len(relative.parts)>=3 and relative.parts[0] in ('crates','spikes')

def main():
 p=argparse.ArgumentParser();p.add_argument('--metadata',type=Path,required=True);p.add_argument('--lock',type=Path,required=True);p.add_argument('--output',type=Path,required=True);p.add_argument('--supplement',type=Path);args=p.parse_args()
 project_root=Path(__file__).resolve().parents[1];project_license=project_root/'LICENSE'
 metadata=json.loads(args.metadata.read_text());locked=tomllib.loads(args.lock.read_text());checksums={(v['name'],v['version'],v.get('source')):v.get('checksum') for v in locked['package']};out=args.output;out.mkdir(parents=True,exist_ok=True);texts=out/'texts';texts.mkdir(exist_ok=True);packages=[];missing=[]
 for pkg in sorted(metadata['packages'],key=lambda v:(v['name'],v['version'],v['id'])):
  root=Path(pkg['manifest_path']).parent;files=set();explicit=pkg.get('license_file');owned=project_owned(pkg,metadata,project_root)
  if owned:
   assert project_license.is_file() and project_license.read_text().startswith('MIT License\n'),'Explicit project MIT notice is missing or differs'
   files.add(project_license)
  if explicit:files.add(Path(explicit)if Path(explicit).is_absolute()else root/explicit)
  # Registry archives usually include these at their root; workspace crates inherit them.
  for parent in license_roots(pkg,root):
   for pattern in ['LICENSE*','LICENCE*','COPYING*','NOTICE*']:
    files.update(q for q in parent.glob(pattern)if q.is_file())
   if files:break
  if(root/'LICENSES').is_dir():files.update(q for q in(root/'LICENSES').rglob('*')if q.is_file())
  if args.supplement:
   supplement=args.supplement/(pkg['name']+'-'+pkg['version'])
   if supplement.is_dir():
    source=json.loads((supplement/'SOURCE.json').read_text())
    for record in source.get('files',[]):assert hashlib.sha256((supplement/record['file']).read_bytes()).hexdigest()==record['sha256'],'Supplemental source hash differs'
    files.update(q for q in supplement.rglob('*')if q.is_file())
  # Native vendored C libraries have their own notices beyond their Rust binding.
  for sub in ['vendor','dav1d','libdav1d','third_party']:
   if(root/sub).is_dir():files.update(q for q in(root/sub).rglob('*')if q.is_file()and(q.name.upper().startswith(('LICENSE','LICENCE','COPYING','NOTICE'))))
  entries=[]
  for f in sorted(files):
   if not f.is_file():continue
   raw=f.read_bytes();assert len(raw)<=4*1024*1024,f'License file unexpectedly large: {f}';digest=hashlib.sha256(raw).hexdigest();target=texts/(digest+'.txt')
   if not target.exists():target.write_bytes(raw)
   entries.append(dict(file='texts/'+target.name,original=f.name,sha256=digest))
  if not entries:missing.append(pkg['id'])
  packages.append(dict(name=pkg['name'],version=pkg['version'],source=pkg.get('source')or('workspace (Rerun XR)'if owned else'path dependency (third-party terms)'),license_declared=pkg.get('license')or('MIT'if owned else'NOASSERTION'),checksum=checksums.get((pkg['name'],pkg['version'],pkg.get('source'))),repository=pkg.get('repository'),source_archive=('https://static.crates.io/crates/'+pkg['name']+'/'+pkg['name']+'-'+pkg['version']+'.crate')if str(pkg.get('source','')).startswith('registry+')else None,license_texts=entries))
 expected={Path(f['file']).name for package in packages for f in package['license_texts']}
 for file in texts.iterdir():
  if file.name not in expected:
   assert file.suffix=='.txt' and len(file.stem)==64 and hashlib.sha256(file.read_bytes()).hexdigest()==file.stem,'Unexpected file in generated license cache'
   file.unlink()
 report=dict(schema=1,description='Declared metadata and actual license files from the exact Cargo dependency graph; not a new license grant.',packages=packages,missing_license_texts=missing)
 (out/'host-dependencies.json').write_text(json.dumps(report,indent=2,sort_keys=True)+'\n')
 (out/'PROJECT_STATUS.txt').write_text('Original Rerun XR project code is MIT-licensed, copyright 2026 Rerun XR contributors. Third-party components, models and recording data retain their own terms; this notice does not replace or narrow those grants or clear arbitrary recordings for redistribution. This workflow does not publish a release. Optional FFmpeg is not bundled.\n')
 print(json.dumps(dict(packages=len(packages),unique_texts=len(list(texts.iterdir())),missing=missing),indent=2));assert not missing,'Missing dependency license text requires source review before packaging'
if __name__=='__main__':main()
