using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;

namespace RerunXR.Presentation.Editor
{
    /// <summary>Frame-driven interaction acceptance against the unchanged authentic Go2 session.</summary>
    public static class Go2InteractionVerification
    {
        static int stage;
        static DateTime deadline;
        static long cursor,revision;
        static uint cameraView,mapSource;
        static PresentationKey cameraKey;
        static ulong cameraBlob,seriesBlob;
        static ulong[] mapBlobs;
        static ImagePanelRenderer.Resource cameraResource;
        static int tiles;
        static SeriesPanelRenderer plot;
        static long originalStart,originalEnd,start,end;
        static Task request;
        static Vector3 center,position;
        static float scale,yaw;
        static void Require(bool condition,string reason){if(!condition)throw new InvalidOperationException("Go2 interaction: "+reason);}
        static void Next(){stage++;deadline=DateTime.UtcNow.AddSeconds(30);}
        public static bool Advance(WorkspacePresenter p)
        {
            if(stage==10)return true;
            if(stage==0) {
                deadline=DateTime.UtcNow.AddSeconds(30);
                var panel=p.Session.Scene.Representations.Single(e=>e.kind=="image"&&e.view_id!=0&&(string)e.Parameters["entity_path"]=="/world/color_image");
                cameraKey=panel.Key;cameraView=panel.view_id;cameraBlob=panel.blob_ids.Single();cameraResource=p.images.Get(cameraBlob);
                Require(cameraResource!=null,"camera resource not ready before interaction");
                cursor=p.Session.Timeline.Current.t;revision=p.Session.SceneRevision;
                center=p.points.recordingCenter;scale=p.motion.targetScale;position=p.motion.targetPosition;yaw=p.motion.targetYaw;
                p.WorkspacePanels.SetViewVisible(cameraView,false);Next();return false;
            }
            if(DateTime.UtcNow>deadline)throw new TimeoutException("Go2 interaction stage "+stage+" timed out; status="+p.Status);
            Require(p.Session.Timeline.Current.t==cursor,"interaction changed the replay cursor");
            if(request!=null){if(!request.IsCompleted)return false;request.GetAwaiter().GetResult();request=null;}
            switch(stage) {
                case 1:
                    // Subscription acknowledgements and snapshots arrive separately. An older queued
                    // scene may advance SceneRevision before the hide snapshot arrives.
                    if(p.Session.SubscribedViews.Contains(cameraView)||p.Session.SceneRevision<=revision||p.Loading||p.images.Revision!=p.Session.SceneRevision||p.Session.Scene.Representations.Any(e=>e.kind=="image"&&e.Key.Equals(cameraKey)))return false;
                    Require(!p.images.PanelVisible(cameraKey),"hidden camera panel still visible");
                    Require(p.Session.Blobs.Get(cameraBlob)!=null&&ReferenceEquals(p.images.Get(cameraBlob),cameraResource),"hidden camera lost shared immutable texture/cache");
                    revision=p.Session.SceneRevision;p.WorkspacePanels.SetViewVisible(cameraView,true);Next();return false;
                case 2:
                    if(!p.Session.SubscribedViews.Contains(cameraView)||p.Session.SceneRevision<=revision||p.Loading||p.images.Revision!=p.Session.SceneRevision||!p.Session.Scene.Representations.Any(e=>e.kind=="image"&&e.Key.Equals(cameraKey))||!p.images.PanelVisible(cameraKey))return false;
                    var reopened=p.Session.Scene.Representations.Single(e=>e.kind=="image"&&e.Key.Equals(cameraKey));
                    Require(reopened.blob_ids.Single()==cameraBlob&&ReferenceEquals(p.images.Get(cameraBlob),cameraResource),"camera reopen allocated a different unchanged texture");
                    var map=p.Session.Scene.Representations.Single(e=>e.kind=="points"&&(string)e.Parameters["entity_path"]=="/world/global_map");
                    mapSource=map.entity_idx;mapBlobs=map.blob_ids.Distinct().ToArray();tiles=p.points.Residency.Count;
                    Require(mapBlobs.Length>0&&tiles>=mapBlobs.Length,"recorded map tile set unavailable");
                    p.WorkspacePanels.SetSourceVisible(mapSource,false);Next();return false;
                case 3:
                    if(p.Loading||p.points.Residency.Count>=tiles)return false;
                    Require(p.points.Residency.Count==tiles-mapBlobs.Length,"source hide removed the wrong GPU tile count");
                    Require(mapBlobs.All(id=>p.Session.Blobs.Get(id)!=null),"source hide discarded immutable map bytes");
                    p.WorkspacePanels.SetSourceVisible(mapSource,true);Next();return false;
                case 4:
                    if(p.Loading||p.points.Residency.Count!=tiles)return false;
                    Require(mapBlobs.All(id=>p.Session.Blobs.Get(id)!=null),"map reopen lost content identities");
                    p.WorkspacePanels.SetFilter("/world/color_image");
                    Require(p.WorkspacePanels.RecycledRowCount==18&&p.WorkspacePanels.VisibleRowCount==1,"entity filter or bounded row recycling failed");
                    p.WorkspacePanels.SetFilter("path_that_does_not_exist");Require(p.WorkspacePanels.VisibleRowCount==0,"empty entity filter retained stale rows");p.WorkspacePanels.SetFilter("");
                    Require(p.WorkspacePanels.VisibleRowCount>0&&p.WorkspacePanels.VisibleRowCount<=18,"clearing filter lost bounded entity rows");
                    plot=p.PlotPanels.First();originalStart=plot.Window.Start;originalEnd=plot.Window.End;
                    var window=new PlotWindow(originalStart,originalEnd);window.Zoom(.5);window.Pan(.1);start=window.Start;end=window.End;
                    Require(start>originalStart&&end<originalEnd,"plot pan/zoom did not change visible recording window");
                    seriesBlob=p.Session.Scene.Representations.Single(e=>e.kind=="series"&&e.view_id==plot.ViewId).blob_ids.Single();
                    revision=p.Session.SceneRevision;plot.SetWindow(start,end);
                    request=p.Session.SendAsync(new {type="plot_window_request",view_id=plot.ViewId,start,end,pixels=128},CancellationToken.None);Next();return false;
                case 5:
                    if(p.Session.SceneRevision<=revision||p.Loading)return false;
                    var representation=p.Session.Scene.Representations.Single(e=>e.kind=="series"&&e.view_id==plot.ViewId);
                    if(representation.Parameters["window"] is not JArray deliveredWindow||deliveredWindow[0].Value<long>()!=start||deliveredWindow[1].Value<long>()!=end)return false;
                    var payload=p.Session.Blobs.Get(representation.blob_ids.Single());if(payload==null)return false;
                    var data=new SeriesTile(payload);
                    Require(data.ViewId==plot.ViewId&&data.Series.Length>0&&data.Series.Any(s=>s.Times.Length>0),"real plot window contains no recorded buckets");
                    foreach(var s in data.Series) {
                        var richChannels=representation.Parameters["channels"] as JArray;
                        var channel=richChannels?.FirstOrDefault(c=>(uint)c["series_idx"]==s.SeriesIndex);
                        // Pinned rich aggregation anchors buckets to the timeline,
                        // so a clipped window may intersect one extra edge bucket.
                        // MinMax retains both extrema at the same bucket timestamp.
                        int maxBuckets=channel==null?128:129;
                        int representatives=(int?)channel?["style"]?["aggregation"]==5?2:1;
                        Require(s.Times.Distinct().Count()<=maxBuckets&&s.Times.Length<=maxBuckets*representatives,"plot reduction exceeded requested pixel buckets");
                        Require(s.Times.All(t=>t>=start&&t<=end),"plot window delivered out-of-window timestamps");
                        Require(s.Min.Length==s.Times.Length&&s.Max.Length==s.Times.Length,"plot envelope cardinality changed");
                    }
                    Require(representation.blob_ids.Single()!=seriesBlob&&plot.TraceVertexCount>0,"pan/zoom did not update the real plotted data");
                    revision=p.Session.SceneRevision;plot.SetWindow(originalStart,originalEnd);
                    request=p.Session.SendAsync(new {type="plot_window_request",view_id=plot.ViewId,start=originalStart,end=originalEnd,pixels=640},CancellationToken.None);Next();return false;
                case 6:
                    if(p.Session.SceneRevision<=revision||p.Loading)return false;
                    var restored=p.Session.Scene.Representations.Single(e=>e.kind=="series"&&e.view_id==plot.ViewId);
                    if(restored.Parameters["window"] is not JArray restoredWindow||restoredWindow[0].Value<long>()!=originalStart||restoredWindow[1].Value<long>()!=originalEnd)return false;
                    Require(restored.blob_ids.Single()==seriesBlob,"restoring plot window changed recorded data identity");
                    var corners=p.images.PanelWorldCorners(cameraKey);Require(corners.Length==4,"camera focus panel missing");
                    var target=(corners[0]+corners[2])*.5f;
                    p.images.Pointer(new Ray(p.view.transform.position,(target-p.view.transform.position).normalized),true,true);
                    Require(p.images.Captured,"camera panel pointer did not capture");p.images.Release();
                    Next();return false;
                case 7:
                    Require(Vector3.Distance(p.points.recordingCenter,center)>.0001f,"camera panel focus did not change recording center");
                    var expected=new Bounds();bool first=true;
                    void Include(Vector3 point){if(first){expected=new Bounds(point,Vector3.zero);first=false;}else expected.Encapsulate(point);}
                    foreach(var entity in p.Session.Scene.Representations.Where(e=>e.entity_idx==cameraKey.EntityIndex)) {
                        if(entity.Parameters["image_plane"] is JArray plane)foreach(var c in plane.OfType<JArray>())Include(new Vector3(c[0].Value<float>(),c[1].Value<float>(),c[2].Value<float>()));
                        foreach(var id in entity.blob_ids){var bytes=p.Session.Blobs.Get(id);if(bytes==null||BinaryHeader.Read(bytes).FourCC!="LINE")continue;var line=new LineTile(bytes);
                            // LINE bounds are local to retained geometry; compute world bounds independently.
                            var m=(entity.Parameters["root_from_geometry"] as JArray)?.Values<float>().ToArray();
                            Vector3 World(float x,float y,float z)=>m==null?new Vector3(x,y,z):new Vector3(m[0]*x+m[3]*y+m[6]*z+m[9],m[1]*x+m[4]*y+m[7]*z+m[10],m[2]*x+m[5]*y+m[8]*z+m[11]);
                            float Scale(int col)=>m==null?1:Mathf.Sqrt(m[col]*m[col]+m[col+1]*m[col+1]+m[col+2]*m[col+2]);
                            float radiusScale=(float?)entity.Parameters["radius_scale"]??((string)entity.Parameters["role"]=="pinhole_frustum"?1:(float)System.Math.Pow((double)Scale(0)*Scale(3)*Scale(6),1d/3));
                            var padding=Vector3.one*(line.MaxWorldRadius*radiusScale);
                            for(int corner=0;corner<8;corner++){
                                var point=World((corner&1)==0?line.Min[0]:line.Max[0],(corner&2)==0?line.Min[1]:line.Max[1],(corner&4)==0?line.Min[2]:line.Max[2]);
                                Include(point-padding);Include(point+padding);
                            }}
                    }
                    Require(!first&&Vector3.Distance(expected.center,p.points.recordingCenter)<1e-4f,"camera panel focus did not match calibrated camera/frustum bounds");
                    p.FitScene();
                    Next();return false;
                case 8:
                    if(p.Loading||p.motion.Opacity<.999f)return false;
                    Require(p.WorkspacePanels.SourceVisible(mapSource)&&p.WorkspacePanels.VisibleViews.Contains(cameraView)&&p.images.PanelVisible(cameraKey),"interaction restoration left replay hidden");
                    Next();return false;
                case 9:
                    Debug.Log("RERUN_XR_GO2_INTERACTIONS_PASS: camera hide/reopen sharing, map source GPU visibility/cache, bounded filtering, real plot pan/zoom buckets, camera panel pointer focus, original cursor preserved");Next();return true;
            }
            return false;
        }
    }
}
