#!/usr/bin/env python3
"""Import pinned Rerun SVG icons and rasterize deterministic 4x UI assets with macOS sips."""
import hashlib,json,re,shutil,subprocess
from pathlib import Path
repo=Path(__file__).resolve().parent.parent
sdk=Path('/Volumes/M2_EXT_1/Development/SDKs/rerun-0.39.0')
source=sdk/'crates/viewer_support/re_ui/data/icons'
assets=repo/'clients/unity/Assets/RerunXRUnityClient'
icons=['view_2d','view_3d','view_timeseries','view_text','container_tabs','play','pause','visible','invisible','filter','chrome_close','chevron','folder','error','reset','zoom_in','zoom_out']
out=assets/'Resources/RerunXR/Icons';out.mkdir(parents=True,exist_ok=True)
temporary=Path('/Volumes/M2_EXT_1/Development/Builds/ui-icons');temporary.mkdir(parents=True,exist_ok=True)
entries=[]
for name in icons:
    original=source/(name+'.svg')
    if not original.exists():
        if name=='reset':original=source/'reset_view.svg'
        if name=='zoom_in':original=source/'add.svg'
        if name=='zoom_out':original=source/'remove.svg'
        if not original.exists():continue
    raw=original.read_bytes();destination=assets/'UI/Sources/Icons'/original.name;shutil.copyfile(original,destination)
    svg=raw.decode();svg=re.sub(r'(<svg[^>]*?width=")[^"]+',r'\g<1>56',svg,count=1);svg=re.sub(r'(<svg[^>]*?height=")[^"]+',r'\g<1>56',svg,count=1)
    generated=temporary/(name+'.svg');generated.write_text(svg)
    subprocess.run(['sips','-s','format','png',str(generated),'--out',str(out/(name+'.png'))],check=True,stdout=subprocess.DEVNULL)
    entries.append({'asset':name,'source':str(original.relative_to(sdk)),'sha256':hashlib.sha256(raw).hexdigest(),'texture_sha256':hashlib.sha256((out/(name+'.png')).read_bytes()).hexdigest()})
provenance={'notices':[], 'rerun_revision':'da3164fcb09437b5b32375460a8626cd3f960ddd','icon_conversion':'macOS sips SVG rasterizer, 56x56 RGBA; source SVGs retained unmodified','icons':entries,'fonts':[]}
for name,url,license in [('Inter-Medium.otf','https://github.com/rerun-io/rerun/blob/da3164fcb09437b5b32375460a8626cd3f960ddd/crates/viewer_support/re_ui/data/Inter-Medium.otf','Inter-OFL.txt'),('JetBrainsMono-Regular.ttf','https://github.com/JetBrains/JetBrainsMono/blob/v2.304/fonts/ttf/JetBrainsMono-Regular.ttf','JetBrainsMono-OFL.txt')]:
    provenance['fonts'].append({'asset':name,'source':url,'sha256':hashlib.sha256((assets/'Resources/RerunXR/Fonts'/name).read_bytes()).hexdigest(),'license':'UI/Licenses/'+license})
for name in ['LICENSE-MIT','LICENSE-APACHE']:
    shutil.copyfile(sdk/name,assets/'UI/Licenses'/('Rerun-'+name+'.txt'))

packaged=assets/'Resources/RerunXR/Licenses';packaged.mkdir(parents=True,exist_ok=True)
for notice in sorted((assets/'UI/Licenses').glob('*.txt')):
    shutil.copyfile(notice,packaged/notice.name)
    provenance['notices'].append({'resource':'RerunXR/Licenses/'+notice.stem,'sha256':hashlib.sha256(notice.read_bytes()).hexdigest()})
(assets/'UI/provenance.json').write_text(json.dumps(provenance,indent=2)+'\n')
shutil.copyfile(assets/'UI/provenance.json',assets/'Resources/RerunXR/Provenance.json')
streaming=assets.parent/'StreamingAssets/rerun-ui-notices';streaming.mkdir(parents=True,exist_ok=True)
for notice in packaged.glob('*.txt'):shutil.copyfile(notice,streaming/notice.name)
shutil.copyfile(assets/'UI/provenance.json',streaming/'provenance.json')
