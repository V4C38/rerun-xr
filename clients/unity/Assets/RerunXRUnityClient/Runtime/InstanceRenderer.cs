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
        public bool EnablePicking;
        readonly Dictionary<Primitive,MeshTile> pickMeshes=new Dictionary<Primitive,MeshTile>();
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
            public float[] CapsuleRatios;
            public Vector3 Min=Vector3.one*float.PositiveInfinity,Max=Vector3.one*float.NegativeInfinity;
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
        public IEnumerable<ulong> CpuInputBlobIds => resources.Keys;
        readonly LinkedList<ulong> lru = new LinkedList<ulong>();
        readonly Dictionary<Primitive, Mesh> meshes = new Dictionary<Primitive, Mesh>();
        struct InstanceData{public Matrix4x4 objectToWorld;}
        readonly Matrix4x4[] matrices = new Matrix4x4[BatchSize];
        readonly InstanceData[] instanceData = new InstanceData[BatchSize];
        readonly Vector4[] colors = new Vector4[BatchSize];
        readonly float[] capsuleRatios = new float[BatchSize];
        Mesh dimensionalCapsule;
        MaterialPropertyBlock properties;
        long residentBytes;
        public long ResidentBytes => residentBytes;
        public int LastConstructedRecords { get; private set; }
        public int LastUploadBytes => LastConstructedRecords*ConstructionBytesPerRecord;
        public int ResidentResources => resources.Count;
        void Awake()
        {
            properties = new MaterialPropertyBlock();
            if (material == null) material = new Material(Shader.Find("RerunXR/Instances"));
            else material = Instantiate(material);
            material.enableInstancing = true;
            foreach (Primitive primitive in Enum.GetValues(typeof(Primitive))) meshes[primitive] = Build(primitive);
            dimensionalCapsule=BuildDimensionalCapsule();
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
                    var parsed=new InstanceWire(frame);var count=parsed.Count;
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
                    resource=new Resource {Wire=parsed,Bytes=bytes};
                    resources.Add(id,resource);lru.AddLast(id);residentBytes+=bytes;
                }
                lru.Remove(id);lru.AddLast(id);
                while(!resource.Complete && uploadBytes>=ConstructionBytesPerRecord)
                {
                    var count=Math.Min(BatchSize,Math.Min(resource.Wire.Count-resource.Built,uploadBytes/ConstructionBytesPerRecord));
                    var batch=new Batch {Offset=resource.Built,Matrices=new Matrix4x4[count],Colors=new Vector4[count],CapsuleRatios=resource.Wire.CapsuleDimensions?new float[count]:null};
                    for(var i=0;i<count;i++)
                    {
                        var index=resource.Built+i;var wire=resource.Wire;
                        var matrix=Matrix4x4.TRS(new Vector3(wire.Float(index,0),wire.Float(index,1),wire.Float(index,2)),new Quaternion(wire.Float(index,3),wire.Float(index,4),wire.Float(index,5),wire.Float(index,6)),new Vector3(wire.Float(index,7),wire.Float(index,8),wire.Float(index,9)));
                        batch.Matrices[i]=matrix;
                        if(batch.CapsuleRatios!=null)batch.CapsuleRatios[i]=wire.CapsuleRatio(index);
                        var rgba=wire.Color(index);batch.Colors[i]=new Color((rgba&255)/255f,((rgba>>8)&255)/255f,((rgba>>16)&255)/255f,(rgba>>24)/255f).linear;
                        var bounds=(wire.ScreenSpace||wire.WorldArrow)?new Bounds(new Vector3(0,0,.5f),new Vector3(.001f,.001f,1)):wire.CapsuleDimensions?new Bounds(new Vector3(0,0,wire.CapsuleRatio(index)*.5f),new Vector3(2,2,wire.CapsuleRatio(index)+2)):meshes[wire.Primitive].bounds;
                        for(var corner=0;corner<8;corner++)
                        {
                            var point=matrix.MultiplyPoint3x4(bounds.center+Vector3.Scale(bounds.extents,new Vector3((corner&1)==0?-1:1,(corner&2)==0?-1:1,(corner&4)==0?-1:1)));
                            if(float.IsNaN(point.x)||float.IsInfinity(point.x)||float.IsNaN(point.y)||float.IsInfinity(point.y)||float.IsNaN(point.z)||float.IsInfinity(point.z))throw new InvalidOperationException("Instance bounds exceed render precision");
                            resource.Min=Vector3.Min(resource.Min,point);resource.Max=Vector3.Max(resource.Max,point);batch.Min=Vector3.Min(batch.Min,point);batch.Max=Vector3.Max(batch.Max,point);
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
        SceneEntity[] presentations;readonly Dictionary<PresentationKey,Matrix4x4> placements=new Dictionary<PresentationKey,Matrix4x4>();
        public void SetScene(IEnumerable<SceneEntity> entities){presentations=entities.Where(entity=>entity.kind=="instances").ToArray();placements.Clear();foreach(var entity in presentations)placements[entity.Key]=RoboticsMeshRenderer.Matrix(PoseDrawParameters.Read(entity.Parameters,entity.resource_blob_ids).RootFromGeometry);}
        public bool TryRootBounds(uint? entityIndex,out Bounds result)
        {
            result=default;bool found=false;if(presentations==null)return false;
            foreach(var entity in presentations){if(entityIndex.HasValue&&entity.entity_idx!=entityIndex.Value)continue;
                foreach(var id in entity.blob_ids){if(!Visible.Contains(id)||!resources.TryGetValue(id,out var resource)||!resource.Complete||resource.Built==0)continue;
                    var bounds=TransformBounds(Placement(entity),resource.Min,resource.Max);
                    if(resource.Wire.WorldArrow||points.Motion.HasInstances(entity,id)){bool first=true;var unit=meshes[resource.Wire.Primitive].bounds;foreach(var batch in resource.Batches)for(int i=0;i<batch.Matrices.Length;i++){var matrix=ResolveMatrix(resource,batch.Offset+i,points.Motion.Instance(entity,id,batch.Offset+i,batch.Matrices[i]),Placement(entity),null,(float?)entity.Parameters["radius_scale"]);var part=TransformBounds(matrix,unit.min,unit.max);if(first){bounds=part;first=false;}else bounds.Encapsulate(part);}}if(!found){result=bounds;found=true;}else result.Encapsulate(bounds);
                }
            }
            return found;
        }
        Matrix4x4 Placement(SceneEntity entity)=>points.Motion.Placement(entity,placements.TryGetValue(entity.Key,out var matrix)?matrix:Matrix4x4.identity);
        IEnumerable<(uint,ulong,Matrix4x4,float?)> Draws(){if(presentations==null){foreach(var id in Visible)yield return (0,id,Matrix4x4.identity,null);yield break;}foreach(var entity in presentations)foreach(var id in entity.blob_ids)if(Visible.Contains(id))yield return (entity.view_id,id,Placement(entity),(float?)entity.Parameters["radius_scale"]);}
        void LateUpdate(){if(points?.SpatialViews==null&&!PresentationTime.Capturing)RenderPass();}
        public void RenderPass()
        {
            if(points==null || motion==null || motion.Visibility==WorkspaceVisibility.Hidden)return;

            properties.SetFloat("_Opacity",motion.Opacity);points.BindCircleClip(properties,RenderCamera);
            foreach(var draw in Draws())
            {
                if(!points.Allows(draw.Item1))continue;var id=draw.Item2;var scene=points.SceneMatrixFor(draw.Item1)*draw.Item3;
                if(!resources.TryGetValue(id,out var resource) || !resource.Complete)continue;
                var source=presentations?.FirstOrDefault(e=>e.view_id==draw.Item1&&e.blob_ids.Contains(id));
                foreach(var batch in resource.Batches)
                {
                    for(var i=0;i<batch.Matrices.Length;i++)
                    {
                        matrices[i]=scene*batch.Matrices[i];
                        matrices[i]=ResolveMatrix(resource,batch.Offset+i,points.Motion.Instance(source,id,batch.Offset+i,batch.Matrices[i]),scene,RenderCamera!=null?RenderCamera:points.RenderCamera,draw.Item4.HasValue?GeomMean(points.SceneMatrixFor(draw.Item1))*draw.Item4.Value:(float?)null);
                    }
                    Array.Copy(batch.Colors,colors,batch.Colors.Length);
                    properties.SetVectorArray("_InstanceColor",colors);
                    properties.SetFloat("_CapsuleDimensions",resource.Wire.CapsuleDimensions?1:0);
                    if(batch.CapsuleRatios!=null){Array.Copy(batch.CapsuleRatios,capsuleRatios,batch.CapsuleRatios.Length);properties.SetFloatArray("_CapsuleRatio",capsuleRatios);}
                    for(var i=0;i<batch.Matrices.Length;i++)instanceData[i].objectToWorld=matrices[i];
                    var bounds=TransformBounds(scene,batch.Min,batch.Max);
                    if(resource.Wire.ScreenSpace||resource.Wire.WorldArrow||points.Motion.HasInstances(source,id)){
                        var local=meshes[resource.Wire.Primitive].bounds;var first=true;
                        for(var i=0;i<batch.Matrices.Length;i++){var current=TransformBounds(matrices[i],local.min,local.max);if(first){bounds=current;first=false;}else bounds.Encapsulate(current);}
                    }
                    // Explicit bounds include shader-expanded Capsule segments. Automatic
                    // mesh bounds only describe the unit hemispheres and would cull long bodies.
                    var render=new RenderParams(material){camera=(RenderCamera!=null?RenderCamera:points.RenderCamera),layer=RenderCamera!=null?RenderLayer:points.DrawLayer,matProps=properties,worldBounds=bounds,shadowCastingMode=ShadowCastingMode.Off,receiveShadows=false,lightProbeUsage=LightProbeUsage.Off};
                    Graphics.RenderMeshInstanced(render,resource.Wire.CapsuleDimensions?dimensionalCapsule:meshes[resource.Wire.Primitive],0,instanceData,batch.Matrices.Length);
                }
            }
        }
        static float GeomMean(Matrix4x4 matrix)=> (float)Math.Pow((double)matrix.MultiplyVector(Vector3.right).magnitude*matrix.MultiplyVector(Vector3.up).magnitude*matrix.MultiplyVector(Vector3.forward).magnitude,1d/3);
        Matrix4x4 ResolveMatrix(Resource resource,int index,Matrix4x4 source,Matrix4x4 scene,Camera camera,float? sourceRadiusScale=null)
        {
            if(!resource.Wire.ScreenSpace&&!resource.Wire.WorldArrow)return scene*source;
            var origin=scene.MultiplyPoint3x4(source.MultiplyPoint3x4(Vector3.zero));
            var end=scene.MultiplyPoint3x4(source.MultiplyPoint3x4(Vector3.forward));
            var length=Vector3.Distance(origin,end);
            float radius;
            if(resource.Wire.ScreenSpace){
                var depth=Mathf.Max(.001f,Mathf.Abs(Vector3.Dot(origin-camera.transform.position,camera.transform.forward)));
                var worldPerPixel=camera.orthographic?2*camera.orthographicSize/Mathf.Max(1,camera.pixelHeight):2*depth*Mathf.Tan(camera.fieldOfView*Mathf.Deg2Rad*.5f)/Mathf.Max(1,camera.pixelHeight);
                radius=resource.Wire.Float(index,7)*worldPerPixel;
            }else{
                radius=resource.Wire.Float(index,7)*(sourceRadiusScale??GeomMean(scene));
            }
            var headLength=Mathf.Min(length*.75f,radius*4);
            var direction=length>.000001f?(end-origin)/length:Vector3.forward;var cone=resource.Wire.Primitive==Primitive.Cone;
            return Matrix4x4.TRS(cone?end-direction*headLength:origin,Quaternion.LookRotation(direction),cone?new Vector3(headLength*.5f,headLength*.5f,headLength):new Vector3(radius,radius,Mathf.Max(0,length-headLength)));
        }
        public IEnumerable<PickDraw> PickDraws(uint viewId,Camera camera)
        {
            if(!EnablePicking||presentations==null||camera==null)yield break;
            foreach(var entity in presentations){if(entity.view_id!=viewId||!(entity.Parameters["archetypes"]?.Any(v=>v.ToString()=="rerun.archetypes.Arrows3D")??false))continue;
                var scene=points.SceneMatrixFor(viewId);if(Mathf.Abs(scene.determinant)<1e-12f)continue;
                foreach(var id in entity.blob_ids){if(!Visible.Contains(id)||!resources.TryGetValue(id,out var resource)||!resource.Complete||!pickMeshes.TryGetValue(resource.Wire.Primitive,out var mesh))continue;
                    foreach(var batch in resource.Batches)for(int i=0;i<batch.Matrices.Length;i++){
                        var index=batch.Offset+i;var alpha=(resource.Wire.Color(index)>>24)/255f;if(alpha==0)continue;
                        var matrix=scene.inverse*ResolveMatrix(resource,index,batch.Matrices[i],scene*Placement(entity),camera,entity.Parameters["radius_scale"]!=null?GeomMean(scene)*(float)entity.Parameters["radius_scale"]:(float?)null);
                        var lo=new Vector3(mesh.Min[0],mesh.Min[1],mesh.Min[2]);var hi=new Vector3(mesh.Max[0],mesh.Max[1],mesh.Max[2]);
                        yield return new PickDraw{Entity=entity,BlobId=id,Kind=PickPrimitiveKind.Instance,Mesh=mesh,Count=1,DeliveredInstance=(uint)index,SurfaceOpacity=alpha,Scene=scene,RootFromGeometry=matrix,LocalBounds=new Bounds((lo+hi)*.5f,hi-lo)};
                    }
                }
            }
        }
        static MeshTile PickMesh(Primitive primitive,List<Vector3> vertices,List<int> indices)
        {
            using(var stream=new System.IO.MemoryStream())using(var writer=new System.IO.BinaryWriter(stream)){
                writer.Write(System.Text.Encoding.ASCII.GetBytes("MESH"));writer.Write((ushort)0);writer.Write((ushort)0);writer.Write((ulong)primitive+1);writer.Write(0u);writer.Write(8+vertices.Count*16+indices.Count*4);
                writer.Write(vertices.Count);writer.Write(indices.Count);foreach(var p in vertices){writer.Write(p.x);writer.Write(p.y);writer.Write(p.z);}foreach(var p in vertices)writer.Write(0xffffffffu);foreach(var index in indices)writer.Write(index);return MeshTile.ReadImmutable(stream.ToArray());
            }
        }
        static Bounds TransformBounds(Matrix4x4 matrix,Vector3 min,Vector3 max)
        {
            var lo=Vector3.one*float.PositiveInfinity;var hi=Vector3.one*float.NegativeInfinity;
            for(var corner=0;corner<8;corner++){
                var point=matrix.MultiplyPoint3x4(new Vector3((corner&1)==0?min.x:max.x,(corner&2)==0?min.y:max.y,(corner&4)==0?min.z:max.z));
                if(float.IsNaN(point.x)||float.IsInfinity(point.x)||float.IsNaN(point.y)||float.IsInfinity(point.y)||float.IsNaN(point.z)||float.IsInfinity(point.z))throw new InvalidOperationException("Instanced draw bounds exceed render precision");
                lo=Vector3.Min(lo,point);hi=Vector3.Max(hi,point);
            }
            var size=hi-lo;if(float.IsInfinity(size.x)||float.IsInfinity(size.y)||float.IsInfinity(size.z))throw new InvalidOperationException("Instanced draw extent exceeds render precision");return new Bounds(lo*.5f+hi*.5f,size);
        }
        // The equators are separate vertices: UV.x selects the top cap's axial
        // translation. The connecting strip becomes the cylindrical body without
        // stretching either hemisphere or changing its independent radius.
        static Mesh BuildDimensionalCapsule()
        {
            const int segments=24,hemisphereRings=8;
            var vertices=new List<Vector3>();var normals=new List<Vector3>();var uv=new List<Vector2>();var indices=new List<int>();
            for(var ring=0;ring<=hemisphereRings*2+1;ring++){
                var top=ring>hemisphereRings;
                var latitude=top?(ring-hemisphereRings-1)*Mathf.PI/(2*hemisphereRings):-Mathf.PI*.5f+ring*Mathf.PI/(2*hemisphereRings);
                for(var segment=0;segment<=segments;segment++){
                    var angle=segment*2*Mathf.PI/segments;var normal=new Vector3(Mathf.Cos(latitude)*Mathf.Cos(angle),Mathf.Cos(latitude)*Mathf.Sin(angle),Mathf.Sin(latitude));
                    vertices.Add(normal);normals.Add(normal);uv.Add(new Vector2(top?1:0,0));
                }
            }
            for(var ring=0;ring<hemisphereRings*2+1;ring++)for(var segment=0;segment<segments;segment++){
                var a=ring*(segments+1)+segment;var b=a+1;var c=b+segments+1;var d=a+segments+1;
                indices.Add(a);indices.Add(b);indices.Add(c);indices.Add(a);indices.Add(c);indices.Add(d);
            }
            var mesh=new Mesh{name="Rerun Capsule independent dimensions"};mesh.SetVertices(vertices);mesh.SetNormals(normals);mesh.SetUVs(0,uv);mesh.SetTriangles(indices,0);mesh.bounds=new Bounds(Vector3.zero,Vector3.one*2);mesh.UploadMeshData(true);return mesh;
        }
        // Box spans [-1,1]; rotational primitives have unit radius, along +Z from 0 to 1.
        Mesh Build(Primitive primitive)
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
            if(primitive==Primitive.Cylinder||primitive==Primitive.Cone)pickMeshes[primitive]=PickMesh(primitive,vertices,indices);
            var mesh = new Mesh { name = "Rerun " + primitive }; mesh.SetVertices(vertices); mesh.SetTriangles(indices, 0); mesh.RecalculateNormals(); mesh.RecalculateBounds(); mesh.UploadMeshData(true); return mesh;
        }
        public void ResetSource(){resources.Clear();lru.Clear();residentBytes=0;Visible.Clear();presentations=null;placements.Clear();}
        void OnDestroy() { ResetSource();pickMeshes.Clear();foreach (var mesh in meshes.Values) Destroy(mesh); Destroy(dimensionalCapsule); Destroy(material); }
    }
}
