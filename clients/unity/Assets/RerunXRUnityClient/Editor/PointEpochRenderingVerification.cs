using System;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation.Editor
{
    /// <summary>Production renderer/arenas with deliberately missing replacement
    /// PNTS and POSE resources. Supplemental synthetic GPU proof, no throughput claim.</summary>
    public static class PointEpochRenderingVerification
    {
        static void Need(bool value,string why){if(!value)throw new InvalidOperationException("Point epochs GPU: "+why);}
        static byte[] Frame(string kind,ulong id,byte[] payload){using var stream=new MemoryStream();using var w=new BinaryWriter(stream);w.Write(Encoding.ASCII.GetBytes(kind));w.Write((ushort)1);w.Write((ushort)0);w.Write(id);w.Write((uint)1);w.Write((uint)payload.Length);w.Write(payload);return stream.ToArray();}
        static byte[] Point(ulong id,float x){using var stream=new MemoryStream();using var w=new BinaryWriter(stream);for(var i=0;i<2;i++){w.Write(x);w.Write(0f);w.Write(0f);}w.Write(0f);w.Write(0f);w.Write(0f);w.Write(1u);w.Write(1u);w.Write(.06f);for(var i=0;i<4;i++)w.Write((ushort)0);w.Write(0xff40dd20u);return Frame("PNTS",id,stream.ToArray());}
        static byte[] Pose(ulong id,float y){using var stream=new MemoryStream();using var w=new BinaryWriter(stream);w.Write(0x80000001u);w.Write(1u);foreach(var v in new[]{1f,0,0,0,1,0,0,0,1,0,y,0})w.Write(v);return Frame("POSE",id,stream.ToArray());}
        static SceneEntity Entity(ulong a,ulong b,ulong pose,uint view=0)=>new SceneEntity{entity_idx=1,view_id=view,kind="points",blob_ids=new[]{a,b},resource_blob_ids=new[]{pose},Parameters=new JObject{{"entity_path","/synthetic/epoch"},{"pose_blob_id",pose},{"pose_count",1},{"root_from_geometry",JArray.FromObject(PoseDrawParameters.Identity)},{"rate_class","points"},{"source_hz",10},{"delivered_hz",10}}};
        static void Bounds(PointRenderer points,float lo,float hi,float y){Need(points.TryRootBounds(out var min,out var max),"complete group has no bounds");Need(Mathf.Abs(min.x-lo)<1e-5&&Mathf.Abs(max.x-hi)<1e-5&&Mathf.Abs(min.y-y)<1e-5,"partial/replaced group leaked into committed bounds");}
        public static System.Collections.Generic.IEnumerator<object> Verify(WorkspacePresenter workspace,string output,Action<JObject> complete)
        {
            Need(workspace.motion.Opacity>.5f,"proof requires a visible configured workspace");
            var cameraRoot=new GameObject("Point epoch proof camera",typeof(Camera));var camera=cameraRoot.GetComponent<Camera>();camera.enabled=false;camera.orthographic=true;camera.orthographicSize=1;camera.aspect=1;camera.transform.position=new Vector3(0,0,-3);camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;camera.cullingMask=1<<29;
            var target=new RenderTexture(256,256,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);target.Create();camera.targetTexture=target;var image=new Texture2D(256,256,TextureFormat.RGBA32,false,true);
            var root=new GameObject("Production atomic point epoch renderer");root.SetActive(false);var points=root.AddComponent<PointRenderer>();points.lod=workspace.points.lod;points.material=workspace.points.material;points.motion=workspace.motion;points.view=camera;points.RenderLayer=29;points.maxVisiblePoints=100;root.SetActive(true);points.enabled=false;
            var cache=new BlobCache(1024*1024);var checks=0;
            void Add(ulong id,byte[] bytes)=>cache.Add(id,bytes);
            void Pixel(Vector3 point,bool expected,string why){var projected=camera.WorldToViewportPoint(point);var x=Mathf.RoundToInt(projected.x*256);var y=Mathf.RoundToInt(projected.y*256);var hit=false;for(var dy=-2;dy<=2;dy++)for(var dx=-2;dx<=2;dx++){var color=image.GetPixel(x+dx,y+dy);hit|=color.g>.1f;}Need(hit==expected,why);checks++;}
            void Draw(string name){points.RenderPass();camera.Render();var previous=RenderTexture.active;try{RenderTexture.active=target;image.ReadPixels(new Rect(0,0,256,256),0,0);image.Apply();}finally{RenderTexture.active=previous;}Directory.CreateDirectory(output);File.WriteAllBytes(Path.Combine(output,name+".png"),image.EncodeToPNG());}
            void Upload(ulong[] ids){points.PoseResources.Apply(new ulong[]{101,102}.Where(id=>points.RequiredPointPoseIds.Contains(id)),cache,4096);points.Apply(ids,cache,4096);}
            try{
                Add(1,Point(1,-.6f));Add(2,Point(2,-.2f));Add(101,Pose(101,0));points.SetScene(new[]{Entity(1,2,101)});Upload(new ulong[]{1,2});Bounds(points,-.6f,-.2f,0);Draw("complete-old");Pixel(new Vector3(-.6f,0,0),true,"initial PNTS+POSE draw absent");Pixel(new Vector3(-.2f,0,0),true,"initial complete accumulation absent");yield return null;
                points.SetPresentationContinuity(true);points.SetScene(new[]{Entity(3,4,102)});Add(3,Point(3,.2f));Upload(new ulong[]{3,4});Need(points.PendingPresentations==1,"missing candidate published");Need(points.RequiredPointPoseIds.OrderBy(id=>id).SequenceEqual(new ulong[]{101,102}),"old POSE loan lost");Bounds(points,-.6f,-.2f,0);Draw("missing-point-and-pose");Pixel(new Vector3(-.6f,0,0),true,"old complete cloud vanished during upload wait");Pixel(new Vector3(.2f,.4f,0),false,"partial candidate reached GPU presentation");yield return null;
                Add(4,Point(4,.6f));Upload(new ulong[]{3,4});Need(points.PendingPresentations==1,"candidate published without POSE");Bounds(points,-.6f,-.2f,0);Draw("missing-pose");Pixel(new Vector3(-.2f,0,0),true,"old accumulated tile vanished before pose upload");yield return null;
                Add(102,Pose(102,.4f));Upload(new ulong[]{3,4});Need(points.PendingPresentations==0,"complete replacement not committed");Need(points.RequiredPointPoseIds.SequenceEqual(new ulong[]{102}),"completed swap retained obsolete POSE loan");Bounds(points,.2f,.6f,.4f);Draw("complete-new");Pixel(new Vector3(.2f,.4f,0),true,"new original pose not applied");Pixel(new Vector3(.6f,.4f,0),true,"complete accumulated replacement missing");Pixel(new Vector3(-.6f,0,0),false,"obsolete old cloud still drawn after swap");yield return null;
                points.SetPresentationContinuity(false);points.SetScene(new[]{Entity(5,6,101)});Upload(new ulong[]{5,6});Need(!points.TryRootBounds(out _,out _),"paused exact seek retained preceding geometry");Draw("paused-exact-wait");Pixel(new Vector3(.2f,.4f,0),false,"paused exact seek drew stale scan");yield return null;
                points.SetScene(Array.Empty<SceneEntity>());Upload(Array.Empty<ulong>());Need(!points.RequiredPointPoseIds.Any()&&!points.RetainedPointResources.Any(),"hide retained presentation loans");Draw("hidden");Pixel(new Vector3(-.6f,0,0),false,"hidden point presentation survived");
                Need(points.Residency.PointResidentCount<=points.Residency.PointCapacity&&points.PoseResources.ResidentBytes<=2*1024*1024,"GPU arenas escaped limits");complete(new JObject{{"result","passed"},{"synthetic",true},{"hardware_verified",false},{"production_point_renderer",true},{"missing_point_and_pose",true},{"atomic_accumulation_swap",true},{"exact_seek_and_hide_clear",true},{"pixel_assertions",checks}});
            }finally{points.Residency.CompletePointDraws();points.PoseResources.CompleteReads();camera.targetTexture=null;target.Release();UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(cameraRoot);UnityEngine.Object.DestroyImmediate(target);UnityEngine.Object.DestroyImmediate(image);}
        }
    }
}
