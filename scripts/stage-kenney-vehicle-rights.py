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
 brand=repository/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Brand';profile=json.loads((brand/'SensorVehicle-provenance.json').read_text());folder=handoff/'assets/hero-car-research-vehicle-v1';folder.mkdir(parents=True,exist_ok=True)
 evidence.mkdir(parents=True,exist_ok=True)
 page=evidence/'source-page.json'
 if not page.exists():page=evidence/'source-page.html'
 if not page.exists():raise ValueError('Save the downloaded official current vehicle source page before staging')
 rows=[]
 for source,name in [(brand/'SensorVehicle-provenance.json','source-provenance.json'),(brand/'SensorVehicle-LICENSE.txt','source-license.txt'),(page,'official-source-page'+page.suffix)]:
  target=folder/name;shutil.copyfile(source,target);rows.append(dict(file=str(folder.relative_to(handoff)/name),sha256=digest(target)))
 notice=dict(schema=1,creator=profile['creator'],title=profile['title']+' (illustrative substitute)',source_url=profile['source_url'],license=profile['license'],license_url=profile['license_url'],changes=profile['changes'],original_publisher_notice=(brand/'SensorVehicle-LICENSE.txt').read_text(),source_sha256=profile['source_sha256'],source_archive_sha256=profile.get('source_archive_sha256'),output_sha256=profile['output_sha256'])
 write(folder/'data-notice.json',notice)
 path=repository/'preparation/selection-six/rights.json';ledger=json.loads(path.read_text());grant=next(r for r in ledger['assets'] if r['id']=='hero-car');grant.update(notice_file=str((folder/'data-notice.json').relative_to(handoff)),source_sha256=profile['source_sha256'],source_archive_sha256=profile.get('source_archive_sha256'),output_sha256=profile['output_sha256'],source_license=profile['license'],evidence_sha256=digest(folder/'data-notice.json'),publisher_evidence=rows);write(path,ledger)
def publish(repository,handoff):
 import importlib.util
 spec=importlib.util.spec_from_file_location('selection',Path(__file__).with_name('integrate-selection.py'));module=importlib.util.module_from_spec(spec);spec.loader.exec_module(module)
 assets=repository/'clients/unity/Assets/StreamingAssets/RerunXRExamples';resources=repository/'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Examples'
 ledger=json.loads((repository/'preparation/selection-six/rights.json').read_text());data=json.loads((assets/'data-notices.json').read_text());grant=next(row for row in ledger['assets'] if row['id']=='hero-car')
 credits,files=module.asset_credit_rows(dict(assets=[grant]),handoff,assets,lambda path:None,json.loads((resources/'index.json').read_text())['recordings'],repository)
 old_files=set(next(row for row in data['assets'] if row['id']=='hero-car')['original_notice_files']);data['assets']=[credits[0] if row['id']=='hero-car' else row for row in data['assets']];data['files']=[row for row in data['files'] if row['path'] not in old_files]+files
 for recording in data['recordings']:
  recording['asset_credits']=[credits[0] if row['id']=='hero-car' else row for row in recording.get('asset_credits',[])]
 body=(json.dumps(data,ensure_ascii=False,indent=2)+'\n').encode();(assets/'data-notices.json').write_bytes(body);(resources/'DataCredits.json').write_bytes(body)
 for path in [resources/'index.json',assets/'index.json']:
  value=json.loads(path.read_text());value['data_notices_sha256']=hashlib.sha256(body).hexdigest();write(path,value)
if __name__=='__main__':
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('--repository',type=Path,default=Path(__file__).resolve().parents[1]);p.add_argument('--handoff',type=Path,default=Path('/Volumes/M2_EXT_1/Development/Builds/recording-corrections/handoff'));p.add_argument('--evidence',type=Path,default=Path('/Volumes/M2_EXT_1/Development/Builds/selection-corrections-research/hero-assets'));p.add_argument('--publish',action='store_true');a=p.parse_args();stage(a.repository,a.handoff,a.evidence)
 if a.publish:publish(a.repository,a.handoff)
