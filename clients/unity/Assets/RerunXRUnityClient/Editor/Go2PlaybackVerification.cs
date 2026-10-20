using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Presentation;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    public static class Go2PlaybackVerification
    {
        static int stage;
        static Task request;
        static double started, deadline;
        static long cursor, revision, playBegin;
        static readonly System.Collections.Generic.HashSet<ulong> requestedImages=new System.Collections.Generic.HashSet<ulong>();
        static int updates, completedImages, startFrame;
        static ulong previousImage;
        public static bool Advance(WorkspacePresenter p)
        {
            if(request!=null){if(!request.IsCompleted)return false;request.GetAwaiter().GetResult();request=null;}
            if(stage!=0 && Time.realtimeSinceStartupAsDouble>deadline)throw new TimeoutException("Sustained Go2 playback did not settle");
            if(stage==0){
                cursor=p.Session.Timeline.Current.t;revision=p.Session.SceneRevision;
                started=Time.realtimeSinceStartupAsDouble;deadline=started+80;startFrame=Time.frameCount;
                var activity=p.Session.Recording["image_activity"] as JArray;
                var ranges=activity.OfType<JObject>().Where(stream=>(string)stream["path"]=="/world/color_image").SelectMany(stream=>(JArray)stream["ranges"]).OfType<JArray>().Where(range=>range[1].Value<long>()-range[0].Value<long>()>=35_000_000_000L).OrderByDescending(range=>range[1].Value<long>()-range[0].Value<long>()).ToArray();
                if(ranges.Length==0)throw new InvalidOperationException("Real recording has no sufficiently long camera activity interval");
                var rangeStart=ranges[0][0].Value<long>();var duration=ranges[0][1].Value<long>()-rangeStart;
                var playStart=rangeStart+Math.Min(30_000_000_000L,(duration-30_000_000_000L)/2);
                playBegin=playStart;Debug.Log($"GO2_PLAY_REQUEST: start={playBegin} previous={cursor}");
                request=p.Session.SendAsync(new {type="time_request",timeline="log_time",t=playStart,mode="playing",speed=1},CancellationToken.None);
                stage=1;return false;
            }
            if(stage==1) {
                if(p.Session.Timeline.Current.mode!="playing" || p.Session.Timeline.Current.t<playBegin || p.Session.Timeline.Current.t>playBegin+35_000_000_000L)return false;
                started=Time.realtimeSinceStartupAsDouble;startFrame=Time.frameCount;stage=2;
                Debug.Log($"GO2_PLAY_STARTED: cursor={p.Session.Timeline.Current.t}");return false;
            }
            if(stage==2){
                if(p.Session.SceneRevision!=revision){updates++;revision=p.Session.SceneRevision;}
                if(p.Session.Blobs.Bytes>256L*1024*1024||p.images.ResidentPixels>16_777_216||p.images.StagingBytes>16L*1024*1024||p.instances.ResidentBytes>32L*1024*1024)throw new InvalidOperationException("Replay exceeded a residency or staging limit");
                var camera=p.Session.Scene.Representations.FirstOrDefault(e=>e.kind=="image"&&e.view_id==0);
                if(camera!=null){requestedImages.Add(camera.blob_ids[0]);var id=p.images.PresentedBlobId(camera.Key);if(id!=0&&id!=previousImage&&p.images.Get(id)!=null){completedImages++;previousImage=id;}}
                if(Time.realtimeSinceStartupAsDouble-started<30)return false;
                if(updates<20||completedImages<5)throw new InvalidOperationException($"Replay did not deliver sustained scene/image updates: {updates}/{completedImages}; requested images {requestedImages.Count}; cursor {p.Session.Timeline.Current.t} mode {p.Session.Timeline.Current.mode} sample {(string)camera?.Parameters["sample_time"]}; game frames {Time.frameCount-startFrame}, last image upload {p.images.LastUploadBytes} bytes/{p.images.LastApplyMilliseconds:0.###}ms, decode queue {p.images.WaitingDecodes}, finished {p.images.CompletedUploadCount}, pending bytes {p.images.PendingUploadBytes}");
                Go2ReplayVerification.Capture(p,Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"go2/active-camera-playback.png"));
                request=p.Session.SendAsync(new {type="time_request",timeline="log_time",t=cursor,mode="paused"},CancellationToken.None);stage=3;return false;
            }
            if(p.Session.Timeline.Current.t!=cursor||p.Session.Timeline.Current.mode!="paused"||p.Loading)return false;
            Debug.Log($"RERUN_XR_GO2_SUSTAINED_PASS: 30 seconds, {updates} scene revisions, {completedImages} completed camera images; bounded blob/texture/decode/instance residency");
            return true;
        }
    }
}
