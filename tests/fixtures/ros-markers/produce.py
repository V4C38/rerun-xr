#!/usr/bin/env python3
"""Independent ROS 2 CDR1 Marker producer using only Python's struct module."""
import json
import struct
from pathlib import Path

class Cdr:
    def __init__(self, little):
        self.order = '<' if little else '>'
        self.data = bytearray(b'\x00\x01\x00\x00' if little else b'\x00\x00\x00\x00')
    def scalar(self, kind, value):
        alignment = struct.calcsize(kind)
        self.data.extend(b'\0' * (-(len(self.data)-4) % alignment))
        self.data.extend(struct.pack(self.order+kind, value))
    def string(self, value):
        encoded=value.encode()+b'\0'
        self.scalar('I',len(encoded)); self.data.extend(encoded)
    def header(self):
        self.scalar('i',1700000000);self.scalar('I',123456789);self.string('map')
    def vector(self, values):
        for value in values:self.scalar('d',value)
    def marker(self, modern, action=0, bad=False, marker_id=-7):
        self.header();self.string('hand/left');self.scalar('i',marker_id)
        self.scalar('i',7);self.scalar('i',action)
        self.vector([float('nan') if bad else 1,2,3]);self.vector([0,0,0,1]);self.vector([.1,.2,.3])
        for value in [1,.5,.25,.75]:self.scalar('f',value)
        self.scalar('i',2);self.scalar('I',5);self.scalar('B',1)
        self.scalar('I',2);self.vector([0,0,0]);self.vector([1,2,3])
        self.scalar('I',2)
        for value in [1,0,0,1,0,1,0,.5]:self.scalar('f',value)
        if modern:
            self.string('embedded://texture');self.header();self.string('png')
            self.scalar('I',3);self.data.extend(b'PNG')
            self.scalar('I',2)
            for value in [0,0,1,1]:self.scalar('f',value)
        self.string('actual source label');self.string('embedded://part.glb')
        if modern:
            self.string('part.glb');self.scalar('I',4);self.data.extend(b'glTF')
        self.scalar('B',1)

vectors=[]
for little in [True,False]:
    for modern in [False,True]:
        for array in [False,True]:
            c=Cdr(little)
            if array:c.scalar('I',1)
            c.marker(modern)
            vectors.append(dict(name=f'{"le" if little else "be"}-{"modern" if modern else "classic"}-{"array" if array else "marker"}',
                modern=modern,array=array,hex=c.data.hex()))
Path(__file__).with_name('goldens.json').write_text(json.dumps(vectors,indent=2)+'\n')

# Structurally valid mixed array: bad ADD must not suppress valid siblings or DELETE.
c=Cdr(True);c.scalar('I',3)
c.marker(False,marker_id=1)
c.marker(False,bad=True,marker_id=2)
c.marker(False,action=2,bad=True,marker_id=3)
Path(__file__).with_name('invalid-add-array.json').write_text(json.dumps({'hex':c.data.hex()},indent=2)+'\n')
