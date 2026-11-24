using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation
{
    /// <summary>Small, private derived buffers. Immutable source resources remain owned by replay.</summary>
    public sealed class MotionGeometry:IDisposable
    {
        public sealed class Geometry:IDisposable
        {
            public GraphicsBuffer Buffer;
            public Vector3[] Positions;
            internal Vector3[] Original;
            public Bounds Bounds;
            internal PresentationMotion.Interval Interval;
            internal decimal Tick=decimal.MinValue;
            public void Dispose()=>Buffer?.Dispose();
        }
        readonly Dictionary<Material,Material> variants=new Dictionary<Material,Material>();
        readonly Dictionary<(PresentationKey,string,ulong),Geometry> cache=new Dictionary<(PresentationKey,string,ulong),Geometry>();
        WorkspacePresenter owner;RerunXRSession session;long generation=-1,query=-1;decimal presentationCursor;PresentationMotion motion;bool attempted;
        GraphicsBuffer dummy;
        public long UploadedBytes{get;private set;}
        public long RetainedBytes=>(motion?.RetainedBytes??0)+cache.Values.Sum(g=>(long)(g.Positions?.Length??0)*36)+ (dummy!=null?12:0);
        bool Active=>owner!=null&&owner.Ready&&session==owner.Session&&session?.IsLocal==true&&query==session.QueryGeneration&&session.Timeline.Current.mode=="playing"&&!session.LocalBuffering&&!session.LocalSuspended&&motion?.Timeline==session.Timeline.Current.timeline;
        decimal Tick=>presentationCursor;
        public static bool CompanionMatchesSource(string exampleId,string sourceManifest,string catalogueManifest,string resource){
            // A historical package may have the same example ID but different content.
            // Its optional companion is unavailable; never apply the current one to it.
            if(sourceManifest!=catalogueManifest)return false;
            if(resource!="RerunXR/Examples/"+exampleId+"-motion")throw new InvalidDataException("Motion catalogue binding differs");
            return true;
        }
        public void Update(WorkspacePresenter presenter){
            owner=presenter;
            if(session!=presenter.Session||generation!=(presenter.Session?.SourceGeneration??-1)){Clear();session=presenter.Session;generation=session?.SourceGeneration??-1;attempted=false;motion=null;}
            query=session?.QueryGeneration??-1;presentationCursor=session?.LocalPresentationCursor??0;
            if(attempted||session?.IsLocal!=true||!owner.Ready)return;attempted=true;
            try{
                var catalogue=JObject.Parse(Resources.Load<TextAsset>("RerunXR/Examples/index").text);
                var row=(catalogue["recordings"]as JArray)?.OfType<JObject>().SingleOrDefault(r=>(string)r["id"]==owner.ActiveExampleId);
                string resource=(string)row?["motion_resource"];if(resource==null)return;
                if(!CompanionMatchesSource(owner.ActiveExampleId,owner.LocalPackageIdentity,(string)row["manifest_sha256"],resource))return;
                var asset=Resources.Load<TextAsset>(resource);if(asset==null||asset.bytes.Length>8*1024*1024)throw new InvalidDataException("Missing or oversized motion companion");var bytes=asset.bytes;
                using(var sha=SHA256.Create())if(string.Concat(sha.ComputeHash(bytes).Select(b=>b.ToString("x2")))!=(string)row["motion_sha256"])throw new InvalidDataException("Motion companion hash differs");
                using(var input=new GZipStream(new MemoryStream(bytes,false),CompressionMode.Decompress))using(var output=new MemoryStream()){
                    var block=new byte[65536];int n;while((n=input.Read(block,0,block.Length))>0){if(output.Length+n>32*1024*1024)throw new InvalidDataException("Expanded motion companion exceeds bound");output.Write(block,0,n);}
                    motion=new PresentationMotion(JObject.Parse(System.Text.Encoding.UTF8.GetString(output.ToArray())),(string)row["source_sha256"],owner.LocalPackageIdentity,(string)session.Recording["store_id"]);
                }
            }catch(Exception e)when(e is IOException||e is ArgumentException||e is InvalidOperationException||e is Newtonsoft.Json.JsonException||e is FormatException||e is OverflowException){Debug.LogWarning("Recording interpolation unavailable: "+e.Message);motion=null;}
        }
        PresentationMotion.Interval Interval(SceneEntity entity,ulong blob)=>Active&&entity!=null?motion.Find(entity,blob,checked((long)decimal.Floor(Tick))):null;
        static Matrix4x4 UnityMatrix(System.Numerics.Matrix4x4 m)=>new Matrix4x4(new Vector4(m.M11,m.M12,m.M13,m.M14),new Vector4(m.M21,m.M22,m.M23,m.M24),new Vector4(m.M31,m.M32,m.M33,m.M34),new Vector4(m.M41,m.M42,m.M43,m.M44));
        public Matrix4x4 Placement(SceneEntity entity,Matrix4x4 fallback){if(entity?.blob_ids?.Length>0){var interval=Interval(entity,entity.blob_ids[0]);if(interval?.Placement==true)return UnityMatrix(interval.PlacementAt(Tick));}return fallback;}
        public bool HasInstances(SceneEntity entity,ulong blob)=>Interval(entity,blob)?.Placement==false;
        public Matrix4x4 Instance(SceneEntity entity,ulong blob,int index,Matrix4x4 original){var interval=Interval(entity,blob);return interval!=null&&!interval.Placement&&index<interval.Count?UnityMatrix(interval.Delta(index,Tick))*original:original;}
        public Geometry Get(SceneEntity entity,ulong blob){
            var interval=Interval(entity,blob);if(interval==null||interval.Placement||entity.kind=="instances")return null;
            var key=(entity.Key,entity.kind,blob);
            if(!cache.TryGetValue(key,out var result)){
                // Only the current frame's small tracked streams are retained.
                if(cache.Count>=32)Clear();
                result=new Geometry();cache.Add(key,result);
            }
            if(result.Interval==interval&&result.Tick==Tick)return result;
            if(result.Original==null){
                var bytes=session.Blobs.Get(blob);if(bytes==null)return null;
                int count,offset;PointTile points=null;
                if(entity.kind=="points"){points=PointTile.ReadImmutable(bytes);count=points.Count;offset=points.RecordsOffset;}
                else{var lines=new LineTile(bytes);count=lines.Points;offset=BinaryHeader.Size+20+lines.Strips*4;}
                if(count!=interval.Count)return null;
                result.Original=new Vector3[count];result.Positions=new Vector3[count];result.Buffer=new GraphicsBuffer(GraphicsBuffer.Target.Structured,count,12);
                for(int i=0;i<count;i++)for(int a=0;a<3;a++)result.Original[i][a]=points!=null?points.Min[a]+BitConverter.ToUInt16(bytes,offset+i*8+a*2)*points.Scale[a]:BitConverter.ToSingle(bytes,offset+i*12+a*4);
            }
            for(int i=0;i<result.Positions.Length;i++){
                var delta=interval.Offset(i,Tick);var p=result.Original[i]+new Vector3(delta.X,delta.Y,delta.Z);result.Positions[i]=p;if(i==0)result.Bounds=new Bounds(p,Vector3.zero);else result.Bounds.Encapsulate(p);
            }
            result.Buffer.SetData(result.Positions);UploadedBytes+=result.Positions.Length*12;result.Interval=interval;result.Tick=Tick;return result;
        }
        public PickDraw Decorate(PickDraw draw){var g=Get(draw.Entity,draw.BlobId);if(g!=null){draw.MotionPositions=g.Positions;draw.LocalBounds=g.Bounds;}return draw;}
        public Material Bind(MaterialPropertyBlock properties,SceneEntity entity,ulong blob,Material material){
            var g=Get(entity,blob);if(g==null)return material;
            if(!variants.TryGetValue(material,out var variant)){variant=UnityEngine.Object.Instantiate(material);variant.name=material.name+" interpolated";variant.EnableKeyword("RERUN_MOTION");variants.Add(material,variant);}
            variant.SetFloat("_Opacity",material.GetFloat("_Opacity"));
            // Draws retain a stable shader variant; other groups can use the base material.
            properties.SetBuffer("_MotionPositions",g.Buffer);properties.SetInt("_MotionCount",g.Positions.Length);return variant;
        }
        public Vector3 Label(PresentationKey key,Vector3 original){if(!Active)return original;var entity=session.Scene.Representations.FirstOrDefault(e=>e.Key.Equals(key)&&e.kind=="points");if(entity==null||entity.blob_ids.Length!=1)return original;var g=Get(entity,entity.blob_ids[0]);if(g!=null&&g.Positions.Length==1)return Placement(entity,Matrix4x4.identity).MultiplyPoint3x4(g.Positions[0]);var root=RoboticsMeshRenderer.Matrix(PoseDrawParameters.Read(entity.Parameters,entity.resource_blob_ids).RootFromGeometry);return Placement(entity,root).MultiplyPoint3x4(root.inverse.MultiplyPoint3x4(original));}
        void Clear(){foreach(var g in cache.Values)g.Dispose();cache.Clear();}
        public void Dispose(){Clear();dummy?.Dispose();dummy=null;foreach(var variant in variants.Values){if(Application.isPlaying)UnityEngine.Object.Destroy(variant);else UnityEngine.Object.DestroyImmediate(variant);}variants.Clear();}
    }
}
