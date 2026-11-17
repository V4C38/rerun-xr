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
        public readonly bool Origin,Compact;
        public readonly long? Start,End;
        public RecordedLabelTarget(string path,string english,string chinese,bool origin=false,long? start=null,long? end=null,bool compact=true){Path=path;English=english;Chinese=chinese;Origin=origin;Start=start;End=end;Compact=compact;}
        internal const string HoCapSource="f268f4e39ffcfce345ff00d505952842b042514d8152021be47a579134ea312a";
        internal static IReadOnlyList<RecordedLabelTarget> ForSource(string source){
            switch(source){
                case "efba185b5e3f49c20a4f464c68c629553ce24e167420b72b79bd9b6b71bee614":return new[]{new RecordedLabelTarget("/world/go2/body_axes","Unitree Go2","宇树 Go2",true,1778055579617328896,1778055639578562560)};
                case "2e6d40ac15c80e6ceb3ae78788f34df10ea159c5608669b9c08410bb90c60ec0":return new[]{new RecordedLabelTarget("/world/cameras/side/depth","UR5e arm","UR5e 机械臂")};
                case "92603b3a6507141af3e9de1bbf8779efcb574ae07f849d1eec37888adc49b4e5":return new[]{new RecordedLabelTarget("/world/ego","Recording vehicle","采集车辆",true,1532402927647951000,1532402946797517000)};
                case HoCapSource:return new[]{
                    new RecordedLabelTarget("/world/workbench/annotations/hands/right/joints","Right hand","右手",false,0,790,compact:false),
                    new RecordedLabelTarget("/world/workbench/annotations/hands/left/joints","Left hand","左手",false,0,790,compact:false)};
                case "1c23af46415586a85ce8d5ffd139c3d025b9765282cb486c0072dfffffd9dbe8":return new[]{new RecordedLabelTarget("/mri/t1","Structural MRI","结构磁共振影像")};
                case "70b08eaa8698467549d979074f4e668363cc0d00e2d94def13a118a322972f52":return new[]{new RecordedLabelTarget("/world/current_camera/pinhole","Estimated camera pose","估计相机位姿",true,1200,2522)};
                default:return Array.Empty<RecordedLabelTarget>();
            }
        }
        public string Text=>UiLocalization.SpeechLanguage=="zh"?Chinese:English;
        public bool Contains(long time)=>(!Start.HasValue||time>=Start.Value)&&(!End.HasValue||time<=End.Value);
        public static bool TrySourceLocalAnchor(Transform sourceFrame,Transform workspace,Matrix4x4 basis,Vector3 recordingCenter,Vector3 sourceRoot,out Vector3 local){
            // Compose authored local TRS only. Inverting the presented workspace
            // becomes singular at valid subnormal scales and during collapse.
            local=default;if(sourceFrame==null||workspace==null)return false;
            var sourceToWorkspace=Matrix4x4.identity;var current=sourceFrame;
            while(current!=null&&current!=workspace){sourceToWorkspace=Matrix4x4.TRS(current.localPosition,current.localRotation,current.localScale)*sourceToWorkspace;current=current.parent;}
            if(current!=workspace)return false;
            local=sourceToWorkspace.MultiplyPoint3x4(basis.MultiplyVector(sourceRoot-recordingCenter));
            return FinitePoint(local);
        }
        public static bool FinitePoint(Vector3 point)=>float.IsFinite(point.x)&&float.IsFinite(point.y)&&float.IsFinite(point.z);
        public static bool TryAnchor(bool origin,JToken transform,Matrix4x4 scene,Func<Bounds?> worldBounds,out Vector3 point){
            point=default;
            if(origin){
                if(!TryOrigin(transform,out var local))return false;
                point=scene.MultiplyPoint3x4(local);
            }else{
                var bounds=worldBounds();if(!bounds.HasValue)return false;point=bounds.Value.center;
            }
            return FinitePoint(point);
        }
        public static bool TryOrigin(JToken token,out Vector3 origin){
            origin=default;if(!(token is JArray values)||values.Count!=12)return false;
            for(int i=0;i<12;i++){if(values[i].Type!=JTokenType.Float&&values[i].Type!=JTokenType.Integer)return false;double value=values[i].Value<double>();if(double.IsNaN(value)||double.IsInfinity(value)||Math.Abs(value)>float.MaxValue)return false;}
            origin=new Vector3(values[9].Value<float>(),values[10].Value<float>(),values[11].Value<float>());return true;
        }
    }
    /// <summary>Load only the active catalogue's independently source-, manifest- and store-bound original poses.</summary>
    internal static class RecordedSourceAnchors
    {
        const int MaximumResourceBytes=1024*1024;
        static bool IsSha(string value)=>value!=null&&value.Length==64&&value.All(c=>c>='0'&&c<='9'||c>='a'&&c<='f');
        internal static SourcePoseAnchorTrack Load(byte[] catalogueBytes,string exampleId,string sourceSha,string manifestSha,string storeId,Func<string,byte[]> loadResource){
            if(catalogueBytes==null||catalogueBytes.Length>MaximumResourceBytes||string.IsNullOrEmpty(exampleId)||exampleId.Length>64||exampleId.Any(c=>!(c>='a'&&c<='z'||c>='0'&&c<='9'||c=='-'))||!IsSha(sourceSha)||!IsSha(manifestSha)||string.IsNullOrEmpty(storeId))throw new InvalidDataException("Active recording anchor identity missing");
            var catalogue=JObject.Parse(System.Text.Encoding.UTF8.GetString(catalogueBytes));
            if((int?)catalogue["schema"]!=1||!(catalogue["recordings"] is JArray rows)||rows.Count>16)throw new InvalidDataException("Recording anchor catalogue format differs");
            var matches=rows.OfType<JObject>().Where(row=>(string)row["id"]==exampleId).ToArray();
            if(matches.Length!=1)throw new InvalidDataException("Active recording catalogue identity is not unique");
            var active=matches[0];string resource=(string)active["source_anchor_resource"],expectedSha=(string)active["source_anchor_sha256"];
            if((string)active["source_sha256"]!=sourceSha||(string)active["manifest_sha256"]!=manifestSha||resource!="RerunXR/Examples/"+exampleId+"-anchors"||!IsSha(expectedSha))throw new InvalidDataException("Active recording anchor descriptor differs");
            var bytes=loadResource(resource);
            if(bytes==null||bytes.Length>MaximumResourceBytes)throw new InvalidDataException("Original recording anchors missing or oversized");
            using(var hash=SHA256.Create()){string sha=BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();if(sha!=expectedSha)throw new InvalidDataException("Recording anchor content hash differs");}
            return new SourcePoseAnchorTrack(JObject.Parse(System.Text.Encoding.UTF8.GetString(bytes)),sourceSha,manifestSha,storeId);
        }
    }
    public sealed partial class WorkspacePresenter
    {
        string labelManifestIdentity,labelSourceIdentity;
        string subjectPinIdentity;
        internal void ResetRecordedSubjectPinInitialization()=>subjectPinIdentity=null;
        public bool SubjectPinEnabled=>motion?.SpatialPresentation?.SubjectPinned==true;
        public bool SubjectPinControlAvailable=>Ready&&motion?.SpatialPresentation?.Initialized==true&&TryRecordedSubjectLocalAnchor(out _);
        public bool ToggleSubjectPin(){
            var spatial=motion?.SpatialPresentation;if(spatial?.Initialized!=true||!TryRecordedSubjectLocalAnchor(out var local))return false;
            bool requested=!spatial.SubjectPinned;spatial.SetSubjectAnchor(local,requested);return spatial.SubjectPinned==requested;
        }
        internal bool TryRecordedSubjectLocalAnchor(out Vector3 local){
            local=default;var profile=ActivePresentationProfile;
            if(profile?.PinAvailable!=true||string.IsNullOrEmpty(profile.SubjectAnchorPath))return false;
            var anchor=RecordedLabels.FirstOrDefault(label=>label.Path==profile.SubjectAnchorPath)??new RecordedLabelTarget(profile.SubjectAnchorPath,"","",true);
            if(!TryRecordedOriginSource(anchor,false,out var sourcePoint,out var sourceView))return false;
            var basis=points.SpatialViews?.FitBasisFor(sourceView)??points.wireToUnity;
            return RecordedLabelTarget.TrySourceLocalAnchor(points.transform,motion.transform,basis,points.recordingCenter,sourcePoint,out local);
        }
        internal void UpdateRecordedSubjectPin(){
            var spatial=motion?.SpatialPresentation;
            if(spatial?.Initialized!=true||!TryRecordedSubjectLocalAnchor(out var local))return;
            string identity=LocalPackageIdentity+"|"+Session.SourceGeneration;
            bool first=subjectPinIdentity!=identity;
            spatial.SetSubjectAnchor(local,first?ActivePresentationProfile.DefaultPin:spatial.SubjectPinned);
            subjectPinIdentity=identity;
        }
        string RecordedSourceIdentity {
            get {if(labelManifestIdentity!=LocalPackageIdentity){labelManifestIdentity=LocalPackageIdentity;labelSourceIdentity=(string)localPackageStore?.Manifest.Metadata["source_sha256"];}return labelSourceIdentity;}
        }
        public IReadOnlyList<RecordedLabelTarget> RecordedLabels {
            get {
                if(ActivePresentationProfile?.PermanentLabel==false)return Array.Empty<RecordedLabelTarget>();
                return RecordedSourceIdentity==RecordedLabelTarget.HoCapSource?HoCapLabelTargets():RecordedLabelTarget.ForSource(RecordedSourceIdentity);
            }
        }
        IReadOnlyList<RecordedLabelTarget> HoCapLabelTargets(){
            const string prefix="/world/workbench/annotations/objects/";
            var result=new List<RecordedLabelTarget>(RecordedLabelTarget.ForSource(RecordedLabelTarget.HoCapSource));
            string selected=SelectedEntity.HasValue?(string)Session?.Scene.Representations.FirstOrDefault(entity=>entity.entity_idx==SelectedEntity.Value.EntityIndex)?.Parameters["entity_path"]:null;
            var ids=new[]{"G18_1","G18_2","G18_3","G18_4"}.OrderBy(id=>selected!=null&&(selected==prefix+id||selected.StartsWith(prefix+id+"/",StringComparison.Ordinal))?0:1);
            foreach(var id in ids){var target=new RecordedLabelTarget(prefix+id+"/identity","Object "+id,"物体 "+id,true,0,790);if(TryRecordedLabelAnchor(target,out _,out _)){result.Add(target);break;}}
            return result;
        }
        SourcePoseAnchorTrack recordedPoseAnchors;string recordedAnchorIdentity;bool recordedAnchorAttempted;
        bool TryRecordedEgoSourcePose(out Vector3 center){
            center=default;
            string identity=LocalPackageIdentity+"|"+RecordedSourceIdentity+"|"+localPackageStore.Manifest.StoreId+"|"+ActiveExampleId+"|"+Session.SourceGeneration;
            if(recordedAnchorIdentity!=identity){recordedAnchorIdentity=identity;recordedAnchorAttempted=false;recordedPoseAnchors=null;}
            if(!recordedAnchorAttempted){
                recordedAnchorAttempted=true;
                try{
                    var catalogue=Resources.Load<TextAsset>("RerunXR/Examples/index");
                    recordedPoseAnchors=RecordedSourceAnchors.Load(catalogue?.bytes,ActiveExampleId,RecordedSourceIdentity,LocalPackageIdentity,localPackageStore.Manifest.StoreId,resource=>Resources.Load<TextAsset>(resource)?.bytes);
                }catch(Exception error)when(error is InvalidDataException||error is ArgumentException||error is Newtonsoft.Json.JsonException||error is InvalidCastException||error is FormatException||error is OverflowException){Debug.LogWarning("Recording vehicle label unavailable: "+error.Message);}
            }
            if(recordedPoseAnchors==null||Session.Scene.Timeline!=recordedPoseAnchors.Timeline)return false;
            float[] pose;
            bool smooth=Session.Timeline.Current.mode=="playing"&&!Session.LocalBuffering&&!Session.LocalSuspended;
            bool available=smooth?recordedPoseAnchors.TryInterpolatedAt(Session.Timeline.Current.t,out pose):recordedPoseAnchors.TryAt(Session.Scene.Cursor.Value,out pose);
            if(!available)return false;
            center=new Vector3(pose[0],pose[1],pose[2]);return RecordedLabelTarget.FinitePoint(center);
        }
        bool RecordedAnchorReady(RecordedLabelTarget target){
            // Refresh the source binding independently of permanent-label policy.
            var source=RecordedSourceIdentity;
            return Session!=null&&Ready&&localPackageStore!=null&&LocalPackageIdentity==labelManifestIdentity&&Session.Scene.Cursor.HasValue&&target.Contains(Session.Scene.Cursor.Value);
        }
        bool RecordedAnchorVisible(SceneEntity entity)=>points.Allows(entity.view_id)&&WorkspacePanels?.SourceVisible(entity.entity_idx)!=false&&(WorkspacePanels==null||WorkspacePanels.VisibleViews.Contains(entity.view_id));
        bool TryRecordedOriginSource(RecordedLabelTarget target,bool requireVisible,out Vector3 sourcePoint,out uint sourceView){
            sourcePoint=default;sourceView=0;if(!RecordedAnchorReady(target))return false;
            bool ego=target.Path=="/world/ego";
            if(ego&&!TryRecordedEgoSourcePose(out sourcePoint))return false;
            foreach(var entity in Session.Scene.Representations){
                string path=(string)entity.Parameters["entity_path"];
                if(ego?(path!="/world/lidar/static"&&path!="/world/lidar/moving"):path!=target.Path)continue;
                if(requireVisible&&!RecordedAnchorVisible(entity))continue;
                if(!ego){var matrix=points.Motion.Placement(entity,RoboticsMeshRenderer.Matrix(PoseDrawParameters.Read(entity.Parameters,entity.resource_blob_ids).RootFromGeometry));sourcePoint=matrix.MultiplyPoint3x4(Vector3.zero);if(!RecordedLabelTarget.FinitePoint(sourcePoint))continue;}
                // The original ego pose is in /world. A canonical LiDAR view supplies
                // that source/view basis, independently of generic renderer bounds.
                sourceView=entity.view_id;return true;
            }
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
        public JObject RecordedSubjectDiagnostics {
            get {
                if(Session==null)return new JObject{["session_available"]=false};
                var targets=RecordedLabels;bool localAvailable=TryRecordedSubjectLocalAnchor(out var local);
                return new JObject{["pin_local_anchor_available"]=localAvailable,["pin_local_anchor"]=localAvailable?new JArray(local.x,local.y,local.z):null,["subject_pinned"]=motion?.SpatialPresentation?.SubjectPinned,["source_sha256"]=RecordedSourceIdentity,["manifest"]=LocalPackageIdentity,["cached_manifest"]=labelManifestIdentity,["cursor"]=Session?.Scene.Cursor,
                    ["targets"]=new JArray(targets.Select(target=>new JObject{["path"]=target.Path,["origin"]=target.Origin,["in_lifetime"]=Session?.Scene.Cursor is long cursor&&target.Contains(cursor),
                        ["representations"]=new JArray(Session.Scene.Representations.Where(entity=>(string)entity.Parameters["entity_path"]==target.Path).Select(entity=>new JObject{
                            ["view"]=entity.view_id,["kind"]=entity.kind,["allows"]=points?.Allows(entity.view_id),["source_visible"]=WorkspacePanels?.SourceVisible(entity.entity_idx),["view_visible"]=WorkspacePanels?.VisibleViews.Contains(entity.view_id),["root_from_geometry"]=entity.Parameters["root_from_geometry"]?.DeepClone(),["has_bounds"]=TryAssistantSourceBounds(entity.entity_idx,entity.view_id,out _) }))}))};
            }
        }
        internal bool TryRecordedLabelSourcePoint(RecordedLabelTarget target,out Vector3 sourcePoint,out uint sourceView){
            sourcePoint=default;sourceView=0;if(!RecordedAnchorReady(target))return false;
            if(target.Origin)return TryRecordedOriginSource(target,true,out sourcePoint,out sourceView);
            foreach(var entity in Session.Scene.Representations){
                if((string)entity.Parameters["entity_path"]!=target.Path||!RecordedAnchorVisible(entity)||!TryGetSourceBounds(entity.entity_idx,out var bounds))continue;
                sourcePoint=bounds.center;sourceView=entity.view_id;return RecordedLabelTarget.FinitePoint(sourcePoint);
            }
            return false;
        }
        internal bool TryRecordedLabelAnchor(RecordedLabelTarget target,out Vector3 center,out uint sourceView){
            center=default;
            if(!TryRecordedLabelSourcePoint(target,out var sourcePoint,out sourceView))return false;
            center=points.SceneMatrixFor(sourceView).MultiplyPoint3x4(sourcePoint);return RecordedLabelTarget.FinitePoint(center);
        }
    }
}
