"""Admission and surround coverage of the actual packaged introduction assets."""
import hashlib
import json
import math
from pathlib import Path
import struct
import unittest
import wave

BRAND = Path(__file__).resolve().parents[1] / 'clients/unity/Assets/RerunXRUnityClient/Resources/RerunXR/Brand'


# Exact generated-byte identity pins; qualification is recorded separately by the pipeline.
HK_SOURCE_SHA='efba185b5e3f49c20a4f464c68c629553ce24e167420b72b79bd9b6b71bee614'
HK_MANIFEST_SHA='2940d1f916d4137593c7ad0844c40c95ca3fad5067a93f01201ca8ffe2bb9a85'
HK_EXCERPT_SHA='ff978f2ce439a1ce9ff8902c13dc3fdda107b2ac2f7b4c2e97542431bcd34e4f'
NUSCENES_SOURCE_SHA='92603b3a6507141af3e9de1bbf8779efcb574ae07f849d1eec37888adc49b4e5'
NUSCENES_MANIFEST_SHA='405dcc164291d586db5d61523e1878711551843b86b7283d5204651f9f2f8a9a'

class OnboardingAssets(unittest.TestCase):
    @unittest.skipUnless((BRAND / 'go2-moving-intro.bytes').is_file(), "Source-derived private APK input is not materialized in this source checkout")
    def test_animated_surround_excerpt(self):
        provenance = json.loads((BRAND / 'go2-moving-intro-provenance.json').read_text())
        self.assertEqual((provenance['source_start_seconds'], provenance['duration_seconds'], provenance['fps']), (12, 6, 10))
        self.assertEqual(provenance['source_manifest_sha256'], HK_MANIFEST_SHA)
        self.assertEqual(provenance['source_rrd_sha256'], HK_SOURCE_SHA)
        self.assertEqual(provenance['source_paths'], ['/world/prior_map', '/world/instantaneous_lidar'])
        self.assertEqual(provenance['frame_count'], 60)
        data=(BRAND / 'go2-moving-intro.bytes').read_bytes()
        self.assertEqual(hashlib.sha256(data).hexdigest(), provenance['output_sha256'])
        self.assertEqual(provenance['output_sha256'], HK_EXCERPT_SHA)
        targets=[row['target_ns'] for row in provenance['current_samples']]
        self.assertEqual(len(targets),60)
        self.assertEqual(targets[0],1778055591584232192)
        self.assertEqual(targets[-1]-targets[0],5_900_000_000)
        self.assertTrue(all(b-a==100_000_000 for a,b in zip(targets,targets[1:])))

        hashes = set()
        with (BRAND / 'go2-moving-intro.bytes').open('rb') as stream:
            magic, frames = struct.unpack('<II', stream.read(8))
            self.assertEqual((magic, frames), (0x31525854, 60))
            for _ in range(frames):
                count, indices = struct.unpack('<II', stream.read(8))
                self.assertTrue(20000 <= count <= 50000)
                self.assertEqual(indices, 0)
                vertices = stream.read(count * 12)
                colors = stream.read(count * 4)
                self.assertEqual(len(colors), count * 4)
                sectors = [0] * 8
                for x, y, z in struct.iter_unpack('<fff', vertices):
                    self.assertTrue(all(math.isfinite(v) for v in (x, y, z)))
                    if y > .25 and .4 < math.hypot(x, z) < 8:
                        sectors[min(7, int((math.atan2(x, z) + math.pi) / (math.pi / 4)))] += 1
                # Reviewed Hong Kong capture: every azimuth sector remains populated;
                # do not impose the retired apartment scan density on this source.
                self.assertGreater(min(sectors), 500, sectors)
                hashes.add(hashlib.sha256(vertices + colors).digest())
            self.assertFalse(stream.read(1))
        self.assertGreater(len(hashes), 20, 'Excerpt must animate authentic changing scans; repeated source samples are valid')

    @unittest.skipUnless((BRAND / 'go2-moving-intro.bytes').is_file(), "Source-derived private APK input is not materialized in this source checkout")
    def test_immersive_camera_coverage_and_depth(self):
        import math
        data=(BRAND/'go2-moving-intro.bytes').read_bytes();offset=8
        c,s=math.cos(math.radians(75)),math.sin(math.radians(75))
        for frame in range(60):
            n,indices=struct.unpack_from('<II',data,offset);offset+=8
            points=struct.iter_unpack('<fff',data[offset:offset+n*12]);offset+=n*16+indices*4
            visible=0;cells=set();depth=[0,0,0]
            for x,y,z in points:
                x,z=c*x-s*z,s*x+c*z;y-=.8
                if z>.2 and abs(x)<z*.625*4/3 and abs(y)<z*.625:
                    visible+=1;cells.add((int((x/z/(.625*4/3)+1)*20),int((y/z/.625+1)*15)))
                    depth[0 if z<1.5 else 1 if z<3 else 2]+=1
            self.assertGreater(visible,5000,frame)
            self.assertGreater(len(cells),500,frame)
            # This Hong Kong observer has fewer near points than the former apartment.
            # Keep all three depth layers populated without modifying source geometry.
            self.assertGreater(min(depth),150,frame)

    def test_second_excerpt_uses_nuscenes_and_no_retired_data_remains(self):
        for retired in ('arkit-scenes-intro*','pandaset-intro*'):
            self.assertFalse(list(BRAND.glob(retired)))
        provenance=json.loads((BRAND/'nuscenes-intro-provenance.json').read_text())
        self.assertEqual(provenance['source_manifest_sha256'],NUSCENES_MANIFEST_SHA)
        self.assertEqual(provenance['source_rrd_sha256'],NUSCENES_SOURCE_SHA)
        self.assertEqual(provenance['source_paths'],['/world/lidar/static','/world/lidar/moving'])
        self.assertEqual((provenance['frame_count'],provenance['fps'],provenance['duration_seconds']),(1,0,0))
        data=(BRAND/'nuscenes-intro.bytes').read_bytes()
        self.assertEqual(hashlib.sha256(data).hexdigest(),provenance['output_sha256'])
        magic,frames,count,indices=struct.unpack_from('<IIII',data)
        self.assertEqual((magic,frames,count,indices),(0x31525854,1,40000,0))
        self.assertEqual(len(data),16+count*16)
        points=list(struct.iter_unpack('<fff',data[16:16+count*12]))
        self.assertTrue(all(math.isfinite(v) for point in points for v in point))
        spans=[max(p[axis] for p in points)-min(p[axis] for p in points) for axis in range(3)]
        self.assertAlmostEqual(max(spans),.32,places=6)
        self.assertGreater(sum(span>.1 for span in spans),1)

    @unittest.skipUnless((BRAND / 'StartupPoints.bytes').is_file(), "Source-derived private APK input is not materialized in this source checkout")
    def test_individually_revealed_startup_points(self):
        data = (BRAND / 'StartupPoints.bytes').read_bytes()
        count, = struct.unpack_from('<I', data)
        self.assertEqual(count, 1280)
        points = list(struct.iter_unpack('<ffffBBBB', data[4:]))
        self.assertEqual(len(points), count)
        self.assertGreater(len({round(p[3], 5) for p in points}), 1200)
        self.assertGreater(max(p[2] for p in points) - min(p[2] for p in points), .9)

    def test_document_illustration_cutouts(self):
        import zlib
        for name in ('Go2RobotIllustration',):
            data=(BRAND/(name+'.png')).read_bytes()
            self.assertEqual(data[:8],b'\x89PNG\r\n\x1a\n')
            width,height,depth,kind=struct.unpack_from('>IIBB',data,16)
            self.assertEqual((depth,kind),(8,6),name)
            offset=8;compressed=bytearray()
            while offset<len(data):
                size,=struct.unpack_from('>I',data,offset);tag=data[offset+4:offset+8]
                if tag==b'IDAT':compressed.extend(data[offset+8:offset+8+size])
                offset+=size+12
            raw=zlib.decompress(compressed);stride=width*4;previous=bytearray(stride);alpha_min=255;alpha_max=0
            for y in range(height):
                start=y*(stride+1);mode=raw[start];row=bytearray(raw[start+1:start+1+stride])
                for x in range(stride):
                    left=row[x-4] if x>=4 else 0;up=previous[x];corner=previous[x-4] if x>=4 else 0
                    if mode==1:predict=left
                    elif mode==2:predict=up
                    elif mode==3:predict=(left+up)//2
                    elif mode==4:
                        p=left+up-corner;a,b,c=abs(p-left),abs(p-up),abs(p-corner)
                        predict=left if a<=b and a<=c else up if b<=c else corner
                    else:predict=0
                    row[x]=(row[x]+predict)&255
                alpha_min=min(alpha_min,min(row[3::4]));alpha_max=max(alpha_max,max(row[3::4]));previous=row
            self.assertEqual(alpha_min,0,name);self.assertGreater(alpha_max,0,name)

    def test_soft_original_audio(self):
        with wave.open(str(BRAND / 'Startup.wav')) as stream:
            self.assertEqual((stream.getnchannels(), stream.getsampwidth(), stream.getframerate()), (2, 2, 48000))
            self.assertAlmostEqual(stream.getnframes() / stream.getframerate(), 3.5)
            samples = [sample[0] for sample in struct.iter_unpack('<h', stream.readframes(stream.getnframes()))]
        self.assertLess(max(abs(v) for v in samples), 12000)
        self.assertLess(abs(sum(samples) / len(samples)), 10)

    def test_official_go2_model_and_illustration(self):
        provenance = json.loads((BRAND / 'Go2Robot-provenance.json').read_text())
        data = (BRAND / 'Go2Robot.bytes').read_bytes()
        self.assertEqual(hashlib.sha256(data).hexdigest(), provenance['output_sha256'])
        magic, frames, vertices, indices = struct.unpack_from('<IIII', data)
        self.assertEqual((magic, frames), (0x31525854, 1))
        self.assertTrue(10000 < vertices < 600000)
        self.assertEqual(indices, vertices)
        self.assertEqual(len(data), 16 + vertices * 16 + indices * 4)
        for index, in struct.iter_unpack('<I', data[16 + vertices * 16:]):
            self.assertLess(index, vertices)
        self.assertIn('BSD 3-Clause', (BRAND / 'Go2Robot-LICENSE.txt').read_text())
        illustration = (BRAND / 'Go2RobotIllustration.png').read_bytes()
        self.assertEqual(illustration[:8], b'\x89PNG\r\n\x1a\n')
        self.assertEqual(struct.unpack_from('>II', illustration, 16), (1024, 640))
