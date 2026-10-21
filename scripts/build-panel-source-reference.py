#!/usr/bin/env python3
"""Independent analytical oracle for the SDK rich-panel fixture (synthetic)."""
import argparse,hashlib,json,math,struct
from pathlib import Path

def f32(value):return struct.unpack('<f',struct.pack('<f',value))[0]

def main():
    args=argparse.ArgumentParser();args.add_argument('source',type=Path);args.add_argument('output',type=Path);options=args.parse_args()
    base=1_800_000_000_000_000_001;step=10_000_003;frame=10;t=base+frame*step
    values=[{'path':'/signals/lines','column':0,'value':f32(math.sin(frame*.17)*5),'unit':''},{'path':'/signals/lines','column':1,'value':f32(frame*.1),'unit':''},{'path':'/signals/points','column':0,'value':f32(frame*.02),'unit':''}]
    for column,(value,variance)in enumerate([(100+frame,4+frame*.1),(200-frame*.25,16)]):
        values.append({'path':'/signals/pressure','column':column,'value':f32(value),'unit':'Pa','band_low':f32(value-math.sqrt(variance)),'band_high':f32(value+math.sqrt(variance))})
    source=options.source.resolve();metadata={'schema':1,'synthetic':True,'authentic_demo_evidence':False,'source':str(source),'source_sha256':hashlib.sha256(source.read_bytes()).hexdigest(),'timeline':'recording','base':base,'step':step,'window':[t,t+1],'signals':values,'log_rows':168,'error_rows':15,'document_running_time':base+50*step,'document_clear_time':base+100*step,'document_restore_time':base+130*step,'unicode':['中文','日本語','한글','😀','🚀'],'authoritative_formulas':'Independent Python math and IEEE f32 packing; source is SDK fixture, not an authentic demo'}
    options.output.parent.mkdir(parents=True,exist_ok=True);options.output.write_text(json.dumps(metadata,indent=2,ensure_ascii=False)+'\n');print(options.output)
if __name__=='__main__':main()
