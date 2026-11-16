using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using System.Security.Cryptography;
using UnityEngine;
namespace RerunXR.Presentation
{
    // Runtime-only independent qualification pins; never read these from the catalogue under test.
    public static class SixRecordingRuntimeProof
    {
        public static readonly string[] Ids={"go2-moving","ur5-hanoi","nuscenes","hocap","openneuro-mri","mast3r-slam"};
        static readonly Dictionary<string,string> SourcePins=new Dictionary<string,string>{
            {"go2-moving","efba185b5e3f49c20a4f464c68c629553ce24e167420b72b79bd9b6b71bee614"},
            {"ur5-hanoi","2e6d40ac15c80e6ceb3ae78788f34df10ea159c5608669b9c08410bb90c60ec0"},
            {"nuscenes","92603b3a6507141af3e9de1bbf8779efcb574ae07f849d1eec37888adc49b4e5"},
            {"hocap","f268f4e39ffcfce345ff00d505952842b042514d8152021be47a579134ea312a"},
            {"openneuro-mri","1c23af46415586a85ce8d5ffd139c3d025b9765282cb486c0072dfffffd9dbe8"},
            {"mast3r-slam","70b08eaa8698467549d979074f4e668363cc0d00e2d94def13a118a322972f52"},
        };
        static readonly Dictionary<string,string> ManifestPins=new Dictionary<string,string>{
            {"go2-moving","debac1c8f7c21c319dcf7f158b56a04bd6b126fb57b75b19a14a05a8edc76247"},
            {"ur5-hanoi","a03584a1f021770e507dcd0189d51f8d927b744aeadf63feb05fc4a590a19799"},
            {"nuscenes","08ebdbe44493a25574a6cdcd0e19fd9af6ee1a16af7e008ea6c0c68b47ae7f83"},
            {"hocap","8bca58fbd2544f22f888b1292d3cd4e4cefdd36b296f65d05d98007be13c7a92"},
            {"openneuro-mri","7d4c6b073f7e8d8a716ca0d7c656ddf8a1e0381ee6c65ea51e8b9f6c5196b7d5"},
            {"mast3r-slam","9ad75c59d861a0810f1af56a40553343e773ade56a2699218926ff5c6a6eed2b"},
        };
        public static int CameraCount(string id)
        {
            switch(id){case "go2-moving":return 1;case "ur5-hanoi":return 2;case "nuscenes":case "hocap":return 3;case "openneuro-mri":return 0;case "mast3r-slam":return 2;default:throw new InvalidOperationException("Unknown six-recording source: "+id);}
        }
        public static string CameraPath(string id)
        {
            switch(id){case "go2-moving":return "/world/go2_camera/image";case "ur5-hanoi":return "/world/cameras/side/rgb";case "nuscenes":return "/world/cameras/CAM_FRONT/image";case "hocap":return "/world/cameras/105322251564/rgb";case "mast3r-slam":return "/world/current_camera/pinhole/image";default:throw new InvalidOperationException("Source has no RGB playback camera: "+id);}
        }
        static readonly string[] HoCapDepthCameras={"105322251564","043422252387","037522251142","105322251225","108222250342","117222250549","046122250168","115422250549"};
        static bool Registered(PickDraw draw)=>draw.Texture!=null&&draw.TextureBlobId!=0&&draw.Depth.sample_stride>=1&&draw.Depth.source_resolution!=null&&draw.Depth.source_resolution.Length==2&&draw.Depth.source_resolution.All(size=>size>0);
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException(message);}
        public static JObject RequirePresentation(WorkspacePresenter p,string id)
        {
            RequireBound(p,id);
            var session=p.Session;Need(session.IsLocal&&session.Hello==null&&session.LocalPresentationCoversCursor,"Six-recording replay is not coherent socket-free local presentation");
            var entities=session.Scene.Representations.ToArray();
            p.points.RenderPass();p.lines.RenderPass();p.meshes.RenderPass();p.depths.RenderPass();p.volumes?.RenderPass();
            var points=session.Layout.Views.Keys.SelectMany(view=>p.points.PickDraws(view)).Where(draw=>draw.Buffer!=null&&draw.Buffer.IsValid()&&draw.Count>0).ToArray();
            var lines=session.Layout.Views.Keys.SelectMany(view=>p.lines.PickDraws(view)).Where(draw=>draw.Buffer!=null&&draw.Buffer.IsValid()&&draw.Count>0).ToArray();
            var depths=session.Layout.Views.Keys.SelectMany(view=>p.depths.PickDraws(view)).Where(draw=>draw.Buffer!=null&&draw.Buffer.IsValid()&&draw.SampleCount>0).ToArray();
            var readyDepths=p.depths.Visible.Where(cloud=>cloud.ColorTexture!=null&&cloud.ColorBlob!=0&&cloud.Projection.sample_stride>=1&&cloud.Projection.source_resolution?.Length==2&&cloud.Projection.source_resolution.All(size=>size>0)&&cloud.ValidatedResource!=null&&cloud.ValidatedResource.Buffer!=null&&cloud.ValidatedResource.Buffer.IsValid()&&ReferenceEquals(p.points.Residency.Depth(cloud.Blob),cloud.ValidatedResource)).ToArray();
            var meaningfulDepth=depths.Where(draw=>Registered(draw)&&ValidDepthPixels(draw)>=256).ToArray();
            long staticHistoryPoints=points.Where(draw=>PathOf(draw)=="/world/lidar/static").GroupBy(draw=>new{draw.BlobId,draw.PoseIndex}).Sum(group=>(long)group.First().Count);
            int paletteColors=id=="go2-moving"||id=="nuscenes"?PaletteColors(points.Where(draw=>PathOf(draw).Contains("lidar")||PathOf(draw)=="/world/prior_map")):0;
            Canvas.ForceUpdateCanvases();
            int rgb=entities.Count(e=>e.kind=="image"&&p.images.TryPresented(e.Key,out var imageBlob,out var resource,out var shown)&&resource.Texture.IsCreated()&&(p.images.PlaneVisible(shown)||p.RecordedCanvases.RasterPresented(e.Key,imageBlob,resource.Texture)));
            Need(p.RecordedCanvases.CanvasCount==CameraCount(id),"Wrong independent RGB panel count for "+id);
            if(CameraCount(id)>0){Need(rgb>=CameraCount(id),"Original RGB panels have not reached actual GPU presentation: "+id);Need(entities.Any(e=>e.kind=="image"&&(string)e.Parameters["entity_path"]==CameraPath(id)),"Canonical camera missing: "+id);}
            Func<string,bool> hasPoints=path=>points.Any(draw=>(string)draw.Entity.Parameters["entity_path"]==path);
            switch(id)
            {
                case "go2-moving":
                    Need(hasPoints("/world/prior_map")&&hasPoints("/world/instantaneous_lidar")&&p.points.LastDrawPairs>0,"Hong Kong original map/LiDAR GPU draws missing");
                    Need(entities.Any(e=>(string)e.Parameters["entity_path"]=="/world/go2/body_axes"),"Hong Kong recorded Go2 pose axes missing");
                    Need(paletteColors>16,"Hong Kong GPU LiDAR has lost its source-height palette");
                    Need(entities.Any(e=>e.kind=="image"&&(string)e.Parameters["entity_path"]=="/world/go2_camera/image"&&session.Layout.Views.TryGetValue(e.view_id,out var imageView)&&imageView.Class=="Spatial3D"&&p.images.TryPresented(e.Key,out _,out _,out var shown)&&p.images.PlaneVisible(shown)),"Hong Kong pose-following 3D camera image plane missing");
                    Need(session.Scene.Pinholes.OfType<JObject>().Any(e=>(string)e["entity_path"]=="/world/go2_camera/image")&&lines.Any(draw=>PathOf(draw)=="/world/go2_camera/image"&&(string)draw.Entity.Parameters["role"]=="pinhole_frustum"),"Hong Kong illustrative camera frustum GPU draw missing");
                    if(session.Timeline.Current.t>=session.ActiveTimeline.Bounds.AtFraction(.01))Need(lines.Any(draw=>PathOf(draw)=="/world/recorded_trajectory"),"Hong Kong recorded prefix trajectory GPU draw missing");break;
                case "ur5-hanoi":
                    Need(meaningfulDepth.Any(draw=>PathOf(draw)=="/world/cameras/side/depth"),"UR5 needs actual calibrated registered-color depth geometry");
                    Need(entities.Any(e=>e.kind=="image"&&(string)e.Parameters["entity_path"]=="/panels/wrist/rgb"),"UR5 original wrist camera missing");break;
                case "nuscenes":
                    Need(hasPoints("/world/lidar/static")&&hasPoints("/world/lidar/moving")&&p.points.LastDrawPairs>0,"nuScenes causal static history and latest moving LiDAR draws missing");
                    foreach(var camera in new[]{"CAM_FRONT_LEFT","CAM_FRONT","CAM_FRONT_RIGHT","CAM_BACK_RIGHT","CAM_BACK","CAM_BACK_LEFT"})
                    {
                        var pinhole=session.Scene.Pinholes.OfType<JObject>().SingleOrDefault(e=>(string)e["entity_path"]=="/world/cameras/"+camera+"/image");
                        Need(pinhole!=null,"Original nuScenes calibrated camera missing: "+camera);
                        var calibration=CameraProjection.Read(pinhole["projection"]);Need(calibration.Resolution.SequenceEqual(new float[]{640,360}),"nuScenes camera did not retain qualified source resolution");
                    }
                    Need(paletteColors>16,"nuScenes GPU LiDAR has lost its source distance palette");
                    if(session.Timeline.Current.t>=session.ActiveTimeline.Bounds.AtFraction(.03))Need(staticHistoryPoints>35000,"nuScenes must present multiple causal static sweeps, not only one latest LiDAR frame");break;
                case "hocap":
                    Need(SourcePins[id]==HoCapDepthSourceProof.SourceSha256&&SourcePins[id]==HoCapDepthDeliveryProof.SourceSha256&&ManifestPins[id]==HoCapDepthDeliveryProof.ReplayManifestSha256&&session.Scene.Timeline=="frame_index"&&session.Scene.Cursor.HasValue&&session.ActiveTimeline.name=="frame_index"&&session.ActiveTimeline.Bounds.Start==0&&session.ActiveTimeline.Bounds.End==790,"HO-Cap independent source-positive witness does not match source/timeline/cursor");
                    foreach(string camera in HoCapDepthCameras)
                    {
                        string path="/world/cameras/"+camera+"/depth";
                        var clouds=readyDepths.Where(cloud=>(string)cloud.Source.Parameters["entity_path"]==path).ToArray();
                        int expected=HoCapDepthDeliveryProof.ExpectedAt(camera,session.Scene.Cursor.Value);
                        Need(expected<=HoCapDepthSourceProof.ExpectedAt(camera,session.Scene.Cursor.Value),"HO-Cap delivered subset exceeds independently witnessed original positive rays: "+camera);
                        Need(expected==0||clouds.Length>0,"HO-Cap source-positive registered depth GPU resource missing for "+camera);
                        bool primary=camera=="105322251564"||camera=="105322251225"||camera=="108222250342";
                        foreach(var cloud in clouds)
                        {
                            Need(cloud.Projection.source_resolution.SequenceEqual(primary?new[]{640,480}:new[]{320,240}),"HO-Cap depth camera source resolution changed: "+camera);
                            // Preserve original source-raster calibration, while checking the independently
                            // witnessed delivered subset rather than the larger original grid.
                            Need(cloud.ValidatedResource.Tile.Width==160&&cloud.ValidatedResource.Tile.Height==120,"HO-Cap delivered grid differs from qualified exact subset: "+camera);
                            Need(cloud.ValidatedResource.PositiveCount==expected,"HO-Cap ready positive rays differ from independent delivered-subset witness: "+camera+" cursor="+session.Scene.Cursor+" sample="+cloud.Source.Parameters["sample_time"]+" expected="+expected+" actual="+cloud.ValidatedResource.PositiveCount+" blob="+cloud.Blob);
                            if(expected>0)Need(depths.Any(draw=>PathOf(draw)==path&&draw.BlobId==cloud.Blob&&Registered(draw)&&ValidDepthPixels(draw)>0),"HO-Cap positive camera perspective disappeared: "+camera);
                        }
                    }
                    foreach(string camera in new[]{"105322251564","108222250342"})Need(meaningfulDepth.Any(draw=>PathOf(draw)=="/world/cameras/"+camera+"/depth"),"HO-Cap meaningful registered-color depth missing for "+camera);
                    foreach(string camera in new[]{"105322251564","105322251225","108222250342"})Need(entities.Any(e=>e.kind=="image"&&(string)e.Parameters["entity_path"]=="/world/cameras/"+camera+"/rgb"),"HO-Cap original RGB camera missing: "+camera);
                    foreach(string side in new[]{"right","left"}){Need(hasPoints("/world/workbench/annotations/hands/"+side+"/joints"),"Published HO-Cap "+side+" hand joints missing");Need(lines.Any(draw=>PathOf(draw)=="/world/workbench/annotations/hands/"+side+"/bones"),"Published HO-Cap "+side+" hand skeleton missing");}
                    Need(!entities.Any(e=>e.kind=="depth_panel"),"HO-Cap RGB-only blueprint unexpectedly includes duplicate depth panels");break;
                case "mast3r-slam":
                    Need(points.Any(draw=>PathOf(draw).StartsWith("/world/keyframes/",StringComparison.Ordinal))&&p.points.LastDrawPairs>0,"MASt3R original reconstructed keyframe pointcloud GPU draw missing");
                    long cursor=session.Timeline.Current.t;
                    foreach(var keyframe in new[]{new[]{60,1533},new[]{75,1898},new[]{80,2050}})
                        Need(points.Any(draw=>PathOf(draw).Contains("/keyframes/keyframe-"+keyframe[0]+"/"))==(cursor>=keyframe[1]),"MASt3R keyframe creation lifetime differs from original source: "+keyframe[0]);
                    Need(session.ActiveTimeline.Bounds.Start==1200&&session.ActiveTimeline.Bounds.End==2522,"MASt3R preview must include evolving reconstruction frames1200–2522");break;
                case "openneuro-mri":
                    var volume=p.volumes.Visible.Single();var resource=p.volumes.Residency.Get(volume.Blob);
                    Need(resource!=null&&resource.Complete&&resource.Texture.IsCreated()&&resource.Texture.width==256&&resource.Texture.height==156&&resource.Texture.volumeDepth==256&&p.volumes.DrawnVolumes>0,"Original OpenNeuro MRI volume GPU draw missing");
                    var panels=p.TensorPanels.ToArray();Need(panels.Length==3&&panels.All(panel=>panel.Interactive&&panel.Resource?.Complete==true&&panel.Pixels.enabled),"MRI requires three actual original-value GPU slice panels");
                    Need(panels.Select(panel=>(int)panel.Parameters.Selection["sliders"][0]).OrderBy(axis=>axis).SequenceEqual(new[]{0,1,2}),"MRI slice views are not independent orthogonal axes");break;
            }
            return new JObject{["id"]=id,["manifest_sha256"]=p.LocalPackageIdentity,["source_sha256"]=SourcePins[id],["rgb_planes"]=rgb,["camera_panels"]=p.RecordedCanvases.CanvasCount,["point_draws"]=points.Length,["point_draw_pairs"]=p.points.LastDrawPairs,["line_draws"]=lines.Length,["volume_draws"]=p.volumes?.DrawnVolumes??0,["tensor_panels"]=p.TensorPanels.Count(),["socket_free"]=true,["static_history_points"]=staticHistoryPoints,["source_depth_expected_positives"]=id=="hocap"?JObject.FromObject(HoCapDepthCameras.ToDictionary(camera=>camera,camera=>HoCapDepthSourceProof.ExpectedAt(camera,session.Scene.Cursor.Value))):null,["delivered_depth_expected_positives"]=id=="hocap"?JObject.FromObject(HoCapDepthCameras.ToDictionary(camera=>camera,camera=>HoCapDepthDeliveryProof.ExpectedAt(camera,session.Scene.Cursor.Value))):null,["ready_registered_depth_paths"]=new JArray(readyDepths.Select(cloud=>(string)cloud.Source.Parameters["entity_path"]).Distinct().OrderBy(path=>path,StringComparer.Ordinal)),["registered_depth_paths"]=new JArray(depths.Where(Registered).Select(PathOf).Distinct().OrderBy(path=>path,StringComparer.Ordinal)),["depth_draws"]=depths.Length,["meaningful_registered_depth_draws"]=meaningfulDepth.Length,["depth_geometry_signature"]=DepthSignature(meaningfulDepth),["palette_distinct_colors"]=paletteColors,["stereo_verified"]=false,["presentation_scope"]="single-camera GPU presentation; two-eye MRI qualification is separate"};
        }
        static string PathOf(PickDraw draw)=>(string)draw.Entity.Parameters["entity_path"]??"";
        static int ValidDepthPixels(PickDraw draw)
        {
            var tile=draw.DepthResource?.Tile;var projection=draw.Depth;
            if(tile==null||projection==null||draw.DepthResource.Buffer==null||!draw.DepthResource.Buffer.IsValid())return 0;
            projection.Validate(tile);int valid=0;
            var positive=draw.DepthResource.PositivePixels;
            Need(positive!=null&&draw.SampleCount>0&&draw.SampleCount<=positive.Length,"Submitted depth has no matching ready-uploaded positive-index mirror");
            for(int q=0;q<draw.SampleCount;q++)
            {
                int ordinal=DepthGpu.SampleOrdinal(q,positive.Length,draw.SampleCount);int pixel=checked((int)positive[ordinal]);
                double z=tile.Scalar(pixel)/tile.Meter;
                if(!double.IsNaN(z)&&!double.IsInfinity(z)&&z>0&&projection.Backproject(tile,pixel).All(value=>!float.IsNaN(value)&&!float.IsInfinity(value))){valid++;if(valid>=256)return valid;}
            }
            return valid;
        }
        static string DepthSignature(IEnumerable<PickDraw> draws)
        {
            // Hash actual original scalar samples, excluding blob IDs/timestamps/headers.
            using(var hash=SHA256.Create())using(var stream=new MemoryStream())using(var writer=new BinaryWriter(stream))
            {
                foreach(var draw in draws.OrderBy(PathOf,StringComparer.Ordinal))
                {var tile=draw.DepthResource.Tile;writer.Write(PathOf(draw));writer.Write(tile.Pixels);for(int i=0;i<tile.Pixels;i++)writer.Write(tile.Scalar(i)/tile.Meter);}
                writer.Flush();stream.Position=0;return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-","").ToLowerInvariant();
            }
        }
        static int PaletteColors(IEnumerable<PickDraw> draws)
        {
            var colors=new HashSet<uint>();
            foreach(var draw in draws.GroupBy(value=>value.BlobId).Select(group=>group.First()))
            {
                // Read the actual uploaded PNTS RGBA words, not a declared palette name.
                var rgba=new uint[draw.Count];draw.Buffer.GetData(rgba,0,(draw.BaseOffset+48+draw.Count*8)/4,draw.Count);
                foreach(uint color in rgba){colors.Add(color);if(colors.Count>16)return colors.Count;}
            }
            return colors.Count;
        }
        public static void RequireBound(WorkspacePresenter presenter,string id)
        {
            if(!SourcePins.TryGetValue(id,out var pin)||presenter.ActiveExampleId!=id||presenter.LocalPackageIdentity!=ManifestPins[id])
                throw new InvalidOperationException("Replacement source/package binding failed: "+id+" "+presenter.LocalPackageIdentity);
            var catalogue=JObject.Parse(Resources.Load<TextAsset>("RerunXR/Examples/index").text);
            var row=((JArray)catalogue["recordings"]).OfType<JObject>().Single(entry=>(string)entry["id"]==id);
            if((string)row["source_sha256"]!=pin||(string)row["manifest_sha256"]!=presenter.LocalPackageIdentity)throw new InvalidOperationException("Catalogue differs from source-qualified preview: "+id);
        }
    }
}
