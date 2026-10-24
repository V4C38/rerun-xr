#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Packages;
using RerunXR.Client.Replay;

namespace RerunXR.Client
{
    public sealed partial class RerunXRSession
    {
        Task<LocalTensorQueryProvider>? localTensorProvider;
        readonly Dictionary<PresentationKey,JObject> localTensorControls=new Dictionary<PresentationKey,JObject>();
        CancellationTokenSource? localTensorControlCancellation;
        Task? localTensorControlTask;
        long localTensorControlVersion;
        Task<LocalTensorQueryProvider> LocalTensorProvider(CancellationToken cancellation)
            =>localTensorProvider??=LocalTensorQueryProvider.OpenAsync(localStore??throw new InvalidOperationException("Local source is unavailable"),connectionLifetime.Token);
        async Task ApplyLocalTensorFramesAsync(PreparedLocalFrame frame,uint[]? views,CancellationToken cancellation)
        {
            if(localStore?.Manifest.RequiredFeatures.Contains("tensor_rows_v1")!=true)return;
            var provider=await LocalTensorProvider(cancellation);
            var controls=localTensorControls.ToDictionary(p=>p.Key,p=>(JObject)p.Value.DeepClone());
            await provider.ApplyAsync(frame,views,controls,cancellation);
        }
        /// <summary>Shared tensor control entrypoint. Local requests rebuild one coherent
        /// candidate at the existing geometry cursor, using original packaged scalar values.</summary>
        public async Task SetTensorControlsAsync(PresentationKey key,JObject controls,CancellationToken cancellation)
        {
            if(!IsLocal){await SendAsync(new{type="tensor_slice_request",view_id=key.ViewId,entity_idx=key.EntityIndex,controls},cancellation);return;}
            cancellation.ThrowIfCancellationRequested();
            if(localSuspended||Volatile.Read(ref disposed)!=0)throw new OperationCanceledException("Local tensor source is suspended or closed");
            long source=SourceGeneration;
            var request=(JObject)controls.DeepClone();
            var provider=await LocalTensorProvider(cancellation);
            if(source!=SourceGeneration||!IsLocal)throw new OperationCanceledException("Original tensor source changed");
            if(!SubscribedViews.Contains(key.ViewId)||!Scene.Representations.Any(e=>e.Key.Equals(key)&&e.kind=="tensor_panel"))throw new InvalidOperationException("Original tensor view is not visible");
            provider.ValidateControls(key,request);
            var previous=localTensorControlTask;localTensorControlCancellation?.Cancel();
            var lifetime=CancellationTokenSource.CreateLinkedTokenSource(cancellation,connectionLifetime.Token);
            localTensorControlCancellation=lifetime;long version=checked(++localTensorControlVersion);
            var task=RunLocalTensorControlAsync(provider,key,request,source,version,previous,lifetime);
            localTensorControlTask=task;
            try{await task;}
            finally{if(ReferenceEquals(localTensorControlTask,task))localTensorControlTask=null;}
        }
        async Task RunLocalTensorControlAsync(LocalTensorQueryProvider provider,PresentationKey key,JObject controls,long source,long version,Task? previous,CancellationTokenSource lifetime)
        {
            JObject? old=null;bool applied=false;
            try
            {
                if(previous!=null)try{await previous;}catch(Exception){}
                lifetime.Token.ThrowIfCancellationRequested();
                if(source!=SourceGeneration||version!=localTensorControlVersion||localSuspended)throw new OperationCanceledException(lifetime.Token);
                localTensorControls.TryGetValue(key,out old);localTensorControls[key]=controls;applied=true;
                await PrepareLocalAsync(Timeline.Current.timeline,Timeline.Current.t,SubscribedViews.ToArray(),lifetime.Token);
            }
            catch
            {
                if(applied&&source==SourceGeneration&&version==localTensorControlVersion){if(old==null)localTensorControls.Remove(key);else localTensorControls[key]=old;}
                throw;
            }
            finally
            {
                if(ReferenceEquals(localTensorControlCancellation,lifetime))localTensorControlCancellation=null;
                lifetime.Dispose();
            }
        }
        async Task StopLocalTensorQueriesAsync()
        {
            localTensorControlCancellation?.Cancel();var task=localTensorControlTask;
            if(task!=null)try{await task;}catch(Exception){}
            var provider=localTensorProvider;if(provider!=null)try{await provider;}catch(Exception){}
        }
        void DisposeLocalTensorQueries()
        {
            localTensorControlVersion++;localTensorControlCancellation?.Cancel();localTensorControls.Clear();localTensorProvider=null;
        }
    }
}
