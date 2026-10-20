using System;
using System.Collections.Generic;
using System.Linq;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.Rendering;

namespace RerunXR.Presentation
{
    /// <summary>Shared immutable instances; bounded admission, incremental construction and 256-instance draws.</summary>
    public sealed class InstanceRenderer : MonoBehaviour
    {
        public Material material;
        public int RenderLayer;
        public Camera RenderCamera;
        public PointRenderer points;
        public MotionSystem motion;
        public readonly List<ulong> Visible = new List<ulong>();
        const long Limit = 32 * 1024 * 1024;
        const int BatchSize = 256, ConstructionBytesPerRecord = 192;
        sealed class Batch
        {
            public int Offset;
            public Matrix4x4[] Matrices;
            public Vector4[] Colors;
        }
        sealed class Resource
        {
            public InstanceWire Wire;
            public readonly List<Batch> Batches = new List<Batch>();
            public int Built;
            public Vector3 Min = Vector3.one * float.PositiveInfinity, Max = Vector3.one * float.NegativeInfinity;
            public long Bytes;
            public bool Complete => Built == Wire.Count;
        }
        readonly Dictionary<ulong, Resource> resources = new Dictionary<ulong, Resource>();
        readonly LinkedList<ulong> lru = new LinkedList<ulong>();
        readonly Dictionary<Primitive, Mesh> meshes = new Dictionary<Primitive, Mesh>();
        readonly Matrix4x4[] matrices = new Matrix4x4[BatchSize];
        readonly Vector4[] colors = new Vector4[BatchSize];
        MaterialPropertyBlock properties;
        long residentBytes;
        public long ResidentBytes => residentBytes;
        public int LastConstructedRecords { get; private set; }
        public int ResidentResources => resources.Count;
        void Awake()
        {
            properties = new MaterialPropertyBlock();
            if (material == null) material = new Material(Shader.Find("RerunXR/Instances"));
            else material = Instantiate(material);
            material.enableInstancing = true;
            foreach (Primitive primitive in Enum.GetValues(typeof(Primitive))) meshes[primitive] = Build(primitive);
        }
        public bool Apply(IEnumerable<ulong> ids, BlobCache cache, int uploadBytes)
        {
            var required = new HashSet<ulong>(ids); LastConstructedRecords=0;
            // Drop obsolete partial builds immediately. Complete immutable resources use LRU.
            foreach(var id in resources.Keys.Where(id=>!required.Contains(id) && !resources[id].Complete).ToArray()) Remove(id);
            foreach (var id in required)
            {
                if (!resources.TryGetValue(id,out var resource))
                {
                    var frame=cache.Get(id);if(frame==null)continue;
                    var header=BinaryHeader.Read(frame);
                    if(header.FourCC!="INST" || header.PayloadLength<8)throw new InvalidOperationException("Expected INST payload");
                    var count=BitConverter.ToUInt32(frame,28);
                    if(8L+count*44L!=header.PayloadLength)throw new InvalidOperationException("Invalid INST count");
                    // Validate count and reserve all residency before materializing even one record.
                    var bytes=512L+frame.Length+count*256L;
                    if(bytes>Limit)throw new InvalidOperationException("INST exceeds geometry residency budget");
                    while(residentBytes+bytes>Limit)
                    {
                        var victim=lru.First;
                        while(victim!=null && required.Contains(victim.Value))victim=victim.Next;
                        if(victim==null)throw new InvalidOperationException("Visible instances exceed geometry residency budget");
                        Remove(victim.Value);
                    }
                    resource=new Resource {Wire=new InstanceWire(frame),Bytes=bytes};
                    resources.Add(id,resource);lru.AddLast(id);residentBytes+=bytes;
                }
                lru.Remove(id);lru.AddLast(id);
                while(!resource.Complete && uploadBytes>=ConstructionBytesPerRecord)
                {
                    var count=Math.Min(BatchSize,Math.Min(resource.Wire.Count-resource.Built,uploadBytes/ConstructionBytesPerRecord));
                    var batch=new Batch {Offset=resource.Built,Matrices=new Matrix4x4[count],Colors=new Vector4[count]};
                    for(var i=0;i<count;i++)
                    {
                        var index=resource.Built+i;var wire=resource.Wire;
                        var matrix=Matrix4x4.TRS(new Vector3(wire.Float(index,0),wire.Float(index,1),wire.Float(index,2)),new Quaternion(wire.Float(index,3),wire.Float(index,4),wire.Float(index,5),wire.Float(index,6)),new Vector3(wire.Float(index,7),wire.Float(index,8),wire.Float(index,9)));
                        batch.Matrices[i]=matrix;
                        var rgba=wire.Color(index);batch.Colors[i]=new Color((rgba&255)/255f,((rgba>>8)&255)/255f,((rgba>>16)&255)/255f,(rgba>>24)/255f).linear;
                        var bounds=wire.ScreenSpace?new Bounds(new Vector3(0,0,.5f),new Vector3(.001f,.001f,1)):meshes[wire.Primitive].bounds;
                        for(var corner=0;corner<8;corner++)
                        {
                            var point=matrix.MultiplyPoint3x4(bounds.center+Vector3.Scale(bounds.extents,new Vector3((corner&1)==0?-1:1,(corner&2)==0?-1:1,(corner&4)==0?-1:1)));
                            resource.Min=Vector3.Min(resource.Min,point);resource.Max=Vector3.Max(resource.Max,point);
                        }
                    }
                    resource.Batches.Add(batch);resource.Built+=count;LastConstructedRecords+=count;uploadBytes-=count*ConstructionBytesPerRecord;
                }
            }
            return required.All(id=>resources.TryGetValue(id,out var resource) && resource.Complete);
        }
        void Remove(ulong id) {residentBytes-=resources[id].Bytes;resources.Remove(id);lru.Remove(id);}
        public bool TryBounds(ulong id,out Vector3 min,out Vector3 max)
        {
            if(resources.TryGetValue(id,out var resource) && resource.Complete && resource.Built>0){min=resource.Min;max=resource.Max;return true;}
            min=max=default;return false;
        }
        void LateUpdate()
        {
            if(points==null || motion==null || motion.Visibility==WorkspaceVisibility.Hidden)return;
            var scene=transform.localToWorldMatrix*points.wireToUnity*Matrix4x4.Translate(-points.recordingCenter);
            properties.SetFloat("_Opacity",motion.Opacity);
            foreach(var id in Visible)
            {
                if(!resources.TryGetValue(id,out var resource) || !resource.Complete)continue;
                foreach(var batch in resource.Batches)
                {
                    for(var i=0;i<batch.Matrices.Length;i++)
                    {
                        matrices[i]=scene*batch.Matrices[i];
                        if(resource.Wire.ScreenSpace)
                        {
                            var index=batch.Offset+i;var source=batch.Matrices[i];
                            var origin=scene.MultiplyPoint3x4(source.MultiplyPoint3x4(Vector3.zero));
                            var end=scene.MultiplyPoint3x4(source.MultiplyPoint3x4(Vector3.forward));
                            var length=Vector3.Distance(origin,end);var camera=points.view;
                            var depth=Mathf.Max(.001f,Mathf.Abs(Vector3.Dot(origin-camera.transform.position,camera.transform.forward)));
                            var worldPerPixel=camera.orthographic?2*camera.orthographicSize/Mathf.Max(1,camera.pixelHeight):2*depth*Mathf.Tan(camera.fieldOfView*Mathf.Deg2Rad*.5f)/Mathf.Max(1,camera.pixelHeight);
                            var radius=resource.Wire.Float(index,7)*worldPerPixel;
                            var headLength=Mathf.Min(length*.75f,radius*4);
                            var direction=length>.000001f?(end-origin)/length:Vector3.forward;
                            var cone=resource.Wire.Primitive==Primitive.Cone;
                            var position=cone?end-direction*headLength:origin;
                            var scale=cone?new Vector3(headLength*.5f,headLength*.5f,headLength):new Vector3(radius,radius,Mathf.Max(0,length-headLength));
                            matrices[i]=Matrix4x4.TRS(position,Quaternion.LookRotation(direction),scale);
                        }
                    }
                    Array.Copy(batch.Colors,colors,batch.Colors.Length);
                    properties.SetVectorArray("_InstanceColor",colors);
                    Graphics.DrawMeshInstanced(meshes[resource.Wire.Primitive],0,material,matrices,batch.Matrices.Length,properties,ShadowCastingMode.Off,false,RenderLayer,RenderCamera??points.view,LightProbeUsage.Off);
                }
            }
        }
        // Box spans [-1,1]; rotational primitives have unit radius, along +Z from 0 to 1.
        static Mesh Build(Primitive primitive)
        {
            var vertices = new List<Vector3>(); var indices = new List<int>();
            Action<Vector3, Vector3, Vector3> triangle = (a, b, c) => { var offset = vertices.Count; vertices.Add(a); vertices.Add(b); vertices.Add(c); indices.Add(offset); indices.Add(offset + 1); indices.Add(offset + 2); };
            if (primitive == Primitive.Box)
            {
                var corners = Enumerable.Range(0, 8).Select(i => new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1)).ToArray();
                foreach (var face in new[] { new[] {0,2,3,1}, new[] {4,5,7,6}, new[] {0,1,5,4}, new[] {2,6,7,3}, new[] {0,4,6,2}, new[] {1,3,7,5} }) { triangle(corners[face[0]], corners[face[1]], corners[face[2]]); triangle(corners[face[0]], corners[face[2]], corners[face[3]]); }
            }
            else
            {
                const int segments = 24;
                int rings = primitive == Primitive.Ellipsoid || primitive == Primitive.Capsule ? 16 : 1;
                Func<int, int, Vector3> vertex = (ring, segment) => {
                    float t = ring / (float)rings, angle = segment * 2 * Mathf.PI / segments;
                    float radius = primitive == Primitive.Cone ? 1 - t : 1, z = t;
                    if (primitive == Primitive.Ellipsoid || primitive == Primitive.Capsule) { radius = Mathf.Sin(t * Mathf.PI); z = -Mathf.Cos(t * Mathf.PI); if (primitive == Primitive.Capsule) z += z >= 0 ? 1 : -1; }
                    return new Vector3(radius * Mathf.Cos(angle), radius * Mathf.Sin(angle), z);
                };
                for (int ring = 0; ring < rings; ring++) for (int segment = 0; segment < segments; segment++) { var a = vertex(ring, segment); var b = vertex(ring, segment + 1); var c = vertex(ring + 1, segment + 1); var d = vertex(ring + 1, segment); triangle(a, b, c); triangle(a, c, d); }
                if (rings == 1) for (int segment = 0; segment < segments; segment++) { triangle(Vector3.zero, vertex(0, segment + 1), vertex(0, segment)); if (primitive == Primitive.Cylinder) triangle(Vector3.forward, vertex(1, segment), vertex(1, segment + 1)); }
            }
            var mesh = new Mesh { name = "Rerun " + primitive }; mesh.SetVertices(vertices); mesh.SetTriangles(indices, 0); mesh.RecalculateNormals(); mesh.RecalculateBounds(); mesh.UploadMeshData(true); return mesh;
        }
        void OnDestroy() { resources.Clear(); lru.Clear(); foreach (var mesh in meshes.Values) Destroy(mesh); Destroy(material); }
    }
}
