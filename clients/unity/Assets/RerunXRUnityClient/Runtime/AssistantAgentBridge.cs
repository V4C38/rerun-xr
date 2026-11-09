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
    /// and actual renderer receipts. No provider credential or arbitrary model coordinate enters the client.</summary>
    [DefaultExecutionOrder(1200)]
    public sealed class AssistantAgentBridge:MonoBehaviour
    {
        WorkspacePresenter owner;NarratorCoordinator narrator;AssistantCoordinator coordinator;
        AssistantServiceClient service;AssistantToolCatalog tools;AssistantModelTurnLoop model;
        readonly AssistantMemory memory=new AssistantMemory();
        readonly AssistantArtifactRegistry artifacts=new AssistantArtifactRegistry();
        readonly AssistantSeekRegistry seeks=new AssistantSeekRegistry();
        AssistantPresentationAdapter presentation;AssistantAttentionTracker attention;
        readonly Dictionary<string,AssistantBoundSource> sources=new Dictionary<string,AssistantBoundSource>(StringComparer.Ordinal);
        CancellationTokenSource sourceLifetime=new CancellationTokenSource(),turnLifetime;
        readonly CancellationTokenSource bridgeLifetime=new CancellationTokenSource();bool speechInstalling,speechInstalled;float nextSpeechInstall;
        RerunXRSession observedSession;long observedSource=-1;string recordingId;bool configuring;float nextConfiguration;
        AssistantStamp turnIdentity;long turnSerial;
        string Say(string english,string chinese)=>narrator.Language=="zh"?chinese:english;
        public bool Ready=>service!=null&&model!=null&&recordingId!=null;
        public void Initialize(WorkspacePresenter presenter)
        {
            owner=presenter;narrator=owner.AssistantNarrator;coordinator=narrator.Coordinator;
            presentation=new AssistantPresentationAdapter(owner,narrator,memory,sources,artifacts,seeks);attention=new AssistantAttentionTracker(owner,narrator,sources,presentation);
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
            service?.Dispose();service=null;model=null;tools=null;recordingId=null;sources.Clear();artifacts.Clear();seeks.Clear();presentation.Reset();attention.Reset();memory.OpenRecording(null);nextConfiguration=0;
        }
        void Update()
        {
            if(owner==null||coordinator==null)return;
#if UNITY_ANDROID && !UNITY_EDITOR
            if(!speechInstalling&&!speechInstalled&&!narrator.SpeechReady&&owner.AssistantConnectionCredentials!=null&&Time.unscaledTime>=nextSpeechInstall)InstallSpeech(owner.AssistantConnectionCredentials);
#endif
            if(owner.Session!=observedSession||(owner.Session?.SourceGeneration??-1)!=observedSource){observedSession=owner.Session;observedSource=owner.Session?.SourceGeneration??-1;ResetSource();}
            var facts=owner.AssistantCurrentRecordingFacts();
            if(facts!=null&&coordinator.State.Recording!=null&&coordinator.State.Recording.StoreId==facts.StoreId)
            {
                var known=coordinator.State.Recording;
                if(known.SourceSha256==facts.SourceSha256&&known.PlaybackSha256==facts.PlaybackSha256)
                    coordinator.TryUpdateRecordingFacts(coordinator.Stamp,new AssistantRecordingFacts(facts.StoreId,facts.Timeline,facts.Cursor,facts.SourceSha256,facts.PlaybackSha256,known.SemanticSha256,facts.PresentedRevision));
            }
            if(!Ready&&!configuring&&Time.unscaledTime>=nextConfiguration&&owner.AssistantConnectionCredentials!=null&&facts?.SourceSha256!=null&&facts.PlaybackSha256!=null&&coordinator.Phase==AssistantPhase.Idle)
                ConfigureForSource(owner.AssistantConnectionCredentials,facts);
            attention.Update(coordinator.State.Recording??facts);
        }
        async void InstallSpeech(ConnectionCredentials credentials)
        {
            speechInstalling=true;nextSpeechInstall=Time.unscaledTime+30;
            try{using var download=new AssistantServiceClient(credentials);await narrator.InstallSpeechPackAsync(download,bridgeLifetime.Token);speechInstalled=true;}
            catch(OperationCanceledException){}
            catch(Exception){narrator.ShowStatus(Say("Voice setup failed. Check your paired computer and free space.","语音设置失败。请检查配对电脑的连接和可用空间。"));}
            finally{speechInstalling=false;}
        }
        async void ConfigureForSource(ConnectionCredentials credentials,AssistantRecordingFacts facts)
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
                    sources.Clear();var original=owner.Session?.Recording?["entities"] as JArray;
                    foreach(var row in (catalog["entities"] as JArray??new JArray()).OfType<JObject>())
                    {
                        string reference=(string)row["ref"],path=(string)row["path"];
                        if(string.IsNullOrWhiteSpace(reference)||string.IsNullOrWhiteSpace(path)||row["entity_idx"]?.Type!=JTokenType.Integer||!uint.TryParse(row["entity_idx"].ToString(),NumberStyles.None,CultureInfo.InvariantCulture,out var index)||original==null||!original.Any(e=>(uint?)e["entity_idx"]==index&&(string)e["path"]==path))continue;
                        sources[reference]=new AssistantBoundSource{Entity=index,Path=path,Label=(string)row["label"]??path};
                    }
                    service=candidate;candidate=null;recordingId=id;tools=new AssistantToolCatalog();tools.RegisterDefaultQueries(service,()=>recordingId);AssistantPresentationTools.Register(tools,presentation);
                    AssistantNarrationTools.Register(tools,new AssistantNarrationAdapter(presentation,narrator));
                    tools.Register("xr_resolve_reference","Resolve an exact displayed number, color or name from the last acknowledged highlight group; if ambiguous ask a short clarification.",AssistantToolCatalog.ObjectSchema(("alias",AssistantToolCatalog.StringSchema(256))),(context,args,ct)=>
                    {var found=memory.ResolveCurrentGroup((string)args["alias"]);return Task.FromResult<JToken>(found==null?new JObject{["ambiguous_or_missing"]=true}:new JObject{["target"]=found.ToJson()});});
                    tools.Register("xr_reference_times","Get registered seek references for the frozen utterance frame and any explicit time-navigation command parsed from the original user speech. No model time argument is accepted.",AssistantToolCatalog.ObjectSchema(),(context,args,ct)=>Task.FromResult<JToken>(seeks.ReferenceTimes(context.Stamp)));
                    tools.ResultDecorator=presentation.DecorateResult;model=new AssistantModelTurnLoop(service,tools);memory.OpenRecording(binding);
                    return;
                }
            }
            catch(OperationCanceledException){}
            catch(Exception){narrator.ShowStatus(Say("Cannot reach your paired computer. Check its connection.","无法连接配对电脑。请检查连接。"));}
            finally{candidate?.Dispose();configuring=false;}
        }
        async void TranscriptReady(string transcript,AssistantStamp stamp)
        {
            if(!coordinator.IsCurrent(stamp))return;
            if(!Ready){if(!coordinator.TrySetPhase(stamp,AssistantPhase.Idle))return;narrator.ShowStatus(Say("This recording is not ready for questions yet. Prepare it on your paired computer.","这份记录暂时还不能回答问题。请先在配对电脑上准备好。"));narrator.SpeakAgentResponse(stamp,Say("This recording is not ready for questions yet.","这份记录暂时还不能回答问题。"),narrator.Language);return;}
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
                memory.RememberTurn("turn-"+checked(++turnSerial).ToString(CultureInfo.InvariantCulture),remembered,Array.Empty<string>());
                narrator.SpeakAgentResponse(current,answer,narrator.Language);
            }
            catch(OperationCanceledException)
            {
                var current=coordinator.Stamp;
                if(current.SourceGeneration==stamp.SourceGeneration&&current.IntentRevision==stamp.IntentRevision&&current.TurnId==stamp.TurnId&&!sourceLifetime.IsCancellationRequested&&coordinator.State.ModelPending){coordinator.TryFail(current,"Assistant request timed out");narrator.ShowStatus(Say("That took too long. Please try again.","等待时间过长，请重试。"));}
            }
            catch(Exception)
            {
                var current=coordinator.Stamp;
                if(current.SourceGeneration==stamp.SourceGeneration&&current.IntentRevision==stamp.IntentRevision&&current.TurnId==stamp.TurnId&&coordinator.State.ModelPending&&coordinator.State.LastError==null){coordinator.TryFail(current,"Assistant request failed");narrator.ShowStatus(Say("Check the connection to your paired computer and try again.","请检查配对电脑的连接，然后重试。"));narrator.SpeakAgentResponse(current,Say("I couldn’t complete that request. Please try again.","未能完成这个请求，请重试。"),narrator.Language);}
            }
        }
        void OnDestroy()
        {
            bridgeLifetime.Cancel();bridgeLifetime.Dispose();
            sourceLifetime.Cancel();sourceLifetime.Dispose();turnLifetime?.Cancel();turnLifetime?.Dispose();service?.Dispose();
            attention?.Dispose();
            presentation?.Dispose();
            if(narrator!=null){narrator.TranscriptReady-=TranscriptReady;narrator.CaptureReference=null;}if(coordinator!=null)coordinator.Changed-=StateChanged;
        }
    }
}
