using System;
using System.Collections.Generic;
using System.IO;
using RerunXR.Client;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Rendering;
using Unity.Jobs;
namespace RerunXR.Presentation
{
    /// <summary>Private physics scene: UI, frustums and unrelated colliders cannot
    /// impersonate a source hit. Immutable draw+affine keys share baked colliders.</summary>
    public sealed class MeshPickCache:IDisposable
    {
        const long Budget=256L*1024*1024;
        const int MaximumTriangles=2_000_000,MaximumEntries=256,MaximumBakes=2;
        static int outstandingBakes,globalTriangles;static long globalBytes;
        public static int OutstandingBakes=>outstandingBakes;
        readonly Scene scene;
        sealed class Entry {public ulong Id;public Matrix4x4 Matrix;public Mesh Mesh;public MeshCollider Collider;public long Bytes;public int Triangles;public long Used;public JobHandle Bake;public bool Pending,Retiring;}
        struct BakeJob:IJob {public EntityId MeshId;public void Execute(){Physics.BakeMesh(MeshId,false,MeshColliderCookingOptions.None);}}
        readonly List<Entry> entries=new List<Entry>();long clock,bytes;int triangles;bool disposed,sceneReleased;
        public int BakesStarted{get;private set;}public int BakesCompleted{get;private set;}
        public int PendingBakes{get{int count=0;foreach(var entry in entries)if(entry.Pending)count++;return count;}}
        internal bool NeedsRetirement{get{foreach(var entry in entries)if(entry.Pending&&entry.Retiring)return true;return false;}}
        public long ResidentBytes=>bytes;public int Count=>entries.Count;
        static long sceneSerial;
        public MeshPickCache(){scene=SceneManager.CreateScene("Rerun XR isolated mesh picking "+System.Threading.Interlocked.Increment(ref sceneSerial),new CreateSceneParameters(LocalPhysicsMode.Physics3D));}
        /// <returns>False while the bounded worker bake is pending. The caller must retain
        /// its draw and retry; a pending collider is never interpreted as a miss.</returns>
        public bool TryRaycasts(PickDraw draw,Ray ray,float limit,List<RaycastHit> hits)
        {
            if(disposed)throw new ObjectDisposedException(nameof(MeshPickCache));
            hits.Clear();Poll();var matrix=draw.Scene*draw.RootFromGeometry;var entry=entries.Find(item=>!item.Retiring&&item.Id==draw.BlobId&&item.Matrix==matrix);
            if(entry==null){
                if(outstandingBakes>=MaximumBakes)return false;
                entry=Create(draw,matrix);if(entry==null)return false;
                entries.Add(entry);bytes+=entry.Bytes;triangles+=entry.Triangles;globalBytes+=entry.Bytes;globalTriangles+=entry.Triangles;JobHandle.ScheduleBatchedJobs();
                return false;
            }
            entry.Used=++clock;if(entry.Pending)return false;
            bool backfaces=Physics.queriesHitBackfaces;Physics.queriesHitBackfaces=true;
            try{var current=ray;float offset=0;for(int attempt=0;attempt<32;attempt++){
                if(!entry.Collider.Raycast(current,out var hit,limit-offset))return true;
                hit.distance+=offset;
                if(VisibleTriangle(draw.Mesh,hit.triangleIndex,hit.barycentricCoordinate)&&VisibleFace(draw,hit.triangleIndex,ray.direction,matrix)){hits.Add(hit);if(draw.Texture==null||draw.TextureOpaque)return true;}
                offset=hit.distance+Mathf.Max(.000001f,Mathf.Abs(hit.distance)*.0000002f);if(offset>=limit)return true;current=new Ray(ray.GetPoint(offset),ray.direction);
            }if(entry.Collider.Raycast(current,out _,limit-offset))throw new InvalidOperationException("Source mesh picking exceeds 32 surface intersections; query is not silently truncated");return true;}finally{Physics.queriesHitBackfaces=backfaces;}
        }
        Entry Create(PickDraw draw,Matrix4x4 matrix)
        {
            var tile=draw.Mesh;var n=tile.Indices/3;long needed=tile.Vertices*24L+tile.Indices*8L+n*96L;
            if(n>MaximumTriangles||needed>Budget)throw new InvalidOperationException("Source mesh exceeds bounded picking collider budget");
            while(entries.Count>=MaximumEntries||globalBytes+needed>Budget||globalTriangles+n>MaximumTriangles){Entry oldest=null;foreach(var value in entries)if(!value.Pending&&(oldest==null||value.Used<oldest.Used))oldest=value;if(oldest==null)return null;Remove(oldest);}
            var vertices=new Vector3[tile.Vertices];var indices=new int[tile.Indices];using(var reader=new BinaryReader(new MemoryStream(tile.Frame,false))){reader.BaseStream.Position=BinaryHeader.Size+8;for(int i=0;i<vertices.Length;i++)vertices[i]=matrix.MultiplyPoint3x4(new Vector3(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle()));reader.BaseStream.Position=BinaryHeader.Size+tile.IndicesOffset;for(int i=0;i<indices.Length;i++)indices[i]=checked((int)reader.ReadUInt32());}
            var mesh=new Mesh{name="Source picking collider",indexFormat=IndexFormat.UInt32};
            try{mesh.vertices=vertices;mesh.triangles=indices;mesh.RecalculateBounds();
                var entry=new Entry{Id=draw.BlobId,Matrix=matrix,Mesh=mesh,Bytes=needed,Triangles=n,Used=++clock};
                entry.Bake=new BakeJob{MeshId=mesh.GetEntityId()}.Schedule();entry.Pending=true;outstandingBakes++;BakesStarted++;return entry;
            }catch{Destroy(mesh);throw;}
        }
        /// <summary>Completes only jobs already signalled ready. No worker wait on a render tick.</summary>
        public void Poll()
        {
            for(int i=entries.Count-1;i>=0;i--){var entry=entries[i];if(entry.Pending&&entry.Bake.IsCompleted)FinishBake(entry);if(!entry.Pending&&entry.Retiring)Remove(entry);}
            if(disposed&&entries.Count==0)ReleaseScene();
        }
        void FinishBake(Entry entry)
        {
            entry.Bake.Complete();entry.Pending=false;outstandingBakes--;BakesCompleted++;
            if(entry.Retiring||disposed)return;
            var go=new GameObject("Immutable source collider");
            try{SceneManager.MoveGameObjectToScene(go,scene);entry.Collider=go.AddComponent<MeshCollider>();entry.Collider.cookingOptions=MeshColliderCookingOptions.None;entry.Collider.sharedMesh=entry.Mesh;}
            catch{Destroy(go);entry.Collider=null;entry.Retiring=true;throw;}
        }
        /// <summary>Explicit test/application-shutdown barrier. Production render/cancel/eviction
        /// paths use Poll and retain pending meshes instead of blocking on a worker.</summary>
        public void CompletePendingForVerification(){foreach(var entry in entries)if(entry.Pending)entry.Bake.Complete();Poll();}
        static bool VisibleFace(PickDraw draw,int triangle,Vector3 direction,Matrix4x4 matrix)
        {
            if(draw.Kind==PickPrimitiveKind.Voxel||draw.Mesh.FaceMode==1)return true;
            var p=new Vector3[3];for(int i=0;i<3;i++){int vertex=BitConverter.ToInt32(draw.Mesh.Frame,BinaryHeader.Size+draw.Mesh.IndicesOffset+(triangle*3+i)*4);int at=BinaryHeader.Size+8+vertex*12;p[i]=matrix.MultiplyPoint3x4(new Vector3(BitConverter.ToSingle(draw.Mesh.Frame,at),BitConverter.ToSingle(draw.Mesh.Frame,at+4),BitConverter.ToSingle(draw.Mesh.Frame,at+8)));}
            bool front=Vector3.Dot(Vector3.Cross(p[1]-p[0],p[2]-p[0]),direction)<0;if(draw.Scene.determinant<0)front=!front;return draw.Mesh.FaceMode==2?front:!front;
        }
        static bool VisibleTriangle(MeshTile tile,int triangle,Vector3 barycentric)
        {
            if(tile.AlbedoFactor[3]==0||triangle<0||triangle>=tile.Indices/3)return false;
            float alpha=0;for(int i=0;i<3;i++){int vertex=BitConverter.ToInt32(tile.Frame,BinaryHeader.Size+tile.IndicesOffset+(triangle*3+i)*4);alpha+=tile.Frame[BinaryHeader.Size+tile.ColoursOffset+vertex*4+3]*barycentric[i];}return alpha>0;
        }
        void Remove(Entry entry){if(entry.Pending)throw new InvalidOperationException("Cannot destroy a mesh owned by a bake job");entries.Remove(entry);bytes-=entry.Bytes;triangles-=entry.Triangles;globalBytes-=entry.Bytes;globalTriangles-=entry.Triangles;if(entry.Collider!=null){entry.Collider.enabled=false;entry.Collider.sharedMesh=null;Destroy(entry.Collider.gameObject);}Destroy(entry.Mesh);}
        // Private objects can retire immediately once their worker is complete.
        static void Destroy(UnityEngine.Object value){if(value!=null)UnityEngine.Object.DestroyImmediate(value);}
        public void Clear(){for(int i=entries.Count-1;i>=0;i--){var entry=entries[i];entry.Retiring=true;if(!entry.Pending)Remove(entry);}if(NeedsRetirement)MeshBakeRetirement.Register(this);}
        void ReleaseScene(){if(sceneReleased)return;sceneReleased=true;if(scene.IsValid())SceneManager.UnloadSceneAsync(scene);}
        public void Dispose(){if(disposed)return;disposed=true;Clear();if(entries.Count==0)ReleaseScene();}

    }
}
