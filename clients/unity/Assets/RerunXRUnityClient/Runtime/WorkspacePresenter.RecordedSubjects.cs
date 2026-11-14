using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Security.Cryptography;
using RerunXR.Client;
using Newtonsoft.Json.Linq;
using UnityEngine;
namespace RerunXR.Presentation
{
    public sealed class RecordedLabelTarget
    {
        public readonly string Path,English,Chinese;
        public readonly bool Origin;
        public readonly long? Start,End;
        public RecordedLabelTarget(string path,string english,string chinese,bool origin=false,long? start=null,long? end=null){Path=path;English=english;Chinese=chinese;Origin=origin;Start=start;End=end;}
        public string Text=>UiLocalization.SpeechLanguage=="zh"?Chinese:English;
        public bool Contains(long time)=>(!Start.HasValue||time>=Start.Value)&&(!End.HasValue||time<=End.Value);
        public static bool TryOrigin(JToken token,out Vector3 origin){
            origin=default;if(!(token is JArray values)||values.Count!=12)return false;
            for(int i=0;i<12;i++){if(values[i].Type!=JTokenType.Float&&values[i].Type!=JTokenType.Integer)return false;double value=values[i].Value<double>();if(double.IsNaN(value)||double.IsInfinity(value)||Math.Abs(value)>float.MaxValue)return false;}
            origin=new Vector3(values[9].Value<float>(),values[10].Value<float>(),values[11].Value<float>());return true;
        }
    }
    public sealed partial class WorkspacePresenter
    {
        string labelManifestIdentity,labelSourceIdentity;
        string RecordedSourceIdentity {
            get {if(labelManifestIdentity!=LocalPackageIdentity){labelManifestIdentity=LocalPackageIdentity;labelSourceIdentity=(string)localPackageStore?.Manifest.Metadata["source_sha256"];}return labelSourceIdentity;}
        }
        public IReadOnlyList<RecordedLabelTarget> RecordedLabels {
            get {
                switch(RecordedSourceIdentity){
                    case "bbdf60b7ccdd1ba9b4062c49b59e45b9c05910835d3350808158230f09713760":return new[]{
                        new RecordedLabelTarget("/world/go2/body_axes","Unitree Go2","宇树 Go2",true,1778055579617328896,1778055609548052736),
                        new RecordedLabelTarget("/world/prior_map","Accumulated LiDAR map","累计激光雷达地图",false,1778055579584232192,1778055609548052736)};
                    case "a517330420d9923a863bd1862531c35c653fb8e737bf0f9a4fafcabe29ffed7f":return new[]{
                        new RecordedLabelTarget("/world/ego","Recording vehicle","采集车辆",true,1557539924499810048,1557539932400371200),
                        new RecordedLabelTarget("/world/boxes","Publisher object annotations","发布者物体标注",false,1557539924499810048,1557539932400371200)};
                    case "b208901744f29b91aad4ab994d7c88dda47fdd6d112ff1150f800628e0dce5e4":return HoCapLabelTargets();
                    case "989268004859852fcf94fa632a9283c52586f68cfb3ac4274fa28e9d7561427e":return new[]{new RecordedLabelTarget("/mri/t1","Structural MRI","结构磁共振影像")};
                    case "70b08eaa8698467549d979074f4e668363cc0d00e2d94def13a118a322972f52":return new[]{
                        new RecordedLabelTarget("/world/current_camera/pinhole","Estimated camera pose","估计相机位姿",true,1900,2019),
                        new RecordedLabelTarget("/world/keyframes/keyframe-0/pointcloud","Reconstructed scene","重建场景",false,1900,2019)};
                    default:return Array.Empty<RecordedLabelTarget>(); // AIST uses camera panel titles; metric subject anchors are unqualified.
                }
            }
        }
        IReadOnlyList<RecordedLabelTarget> HoCapLabelTargets(){
            const string prefix="/world/workbench/annotations/objects/";
            var result=new List<RecordedLabelTarget>{new RecordedLabelTarget("/world/workbench/annotations/hands/right/joints","Right hand","右手",false,45,495),new RecordedLabelTarget("/world/workbench/annotations/hands/left/joints","Left hand","左手",false,45,495)};
            string selected=SelectedEntity.HasValue?(string)Session?.Scene.Representations.FirstOrDefault(entity=>entity.entity_idx==SelectedEntity.Value.EntityIndex)?.Parameters["entity_path"]:null;
            var ids=new[]{"G18_1","G18_2","G18_3","G18_4"}.OrderBy(id=>selected!=null&&(selected==prefix+id||selected.StartsWith(prefix+id+"/",StringComparison.Ordinal))?0:1);
            foreach(var id in ids){var target=new RecordedLabelTarget(prefix+id+"/identity","Publisher object "+id,"发布者物体 "+id,true,45,495);if(TryRecordedLabelAnchor(target,out _,out _)){result.Add(target);break;}}
            return result;
        }
        SourcePoseAnchorTrack pandaAnchors;string pandaAnchorManifest;bool pandaAnchorAttempted;
        bool TryPandaPoseAnchor(out Vector3 center,out uint sourceView){
            center=default;sourceView=0;
            if(pandaAnchorManifest!=LocalPackageIdentity){pandaAnchorManifest=LocalPackageIdentity;pandaAnchorAttempted=false;pandaAnchors=null;}
            if(!pandaAnchorAttempted){
                pandaAnchorAttempted=true;
                var asset=Resources.Load<TextAsset>("RerunXR/Examples/pandaset-anchors");var catalogue=Resources.Load<TextAsset>("RerunXR/Examples/index");
                if(asset!=null&&catalogue!=null&&asset.bytes.Length<=128*1024){try{
                    var row=(JObject)((JArray)JObject.Parse(catalogue.text)["recordings"]).FirstOrDefault(value=>(string)value["id"]=="pandaset");
                    using(var hash=SHA256.Create()){var sha=BitConverter.ToString(hash.ComputeHash(asset.bytes)).Replace("-","").ToLowerInvariant();if(row==null||(string)row["source_anchor_sha256"]!=sha)throw new InvalidDataException("Vehicle anchor content hash differs");}
                    pandaAnchors=new SourcePoseAnchorTrack(JObject.Parse(asset.text),RecordedSourceIdentity,LocalPackageIdentity,localPackageStore.Manifest.StoreId);
                }catch(Exception error)when(error is InvalidDataException||error is ArgumentException||error is Newtonsoft.Json.JsonException){Debug.LogWarning("Recording vehicle label unavailable: "+error.Message);}}
            }
            if(pandaAnchors==null||Session.Scene.Timeline!=pandaAnchors.Timeline||!pandaAnchors.TryAt(Session.Scene.Cursor.Value,out var pose))return false;
            // The original ego pose is in /world. Use an actually visible LiDAR representation's view transform, never a camera origin.
            foreach(var entity in Session.Scene.Representations){if((string)entity.Parameters["entity_path"]!="/world/lidar"||!TryAssistantSourceBounds(entity.entity_idx,entity.view_id,out _)||!points.Allows(entity.view_id))continue;center=points.SceneMatrixFor(entity.view_id).MultiplyPoint3x4(new Vector3(pose[0],pose[1],pose[2]));sourceView=entity.view_id;return true;}
            return false;
        }
        void EnsureRecordedSubjectAnnotations(){
            // Normal replay labels belong to the source, not to completion of its introduction.
            // A pending/cancelled source request must not attach labels to the previous scene.
            if(!Ready||!OpeningComplete||Session?.IsLocal!=true||!motion.ContentReady||motion.OpeningHeld||localOpenCancellation!=null||stoppingRecovery||Onboarding?.Running==true||RecordedLabels.Count==0)return;
            if(GetComponentsInChildren<RecordedSubjectAnnotation>(true).Any(annotation=>annotation.IsFor(this)))return;
            var node=new GameObject("Recorded subject annotation");node.transform.SetParent(transform,false);node.AddComponent<RecordedSubjectAnnotation>().Show(this,false);
        }
        public bool TryRecordedSubjectStart(out long cursor){
            cursor=0;var targets=RecordedLabels;if(localPackageStore==null||targets.Count==0||!targets[0].Start.HasValue)return false;
            cursor=targets[0].Start.Value;return true;
        }
        public bool TryRecordedSubjectHighlight(out Vector3 center)=>TryRecordedSubjectHighlight(out center,out _);
        internal bool TryRecordedSubjectHighlight(out Vector3 center,out uint sourceView){
            var targets=RecordedLabels;if(targets.Count>0)return TryRecordedLabelAnchor(targets[0],out center,out sourceView);
            center=default;sourceView=0;return false;
        }
        internal bool TryRecordedLabelAnchor(RecordedLabelTarget target,out Vector3 center,out uint sourceView){
            center=default;sourceView=0;
            if(Session==null||!Ready||localPackageStore==null||LocalPackageIdentity!=labelManifestIdentity||Session.Scene.Cursor==null||!target.Contains(Session.Scene.Cursor.Value))return false;
            if(target.Path=="/world/ego")return TryPandaPoseAnchor(out center,out sourceView);
            foreach(var entity in Session.Scene.Representations){
                if((string)entity.Parameters["entity_path"]!=target.Path||!points.Allows(entity.view_id)||WorkspacePanels?.SourceVisible(entity.entity_idx)==false||WorkspacePanels!=null&&!WorkspacePanels.VisibleViews.Contains(entity.view_id))continue;
                if(!TryAssistantSourceBounds(entity.entity_idx,entity.view_id,out var bounds))continue;
                if(target.Origin){
                    if(!RecordedLabelTarget.TryOrigin(entity.Parameters["root_from_geometry"],out var local))continue;
                    center=points.SceneMatrixFor(entity.view_id).MultiplyPoint3x4(local);
                }else center=bounds.center;
                sourceView=entity.view_id;return true;
            }
            return false;
        }
    }
}
