#!/usr/bin/env python3
"""Refresh the current licensed illustrative vehicle's source-bound rights evidence.

The historical command name is retained for callers; metadata comes from the
current source profile rather than assuming a particular asset publisher.
"""
import argparse,hashlib,json,shutil
from pathlib import Path
def digest(p):return hashlib.sha256(p.read_bytes()).hexdigest()
def write(p,value):p.write_text(json.dumps(value,ensure_ascii=False,indent=2)+'\n')
def stage(repository,handoff,evidence):
 brand=repository/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Brand';profile=json.loads((brand/'SensorVehicle-provenance.json').read_text());folder=handoff/'assets/hero-car';folder.mkdir(parents=True,exist_ok=True)
 evidence.mkdir(parents=True,exist_ok=True)
 page=evidence/'source-page.html'
 if not page.exists():raise ValueError('Save the downloaded official current vehicle source page before staging')
 rows=[]
 for source,name in [(brand/'SensorVehicle-provenance.json','source-provenance.json'),(brand/'SensorVehicle-LICENSE.txt','source-license.txt'),(page,'official-source-page.html')]:
  target=folder/name;shutil.copyfile(source,target);rows.append(dict(file='assets/hero-car/'+name,sha256=digest(target)))
 notice=dict(schema=1,creator=profile['creator'],title=profile['title']+' (illustrative substitute)',source_url=profile['source_url'],license='CC0-1.0',license_url=profile['license_url'],changes=profile['changes'],original_publisher_notice=(brand/'SensorVehicle-LICENSE.txt').read_text(),source_sha256=profile['source_sha256'],source_archive_sha256=profile.get('source_archive_sha256'),output_sha256=profile['output_sha256'])
 write(folder/'data-notice.json',notice)
 path=repository/'preparation/selection-six/rights.json';ledger=json.loads(path.read_text());grant=next(r for r in ledger['assets'] if r['id']=='hero-car');grant.update(source_sha256=profile['source_sha256'],source_archive_sha256=profile.get('source_archive_sha256'),output_sha256=profile['output_sha256'],source_license='CC0-1.0',evidence_sha256=digest(folder/'data-notice.json'),publisher_evidence=rows);write(path,ledger)
if __name__=='__main__':
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('--repository',type=Path,default=Path(__file__).resolve().parents[1]);p.add_argument('--handoff',type=Path,default=Path('/Volumes/M2_EXT_1/Development/Builds/recording-corrections/handoff'));p.add_argument('--evidence',type=Path,default=Path('/Volumes/M2_EXT_1/Development/Builds/selection-corrections-research/hero-assets'));a=p.parse_args();stage(a.repository,a.handoff,a.evidence)
