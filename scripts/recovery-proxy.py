#!/usr/bin/env python3
"""Owned loopback fault proxy for real-source recovery qualification. Does not inspect/store payloads."""
import argparse, asyncio, contextlib, json, secrets
from pathlib import Path
from websockets.asyncio.client import connect
from websockets.asyncio.server import serve

class Proxy:
    def __init__(self, upstream, nonce):
        self.upstream, self.nonce = upstream, nonce
        self.online = True
        self.sockets = set()
        self.accepted = self.dropped = self.messages = 0
    async def relay(self, downstream):
        self.accepted += 1
        if not self.online:
            await downstream.close(1013, "Owned offline recovery test")
            return
        try:
            async with connect(self.upstream, max_size=64*1024*1024+24, max_queue=2, write_limit=65536, open_timeout=10, close_timeout=1) as upstream:
                self.sockets.add(downstream)
                async def copy(source, target):
                    async for value in source:
                        self.messages += 1
                        await target.send(value)
                tasks = [asyncio.create_task(copy(downstream, upstream)), asyncio.create_task(copy(upstream, downstream))]
                try:
                    await asyncio.wait(tasks, return_when=asyncio.FIRST_COMPLETED)
                finally:
                    for task in tasks: task.cancel()
                    await asyncio.gather(*tasks, return_exceptions=True)
        except Exception:
            with contextlib.suppress(Exception): await downstream.close(1012, "Owned upstream interruption")
        finally:
            self.sockets.discard(downstream)
    async def control(self, reader, writer):
        try:
            request = await asyncio.wait_for(reader.readuntil(b"\r\n\r\n"), 2)
            if len(request)>4096: raise ValueError("oversized control")
            method, target, _ = request.split(b"\r\n",1)[0].decode("ascii").split(" ")
            command, separator, nonce = target.lstrip("/").partition("?")
            if method != "POST" or not separator or not secrets.compare_digest(nonce, self.nonce) or command not in ("drop", "offline", "online", "status"):
                body, status = b"Rejected", "403 Forbidden"
            else:
                if command=="offline": self.online=False
                if command=="online": self.online=True
                if command in ("drop", "offline"):
                    sockets=list(self.sockets);self.dropped += len(sockets)
                    await asyncio.gather(*(socket.close(1012, "Owned real transport interruption") for socket in sockets), return_exceptions=True)
                body=json.dumps(dict(online=self.online,accepted=self.accepted,dropped=self.dropped,messages=self.messages,active=len(self.sockets))).encode();status="200 OK"
            writer.write(f"HTTP/1.1 {status}\r\nContent-Length: {len(body)}\r\nConnection: close\r\n\r\n".encode()+body)
            await writer.drain()
        except Exception: pass
        finally:
            writer.close();await writer.wait_closed()

async def main():
    parser=argparse.ArgumentParser();parser.add_argument("--upstream",required=True);parser.add_argument("--port",type=int,default=8819);parser.add_argument("--control-port",type=int,default=8820);parser.add_argument("--nonce",required=True);args=parser.parse_args()
    if not args.upstream.startswith(("ws://127.0.0.1:","ws://localhost:")):raise SystemExit("Use an owned loopback host; production pairing/trust must not be proxied")
    if len(args.nonce)<24:raise SystemExit("Use a fresh memory-only control nonce of at least24 characters")
    proxy=Proxy(args.upstream,args.nonce)
    async with serve(proxy.relay,"127.0.0.1",args.port,max_size=64*1024*1024+24,max_queue=2,write_limit=65536,close_timeout=1),await asyncio.start_server(proxy.control,"127.0.0.1",args.control_port,limit=4096) as control:
        print(json.dumps(dict(ready=True,loopback_port=args.port,control_port=args.control_port,payload_logging=False)),flush=True)
        await asyncio.Future()
if __name__=="__main__":asyncio.run(main())
