using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RerunXR.Client.Packages;
using UnityEngine;
using UnityEngine.Networking;

namespace RerunXR.Presentation
{
    /// <summary>Unity HTTP adapter: all bodies go directly to bounded disk staging; no payload buffering.</summary>
    public sealed class RecordingDownload : MonoBehaviour
    {
        SynchronizationContext owner;
        CancellationTokenSource lifetime;
        readonly Dictionary<UnityWebRequest,TaskCompletionSource<bool>> active=new Dictionary<UnityWebRequest,TaskCompletionSource<bool>>();
        void Awake() { owner=SynchronizationContext.Current; lifetime=new CancellationTokenSource(); }
        public Task<InstalledRecording> InstallAsync(RecordingLibrary library, Uri immutablePrefix,
            string manifestIdentity, CancellationToken cancellation, IProgress<float> progress=null)
            =>InstallCoreAsync(library,immutablePrefix,manifestIdentity,cancellation,progress,null);
        public Task<InstalledRecording> InstallAsync(RecordingLibrary library,RecordingCatalogueEntry entry,CancellationToken cancellation,IProgress<float> progress=null)
            =>InstallCoreAsync(library,entry.PackageDirectory,entry.Identity,cancellation,progress,entry);
        public async Task<RecordingCatalogue> LoadCatalogueAsync(Uri uri,CancellationToken cancellation)
        {
            if(owner==null)throw new InvalidOperationException("Downloader must be initialized on the Unity thread");
            uri=RecordingCatalogue.DownloadUri(uri.AbsoluteUri);
            using var linked=CancellationTokenSource.CreateLinkedTokenSource(cancellation,lifetime.Token);
            string path=Path.Combine(Application.temporaryCachePath,"recording-catalogue-"+Guid.NewGuid().ToString("N")+".json");
            try {await FetchOnOwner(uri,path,RecordingCatalogue.MaximumBytes,linked.Token);return await Task.Run(()=>new RecordingCatalogue(File.ReadAllBytes(path)),linked.Token);}
            finally {if(File.Exists(path))File.Delete(path);}
        }
        async Task<InstalledRecording> InstallCoreAsync(RecordingLibrary library,Uri immutablePrefix,string manifestIdentity,CancellationToken cancellation,IProgress<float> progress,RecordingCatalogueEntry entry)
        {
            if(owner==null)throw new InvalidOperationException("Downloader must be initialized on the Unity thread");
            if(immutablePrefix==null||!immutablePrefix.IsAbsoluteUri||
                !(immutablePrefix.Scheme=="https"||immutablePrefix.Scheme=="http"&&immutablePrefix.IsLoopback)||
                immutablePrefix.Query.Length!=0||immutablePrefix.Fragment.Length!=0||immutablePrefix.UserInfo.Length!=0||!immutablePrefix.AbsolutePath.EndsWith("/",StringComparison.Ordinal))
                throw new ArgumentException("Use an immutable HTTPS package directory URL");
            using var linked=CancellationTokenSource.CreateLinkedTokenSource(cancellation,lifetime.Token);
            // The manifest has a separate bounded temporary file; the library owns resumable payload files.
            string temporary=Path.Combine(Application.temporaryCachePath,"recording-manifest-"+Guid.NewGuid().ToString("N")+".json");
            try
            {
                await FetchOnOwner(new Uri(immutablePrefix,"manifest.json"),temporary,PackageManifest.MaximumJsonBytes,linked.Token);
                byte[] manifest=await Task.Run(()=>File.ReadAllBytes(temporary),linked.Token);
                entry?.ValidateManifest(manifest);
                return await library.InstallAsync(manifest,manifestIdentity,(file,path,token)=>
                    FetchOnOwner(new Uri(immutablePrefix,string.Join("/",file.Path.Split('/').Select(Uri.EscapeDataString))),path,file.Length,token),linked.Token,progress);
            }
            finally { if(File.Exists(temporary))File.Delete(temporary); }
        }
        Task FetchOnOwner(Uri uri,string path,long maximumBytes,CancellationToken cancellation)
        {
            var completion=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            owner.Post(_=>{
                if(this==null||!isActiveAndEnabled){completion.TrySetCanceled();return;}
                try { StartCoroutine(Fetch(uri,path,maximumBytes,cancellation,completion)); }
                catch(Exception error){completion.TrySetException(error);}
            },null);
            return completion.Task;
        }
        IEnumerator Fetch(Uri uri,string path,long maximumBytes,CancellationToken cancellation,TaskCompletionSource<bool> completion)
        {
            using var request=UnityWebRequest.Get(uri);
            request.downloadHandler=new DownloadHandlerFile(path){removeFileOnAbort=true};
            request.SetRequestHeader("Accept-Encoding","identity");
            request.timeout=120;
            // Each immutable file must be served directly. Redirects could silently change the identity root.
            request.redirectLimit=0;
            active.Add(request,completion);
            try
            {
            var operation=request.SendWebRequest();
            while(!operation.isDone)
            {
                if(cancellation.IsCancellationRequested){request.Abort();completion.TrySetCanceled();yield break;}
                if(request.downloadedBytes>(ulong)maximumBytes){request.Abort();completion.TrySetException(new InvalidDataException("Recording download exceeds declared size"));yield break;}
                yield return null;
            }
            if(cancellation.IsCancellationRequested){completion.TrySetCanceled();yield break;}
            string encoding=request.GetResponseHeader("Content-Encoding");
            if(request.result!=UnityWebRequest.Result.Success||request.responseCode!=200)
                completion.TrySetException(new IOException("Recording download failed: HTTP "+request.responseCode+" "+request.error));
            else if(!string.IsNullOrEmpty(encoding)&&!string.Equals(encoding,"identity",StringComparison.OrdinalIgnoreCase))
                completion.TrySetException(new InvalidDataException("Encoded package responses are not supported"));
            else if(!File.Exists(path)||new FileInfo(path).Length>maximumBytes)
                completion.TrySetException(new InvalidDataException("Recording download exceeds declared size"));
            else completion.TrySetResult(true);
            }
            finally { active.Remove(request); if(!completion.Task.IsCompleted)completion.TrySetCanceled(); }
        }
        void OnEnable(){if(lifetime!=null&&lifetime.IsCancellationRequested){lifetime.Dispose();lifetime=new CancellationTokenSource();}}
        void OnDisable(){lifetime?.Cancel();foreach(var pair in active.ToArray()){pair.Key.Abort();pair.Value.TrySetCanceled();pair.Key.Dispose();}active.Clear();}
        void OnDestroy(){lifetime?.Cancel();lifetime?.Dispose();}
    }
}
