#!/usr/bin/env python3
"""Bundle actual locked host dependency licenses; never infer a project license."""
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

def main():
 p=argparse.ArgumentParser();p.add_argument('--metadata',type=Path,required=True);p.add_argument('--lock',type=Path,required=True);p.add_argument('--output',type=Path,required=True);p.add_argument('--supplement',type=Path);args=p.parse_args()
 metadata=json.loads(args.metadata.read_text());locked=tomllib.loads(args.lock.read_text());checksums={(v['name'],v['version'],v.get('source')):v.get('checksum') for v in locked['package']};out=args.output;out.mkdir(parents=True,exist_ok=True);texts=out/'texts';texts.mkdir(exist_ok=True);packages=[];missing=[]
 for pkg in sorted(metadata['packages'],key=lambda v:(v['name'],v['version'],v['id'])):
  root=Path(pkg['manifest_path']).parent;files=set();explicit=pkg.get('license_file')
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
  internal=pkg.get('source')is None
  if not entries and not internal:missing.append(pkg['id'])
  packages.append(dict(name=pkg['name'],version=pkg['version'],source=pkg.get('source')or'workspace (private development)',license_declared=pkg.get('license')or('LicenseRef-Proprietary'if internal else'NOASSERTION'),checksum=checksums.get((pkg['name'],pkg['version'],pkg.get('source'))),repository=pkg.get('repository'),source_archive=('https://static.crates.io/crates/'+pkg['name']+'/'+pkg['name']+'-'+pkg['version']+'.crate')if str(pkg.get('source','')).startswith('registry+')else None,license_texts=entries))
 expected={Path(f['file']).name for package in packages for f in package['license_texts']}
 for file in texts.iterdir():
  if file.name not in expected:
   assert file.suffix=='.txt' and len(file.stem)==64 and hashlib.sha256(file.read_bytes()).hexdigest()==file.stem,'Unexpected file in generated license cache'
   file.unlink()
 report=dict(schema=1,description='Declared metadata and actual license files from the exact Cargo dependency graph; not a new license grant.',packages=packages,missing_license_texts=missing)
 (out/'host-dependencies.json').write_text(json.dumps(report,indent=2,sort_keys=True)+'\n')
 (out/'PROJECT_STATUS.txt').write_text('No open-source license has been assigned to this project. These are private development artifacts; publishing or redistribution is outside this workflow. Third-party components retain their own license grants; this notice does not replace or narrow those grants. Optional FFmpeg is not bundled.\n')
 print(json.dumps(dict(packages=len(packages),unique_texts=len(list(texts.iterdir())),missing=missing),indent=2));assert not missing,'Missing dependency license text requires source review before packaging'
if __name__=='__main__':main()
