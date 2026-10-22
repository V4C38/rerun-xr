#!/usr/bin/env python3
"""Copy a local Homebrew engine to a fresh test prefix; never run a global install."""
from __future__ import annotations
import argparse,hashlib,json,os,platform,subprocess
from pathlib import Path

def main():
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('--from',dest='source',type=Path,required=True);p.add_argument('--prefix',type=Path,required=True);a=p.parse_args();source=a.source.resolve();prefix=a.prefix.resolve()
 assert platform.system()=='Darwin','This APFS copy helper is macOS-only';assert prefix not in [source,Path('/opt/homebrew'),Path('/usr/local')]and not prefix.exists(),'A fresh isolated prefix is required';assert(source/'bin/brew').is_file()
 (prefix/'bin').mkdir(parents=True);(prefix/'Library').mkdir()
 for relative in ['bin/brew','Library/Homebrew','.github']:
  item=source/relative
  assert item.exists(),'Incomplete Homebrew engine: '+str(item)
  subprocess.run(['/bin/cp','-cR',str(item),str(prefix/relative)],check=True)
 for item in source.glob('LICENSE*'):
  if item.is_file():subprocess.run(['/bin/cp','-c',str(item),str(prefix/item.name)],check=True)
 env=dict(os.environ,HOMEBREW_NO_AUTO_UPDATE='1',HOMEBREW_NO_ANALYTICS='1',HOMEBREW_CACHE=str(prefix/'test-cache'),HOMEBREW_LOGS=str(prefix/'test-logs'),HOMEBREW_TEMP=str(prefix/'test-temp'),HOMEBREW_BUNDLE_USER_CACHE=str(prefix/'test-bundle-cache'),BUNDLE_USER_HOME=str(prefix/'test-bundle-user'))
 actual=subprocess.check_output([str(prefix/'bin/brew'),'--prefix'],env=env,text=True,timeout=120).strip();assert Path(actual).resolve()==prefix,'Homebrew escaped its isolated prefix'
 commit=subprocess.check_output(['git','-C',str(source),'rev-parse','HEAD'],text=True).strip();report=dict(source=str(source),source_commit=commit,prefix=str(prefix),brew_sha256=hashlib.sha256((prefix/'bin/brew').read_bytes()).hexdigest(),global_install=False)
 (prefix/'test-engine-provenance.json').write_text(json.dumps(report,indent=2)+'\n');print(json.dumps(report,indent=2))
if __name__=='__main__':main()
