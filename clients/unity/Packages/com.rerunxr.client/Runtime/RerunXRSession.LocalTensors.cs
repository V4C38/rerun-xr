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
        public Task SetTensorControlsAsync(PresentationKey key,JObject controls,CancellationToken cancellation)
            =>SetTensorControlsBatchAsync(new Dictionary<PresentationKey,JObject>{{key,controls}},cancellation);
        /// <summary>Validate and apply related local tensor controls in one coherent frame.
        /// Remote requests retain the existing per-view wire contract.</summary>
        public async Task SetTensorControlsBatchAsync(IReadOnlyDictionary<PresentationKey,JObject> controls,CancellationToken cancellation)
        {
            if(controls==null)throw new ArgumentNullException(nameof(controls));
            cancellation.ThrowIfCancellationRequested();
            if(controls.Count==0)return;
            var requests=controls.ToDictionary(pair=>pair.Key,pair=>(JObject)pair.Value.DeepClone());
            if(!IsLocal){foreach(var request in requests)await SendAsync(new{type="tensor_slice_request",view_id=request.Key.ViewId,entity_idx=request.Key.EntityIndex,controls=request.Value},cancellation);return;}
            if(localSuspended||Volatile.Read(ref disposed)!=0)throw new OperationCanceledException("Local tensor source is suspended or closed");
            long source=SourceGeneration;
            var provider=await LocalTensorProvider(cancellation);
            if(source!=SourceGeneration||!IsLocal)throw new OperationCanceledException("Original tensor source changed");
            foreach(var request in requests){
                if(!SubscribedViews.Contains(request.Key.ViewId)||!Scene.Representations.Any(e=>e.Key.Equals(request.Key)&&e.kind=="tensor_panel"))throw new InvalidOperationException("Original tensor view is not visible");
                provider.ValidateControls(request.Key,request.Value);
            }
            var previous=localTensorControlTask;localTensorControlCancellation?.Cancel();
            var lifetime=CancellationTokenSource.CreateLinkedTokenSource(cancellation,connectionLifetime.Token);
            localTensorControlCancellation=lifetime;long version=checked(++localTensorControlVersion);
            var task=RunLocalTensorControlAsync(requests,source,version,previous,lifetime);
            localTensorControlTask=task;
            try{await task;}
            finally{if(ReferenceEquals(localTensorControlTask,task))localTensorControlTask=null;}
        }
        async Task RunLocalTensorControlAsync(Dictionary<PresentationKey,JObject> controls,long source,long version,Task? previous,CancellationTokenSource lifetime)
        {
            var old=new Dictionary<PresentationKey,JObject?>();bool applied=false;
            try
            {
                if(previous!=null)try{await previous;}catch(Exception){}
                lifetime.Token.ThrowIfCancellationRequested();
                if(source!=SourceGeneration||version!=localTensorControlVersion||localSuspended)throw new OperationCanceledException(lifetime.Token);
                foreach(var request in controls){localTensorControls.TryGetValue(request.Key,out var before);old.Add(request.Key,before);localTensorControls[request.Key]=request.Value;}
                applied=true;
                await PrepareLocalAsync(Timeline.Current.timeline,Timeline.Current.t,SubscribedViews.ToArray(),lifetime.Token);
            }
            catch
            {
                // Successors await this task before applying their controls, so a
                // cancelled batch must restore every key even after supersession.
                if(applied&&source==SourceGeneration)foreach(var prior in old){if(prior.Value==null)localTensorControls.Remove(prior.Key);else localTensorControls[prior.Key]=prior.Value;}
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
