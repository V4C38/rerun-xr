"""Independent stdlib wire/source oracle. No Rust/C# production encoder imports."""
import json,math,pathlib,struct,unittest
ROOT=pathlib.Path(__file__).parent
f32=lambda v:struct.unpack('<f',struct.pack('<f',v))[0]
def clean(v):return v if math.isfinite(v) and v>0 else 0.
def capsule_ratio(length,radius):
    radius=clean(f32(radius))
    if radius==0:return None
    ratio=clean(f32(f32(length)/radius))
    # positive Rust f32::round matches floor(+0.5), including half-way values.
    return f32(math.floor(f32(ratio*16)+.5)/16)
def compose(a,b):
    return [sum(a[k*3+r]*b[c*3+k] for k in range(3))+(a[9+r] if c==3 else 0)for c in range(4)for r in range(3)]
identity=[1,0,0,0,1,0,0,0,1,0,0,0]
pose=[1.,2.,3.,0.,0.,0.,1.,-.25,.25,.25]
body=struct.pack('<BB2xI10f4Bf',2,2,1,*pose,255,0,0,128,8.)
(ROOT/'capsules.json').write_text(json.dumps({'definition':'minor1 INST Capsule flag2; TRS40 RGBA4 normalized_segment_length4; record48','hex':body.hex(),'pose':pose,'rgba':[255,0,0,128],'length_ratio':8.},indent=2)+'\n')
world=[0,0,0,.5,2,0,0,0,3,10,20,30]
p=identity[:];p[9]=2;p[10]=4
(ROOT/'source.json').write_text(json.dumps({'singular_world':world,'local_pose':p,'world_pose':compose(world,p),'join':{'shape_count':2,'pose_count':2,'center_count':3,'count':3,'x':[21,32,33]},'capsule_ratios':[[2,.25,8],[1.01,.25,4.0625],[-1,.25,0],[2,0,None]],'global_admission':{'per_entity':256,'total':257,'counts':[300,2,0],'keep':[256,1,0],'suppressed':[False,False,True]}},indent=2)+'\n')
class OracleTests(unittest.TestCase):
    def test_ratio_native_f32_and_pinned_granularity(self):
        source=json.loads((ROOT/'source.json').read_text())
        for l,r,expected in source['capsule_ratios']:self.assertEqual(capsule_ratio(l,r),expected)
    def test_independent_wire_offsets(self):
        self.assertEqual(len(body),56);self.assertEqual(body[:8],bytes([2,2,0,0,1,0,0,0]))
        self.assertEqual(struct.unpack_from('<f',body,52)[0],8.)
    def test_exact_singular_world_composition_without_inverse(self):
        self.assertEqual(compose(world,p),[0,0,0,.5,2,0,0,0,3,12,28,30])
    def test_zip_is_not_cartesian(self):
        centers=[1,2,3];poses=[10,20];self.assertEqual([10+min(centers[i],3)+poses[min(i,1)]for i in range(3)],[21,32,33])
if __name__=='__main__':unittest.main()
