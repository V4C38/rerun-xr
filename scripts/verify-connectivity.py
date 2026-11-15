#!/usr/bin/env python3
"""Original source or explicit synthetic SDK fixture -> plain WS/PIN -> production managed client.
Run through scripts/dev. Servers/producers are owned subprocesses; public relays are never registered.
"""
import argparse, hashlib, json, os, re, signal, subprocess, time
from pathlib import Path

def wait_file(path, predicate, deadline, process):
    while time.monotonic()<deadline:
        if process.poll() is not None:
            raise RuntimeError(f"Owned process exited {process.returncode}; inspect {path}")
        if path.exists():
            value=path.read_text(errors="replace")
            result=predicate(value)
            if result:return result
        time.sleep(.05)
    raise TimeoutError(f"Timed out waiting for {path}")

def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--server",type=Path,required=True,help="Immutable checksum-recorded host binary")
    parser.add_argument("--source",type=Path)
    parser.add_argument("--producer",type=Path,help="Explicit SDK synthetic stream-live-fixture binary; requires --mode live")
    parser.add_argument("--mode",choices=["paged","eager","live"],default="paged")
    parser.add_argument("--memory-mib",type=int,default=2048)
    parser.add_argument("--output",type=Path,required=True)
    args=parser.parse_args();repo=Path(__file__).resolve().parents[1]
    builds=Path(os.environ["RERUN_XR_BUILDS"]).resolve();out=args.output.resolve()
    if builds not in out.parents:raise ValueError("Output must stay under configured external builds")
    if not args.server.is_file():raise ValueError("Host binary is missing")
    if args.mode=="live":
        if args.source or not args.producer or not args.producer.is_file():raise ValueError("Live proof requires --producer, without --source")
    elif not args.source or not args.source.is_file() or args.producer:raise ValueError("Recording proof requires --source, without --producer")
    out.mkdir(parents=True,exist_ok=True);log=out/"host.log";env=os.environ.copy();env.pop("RERUN_XR_TOKEN",None)
    command=[str(args.server),"--bind","127.0.0.1:0","--status-bind","127.0.0.1:0","--no-discovery","--no-pin-relay"]
    if args.mode=="live":command += ["--serve","127.0.0.1:0","--live-memory-mib",str(args.memory_mib)]
    else:
        command += ["--file",str(args.source.resolve()),"--replay-memory-mib",str(args.memory_mib),"--paging-cache",str(out/"source-cache")]
        if args.mode=="eager":command += ["--eager-file"]
    processes=[];shutdown=[];started=time.monotonic()
    try:
        with log.open("wb") as output:
            host=subprocess.Popen(command,stdout=output,stderr=subprocess.STDOUT,env=env,cwd=repo);processes.append(host)
            text=wait_file(log,lambda text:text if re.search(r"Open http://127\.0\.0\.1:\d+/",text) else None,time.monotonic()+180,host)
            endpoint=re.search(r"ws://127\.0\.0\.1:(\d+)/rerun-xr",text);status=re.search(r"Open (http://127\.0\.0\.1:\d+/)",text)
            if not endpoint or not status:raise ValueError("Host did not expose its public local listener/status addresses")
            origin=f"http://127.0.0.1:{endpoint[1]}/";extra=[]
            if args.mode=="live":
                ingress=re.search(r"SDK ingress: (rerun\+http://127\.0\.0\.1:\d+/proxy)",text)
                if not ingress:raise ValueError("SDK ingress address missing")
                control=out/"synthetic-control";control.mkdir();producer_log=(out/"producer.log").open("wb")
                producer=subprocess.Popen([str(args.producer),ingress[1],str(control)],stdout=producer_log,stderr=subprocess.STDOUT,env=env,cwd=repo);processes.append(producer)
                wait_file(control/"published",lambda value:value.strip()=="static" or value.strip().isdigit() and int(value)>=9,time.monotonic()+60,producer);extra=[str(control)]
            proof=out/"source-proof.json"
            result=subprocess.run(["dotnet","run","--project",str(repo/"clients/dotnet/RerunXRConnectivity.Tests/RerunXRConnectivity.Tests.csproj"),"--artifacts-path",str(out/"dotnet"),"--","--host",origin,status[1],str(proof),*extra],cwd=repo,env=env,stdout=(out/"managed.log").open("wb"),stderr=subprocess.STDOUT,timeout=180)
            if result.returncode:raise RuntimeError("Production managed connectivity proof failed; inspect managed.log")
            evidence=json.loads(proof.read_text());evidence.update({"source_mode":args.mode,"source_authenticity":"synthetic SDK fixture" if args.mode=="live" else "caller-supplied recording; authenticity and provenance remain in its corpus manifest","server_sha256":hashlib.file_digest(args.server.open("rb"),"sha256").hexdigest(),"elapsed_seconds":time.monotonic()-started})
            if args.source:evidence.update({"source_path":str(args.source.resolve()),"source_sha256":hashlib.file_digest(args.source.open("rb"),"sha256").hexdigest(),"source_bytes":args.source.stat().st_size})
            if args.producer:evidence["producer_sha256"]=hashlib.file_digest(args.producer.open("rb"),"sha256").hexdigest()
            proof.write_text(json.dumps(evidence,indent=2)+"\n")
    finally:
        shutdown_failed=False
        for process in reversed(processes):
            if process.poll() is not None:continue
            begin=time.monotonic();process.send_signal(signal.SIGTERM)
            try:code=process.wait(timeout=8)
            except subprocess.TimeoutExpired:process.kill();process.wait();raise RuntimeError("Owned process exceeded bounded SIGTERM shutdown")
            shutdown.append({"pid":process.pid,"seconds":time.monotonic()-begin,"exit_code":code})
            if process is processes[0] and code != 0:shutdown_failed=True
        (out/"shutdown.json").write_text(json.dumps(shutdown,indent=2)+"\n")
        if shutdown_failed:raise RuntimeError("Owned host or producer reported an unsuccessful shutdown; inspect shutdown.json")
        text=log.read_text(errors="replace") if log.exists() else ""
        if "?token=" in text or "Local session token:" in text:raise RuntimeError("Credentials leaked into redirected host output")
    print("PASS: source → endpoint QR/PIN locator → immediate production session → bounded status/rates; owned shutdown complete")
if __name__=="__main__":main()
