using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Actual DimOS ReplayStream-derived grids, original array/palette
    /// oracle, production GPU resources, seeks, visibility and bounded playback.</summary>
    [InitializeOnLoad]
    public static class GridReplayVerification
    {
        const string Active="rerunxr.grids.real.active",Deadline="rerunxr.grids.real.deadline";
        static int stage,index,stable,meshPixelChecks,gridPixelChecks,changes,removals,shared,playScenes;
        static long revision,target,gridStart,voxelStart;static double started;
        static JObject reference;static JArray snapshots;static Task request;static int[] order;
        static uint hiddenSource;static ulong retainedGrid;static ImagePanelRenderer.Resource oldTexture;
        static readonly Dictionary<string,HashSet<ulong>> previousIds=new Dictionary<string,HashSet<ulong>>();
        static readonly Dictionary<long,Dictionary<string,HashSet<ulong>>> knownIds=new Dictionary<long,Dictionary<string,HashSet<ulong>>>();
        static string Corpus=>Environment.GetEnvironmentVariable("RERUN_XR_GRID_CORPUS")??Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_DATASETS"),"m2/go2-derived-grids");
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"grids");
        static GridReplayVerification(){EditorApplication.update+=Update;}
        static void Require(bool value,string message){if(!value)throw new InvalidOperationException("Authentic grids: "+message);}
        public static void Run()
        {
            Require(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RERUN_XR_TOKEN")),"source token missing");
            Load();Require(Hash(File.ReadAllBytes((string)reference["source"]))==(string)reference["source_sha256"],"RRD differs from independently checked corpus");
            Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"verification.json"),"{\"result\":\"running\",\"hardware_verified\":false}");
            WalkingSkeletonBuild.Configure();EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            SessionState.SetBool(Active,true);SessionState.SetString(Deadline,DateTime.UtcNow.AddMinutes(15).Ticks.ToString());EditorApplication.isPlaying=true;
        }
        static void Load()
        {
            reference=JObject.Parse(File.ReadAllText(Path.Combine(Corpus,"source-reference.json")));snapshots=(JArray)reference["snapshots"];
            Require((bool?)reference["synthetic"]==false&&(int)reference["source_frames"]>=50&&(int)reference["genuine_removed_cells"]>0,"source is not authentic sensor-derived data with real removals");
            order=Enumerable.Range(0,snapshots.Count).Concat(new[]{0,snapshots.Count/2,snapshots.Count-1,3,3,0}).ToArray();
        }
        static string Hash(byte[] bytes){using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();}
        static ulong U64(JToken value)=>StrictJson.Unsigned64(value);
        static void Seek(WorkspacePresenter p,long time)
        {
            target=time;revision=p.Session.SceneRevision;stable=0;
            p.grids.CancelObsoletePlayback();p.voxels.CancelObsoletePlayback();
            request=p.Session.SendAsync(new{type="time_request",timeline="recording",t=time,mode="paused"},CancellationToken.None);
        }
        static bool Settled(WorkspacePresenter p)=>p.Session.SceneRevision>revision&&p.Session.Timeline.Current.t==target&&p.Session.Scene.MatchesCursor("recording",target)&&!p.Loading&&p.motion.ContentReady&&p.motion.Opacity>.999f&&p.motion.PoseAtRest;
        static void Update()
        {
            if(!SessionState.GetBool(Active,false))return;
            try
            {
                Require(DateTime.UtcNow.Ticks<long.Parse(SessionState.GetString(Deadline,"0"),CultureInfo.InvariantCulture),"timeout at stage "+stage+" seek "+index);
                if(!EditorApplication.isPlaying)return;
                if(request!=null){if(!request.IsCompleted)return;request.GetAwaiter().GetResult();request=null;}
                var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p==null)return;
                Require(string.IsNullOrEmpty(p.PresentationError),p.PresentationError??"presentation error");
                if(!p.Ready||p.Session?.ActiveTimeline==null)return;
                if(reference==null)Load();
                if(stage==0)
                {
                    if(p.Loading||p.WorkspacePanels.VisibleViews.Length==0)return;
                    RerunXR.Presentation.Editor.GridRenderingVerification.Verify();
                    RerunXR.Presentation.Editor.LabelRenderingVerification.Verify();
                    RerunXR.Presentation.Editor.MeshDrawVerification.Verify(Path.Combine(Output,"mesh-draws.png"));
                    Seek(p,(long)snapshots[order[0]]["time_ns"]);stage=1;return;
                }
                if(stage==1)
                {
                    if(!Settled(p)||++stable<6)return;
                    VerifySample(p,(JObject)snapshots[order[index]]);
                    if(index==0){VerifyRenderedGrid(p);VerifyRenderedVoxels(p,(JObject)snapshots[order[index]]);}
                    if(index==snapshots.Count/2||index==snapshots.Count-1)Go2ReplayVerification.Capture(p,Path.Combine(Output,"derived-replay-"+index+".png"));
                    if(++index<order.Length){Seek(p,(long)snapshots[order[index]]["time_ns"]);return;}
                    var grid=p.Session.Scene.Representations.Single(entity=>entity.kind=="grid_map");hiddenSource=grid.entity_idx;retainedGrid=grid.blob_ids[0];oldTexture=p.images.Get(retainedGrid);
                    revision=p.Session.SceneRevision;p.WorkspacePanels.SetSourceVisible(hiddenSource,false);stage=2;return;
                }
                if(stage==2)
                {
                    if(p.Session.SceneRevision<=revision||p.Loading||p.grids.PresentationCount!=0)return;
                    Require(p.voxels.PresentationCount>0,"hiding GridMap also hid voxel sources");Require(ReferenceEquals(oldTexture,p.images.Get(retainedGrid)),"hide discarded shared map texture");
                    revision=p.Session.SceneRevision;p.WorkspacePanels.SetSourceVisible(hiddenSource,true);stage=3;return;
                }
                if(stage==3)
                {
                    if(p.Session.SceneRevision<=revision||p.Loading||p.grids.PresentationCount!=1)return;
                    Require(ReferenceEquals(oldTexture,p.images.Get(retainedGrid)),"reopen duplicated immutable map texture");
                    var vox=p.Session.Scene.Representations.First(entity=>entity.kind=="voxel_grid");hiddenSource=vox.entity_idx;revision=p.Session.SceneRevision;p.WorkspacePanels.SetSourceVisible(hiddenSource,false);stage=4;return;
                }
                if(stage==4)
                {
                    if(p.Session.SceneRevision<=revision||p.Loading)return;
                    var visible=p.Session.Scene.Representations.Where(entity=>entity.kind=="voxel_grid"&&p.WorkspacePanels.SourceVisible(entity.entity_idx)).ToArray();
                    Require(visible.Length==1&&p.voxels.PresentationCount==visible.Sum(entity=>((JArray)entity.Parameters["bricks"]).Count),"hidden source brick draws survived");
                    revision=p.Session.SceneRevision;p.WorkspacePanels.SetSourceVisible(hiddenSource,true);stage=5;return;
                }
                if(stage==5)
                {
                    if(p.Session.SceneRevision<=revision||p.Loading||p.Session.Scene.Representations.Count(entity=>entity.kind=="voxel_grid")!=2)return;
                    Seek(p,(long)snapshots[2]["time_ns"]);stage=6;return;
                }
                if(stage==6)
                {
                    if(!Settled(p))return;
                    started=Time.realtimeSinceStartupAsDouble;revision=p.Session.SceneRevision;gridStart=p.grids.CompletedPresentationCount;voxelStart=p.voxels.CompletedPresentationCount;
                    request=p.Session.SendAsync(new{type="time_request",mode="playing",speed=1.0},CancellationToken.None);stage=7;return;
                }
                if(stage==7)
                {
                    Bounds(p);if(p.Session.SceneRevision!=revision){playScenes++;revision=p.Session.SceneRevision;}
                    if(Time.realtimeSinceStartupAsDouble-started<8)return;
                    Require(playScenes>=8&&p.grids.CompletedPresentationCount-gridStart>=4&&p.voxels.CompletedPresentationCount-voxelStart>=4,$"playback failed forward progress: scenes {playScenes}, grids {p.grids.CompletedPresentationCount-gridStart}, voxel snapshots {p.voxels.CompletedPresentationCount-voxelStart}");
                    Seek(p,(long)snapshots[0]["time_ns"]);stage=8;return;
                }
                if(stage==8)
                {
                    if(!Settled(p)||++stable<6)return;VerifySample(p,(JObject)snapshots[0]);
                    Require(changes>0&&removals>0,"corpus changes/removals not observed");
                    foreach(var name in new[]{"RerunXR/Voxels","RerunXR/GridMap"}){var shader=Shader.Find(name);Require(shader!=null&&!ShaderUtil.GetShaderMessages(shader).Any(message=>message.severity==UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error),"shader compile failed "+name);}
                    Go2ReplayVerification.Capture(p,Path.Combine(Output,"derived-replay-final.png"));
                    File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="passed",source=(string)reference["source"],source_sha256=(string)reference["source_sha256"],original_recording_sha256=(string)reference["original_recording_sha256"],source_frames=(int)reference["source_frames"],snapshots=snapshots.Count,seeks=order.Length+1,native_voxel_grid=true,solid_uniform_boxes=true,textured_grid_map=true,source_surface_and_color_oracle=true,exact_gpu_mesh_payload=true,exact_gpu_grid_rgba=true,grid_gpu_pixels=gridPixelChecks,voxel_gpu_pixels=meshPixelChecks,changed_mesh_id_sets=changes,removed_mesh_ids=removals,shared_mesh_ids=shared,genuine_removed_cells=(int)reference["genuine_removed_cells"],reverse_repeated_seeks=true,independent_visibility=true,synthetic_clear_shared_geometry_supplement=true,playback_seconds=8,playback_scene_updates=playScenes,hardware_verified=false},Formatting.Indented));
                    SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_AUTHENTIC_GRIDS_PASS source_surfaces_palette_GPU_poses_updates_removals_seeks_visibility_bounded_playback");EditorApplication.Exit(0);
                }
            }
            catch(Exception error){SessionState.SetBool(Active,false);Directory.CreateDirectory(Output);File.WriteAllText(Path.Combine(Output,"verification.json"),JsonConvert.SerializeObject(new{result="failed",stage,index,error=error.ToString(),hardware_verified=false},Formatting.Indented));Debug.LogException(error);EditorApplication.Exit(1);}
        }
        static void Bounds(WorkspacePresenter p)
        {
            Require(p.Session.Blobs.Bytes<=256L*1024*1024&&p.points.Residency.MeshResidentBytes<=64L*1024*1024,"encoded or mesh GPU residency exceeded");
            Require(p.images.ResidentPixels<=16_777_216&&p.images.StagingBytes<=16L*1024*1024,"texture GPU/staging residency exceeded");
            Require(p.images.LastUploadBytes<=(p.motion.manipulating?1024*1024:4*1024*1024),"shared image upload allowance exceeded");
        }
        static Dictionary<Vector3Int,byte[]> SourceCells(JObject sample)
        {
            var positions=File.ReadAllBytes(Path.Combine(Corpus,(string)sample["indices"]));var values=File.ReadAllBytes(Path.Combine(Corpus,(string)sample["values"]));
            Require(positions.Length==(int)sample["voxel_count"]*12&&values.Length==(int)sample["voxel_count"]*4,"source intermediate cardinality changed");
            var result=new Dictionary<Vector3Int,byte[]>();var colors=(JObject)reference["height_colors_f32bits"];
            for(int offset=0;offset<positions.Length;offset+=12)
            {
                var key=new Vector3Int(BitConverter.ToInt32(positions,offset),BitConverter.ToInt32(positions,offset+4),BitConverter.ToInt32(positions,offset+8));
                var bits=BitConverter.ToUInt32(values,offset/3).ToString(CultureInfo.InvariantCulture);result.Add(key,colors[bits].Select(value=>(byte)value).ToArray());
            }
            return result;
        }
        static int FloorDiv(int value,int divisor)=>(int)Math.Floor((double)value/divisor);
        static Dictionary<Vector3Int,byte[]> DeliveredCells(SceneEntity entity,JObject sample)
        {
            var p=VoxelParameters.Read(entity.Parameters);var original=SourceCells(sample);var size=(float)reference["voxel_size"];
            var anchor=new Vector3Int(Mathf.RoundToInt((float)p.RootFromGrid[9]/size),Mathf.RoundToInt((float)p.RootFromGrid[10]/size),Mathf.RoundToInt((float)p.RootFromGrid[11]/size));
            var shift=(int)entity.Parameters["reduction_shift"];Require(shift>=0&&shift<=30,"unexpected corpus coarsening shift");var factor=1<<shift;
            var delivered=new Dictionary<Vector3Int,byte[]>();
            foreach(var pair in original.OrderBy(pair=>pair.Key.x).ThenBy(pair=>pair.Key.y).ThenBy(pair=>pair.Key.z))
            {
                var local=pair.Key-anchor;var coarse=new Vector3Int(FloorDiv(local.x,factor),FloorDiv(local.y,factor),FloorDiv(local.z,factor));
                if(!delivered.ContainsKey(coarse))delivered.Add(coarse,(string)entity.Parameters["source_kind"]=="Boxes3D"?reference["uniform_boxes_rgba"].Select(value=>(byte)value).ToArray():pair.Value);
            }
            return delivered;
        }
        static readonly Vector3Int[] Neighbors={Vector3Int.left,Vector3Int.right,Vector3Int.down,Vector3Int.up,new Vector3Int(0,0,-1),new Vector3Int(0,0,1)};
        static Vector3 Position(MeshTile tile,int index)=>new Vector3(BitConverter.ToSingle(tile.Frame,BinaryHeader.Size+8+index*12),BitConverter.ToSingle(tile.Frame,BinaryHeader.Size+12+index*12),BitConverter.ToSingle(tile.Frame,BinaryHeader.Size+16+index*12));
        static int Index(MeshTile tile,int offset)=>BitConverter.ToInt32(tile.Frame,BinaryHeader.Size+tile.IndicesOffset+offset*4);
        static void VerifySample(WorkspacePresenter p,JObject sample)
        {
            Bounds(p);var entities=p.Session.Scene.Representations.Where(entity=>entity.kind=="grid_map"||entity.kind=="voxel_grid").ToArray();Require(entities.Length==3,"expected GridMap and both voxel representations");
            var now=new Dictionary<string,HashSet<ulong>>();
            foreach(var entity in entities)
            {
                Require((long)entity.Parameters["sample_time"]==(long)sample["time_ns"],"requested source sample identity changed");
                Require(entity.rate.delivered_hz<=2&&entity.rate.source_hz>1,"mesh class rate or source provenance wrong");
                var path=(string)entity.Parameters["entity_path"];var ids=new HashSet<ulong>(entity.blob_ids);now[path]=ids;
                if(previousIds.TryGetValue(path,out var old)){if(!ids.SetEquals(old))changes++;removals+=old.Except(ids).Count();shared+=old.Intersect(ids).Count();}
                if(entity.kind=="grid_map")VerifyGrid(p,entity,sample);else VerifyVoxel(p,entity,sample);
            }
            if(knownIds.TryGetValue(target,out var known))foreach(var pair in now)Require(known[pair.Key].SetEquals(pair.Value),"reverse/repeated seek changed deterministic content IDs");else knownIds[target]=now.ToDictionary(pair=>pair.Key,pair=>new HashSet<ulong>(pair.Value));
            previousIds.Clear();foreach(var pair in now)previousIds[pair.Key]=pair.Value;
        }
        static void VerifyGrid(WorkspacePresenter presenter,SceneEntity entity,JObject sample)
        {
            var parameters=GridParameters.Read(entity.Parameters,entity.blob_ids);Require(parameters.Tiles.Length==1,"small authentic map unexpectedly tiled/reduced");
            Require(parameters.Opacity==1&&parameters.DrawOrder==-10&&parameters.FilterMin==1&&parameters.FilterMag==1,"pinned GridMap source style changed");
            var width=(int)sample["grid_size"][0];var height=(int)sample["grid_size"][1];var cell=(float)sample["grid_resolution"];var origin=sample["grid_origin"].Select(v=>(double)v).ToArray();
            var expectedQuad=new[]{new[]{origin[0],origin[1]+height*cell,origin[2]},new[]{origin[0]+width*cell,origin[1]+height*cell,origin[2]},new[]{origin[0]+width*cell,origin[1],origin[2]},origin};
            for(int c=0;c<4;c++)for(int axis=0;axis<3;axis++)Require(Math.Abs(parameters.Quad[c][axis]-expectedQuad[c][axis])<1e-4,"source GridMap pose/extent changed");
            Require(presenter.grids.TryPresented(entity.Key,out var source)&&source.blob_ids.SequenceEqual(entity.blob_ids),"stale map presented after paused seek");
            var resource=presenter.images.Get(entity.blob_ids[0]);Require(resource!=null&&resource.Complete&&resource.Texture.width==width&&resource.Texture.height==height,"GridMap texture is partial or incorrect size");
            var expected=File.ReadAllBytes(Path.Combine(Corpus,(string)sample["grid_rgba"]));Require(Hash(expected)==(string)sample["grid_rgba_sha256"],"independent source color oracle changed");
            var active=RenderTexture.active;var read=new Texture2D(width,height,TextureFormat.RGBA32,false,false);
            try{RenderTexture.active=resource.Texture;read.ReadPixels(new Rect(0,0,width,height),0,0);read.Apply();var bytes=read.GetRawTextureData<byte>();for(int i=0;i<expected.Length;i++)Require(Math.Abs(bytes[i]-expected[i])<=1,"actual GridMap source/GPU RGBA differs at byte "+i);}
            finally{RenderTexture.active=active;UnityEngine.Object.DestroyImmediate(read);}
            Require((int)entity.Parameters["allocated_pixels"]==width*height&&(int)entity.Parameters["reserved_pixels"]==width*height*2,"actual allocated/overlap pixels not counted");
        }
        static void VerifyVoxel(WorkspacePresenter presenter,SceneEntity entity,JObject sample)
        {
            var parameters=VoxelParameters.Read(entity.Parameters);var cells=DeliveredCells(entity,sample);double area=0;int triangles=0;
            Require(entity.density.source==(int)sample["voxel_count"]&&entity.density.delivered==cells.Count,"voxel density does not match recorded cells");
            foreach(var brick in parameters.Bricks)
            {
                var resource=presenter.points.Residency.Mesh(brick.BlobId);Require(resource!=null,"partial voxel mesh visible");var tile=resource.Tile;
                var words=new uint[tile.Header.PayloadLength/4];resource.Buffer.GetData(words);var actual=new byte[tile.Header.PayloadLength];Buffer.BlockCopy(words,0,actual,0,actual.Length);Require(actual.SequenceEqual(tile.Frame.Skip(BinaryHeader.Size)),"GPU mesh differs from source payload");
                var origin=new Vector3(brick.Coordinate[0]*32,brick.Coordinate[1]*32,brick.Coordinate[2]*32);
                for(int index=0;index<tile.Indices;index+=3)
                {
                    var a=Position(tile,Index(tile,index))+origin;var b=Position(tile,Index(tile,index+1))+origin;var c=Position(tile,Index(tile,index+2))+origin;var cross=Vector3.Cross(b-a,c-a);Require(cross.sqrMagnitude>0,"degenerate greedy face");area+=cross.magnitude*.5;triangles++;
                    var normal=cross.normalized;var inside=(a+b+c)/3-normal*.01f;var key=new Vector3Int(Mathf.FloorToInt(inside.x),Mathf.FloorToInt(inside.y),Mathf.FloorToInt(inside.z));
                    Require(cells.TryGetValue(key,out var color),"greedy face does not touch a recorded occupied cell");var next=key+new Vector3Int(Mathf.RoundToInt(normal.x),Mathf.RoundToInt(normal.y),Mathf.RoundToInt(normal.z));Require(!cells.ContainsKey(next),"internal recorded voxel face was emitted");
                    for(int vertex=0;vertex<3;vertex++){var colorOffset=BinaryHeader.Size+tile.ColoursOffset+Index(tile,index+vertex)*4;for(int channel=0;channel<4;channel++)Require(tile.Frame[colorOffset+channel]==color[channel],"voxel color differs from unmodified pinned palette/source height");}
                }
            }
            var faces=cells.Keys.Sum(key=>Neighbors.Count(delta=>!cells.ContainsKey(key+delta)));Require(Math.Abs(area-faces)<.01,"greedy surface area lost/duplicated recorded faces");Require(triangles==(int)entity.Parameters["triangles"],"triangle accounting differs from actual mesh draws");
            var matrix=VoxelBrickRenderer.Matrix(parameters.RootFromGrid)*Matrix4x4.Scale(new Vector3((float)parameters.VoxelSize[0],(float)parameters.VoxelSize[1],(float)parameters.VoxelSize[2]));var expectedBounds=new Bounds();bool first=true;
            foreach(var key in cells.Keys)for(int corner=0;corner<8;corner++){var point=matrix.MultiplyPoint3x4((Vector3)key+new Vector3((corner&1)==0?0:1,(corner&2)==0?0:1,(corner&4)==0?0:1));if(first){expectedBounds=new Bounds(point,Vector3.zero);first=false;}else expectedBounds.Encapsulate(point);}
            for(int axis=0;axis<3;axis++)Require(Math.Abs(parameters.BoundsMin[axis]-expectedBounds.min[axis])<1e-4&&Math.Abs(parameters.BoundsMax[axis]-expectedBounds.max[axis])<1e-4,"transformed delivered bounds differ from recorded cells");
        }
        static void VerifyRenderedGrid(WorkspacePresenter p)
        {
            var entity=p.Session.Scene.Representations.Single(e=>e.kind=="grid_map");var sample=snapshots.OfType<JObject>().Single(s=>(long)s["time_ns"]==(long)entity.Parameters["sample_time"]);var q=GridParameters.Read(entity.Parameters,entity.blob_ids).Quad;
            var display=p.points.transform.localToWorldMatrix*p.points.wireToUnity*Matrix4x4.Translate(-p.points.recordingCenter);var corners=q.Select(c=>display.MultiplyPoint3x4(new Vector3((float)c[0],(float)c[1],(float)c[2]))).ToArray();var u=corners[1]-corners[0];var v=corners[3]-corners[0];var normal=Vector3.Cross(u,v).normalized;var center=(corners[0]+corners[2])*.5f;
            var root=new GameObject("Actual GridMap isolated graphics",typeof(Camera));var camera=root.GetComponent<Camera>();camera.transform.SetPositionAndRotation(center+normal*Mathf.Max(u.magnitude,v.magnitude),Quaternion.LookRotation(-normal,-v.normalized));camera.orthographic=true;camera.orthographicSize=v.magnitude*.5f;camera.aspect=u.magnitude/v.magnitude;camera.nearClipPlane=.001f;camera.farClipPlane=10;camera.cullingMask=1<<31;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.magenta;
            var width=(int)sample["grid_size"][0];var height=(int)sample["grid_size"][1];var target=new RenderTexture(width,height,24,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear);target.Create();camera.targetTexture=target;var read=new Texture2D(width,height,TextureFormat.RGBAFloat,false,true);var previous=RenderTexture.active;var layer=p.grids.RenderLayer;var previousCamera=p.grids.RenderCamera;
            try{p.grids.RenderLayer=31;p.grids.RenderCamera=camera;p.grids.SendMessage("LateUpdate");camera.Render();RenderTexture.active=target;read.ReadPixels(new Rect(0,0,width,height),0,0);read.Apply();var expected=File.ReadAllBytes(Path.Combine(Corpus,(string)sample["grid_rgba"]));for(int pixel=width/2;pixel<width*height;pixel+=Math.Max(1,width*height/30)){var color=read.GetPixel(pixel%width,height-1-pixel/width);for(int channel=0;channel<3;channel++)Require(Math.Abs(color[channel]-Mathf.GammaToLinearSpace(expected[pixel*4+channel]/255f))<.004,"production GridMap pixel differs from original source RGBA");gridPixelChecks++;}}
            finally{p.grids.RenderLayer=layer;p.grids.RenderCamera=previousCamera;RenderTexture.active=previous;camera.targetTexture=null;target.Release();foreach(var obj in new UnityEngine.Object[]{root,target,read})UnityEngine.Object.DestroyImmediate(obj);}
        }
        static void VerifyRenderedVoxels(WorkspacePresenter p,JObject sample)
        {
            var all=p.Session.Scene.Representations.Where(e=>e.kind=="voxel_grid"&&p.WorkspacePanels.SourceVisible(e.entity_idx)).ToArray();var entity=all.Single(e=>(string)e.Parameters["source_kind"]=="VoxelGridMap");var parameters=VoxelParameters.Read(entity.Parameters);var cells=DeliveredCells(entity,sample);var rootMatrix=VoxelBrickRenderer.Matrix(parameters.RootFromGrid)*Matrix4x4.Scale(new Vector3((float)parameters.VoxelSize[0],(float)parameters.VoxelSize[1],(float)parameters.VoxelSize[2]));var display=p.points.transform.localToWorldMatrix*p.points.wireToUnity*Matrix4x4.Translate(-p.points.recordingCenter);var matrix=display*rootMatrix;
            var bounds=new Bounds();bool first=true;foreach(var key in cells.Keys){var point=matrix.MultiplyPoint3x4((Vector3)key+Vector3.one*.5f);if(first){bounds=new Bounds(point,Vector3.zero);first=false;}else bounds.Encapsulate(point);}
            var z=matrix.MultiplyVector(Vector3.forward).normalized;var y=matrix.MultiplyVector(Vector3.up).normalized;var root=new GameObject("Actual voxel isolated graphics",typeof(Camera));var camera=root.GetComponent<Camera>();camera.transform.SetPositionAndRotation(bounds.center+z*2,Quaternion.LookRotation(-z,y));camera.orthographic=true;camera.orthographicSize=Mathf.Max(bounds.size.x,bounds.size.y,bounds.size.z)*.6f;camera.aspect=1;camera.nearClipPlane=.001f;camera.farClipPlane=10;camera.cullingMask=1<<30;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.magenta;
            var target=new RenderTexture(768,768,24,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear);target.Create();camera.targetTexture=target;var read=new Texture2D(768,768,TextureFormat.RGBAFloat,false,true);var previous=RenderTexture.active;var layer=p.voxels.RenderLayer;var previousCamera=p.voxels.RenderCamera;
            try
            {
                p.voxels.SetScene(new[]{entity},p.Session.SceneRevision);p.voxels.ApplyResources();p.voxels.RenderLayer=30;p.voxels.RenderCamera=camera;p.voxels.SendMessage("LateUpdate");camera.Render();RenderTexture.active=target;read.ReadPixels(new Rect(0,0,768,768),0,0);read.Apply();
                var top=cells.GroupBy(pair=>new Vector2Int(pair.Key.x,pair.Key.y)).Select(group=>group.OrderByDescending(pair=>pair.Key.z).First()).Where(pair=>pair.Value[0]<245||pair.Value[1]>20||pair.Value[2]<245).ToArray();var matched=0;
                for(int i=0;i<top.Length;i+=Math.Max(1,top.Length/40))
                {
                    var pair=top[i];var world=matrix.MultiplyPoint3x4((Vector3)pair.Key+new Vector3(.5f,.5f,1));var pixel=camera.WorldToScreenPoint(world);if(pixel.x<2||pixel.x>765||pixel.y<2||pixel.y>765)continue;var color=read.GetPixel(Mathf.FloorToInt(pixel.x),Mathf.FloorToInt(pixel.y));var delta=0f;for(int channel=0;channel<3;channel++)delta=Mathf.Max(delta,Mathf.Abs(color[channel]-Mathf.GammaToLinearSpace(pair.Value[channel]/255f)));if(delta<.04f)matched++;
                }
                Require(matched>=8,"production actual voxel geometry/color did not reach expected transformed source cells: "+matched);meshPixelChecks+=matched;
            }
            finally{p.voxels.RenderLayer=layer;p.voxels.RenderCamera=previousCamera;p.voxels.SetScene(all,p.Session.SceneRevision);p.voxels.ApplyResources();RenderTexture.active=previous;camera.targetTexture=null;target.Release();foreach(var obj in new UnityEngine.Object[]{root,target,read})UnityEngine.Object.DestroyImmediate(obj);}
        }
    }
}
