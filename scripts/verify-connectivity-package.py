#!/usr/bin/env python3
"""Check production IL2CPP connectivity types, official QR decoder notices, permissions and deep links."""
import argparse,hashlib,json,os,re,subprocess,zipfile
from pathlib import Path
p=argparse.ArgumentParser(description=__doc__);p.add_argument('--apk',type=Path,required=True);p.add_argument('--build-log',type=Path,required=True);a=p.parse_args()
builds=Path(os.environ['RERUN_XR_BUILDS']).resolve();apk=a.apk.resolve()
assert apk.is_relative_to(builds),'APK must remain on configured external builds'
subprocess.run(['python3','scripts/verify-presentation-package.py','--apk',str(apk),'--build-log',str(a.build_log),'--require-labels','--require-recorded-panels'],check=True)
root=Path(__file__).resolve().parents[1]
with zipfile.ZipFile(apk) as package:
 metadata=package.read('assets/bin/Data/Managed/Metadata/global-metadata.dat')
 types=['ConnectWizard','CameraQrScanner','ConnectionTarget','PinRelayResolver','LanDiscovery','QrFrameDecoder','QRCodeReader']
 for value in types:assert value.encode()+b'\0' in metadata,'Connectivity type stripped: '+value
 for removed in ['ConnectionCredentials','PairClient','PairTranscript','PinnedWebSocket']:
  assert removed.encode()+b'\0' not in metadata,'Obsolete pairing type retained: '+removed
 for name in ['LICENSE.txt','NOTICE.txt','PROVENANCE.json']:
  assert package.read('assets/rerun-connectivity/'+name)==(root/'clients/unity/Assets/StreamingAssets/rerun-connectivity'/name).read_bytes(),'QR decoder notice missing or changed: '+name
 original=root/'clients/unity/Assets/Plugins/RerunXR/ZXing/zxing.dll'
 assert hashlib.file_digest(original.open('rb'),'sha256').hexdigest()=='f3b823b6fd6492525a7547989056883def5d43be1e12c4f63fa54df73e3c5cfc','Official QR decoder changed'
tool=sorted((Path(os.environ['ANDROID_HOME'])/'build-tools').glob('*/aapt2'))[-1]
badging=subprocess.check_output([str(tool),'dump','badging',str(apk)],text=True)
for permission in ['INTERNET','ACCESS_NETWORK_STATE','ACCESS_WIFI_STATE','CHANGE_WIFI_MULTICAST_STATE','CAMERA']:
 assert "uses-permission: name='android.permission."+permission+"'" in badging,'Missing connectivity permission: '+permission
assert "uses-feature-not-required: name='android.hardware.camera'" in badging,'Camera must remain optional for PIN/address fallback'
manifest=subprocess.check_output([str(tool),'dump','xmltree','--file','AndroidManifest.xml',str(apk)],text=True)
cleartext=[line.strip() for line in manifest.splitlines() if ':usesCleartextTraffic(' in line]
assert len(cleartext)==1 and re.search(r'=(?:true|\(type 0x12\)0xffffffff)$',cleartext[0]),'Plain LAN connection is disabled in the release manifest'
for required in ['android.intent.action.VIEW','android.intent.category.BROWSABLE','rerun-xr']:
 assert required in manifest,'Connect-code intent missing: '+required
result=dict(result='passed',apk=str(apk),apk_sha256=hashlib.file_digest(apk.open('rb'),'sha256').hexdigest(),connectivity_il2cpp_types=types,official_qr_decoder=True,packaged_apache_notice=True,camera_optional=True,connect_intent=True,hardware_verified=False)
(apk.parent/'connectivity-package-verification.json').write_text(json.dumps(result,indent=2)+'\n');print(json.dumps(result,indent=2))
