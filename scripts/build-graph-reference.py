#!/usr/bin/env python3
"""Extract the observed Zachary matrix from the pinned official NetworkX BSD source.

This creates an independent JSON oracle. The SDK exporter logs these exact
relationships; synthetic edge/clear cases are labelled separately in that RRD.
"""
import argparse,ast,hashlib,json,os,urllib.request
from pathlib import Path

TAG='networkx-3.4.2'
URL=f'https://raw.githubusercontent.com/networkx/networkx/{TAG}/networkx/generators/social.py'
LICENSE=f'https://raw.githubusercontent.com/networkx/networkx/{TAG}/LICENSE.txt'
def main():
    base=Path(os.environ.get('RERUN_XR_BUILDS','/Volumes/M2_EXT_1/Development/Builds'))/'graph-next/corpus'
    p=argparse.ArgumentParser(description=__doc__);p.add_argument('--directory',type=Path,default=base);p.add_argument('--fetch',action='store_true');args=p.parse_args();args.directory.mkdir(parents=True,exist_ok=True)
    source=args.directory/'networkx-social-3.4.2.py';license=args.directory/'NETWORKX-LICENSE.txt'
    if args.fetch:
        for url,path in [(URL,source),(LICENSE,license)]:
            with urllib.request.urlopen(url,timeout=30) as response:data=response.read(2*1024*1024+1)
            assert len(data)<=2*1024*1024,'Source download exceeds bound'
            path.write_bytes(data)
    tree=ast.parse(source.read_text());function=next(n for n in tree.body if isinstance(n,ast.FunctionDef) and n.name=='karate_club_graph')
    values={n.targets[0].id:ast.literal_eval(n.value) for n in function.body if isinstance(n,ast.Assign) and isinstance(n.targets[0],ast.Name) and n.targets[0].id in ('zacharydat','club1')}
    matrix=[[int(v) for v in line.split()] for line in values['zacharydat'].splitlines()];assert len(matrix)==34 and all(len(row)==34 for row in matrix)
    edges={}
    # Match NetworkX's source traversal, including asymmetric source weights.
    for a,row in enumerate(matrix):
        for b,weight in enumerate(row):
            if weight>0:edges[tuple(sorted((a,b)))]=weight
    assert len(edges)==78
    result={'dataset':'Zachary karate club observed social network (1977)','upstream':URL,'documentation':'https://networkx.org/documentation/networkx-3.4.1/reference/generated/networkx.generators.social.karate_club_graph.html','license':'BSD-3-Clause (NetworkX source distribution)','source_sha256':hashlib.sha256(source.read_bytes()).hexdigest(),'license_sha256':hashlib.sha256(license.read_bytes()).hexdigest(),'nodes':[{'id':str(i),'club':'Mr. Hi' if i in values['club1'] else 'Officer','rgba':[75,160,245,255] if i in values['club1'] else [245,152,66,255]} for i in range(34)],'edges':[{'source':str(a),'target':str(b),'weight':weight} for (a,b),weight in sorted(edges.items())],'provenance':'Original empirical adjacency/club membership preserved; source edge weights retained here. SDK styles/layout are derived presentation. Synthetic geometry/clear cases live under separate source path, never described as empirical events.'}
    output=args.directory/'source-reference.json';output.write_text(json.dumps(result,indent=2)+'\n');print('Observed source oracle:34people/78ties; '+str(output))
if __name__=='__main__':main()
