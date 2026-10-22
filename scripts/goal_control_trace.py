"""Owned loopback-only transparent diagnostic relay. Never records credentials or payload bodies."""
import asyncio,json,threading,time
from pathlib import Path
import websockets
class GoalControlTrace:
    def __init__(self,upstream,output,secret):
        self.secret=secret;self.upstream=upstream;self.output=Path(output);self.ready=threading.Event();self.records=[];self.error=None;self.loop=None;self.stopping=None;self.active=False;self.port=None;self.byte_count=0
        self.thread=threading.Thread(target=self._run,name='goal-control-trace',daemon=True);self.thread.start()
        if not self.ready.wait(10):raise TimeoutError('Control trace startup')
        if self.error:raise RuntimeError(self.error)
    def _run(self):
        try:asyncio.run(self._serve())
        except BaseException as error:self.error=type(error).__name__+': '+str(error)[:256];self.ready.set()
    def _record(self,direction,raw):
        if not isinstance(raw,str):return
        try:frame=json.loads(raw)
        except (ValueError,TypeError):return
        if not isinstance(frame,dict):return
        kind=frame.get('type')
        allowed={'time_request','step_request','subscribe_request','time','scene','error','network_budget_ack','navigation_pose_request','navigation_pose','writeback_request','writeback'}
        if kind not in allowed:return
        # Goal coordinates, recording bodies, hello/token and arbitrary source attributes are excluded.
        keys={'type','request_id','timeline','t','cursor','mode','speed','ts_server','direction','view_ids','ok','code','reason','message','views','visible_views','kind','source_time','physical_arrival_verified'}
        safe={key:value for key,value in frame.items() if key in keys}
        for key,value in list(safe.items()):
            if isinstance(value,str):safe[key]=value[:512]
            elif isinstance(value,list):safe[key]=value[:64]
            elif isinstance(value,dict):safe.pop(key)
        record={'direction':direction,'monotonic_seconds':time.monotonic(),**safe};encoded=json.dumps(record)
        if len(self.records)>=16384 or self.byte_count+len(encoded)>2*1024*1024:
            self.error='Bounded control trace capacity exhausted';return
        self.byte_count+=len(encoded);self.records.append(record)
        self.output.write_text((json.dumps(self.records,indent=2)+'\n').replace(self.secret,'<redacted>'))
    async def _serve(self):
        self.loop=asyncio.get_running_loop();self.stopping=asyncio.Event()
        async def handler(client):
            if self.active:await client.close(code=1013,reason='Single diagnostic client');return
            self.active=True
            try:
                async with websockets.connect(self.upstream,max_size=64*1024*1024,max_queue=1,close_timeout=2,open_timeout=10) as host:
                    async def pipe(source,target,direction):
                        async for raw in source:self._record(direction,raw);await target.send(raw)
                    tasks=[asyncio.create_task(pipe(client,host,'client_to_host')),asyncio.create_task(pipe(host,client,'host_to_client'))]
                    try:await asyncio.wait(tasks,return_when=asyncio.FIRST_COMPLETED)
                    finally:
                        for task in tasks:task.cancel()
                        await asyncio.gather(*tasks,return_exceptions=True)
            finally:self.active=False
        async with websockets.serve(handler,'127.0.0.1',0,max_size=64*1024*1024,max_queue=1,close_timeout=2) as server:
            self.port=server.sockets[0].getsockname()[1];self.ready.set();await self.stopping.wait()
    def close(self):
        if self.loop and self.stopping:self.loop.call_soon_threadsafe(self.stopping.set)
        self.thread.join(10)
        if self.thread.is_alive():raise RuntimeError('Control trace did not stop')
