#!/usr/bin/env python3
"""Read original SDK fixture Transform3D poses through the authenticated production WebSocket.
The fixture and any loopback adapter are synthetic supplemental evidence, never a robot arrival claim.
"""
import argparse,asyncio,hashlib,json,time
from pathlib import Path
import websockets
async def run(args):
    config=json.loads(args.navigation.read_text());expected_store=config['store_id'];cases=[]
    async with websockets.connect(args.url,max_size=64*1024*1024,open_timeout=10) as ws:
        await ws.send(json.dumps({'type':'hello_request','protocol':'rerun-xr/1','max_minor':1,'token':args.token,'ts_client':time.time(),'extensions':['selection','multi_view','retained_placements','paged_replay']})+'\n')
        async def until(predicate):
            async with asyncio.timeout(20):
                async for raw in ws:
                    if isinstance(raw,bytes):continue
                    frame=json.loads(raw)
                    if frame.get('type')=='error':raise RuntimeError(frame)
                    if predicate(frame):return frame
            raise RuntimeError('WebSocket closed')
        hello=await until(lambda f:f.get('type')=='hello')
        policy=hello.get('capabilities',{}).get('writeback',{}).get('goal_feedback')
        assert policy and policy['store_id']==expected_store and policy['pose_path']=='/robot'
        await until(lambda f:f.get('type')=='scene')
        for index,cursor in enumerate([19,250,19,300,179,180],1):
            await ws.send(json.dumps({'type':'time_request','timeline':'frame','t':cursor,'mode':'paused','speed':1})+'\n')
            await until(lambda f:f.get('type')=='scene'and f.get('t')==cursor)
            await asyncio.sleep(.22)
            # Extra untrusted coordinates are ignored; only host-configured original W is observed.
            await ws.send(json.dumps({'type':'navigation_pose_request','request_id':index,'pose_path':'/invented','planner_position':[999,999,999]})+'\n')
            frame=await until(lambda f:f.get('type')=='navigation_pose'and f.get('request_id')==index)
            context={'case':index,'requested_cursor':cursor,'response':frame}
            args.output.parent.mkdir(parents=True,exist_ok=True)
            args.output.with_name(args.output.stem+'-last-response.json').write_text(json.dumps(context,indent=2)+'\n')
            assert frame['ok'] and frame['store_id']==expected_store and frame['timeline']=='frame',context
            assert frame['pose_path']=='/robot'and frame['frame_id']=='world'and frame['cursor']==cursor
            expected=0 if cursor<180 else 1 if cursor<240 else 2
            assert frame['planner_position']==[expected,0,0] and frame['source_time']==cursor
            assert frame['physical_arrival_verified']is False
            cases.append({'cursor':cursor,'original_source_time':frame['source_time'],'planner_position':frame['planner_position']})
    report={'result':'passed','synthetic_sdk_fixture':True,'source_sha256':hashlib.sha256(args.source.read_bytes()).hexdigest(),'navigation_sha256':hashlib.sha256(args.navigation.read_bytes()).hexdigest(),'cases':cases,'untrusted_pose_path_and_coordinates_ignored':True,'robot_connected':False,'physical_arrival_verified':False}
    args.output.parent.mkdir(parents=True,exist_ok=True);args.output.write_text(json.dumps(report,indent=2)+'\n')
def main():
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('--url',required=True);p.add_argument('--token',required=True);p.add_argument('--source',type=Path,required=True);p.add_argument('--navigation',type=Path,required=True);p.add_argument('--output',type=Path,required=True);a=p.parse_args();asyncio.run(run(a))
if __name__=='__main__':main()
