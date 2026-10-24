using System.Collections;
using System.Linq;
using UnityEngine;

namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        Coroutine recordingThumbnailCapture;
        void StartRecordingThumbnailCapture(string identity)
        {
            if(recordingThumbnailCapture!=null)StopCoroutine(recordingThumbnailCapture);
            recordingThumbnailCapture=RecordingThumbnailCache.Exists(identity)?null:StartCoroutine(CaptureRecordingThumbnail(identity));
        }
        IEnumerator CaptureRecordingThumbnail(string identity)
        {
            float deadline=Time.realtimeSinceStartup+10;
            while(Time.realtimeSinceStartup<deadline)
            {
                if(LocalPackageIdentity!=identity||Session?.IsLocal!=true)yield break;
                if(Ready&&!Loading&&Session.LocalPresentationCoversCursor)
                {
                    foreach(var entity in Session.Scene.Representations.Where(e=>e.kind=="image"))
                    {
                        var resource=images?.Get(images.PresentedBlobId(entity.Key));if(resource?.Texture==null)continue;
                        RecordingThumbnailCache.Save(identity,resource.Texture);recordingThumbnailCapture=null;yield break;
                    }
                    // Geometry-only recordings still get an actual rendered preview.
                    yield return new WaitForEndOfFrame();
                    if(LocalPackageIdentity!=identity||Session?.IsLocal!=true)yield break;
                    Texture2D preview=null;
                    try{preview=ScreenCapture.CaptureScreenshotAsTexture();if(preview!=null)RecordingThumbnailCache.Save(identity,preview);}
                    finally{if(preview!=null)Destroy(preview);}
                    recordingThumbnailCapture=null;yield break;
                }
                yield return null;
            }
            recordingThumbnailCapture=null;
        }
    }
}
