using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using UnityEngine;
namespace RerunXR.Presentation
{
    // Runtime-only independent qualification pins; never read these from the catalogue under test.
    public static class SixRecordingRuntimeProof
    {
        public static readonly string[] Ids={"go2-moving","aist","pandaset","hocap","openneuro-mri","mast3r-slam"};
        static readonly Dictionary<string,string> SourcePins=new Dictionary<string,string>{
            {"go2-moving","bbdf60b7ccdd1ba9b4062c49b59e45b9c05910835d3350808158230f09713760"},
            {"aist","a7d51b27b1df4f22dcc22b48eced77fe852b32febbde914461476dafed959c85"},
            {"pandaset","a517330420d9923a863bd1862531c35c653fb8e737bf0f9a4fafcabe29ffed7f"},
            {"hocap","b208901744f29b91aad4ab994d7c88dda47fdd6d112ff1150f800628e0dce5e4"},
            {"openneuro-mri","989268004859852fcf94fa632a9283c52586f68cfb3ac4274fa28e9d7561427e"},
            {"mast3r-slam","70b08eaa8698467549d979074f4e668363cc0d00e2d94def13a118a322972f52"},
        };
        static readonly Dictionary<string,string> ManifestPins=new Dictionary<string,string>{
            {"go2-moving","2ad434c159b65c90daff818e47a49ef3ecd701e88b79b85d939bd89d4c836ea8"},
            {"aist","94ae984b559a785be2a01195dde95deda8334d3717aa9906b1bf446404c11973"},
            {"pandaset","2d12224d79941dba8f34c3cbf889931f477ac6bffbec841543813f8c1fdf2459"},
            {"hocap","8c973297f5805b84049fc15b65edd44aae8ffd2ab0424f3b5b27904d1e5e7258"},
            {"openneuro-mri","db661fa62570ecfca32dcb72dc70900c2703046ae3401bec915c3d8a1556f66e"},
            {"mast3r-slam","046a11cdc41751fc8bb21b05d0e4c2b24292b0e5b8a0a6d9c618a1caae7dd828"},
        };
        public static int CameraCount(string id)
        {
            switch(id){case "go2-moving":return 1;case "aist":case "pandaset":case "hocap":return 3;case "openneuro-mri":return 0;case "mast3r-slam":return 2;default:throw new InvalidOperationException("Unknown six-recording source: "+id);}
        }
        public static string CameraPath(string id)
        {
            switch(id){case "go2-moving":return "/camera/front";case "aist":return "/cameras/cam_high/rgb";case "pandaset":return "/world/cameras/front_camera/image";case "hocap":return "/world/cameras/105322251564/rgb";case "mast3r-slam":return "/world/current_camera/pinhole/image";default:throw new InvalidOperationException("Source has no RGB playback camera: "+id);}
        }
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException(message);}
        public static JObject RequirePresentation(WorkspacePresenter p,string id)
        {
            RequireBound(p,id);
            var session=p.Session;Need(session.IsLocal&&session.Hello==null&&session.LocalPresentationCoversCursor,"Six-recording replay is not coherent socket-free local presentation");
            var entities=session.Scene.Representations.ToArray();
            p.points.RenderPass();p.lines.RenderPass();p.meshes.RenderPass();p.depths.RenderPass();p.volumes?.RenderPass();
            var points=session.Layout.Views.Keys.SelectMany(view=>p.points.PickDraws(view)).Where(draw=>draw.Buffer!=null&&draw.Buffer.IsValid()&&draw.Count>0).ToArray();
            var lines=session.Layout.Views.Keys.SelectMany(view=>p.lines.PickDraws(view)).Where(draw=>draw.Buffer!=null&&draw.Buffer.IsValid()&&draw.Count>0).ToArray();
            int rgb=entities.Count(e=>e.kind=="image"&&p.images.TryPresented(e.Key,out _,out var resource,out var shown)&&resource.Texture.IsCreated()&&p.images.PlaneVisible(shown));
            Need(p.RecordedCanvases.CanvasCount==CameraCount(id),"Wrong independent RGB panel count for "+id);
            if(CameraCount(id)>0){Need(rgb>=CameraCount(id),"Original RGB panels have not reached actual GPU presentation: "+id);Need(entities.Any(e=>e.kind=="image"&&(string)e.Parameters["entity_path"]==CameraPath(id)),"Canonical camera missing: "+id);}
            Func<string,bool> hasPoints=path=>points.Any(draw=>(string)draw.Entity.Parameters["entity_path"]==path);
            switch(id)
            {
                case "go2-moving":
                    Need(hasPoints("/world/prior_map")&&hasPoints("/world/instantaneous_lidar")&&p.points.LastDrawPairs>0,"Hong Kong original map/LiDAR GPU draws missing");
                    Need(entities.Any(e=>(string)e.Parameters["entity_path"]=="/world/go2/body_axes"),"Hong Kong recorded Go2 pose axes missing");break;
                case "aist":
                    foreach(string camera in new[]{"cam_high","cam_left_wrist","cam_right_wrist"})Need(entities.Any(e=>e.kind=="image"&&(string)e.Parameters["entity_path"]=="/cameras/"+camera+"/rgb"),"Original AIST overhead/wrist camera missing");break;
                case "pandaset":Need(hasPoints("/world/lidar")&&p.points.LastDrawPairs>0,"PandaSet original LiDAR GPU draw missing");break;
                case "hocap":
                    Need(hasPoints("/world/workbench/points")&&p.points.LastDrawPairs>0,"HO-Cap calibrated workbench GPU draw missing");
                    foreach(string side in new[]{"right","left"}){Need(hasPoints("/world/workbench/annotations/hands/"+side+"/joints"),"Published HO-Cap "+side+" hand joints missing");Need(lines.Any(draw=>(string)draw.Entity.Parameters["entity_path"]=="/world/workbench/annotations/hands/"+side+"/bones"),"Published HO-Cap "+side+" hand skeleton missing");}
                    Need(!entities.Any(e=>e.kind=="depth_panel"),"HO-Cap RGB-only blueprint unexpectedly includes duplicate depth panels");break;
                case "mast3r-slam":Need(points.Any(draw=>((string)draw.Entity.Parameters["entity_path"]??"").StartsWith("/world/keyframes/",StringComparison.Ordinal))&&p.points.LastDrawPairs>0,"MASt3R original reconstructed keyframe pointcloud GPU draw missing");break;
                case "openneuro-mri":
                    var volume=p.volumes.Visible.Single();var resource=p.volumes.Residency.Get(volume.Blob);
                    Need(resource!=null&&resource.Complete&&resource.Texture.IsCreated()&&resource.Texture.width==256&&resource.Texture.height==156&&resource.Texture.volumeDepth==256&&p.volumes.DrawnVolumes>0,"Original OpenNeuro MRI volume GPU draw missing");
                    var panels=p.TensorPanels.ToArray();Need(panels.Length==3&&panels.All(panel=>panel.Interactive&&panel.Resource?.Complete==true&&panel.Pixels.enabled),"MRI requires three actual original-value GPU slice panels");
                    Need(panels.Select(panel=>(int)panel.Parameters.Selection["sliders"][0]).OrderBy(axis=>axis).SequenceEqual(new[]{0,1,2}),"MRI slice views are not independent orthogonal axes");break;
            }
            return new JObject{["id"]=id,["manifest_sha256"]=p.LocalPackageIdentity,["source_sha256"]=SourcePins[id],["rgb_planes"]=rgb,["camera_panels"]=p.RecordedCanvases.CanvasCount,["point_draws"]=points.Length,["point_draw_pairs"]=p.points.LastDrawPairs,["line_draws"]=lines.Length,["volume_draws"]=p.volumes?.DrawnVolumes??0,["tensor_panels"]=p.TensorPanels.Count(),["socket_free"]=true};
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
