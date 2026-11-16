using System;
using System.Collections;
using System.Linq;
using System.Threading.Tasks;
using RerunXR.Client.Connectivity;
using UnityEngine;
namespace RerunXR.Presentation.Connectivity
{
    public enum CameraScanState {Stopped,RequestingPermission,Starting,Scanning,Found,Unavailable}
    /// <summary>One camera, one decode task, reused pixels/luma; no frame upload.</summary>
    public sealed class CameraQrScanner:MonoBehaviour
    {
        public const int MaximumCameraPixels=1024*1024;
        readonly QrFrameDecoder decoder=new QrFrameDecoder();
        ByteDance.PICO.CameraPack.PXR_CamTextureManager picoCamera;
        RenderTexture captureTarget;Texture2D capturePixels;
        WebCamTexture cameraTexture;Color32[] pixels;byte[] luma;Task<ConnectionTarget> pending;
        int generation,decodeGeneration;float nextCapture,started;
        public CameraScanState State{get;private set;}=CameraScanState.Stopped;
        public string Message{get;private set;}="";
        public Texture Preview=>picoCamera!=null?picoCamera.Texture:cameraTexture;
        public event Action<ConnectionTarget> Found;
        public event Action StateChanged;
        void StateTo(CameraScanState state,string message){if(State!=state)Debug.Log("XR_QR_STATE "+state);State=state;Message=message;StateChanged?.Invoke();}
        public void Begin(){Cancel();var version=generation;StateTo(CameraScanState.RequestingPermission,UiLocalization.Text("Allow camera access to scan a server code."));StartCoroutine(Open(version));}
        IEnumerator Open(int version)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if(!UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.Camera))
            {
                var completed=false;var callback=new UnityEngine.Android.PermissionCallbacks();
                callback.PermissionGranted+=_=>completed=true;callback.PermissionDenied+=_=>completed=true;
                UnityEngine.Android.Permission.RequestUserPermission(UnityEngine.Android.Permission.Camera,callback);
                var until=Time.unscaledTime+30;while(!completed&&Time.unscaledTime<until&&version==generation)yield return null;
            }
            if(!UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.Camera)){Unavailable(UiLocalization.Text("Camera access is off. Enter the computer address or PIN, or paste its connect code."));yield break;}
#else
            if(!Application.HasUserAuthorization(UserAuthorization.WebCam))yield return Application.RequestUserAuthorization(UserAuthorization.WebCam);
            if(!Application.HasUserAuthorization(UserAuthorization.WebCam)){Unavailable(UiLocalization.Text("Camera access is off. Enter the computer address or PIN, or paste its connect code."));yield break;}
#endif
            if(version!=generation)yield break;
            #if UNITY_ANDROID && !UNITY_EDITOR
            picoCamera=gameObject.AddComponent<ByteDance.PICO.CameraPack.PXR_CamTextureManager>();
            picoCamera.AutoOpen=false;
            yield return null;if(version!=generation)yield break;
            var readyUntil=Time.unscaledTime+10;
            while(version==generation&&!picoCamera.IsSupported&&Time.unscaledTime<readyUntil)yield return null;
            if(version!=generation)yield break;
            if(!picoCamera.IsSupported){var result=ByteDance.PICO.XR.PXR_CameraImage.GetAvailableCameras(out var available);Debug.Log("XR_QR_CAPABILITY "+result+" cameras="+(available?.Length??0));Unavailable("Camera could not start ("+result+"). Retry scanning or use Enter PIN.");yield break;}
            var modes=picoCamera.GetSupportedResolutions();var size=modes!=null&&modes.Length>0?modes.OrderBy(mode=>Mathf.Abs(Mathf.Log(Mathf.Max(1,mode.x)/(float)Mathf.Max(1,mode.y)))).ThenBy(mode=>Mathf.Abs(Mathf.Max(mode.x,mode.y)-1024)).First():new Vector2Int(640,640);var rates=picoCamera.GetSupportedFPS();var rate=rates!=null&&rates.Length>0?(rates.Contains(ByteDance.PICO.CameraPack.PXRCameraFPS.FPS30)?ByteDance.PICO.CameraPack.PXRCameraFPS.FPS30:rates[0]):ByteDance.PICO.CameraPack.PXRCameraFPS.FPS30;
            picoCamera.OpenCameraAsync(ByteDance.PICO.CameraPack.PXRCameraEye.Left,rate,size);
            started=Time.unscaledTime;nextCapture=started;StateTo(CameraScanState.Starting,UiLocalization.Text("Starting headset camera…"));yield break;
#else
            var devices=WebCamTexture.devices;if(devices.Length==0){Unavailable(UiLocalization.Text("No camera is available. Enter the computer address or PIN, or paste its connect code."));yield break;}
            try{cameraTexture=new WebCamTexture(devices[0].name,640,480,10);cameraTexture.Play();started=Time.unscaledTime;nextCapture=started;StateTo(CameraScanState.Starting,UiLocalization.Text("Starting camera…"));}catch(Exception){Unavailable(UiLocalization.Text("The device camera is unavailable. Enter the computer address or PIN instead."));}
#endif
        }
        public void Cancel(){generation++;StopAllCoroutines();ReleaseCamera();StateTo(CameraScanState.Stopped,"");}
        void ReleaseCamera(){if(picoCamera!=null){picoCamera.Stop();Destroy(picoCamera);picoCamera=null;}if(captureTarget!=null){captureTarget.Release();Destroy(captureTarget);captureTarget=null;}if(capturePixels!=null){Destroy(capturePixels);capturePixels=null;}var owned=cameraTexture;cameraTexture=null;if(owned!=null){try{owned.Stop();}catch(Exception){}Destroy(owned);}pixels=null;if(pending==null)luma=null;}
        void Unavailable(string reason){ReleaseCamera();StateTo(CameraScanState.Unavailable,reason);}
        void Update()
        {
            if(pending!=null&&pending.IsCompleted)
            {
                var operation=pending;pending=null;
                if(operation.IsFaulted){_ = operation.Exception;if(decodeGeneration==generation)Unavailable(UiLocalization.Text("The camera frame could not be read. Enter the computer address or PIN instead."));}
                else if(!operation.IsCanceled&&decodeGeneration==generation&&operation.Result!=null){var code=operation.Result;ReleaseCamera();StateTo(CameraScanState.Found,UiLocalization.Text("Server code found."));Found?.Invoke(code);return;}
            }
            if(picoCamera!=null&&State!=CameraScanState.RequestingPermission)
            {
                if(!picoCamera.IsPlaying){if(Time.unscaledTime-started>10)Unavailable(UiLocalization.Text("Camera startup timed out. Use the computer address or PIN."));return;}
                if(pending!=null||Time.unscaledTime<nextCapture)return;nextCapture=Time.unscaledTime+1;
                if(captureTarget==null){var source=picoCamera.Texture;float scale=Mathf.Min(1,1024f/Mathf.Max(1,source.width),1024f/Mathf.Max(1,source.height));int captureWidth=Mathf.Max(1,Mathf.RoundToInt(source.width*scale)),captureHeight=Mathf.Max(1,Mathf.RoundToInt(source.height*scale));captureTarget=new RenderTexture(captureWidth,captureHeight,0);captureTarget.Create();capturePixels=new Texture2D(captureWidth,captureHeight,TextureFormat.RGBA32,false);}
                var previous=RenderTexture.active;
                try{Graphics.Blit(picoCamera.Texture,captureTarget);RenderTexture.active=captureTarget;capturePixels.ReadPixels(new Rect(0,0,captureTarget.width,captureTarget.height),0,0);capturePixels.Apply();pixels=capturePixels.GetPixels32();PrepareFrame(pixels,captureTarget.width,captureTarget.height,0,false,ref luma,out var w,out var h);var copy=luma;decodeGeneration=generation;pending=Task.Run(()=>decoder.Decode(copy,w,h));StateTo(CameraScanState.Scanning,UiLocalization.Text("Look at the server QR code."));}
                catch(Exception){Unavailable(UiLocalization.Text("Camera capture failed. Use the computer address or PIN."));}
                finally{RenderTexture.active=previous;}
                return;
            }
            if(cameraTexture==null||State!=CameraScanState.Starting&&State!=CameraScanState.Scanning)return;
            if(cameraTexture.width<=16||cameraTexture.height<=16){if(Time.unscaledTime-started>10)Unavailable(UiLocalization.Text("The camera did not provide frames. Enter the computer address or PIN instead."));return;}
            var count=(long)cameraTexture.width*cameraTexture.height;
            if(count>MaximumCameraPixels||cameraTexture.width>1920||cameraTexture.height>1920){Unavailable(UiLocalization.Text("This camera mode is too large for scanning. Enter the computer address or PIN instead."));return;}
            if(pending!=null||Time.unscaledTime<nextCapture||!cameraTexture.didUpdateThisFrame)return;
            nextCapture=Time.unscaledTime+1;
            if(pixels==null||pixels.Length!=count)pixels=new Color32[(int)count];
            int width,height;
            try{cameraTexture.GetPixels32(pixels);PrepareFrame(pixels,cameraTexture.width,cameraTexture.height,cameraTexture.videoRotationAngle,cameraTexture.videoVerticallyMirrored,ref luma,out width,out height);}
            catch(Exception){Unavailable(UiLocalization.Text("The camera frame is unavailable. Enter the computer address or PIN, or paste its connect code."));return;}
            var bytes=luma;var read=decoder;decodeGeneration=generation;
            pending=Task.Run(()=>read.Decode(bytes,width,height));_ = pending.ContinueWith(task=>{_ = task.Exception;},System.Threading.CancellationToken.None,TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);StateTo(CameraScanState.Scanning,UiLocalization.Text("Hold the server code inside the camera view."));
        }
        /// <summary>Actual capture conversion, also exercised by the Editor pixel oracle.</summary>
        public static void PrepareFrame(Color32[] rgba,int width,int height,int rotation,bool mirrored,ref byte[] output,out int outWidth,out int outHeight)
        {
            if(width<1||height<1||(long)width*height>MaximumCameraPixels||rgba==null||rgba.Length!=(long)width*height||rotation!=0&&rotation!=90&&rotation!=180&&rotation!=270)throw new ArgumentException("Camera frame exceeds scan bounds");
            var stride=Math.Max(1,Math.Max((width+1023)/1024,(height+1023)/1024));while(((width+stride-1)/stride)*((height+stride-1)/stride)>QrFrameDecoder.MaximumPixels)stride++;
            var columns=(width+stride-1)/stride;var rows=(height+stride-1)/stride;
            outWidth=rotation==90||rotation==270?rows:columns;outHeight=rotation==90||rotation==270?columns:rows;
            var length=checked(outWidth*outHeight);if(output==null||output.Length!=length)output=new byte[length];
            for(var y=0;y<outHeight;y++)for(var x=0;x<outWidth;x++)
            {
                int u=x,v=y;
                if(rotation==90){u=y;v=rows-1-x;}else if(rotation==180){u=columns-1-x;v=rows-1-y;}else if(rotation==270){u=columns-1-y;v=x;}
                if(mirrored)v=rows-1-v;
                var sx=Math.Min(width-1,u*stride);var sy=height-1-Math.Min(height-1,v*stride);var color=rgba[sy*width+sx];
                output[y*outWidth+x]=(byte)((77*color.r+150*color.g+29*color.b+128)>>8);
            }
        }
        void OnDisable()=>Cancel();
        void OnDestroy()=>ReleaseCamera();
    }
}
