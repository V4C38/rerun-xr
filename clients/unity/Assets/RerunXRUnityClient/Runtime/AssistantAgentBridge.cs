using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Client.Assistant;
using RerunXR.Client.Connectivity;
using UnityEngine;

namespace RerunXR.Presentation
{
    /// <summary>Owner-thread adapter from real local transcripts to authenticated models, exact bound source queries
    /// and actual renderer receipts. Private APKs may use a transiently packaged direct model credential.</summary>
    [DefaultExecutionOrder(1200)]
    public sealed class AssistantAgentBridge:MonoBehaviour
    {
        WorkspacePresenter owner;NarratorCoordinator narrator;AssistantCoordinator coordinator;
        AssistantServiceClient service;OpenAiAssistantModelClient privateModel;AssistantToolCatalog tools;AssistantModelTurnLoop model;
        AssistantLocalQueryClient localQueries;AssistantQueryRouting queries;AssistantAppActions app;
        readonly AssistantMemory memory=new AssistantMemory();
        readonly AssistantArtifactRegistry artifacts=new AssistantArtifactRegistry();
        readonly AssistantSeekRegistry seeks=new AssistantSeekRegistry();
        AssistantPresentationAdapter presentation;AssistantAttentionTracker attention;
        readonly Dictionary<string,AssistantBoundSource> sources=new Dictionary<string,AssistantBoundSource>(StringComparer.Ordinal);
        CancellationTokenSource sourceLifetime=new CancellationTokenSource(),turnLifetime;
        RerunXRSession observedSession;long observedSource=-1;string recordingId;bool configuring;float nextConfiguration;
        AssistantStamp turnIdentity;long turnSerial;JObject recordingOverview;AssistantRecordingFacts overviewBinding;
        string Say(string english,string chinese)=>narrator.Language=="zh"?chinese:english;
        public bool Ready=>model!=null;
        public bool RecordingReady=>recordingId!=null;
        public void Initialize(WorkspacePresenter presenter)
        {
            owner=presenter;narrator=owner.AssistantNarrator;coordinator=narrator.Coordinator;
#if UNITY_ANDROID && !UNITY_EDITOR
            var privateConfiguration=Resources.Load<TextAsset>("RerunXRPrivate/OpenAI");
            if(privateConfiguration!=null){try{privateModel=OpenAiAssistantModelClient.FromPrivateConfiguration(privateConfiguration.text);}catch{narrator.ShowStatus("Private assistant configuration is unavailable. Rebuild the private APK.");}}
#endif
            presentation=new AssistantPresentationAdapter(owner,narrator,memory,sources,artifacts,seeks);attention=new AssistantAttentionTracker(owner,narrator,sources,presentation);
            var registry=Resources.Load<TextAsset>("RerunXR/AssistantKnowledge/Registry");
            if(registry!=null){try{var resources=Resources.LoadAll<TextAsset>("RerunXR/AssistantKnowledge").ToDictionary(asset=>"RerunXR/AssistantKnowledge/"+asset.name,asset=>asset.bytes,StringComparer.Ordinal);localQueries=new AssistantLocalQueryClient(JObject.Parse(registry.text),(resource,ct)=>{ct.ThrowIfCancellationRequested();if(!resources.TryGetValue(resource,out var bytes))throw new System.IO.InvalidDataException("Local recording knowledge is unavailable");return Task.FromResult(bytes);});}catch{narrator.ShowStatus("Local recording knowledge is unavailable. Rebuild the example data.");}}
            queries=new AssistantQueryRouting(localQueries,()=>service);app=new AssistantAppActions(owner,narrator);ConfigureTools();
            narrator.TranscriptReady+=TranscriptReady;narrator.CaptureReference=attention.CaptureReference;
            coordinator.Changed+=StateChanged;
        }
        void StateChanged(AssistantSnapshot state)
        {
            if(turnLifetime!=null&&(state.Stamp.SourceGeneration!=turnIdentity.SourceGeneration||state.Stamp.IntentRevision!=turnIdentity.IntentRevision||state.Stamp.TurnId!=turnIdentity.TurnId||state.LastError!=null&&!state.ModelPending))turnLifetime.Cancel();
        }
        void ResetSource()
        {
            sourceLifetime.Cancel();sourceLifetime.Dispose();sourceLifetime=new CancellationTokenSource();turnLifetime?.Cancel();
            recordingId=null;recordingOverview=null;overviewBinding=null;sources.Clear();artifacts.Clear();seeks.Clear();presentation.Reset();attention.Reset();memory.OpenRecording(null);nextConfiguration=0;ConfigureTools();
        }
        void Update()
        {
            if(owner==null||coordinator==null)return;
            if(service==null&&owner.AssistantConnectionTarget!=null){service=new AssistantServiceClient(owner.AssistantConnectionTarget);ConfigureTools();}
            if(owner.Session!=observedSession||(owner.Session?.SourceGeneration??-1)!=observedSource){observedSession=owner.Session;observedSource=owner.Session?.SourceGeneration??-1;ResetSource();}
            var facts=owner.AssistantCurrentRecordingFacts();
            if(facts!=null&&coordinator.State.Recording!=null&&coordinator.State.Recording.StoreId==facts.StoreId)
            {
                var known=coordinator.State.Recording;
                if(known.SourceSha256==facts.SourceSha256&&known.PlaybackSha256==facts.PlaybackSha256&&(known.Timeline==facts.Timeline||coordinator.State.ActiveSpeech==null))
                    coordinator.TryUpdateRecordingFacts(coordinator.Stamp,new AssistantRecordingFacts(facts.StoreId,facts.Timeline,facts.Cursor,facts.SourceSha256,facts.PlaybackSha256,known.SemanticSha256,facts.PresentedRevision));
            }
            if(recordingId==null&&!configuring&&Time.unscaledTime>=nextConfiguration&&facts?.SourceSha256!=null&&facts.PlaybackSha256!=null&&coordinator.Phase==AssistantPhase.Idle&&coordinator.State.ActiveSpeech==null){
                if(localQueries!=null&&localQueries.TryResolve(facts,out var local))ConfigureLocalSource(facts,local);
                else if(owner.AssistantConnectionTarget!=null)ConfigureForSource(owner.AssistantConnectionTarget,facts);
            }
            attention.Update(coordinator.State.Recording??facts);
        }
        void ConfigureTools(){
            if(queries==null||app==null)return;
            tools=new AssistantToolCatalog();tools.RegisterDefaultQueries(queries,()=>recordingId);AssistantPresentationTools.Register(tools,presentation);
            AssistantNarrationTools.Register(tools,new AssistantNarrationAdapter(presentation,narrator));AssistantAppTools.Register(tools,app);AssistantWorkspaceTools.Register(tools,new AssistantWorkspaceActions(owner));
            tools.Register("xr_resolve_reference","Resolve a displayed number, color or name from the last acknowledged highlight group. Ask a short clarification when ambiguous.",AssistantToolCatalog.ObjectSchema(("alias",AssistantToolCatalog.StringSchema(256))),(context,args,ct)=>{var found=memory.ResolveCurrentGroup((string)args["alias"]);return Task.FromResult<JToken>(found==null?new JObject{["ambiguous_or_missing"]=true}:new JObject{["target"]=found.ToJson()});});
            tools.Register("xr_reference_times","Read registered seek references for the frozen utterance frame and original speech. Model-supplied times are not accepted.",AssistantToolCatalog.ObjectSchema(),(context,args,ct)=>Task.FromResult<JToken>(seeks.ReferenceTimes(context.Stamp)));
            tools.ResultDecorator=presentation.DecorateResult;var provider=privateModel??(IAssistantModelClient)service;model=provider==null?null:new AssistantModelTurnLoop(provider,tools,applicationFacts:ApplicationFacts);
        }
        JObject ApplicationFacts()
        {
            var facts=app.Context();
            facts["active_recording"]=new JObject{["id"]=owner.ActiveExampleId,["title"]=owner.ActiveExampleTitle,["ready"]=owner.Ready};
            // A cache never crosses source/semantic bindings; current view evidence is
            // refreshed independently from immutable recording knowledge.
            if(recordingOverview!=null&&overviewBinding!=null&&coordinator.State.Recording!=null&&overviewBinding.SameRecording(coordinator.State.Recording))
                facts["recording_overview"]=recordingOverview.DeepClone();
            facts["workspace_presentation"]=owner.AssistantWorkspaceState();
            return facts;
        }
        void BindCatalog(JObject catalog,AssistantRecordingFacts facts,string id){
            sources.Clear();var original=owner.Session?.Recording?["entities"] as JArray;
            foreach(var row in (catalog["entities"] as JArray??new JArray()).OfType<JObject>()){
                string reference=(string)row["ref"],path=(string)row["path"];
                if(string.IsNullOrWhiteSpace(reference)||string.IsNullOrWhiteSpace(path)||row["entity_idx"]?.Type!=JTokenType.Integer||!uint.TryParse(row["entity_idx"].ToString(),NumberStyles.None,CultureInfo.InvariantCulture,out var index)||original==null||!original.Any(e=>(uint?)e["entity_idx"]==index&&(string)e["path"]==path))continue;
                sources[reference]=new AssistantBoundSource{Entity=index,Path=path,Label=(string)row["label"]??path};
            }
            recordingId=id;memory.OpenRecording(facts);
        }
        async void ConfigureLocalSource(AssistantRecordingFacts facts,AssistantLocalRecording local){
            configuring=true;nextConfiguration=Time.unscaledTime+2;var cancellation=sourceLifetime.Token;
            try{
                var bound=new AssistantRecordingFacts(facts.StoreId,facts.Timeline,facts.Cursor,facts.SourceSha256,facts.PlaybackSha256,local.SemanticSha256,facts.PresentedRevision);
                if(!coordinator.TryUpdateRecordingFacts(coordinator.Stamp,bound))return;var stamp=coordinator.Stamp;
                var catalog=await localQueries.QueryAsync(stamp,local.RecordingId,"catalog",new JObject(),bound,cancellation) as JObject;
                var overview=await localQueries.QueryAsync(stamp,local.RecordingId,"overview",new JObject(),bound,cancellation) as JObject;
                if(!coordinator.IsCurrent(stamp)||catalog==null||overview==null)return;
                bound.ValidateResultBinding(overview);recordingOverview=overview;overviewBinding=bound;
                BindCatalog(catalog,bound,local.RecordingId);
            }catch(OperationCanceledException){}catch{narrator.ShowStatus(UiLocalization.Text("This recording’s local knowledge could not load. App help is still available."));}
            finally{configuring=false;}
        }
        async void ConfigureForSource(ConnectionTarget credentials,AssistantRecordingFacts facts)
        {
            configuring=true;nextConfiguration=Time.unscaledTime+5;var cancellation=sourceLifetime.Token;AssistantServiceClient candidate=null;
            try
            {
                var initial=coordinator.State.Recording;
                if(initial==null||initial.StoreId!=facts.StoreId)return;
                if(initial.SourceSha256!=facts.SourceSha256||initial.PlaybackSha256!=facts.PlaybackSha256)
                    if(!coordinator.TryUpdateRecordingFacts(coordinator.Stamp,facts))return;
                var stamp=coordinator.Stamp;candidate=new AssistantServiceClient(credentials);
                var inventory=await candidate.QueryAsync(stamp,null,"recordings",new JObject(),null,cancellation);
                if(!coordinator.IsCurrent(stamp)||inventory["recordings"] is not JArray ids)return;
                foreach(var value in ids.Take(64))
                {
                    cancellation.ThrowIfCancellationRequested();string id=value.Type==JTokenType.String?(string)value:(string)value["recording_id"];
                    if(string.IsNullOrWhiteSpace(id))continue;JObject catalog;
                    try{catalog=await candidate.QueryAsync(stamp,id,"catalog",new JObject(),facts,cancellation) as JObject;}
                    catch(System.IO.InvalidDataException){continue;}
                    if(!coordinator.IsCurrent(stamp)||catalog==null)return;
                    string semantic=(string)catalog["semantic_revision"];
                    var binding=new AssistantRecordingFacts(facts.StoreId,facts.Timeline,facts.Cursor,facts.SourceSha256,facts.PlaybackSha256,semantic,facts.PresentedRevision);
                    if(!coordinator.TryUpdateRecordingFacts(stamp,binding))return;
                    service?.Dispose();service=candidate;candidate=null;BindCatalog(catalog,binding,id);ConfigureTools();
                    return;
                }
            }
            catch(OperationCanceledException){}
            catch(Exception){narrator.ShowStatus(Say(UiLocalization.Text("Cannot reach your paired computer. Check its connection."),"无法连接配对电脑。请检查连接。"));}
            finally{candidate?.Dispose();configuring=false;}
        }
        async void TranscriptReady(string transcript,AssistantStamp stamp)
        {
            if(!coordinator.IsCurrent(stamp))return;
            if(!Ready){if(!coordinator.TrySetPhase(stamp,AssistantPhase.Idle))return;narrator.ShowStatus(Say(UiLocalization.Text("AI is unavailable. Check internet access and the private app configuration."),"AI 暂时不可用。请检查网络和私有应用配置。"));return;}
            app.BeginTurn(transcript);
            attention.ResolveWordReference(stamp);
            seeks.BeginTurn(coordinator.State,transcript,owner.Session?.ActiveTimeline);
            narrator.ShowTranscript(transcript);
            turnLifetime?.Cancel();turnLifetime?.Dispose();turnLifetime=CancellationTokenSource.CreateLinkedTokenSource(sourceLifetime.Token);turnLifetime.CancelAfter(TimeSpan.FromSeconds(90));turnIdentity=stamp;var cancellation=turnLifetime.Token;
            try
            {
                string answer=await model.RunAsync(coordinator,stamp,transcript,memory,cancellation);
                cancellation.ThrowIfCancellationRequested();var current=coordinator.Stamp;
                if(current.SourceGeneration!=stamp.SourceGeneration||current.IntentRevision!=stamp.IntentRevision||current.TurnId!=stamp.TurnId||coordinator.State.LastError!=null)return;
                string remembered="User: "+(transcript.Length>2000?transcript.Substring(0,2000):transcript)+"\nAssistant: "+(answer.Length>2000?answer.Substring(0,2000):answer);
                app.RememberTurn(transcript,answer);
                if(coordinator.State.Recording!=null)memory.RememberTurn("turn-"+checked(++turnSerial).ToString(CultureInfo.InvariantCulture),remembered,Array.Empty<string>());
                else{string summary=memory.Summary+"\n"+remembered;memory.SetSummary(summary.Length>8192?summary.Substring(summary.Length-8192):summary);}
                if(narrator.RecordModelResponse(current))narrator.SpeakAgentResponse(current,answer,narrator.Language);
            }
            catch(OperationCanceledException)
            {
                var current=coordinator.Stamp;
                if(current.SourceGeneration==stamp.SourceGeneration&&current.IntentRevision==stamp.IntentRevision&&current.TurnId==stamp.TurnId&&!sourceLifetime.IsCancellationRequested&&coordinator.State.ModelPending){coordinator.TryFail(current,"Assistant request timed out");narrator.ShowStatus(Say(UiLocalization.Text("That took too long. Please try again."),"等待时间过长，请重试。"));}
            }
            catch(AssistantProviderException failure)
            {
                var current=coordinator.Stamp;
                if(current.SourceGeneration==stamp.SourceGeneration&&current.IntentRevision==stamp.IntentRevision&&current.TurnId==stamp.TurnId&&coordinator.State.ModelPending&&coordinator.State.LastError==null){coordinator.TryFail(current,"Assistant provider request failed");narrator.ShowStatus(failure.Code=="authentication_failed"?Say("The private OpenAI key was rejected. Update the private APK.","私有 OpenAI 密钥未通过验证。请更新私有安装包。"):failure.Code=="rate_limited"?Say(UiLocalization.Text("The AI service is busy or its usage limit was reached. Please try again shortly."),"AI 服务繁忙或已达到使用限额，请稍后重试。"):Say(UiLocalization.Text("Cannot reach the AI service. Check the headset’s internet connection."),"无法连接 AI 服务。请检查头显的网络连接。"));}
            }
            catch(Exception)
            {
                var current=coordinator.Stamp;
                if(current.SourceGeneration==stamp.SourceGeneration&&current.IntentRevision==stamp.IntentRevision&&current.TurnId==stamp.TurnId&&coordinator.State.ModelPending&&coordinator.State.LastError==null){coordinator.TryFail(current,"Assistant request failed");narrator.ShowStatus(Say(UiLocalization.Text("I couldn’t complete that request. Please try again."),"未能完成这个请求，请重试。"));narrator.SpeakAgentResponse(current,Say(UiLocalization.Text("I couldn’t complete that request. Please try again."),"未能完成这个请求，请重试。"),narrator.Language);}
            }
        }
        void OnDestroy()
        {
            sourceLifetime.Cancel();sourceLifetime.Dispose();turnLifetime?.Cancel();turnLifetime?.Dispose();service?.Dispose();privateModel?.Dispose();
            attention?.Dispose();
            presentation?.Dispose();
            app?.Dispose();
            if(narrator!=null){narrator.TranscriptReady-=TranscriptReady;narrator.CaptureReference=null;}if(coordinator!=null)coordinator.Changed-=StateChanged;
        }
    }
}
