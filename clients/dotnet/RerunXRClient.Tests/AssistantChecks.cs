using System.Net;
using System.Net.Http;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Assistant;

static class AssistantChecks
{
    static int checks;
    static readonly string A=new('a',64),B=new('b',64),C=new('c',64);
    static AssistantRecordingFacts Facts(long cursor=1792330200551222001,string store="original-store")=>new(store,"log_time",cursor,A,B,C,7);
    static AssistantFocus Focus(string id="robot",string label="Robot")=>new(id,label,AssistantTargetKind.Entity,evidenceId:"e:"+id);
    static void Need(bool value,string message){checks++;if(!value)throw new Exception("Assistant: "+message);}
    static void Reject(Action action,string message){checks++;try{action();}catch(Exception e)when(e is ArgumentException||e is InvalidOperationException||e is System.IO.InvalidDataException||e is NotSupportedException){return;}throw new Exception("Assistant accepted "+message);}
    static async Task RejectAsync(Func<Task> action,string message){checks++;try{await action();}catch(Exception e)when(e is ArgumentException||e is InvalidOperationException||e is System.IO.InvalidDataException||e is OperationCanceledException||e is NotSupportedException){return;}throw new Exception("Assistant accepted "+message);}
    public static async Task Run()
    {
        checks=0;ReducerAndSpeech();UnavailableTurn();Attention();Memory();Projection();ArtifactsAndPaths();SeekReferences();await Tools();await Gateway();await OpenAiModelChecks.Run();await ModelLoop();await BehavioralFlow();await NarrationFlow();await MultiFocusNarration();await ClearLifecycle();
        Console.WriteLine("ASSISTANT_CORE_PASS assertions="+checks+" reducer=immutable fences=source-intent-turn-focus speech=actual-playback attention=locked memory=acknowledged tools=closed broker=bound provider-state=preserved");
    }
    static void ReducerAndSpeech()
    {
        var state=new AssistantSnapshot();var opened=AssistantReducer.OpenSource(state,4,Facts());
        Need(state.Stamp.IntentRevision==0&&state.Recording==null,"pure reducer mutated initial state");
        Need(opened.Recording!.Cursor==1792330200551222001,"source time precision");
        var app=new AssistantCoordinator();app.OpenSource(4,Facts());var before=app.Stamp;
        var listening=app.BeginListening();Need(app.Phase==AssistantPhase.Listening,"listening fact missing");
        Need(!app.TrySetPhase(listening,AssistantPhase.Speaking),"phase setter fabricated audio");
        Need(!app.TryTranscriptReady(before),"old transcript crossed turn");Need(app.TryTranscriptReady(listening),"valid transcript rejected");
        Need(app.TrySetFocus(listening,Focus(),out var focused),"focus failed");Need(focused.FocusRevision>listening.FocusRevision,"focus fence not advanced");
        Need(!app.TrySetFocus(listening,Focus("other"),out _),"stale model reclaimed focus");
        Need(app.TryRegisterAction(focused,"show-robot"),"action admission");
        var cue=new NarrationCue("answer-1","Here is the robot.",NarrationSource.AgentResponse,focusId:"robot",requiredActionId:"show-robot");
        Need(!app.TryStartSpeech(focused,cue),"spoke visible before presentation");
        Need(app.TryReceipt(new PresentationReceipt("show-robot",focused,PresentationStatus.Preparing)),"preparation receipt");
        Need(app.Phase==AssistantPhase.Presenting,"presentation intent mistaken for completion");
        Need(app.TryReceipt(new PresentationReceipt("show-robot",focused,PresentationStatus.Presented)),"renderer presentation receipt");
        Need(!app.TryReceipt(new PresentationReceipt("show-robot",focused,PresentationStatus.Failed,"late")),"terminal receipt reversed");
        Need(app.TryStartSpeech(focused,cue),"speech request rejected");Need(app.Phase==AssistantPhase.PreparingSpeech&&!app.State.SpeechPlaying,"synthesis claimed speaking");
        Need(!(bool)AssistantSessionFacts.Derive(app.State)["speaking"]!,"facts claimed requested audio already playing");
        Need(!app.TrySpeechPlaybackStarted(focused,"wrong-cue"),"wrong playback receipt accepted");
        Need(app.TrySpeechPlaybackStarted(focused,cue.Id)&&app.Phase==AssistantPhase.Speaking,"actual playback not reflected");
        Need(app.TrySpeechPlaybackPaused(focused,cue.Id)&&app.Phase==AssistantPhase.PreparingSpeech&&!app.State.SpeechPlaying,"segment synthesis gap claimed ongoing PCM playback");
        Need(!app.TryFinishSpeech(focused,cue.Id)&&app.TrySpeechPlaybackStarted(focused,cue.Id),"segment synthesis gap prematurely completed narration");
        Need(!app.TryStartSpeech(focused,new NarrationCue("label","Lidar",NarrationSource.HighlightLabel)),"label interrupted answer");
        Need(!app.TryStartSpeech(focused,new NarrationCue("purple","Would you like a tour?",NarrationSource.PurpleScreenLine)),"same-intent screen interrupted answer");
        var manual=app.UserInteraction(Focus("chair","Chair"));Need(app.State.ActiveSpeech==null&&app.CurrentFocus!.Id=="chair","manual focus did not preempt speech");
        Need(!app.TryFinishSpeech(focused,cue.Id),"old speech completion changed new focus");
        Need(app.TryStartSpeech(manual,new NarrationCue("new-screen","Would you like a tour?",NarrationSource.PurpleScreenLine)),"new user navigation cannot narrate purple line");
        Need(!app.TryFinishSpeech(manual,"new-screen"),"synthesis completion claimed spoken without playback");
        Need(app.TrySpeechPlaybackStarted(manual,"new-screen")&&app.TryFinishSpeech(manual,"new-screen"),"matching actual speech finish");
        Need(!app.TryStartSpeech(manual,new NarrationCue("new-screen","Would you like a tour?",NarrationSource.PurpleScreenLine)),"same screen narrated repeatedly");
        Need(!app.TrySetPhase(manual,AssistantPhase.Presenting),"phase fabricated action");
        var derived=AssistantSessionFacts.Derive(app.State);derived["focus"]!["id"]="mutated";Need(app.CurrentFocus!.Id=="chair","facts exposed mutable focus");
        var exact=app.Stamp;Need(app.TryUpdateRecordingFacts(exact,Facts(1792330200551222002))&&app.Stamp.Equals(exact),"presented cursor refresh revoked intent");
        Need(!app.TryUpdateRecordingFacts(exact,new AssistantRecordingFacts("original-store","log_time",0,A,new string('d',64),C)),"known package binding silently changed");
        app.OpenSource(4,Facts(store:"new-store"));Need(!app.IsCurrent(manual)&&app.CurrentFocus==null&&app.State.Actions.Count==0,"same generation source reopen retained references");
        for(int i=0;i<128;i++)Need(app.TryRegisterAction(app.Stamp,"pending-"+i),"bounded action slot rejected early");
        Need(!app.TryRegisterAction(app.Stamp,"overflow"),"unbounded action admission");
        Reject(()=>new AssistantRecordingFacts("s","t",0,"wrong"),"bad source hash");Reject(()=>new AssistantVector3(double.NaN,0,0),"nonfinite position");
        var noMic=new AssistantCoordinator();var micStamp=noMic.BeginListening();Need(noMic.TryFail(micStamp,"Microphone unavailable")&&noMic.Phase==AssistantPhase.Error,"microphone failure remained stuck listening");
    }
    static JObject Binding()=>new(){["source_sha256"]=A,["replay_manifest_sha256"]=B,["store_id"]="original-store"};
    static void UnavailableTurn()
    {
        var app=new AssistantCoordinator();app.OpenSource(1,Facts());var stamp=app.BeginListening();app.TryTranscriptReady(stamp);Need(app.State.ModelPending,"transcript did not establish pending model work");
        Need(app.TrySetPhase(stamp,AssistantPhase.Idle)&&app.IsCurrent(stamp)&&!app.State.ModelPending&&app.Phase==AssistantPhase.Idle,"unavailable model path retained pending work or changed intent");
        // Declining local speech must not be responsible for settling model work.
        Need(!app.TryStartSpeech(stamp,new NarrationCue("unavailable","Not ready",NarrationSource.AgentResponse,requiredActionId:"not-presented"))&&!app.State.ModelPending&&app.Phase==AssistantPhase.Idle,"rejected local error cue left unavailable turn thinking");
        app.TryFail(stamp,"Local voice unavailable");Need(!app.State.ModelPending&&app.IsCurrent(stamp)&&app.Phase==AssistantPhase.Error,"local voice failure resurrected pending model work");
    }
    static void Projection()
    {
        var rows=new JObject{["binding"]=Binding(),["semantic_revision"]=C,["time_type"]="timestamp",["rows"]=new JArray(
            new JObject{["time"]="1792330200551222001",["values"]=new JArray(3.0)},
            new JObject{["time"]="1792330200551222002",["values"]=new JArray(4.0)},
            new JObject{["time"]="1792330200551222003",["values"]=new JArray(new JObject{["nonfinite"]="nan"})},
            new JObject{["time"]="1792330200551222004",["values"]=new JArray(5.0)})};
        var plot=AssistantPlotProjection.Create(rows,Facts());
        Need(plot.Points.Select(p=>p.X).SequenceEqual(new[]{0.0,1.0,3.0}),"plot rounded absolute nanosecond clocks before origin subtraction");
        Need(plot.Points.All(p=>p.BreakBefore)&&plot.TimeOrigin==1792330200551222001,"raw measurement page invented continuity/time origin");
        Need(plot.XLabel.Contains("1792330200551222001")&&plot.XLabel.Contains("timestamp"),"plot lost exact source clock metadata");
        Need(plot.YLabel.Contains("unresolved"),"unknown measurement units fabricated");
        rows["binding"]!["store_id"]="other";Reject(()=>AssistantPlotProjection.Create(rows,Facts()),"cross-recording plot artifact");
        var path=new JObject{["binding"]=Binding(),["semantic_revision"]=C,["world_frame_available"]=false,["vertices"]=new JArray(new JObject{["xy"]=new JArray(1,2),["break_before"]=true},new JObject{["xy"]=new JArray(3,4),["break_before"]=false})};
        var sourcePlot=AssistantPlotProjection.Create(path,Facts());Need(sourcePlot.Points.Count==2&&sourcePlot.Points[0].BreakBefore&&!sourcePlot.Points[1].BreakBefore,"declared trajectory gaps changed");
        Need(sourcePlot.XLabel.Contains("Source X")&&sourcePlot.XLabel.Contains("unresolved"),"source-axis data relabeled as world coordinates");
    }
    static void Attention()
    {
        var history=new AttentionHistory();var a=Focus("hippocampus","Hippocampus");
        for(int i=0;i<4;i++)history.Observe(10+i*.08,7,Facts(100+i),a,AttentionModality.Gaze);
        history.Observe(10.3,7,Facts(104),Focus("sphere"),AttentionModality.AssistantUi);
        var locked=history.LockReference(10.4,7,Facts(105),AttentionModality.Gaze);
        Need(locked.Primary?.Id==a.Id&&locked.Recording.Cursor==103,"sphere erased preactivation gaze or lost observed frame");
        for(int i=0;i<10;i++)history.Observe(10.5+i*.08,7,Facts(200+i),Focus("brainstem"),AttentionModality.Gaze);
        Need(locked.Primary?.Id==a.Id&&locked.Recording.Cursor==103,"later saccade mutated frozen reference");
        Need(history.LockReference(11.3,8,Facts()).Candidates.Count==0,"source generation leaked attention");
        Need(history.LockReference(11.3,7,Facts(store:"other")).Candidates.Count==0,"source identity leaked attention");
        history.Clear();history.Observe(1,1,Facts(),a,AttentionModality.Gaze);history.Observe(1.06,1,Facts(),a,AttentionModality.Gaze);
        Need(history.LockReference(1.1,1,Facts()).Candidates.Count==0,"brief saccade became fixation");
        history.Observe(1.1,1,Facts(),Focus("chair"),AttentionModality.Pointing);
        Need(history.LockReference(1.1,1,Facts(),AttentionModality.Pointing).Primary?.Id=="chair","explicit pointing lost");
        history.Clear();for(int i=0;i<5;i++)history.Observe(2+i*.08,1,Facts(),a,AttentionModality.Gaze);
        for(int i=0;i<5;i++)history.Observe(2.4+i*.08,1,Facts(),Focus("other"),AttentionModality.Gaze);
        Need(history.LockReference(2.8,1,Facts(),AttentionModality.Gaze).Ambiguous,"competing gaze candidates guessed");
        Reject(()=>history.Observe(1,1,Facts(),a,AttentionModality.Gaze),"backward attention clock");
        history.Clear();for(int i=0;i<2000;i++)history.Observe(i*.02,1,Facts(),Focus("p"+i),AttentionModality.Pointing);
        Need(history.Count<=512&&history.Snapshot().All(e=>e.EndedAt>=34.98),"attention lifetime/capacity not bounded");
        history.Clear();Need(history.Count==0,"attention reset");
        for(int i=0;i<5;i++){history.Observe(5+i*.05,1,Facts(),a,AttentionModality.Gaze);history.Observe(5+i*.05,1,Facts(),Focus("pointed"),AttentionModality.Pointing);}
        Need(history.LockReference(5.2,1,Facts(),AttentionModality.Gaze).Primary?.Id==a.Id,"simultaneous pointing fragmented a genuine gaze fixation");
        var app=new AssistantCoordinator();app.OpenSource(1,Facts());
        var activation=history.LockReference(5.2,1,Facts()).WithAlignment(AttentionReferenceAlignment.ActivationLockedWithoutWordTimestamps);
        var stamp=app.BeginListening(activation);app.TryTranscriptReady(stamp);
        var word=history.LockReference(5.15,1,Facts(),AttentionModality.Gaze).WithAlignment(AttentionReferenceAlignment.RecognizedWordTimestamp);
        Need(app.TryResolveUtterance(stamp,word)&&app.State.Utterance!.Primary?.Id==a.Id,"actual deictic-word timing did not resolve immutable speech reference");
        history.Observe(6,1,Facts(),Focus("later"),AttentionModality.Pointing);
        Need(app.TryUpdateAttention(stamp,history.LockReference(6,1,Facts(),maximumAgeSeconds:.4))&&app.State.CurrentAttention!.Primary?.Id=="later"&&app.State.Utterance!.Primary?.Id==a.Id,"current attention overwrote speech referent");
        Need(history.LockReference(7,1,Facts(),maximumAgeSeconds:.4).Candidates.Count==0,"stale gaze masqueraded as current attention");
        app.UserInteraction();Need(!app.TryResolveUtterance(stamp,word),"old transcript timing crossed user intent");
        history.Clear();for(int i=0;i<8;i++)history.Observe(10+i*.05,1,Facts(100+i),a,AttentionModality.Gaze);
        Need(history.LockReference(10.15,1,Facts(),AttentionModality.Gaze).Recording.Cursor==103,"recognition completion cursor replaced original spoken-word frame");
        history.Clear();for(int i=0;i<5;i++)history.ObserveCandidates(20+i*.05,1,Facts(),new[]{a,Focus("overlapping-region")},AttentionModality.Gaze);
        var overlap=history.LockReference(20.2,1,Facts(),AttentionModality.Gaze);
        Need(overlap.Ambiguous&&overlap.Primary==null&&overlap.Candidates.Count==2,"overlapping actual anatomy surfaces guessed a nearest winner");
    }
    static void ArtifactsAndPaths()
    {
        var data=new JObject{["binding"]=Binding(),["semantic_revision"]=C,["coordinate_space"]="recording_root",["source_view_id"]=0,["view_origin"]="/",["root_frame"]="recorded-root",["view_from_root"]=new JArray(RerunXR.Client.PoseDrawParameters.Identity),["vertices"]=new JArray(new JObject{["time"]="100",["position"]=new JArray(0,0,0),["break_before"]=true},new JObject{["time"]="101",["position"]=new JArray(1,0,0),["break_before"]=false},new JObject{["time"]="102",["position"]=new JArray(2,0,0),["break_before"]=true})};
        var path=AssistantPathProjection.Create(data,Facts());Need(path.Points.Count==3&&path.Breaks[2],"verified pose trajectory lost discontinuity");
        Need(path.MatchesView(0,"/",RerunXR.Client.PoseDrawParameters.Identity)&&!path.MatchesView(1,"/",RerunXR.Client.PoseDrawParameters.Identity),"world path accepted a different displayed view");
        var invalid=(JObject)data.DeepClone();invalid["coordinate_space"]="unresolved_xy";Reject(()=>AssistantPathProjection.Create(invalid,Facts()),"uncalibrated XY as spatial path");
        invalid=(JObject)data.DeepClone();invalid["vertices"]![1]!["break_before"]=true;Reject(()=>AssistantPathProjection.Create(invalid,Facts()),"wholly discontinuous poses as a motion path");
        var registry=new AssistantArtifactRegistry();var compact=registry.Capture("xr_trajectory",data,Facts());string reference=(string)compact["artifact_ref"]!;
        data["vertices"]![0]!["position"]![0]=999;
        Need(registry.TryGet(reference,out var original)&&(int)original!["vertices"]![0]!["position"]![0]! == 0,"artifact registry retained a mutable query alias");
        original!["vertices"]![0]!["position"]![0]=888;Need(registry.TryGet(reference,out var again)&&(int)again!["vertices"]![0]!["position"]![0]! == 0,"artifact reader could corrupt trusted geometry");
        var mesh=new JObject{["binding"]=Binding(),["semantic_revision"]=C,["geometry"]=new JObject{["vertices"]=new JArray(Enumerable.Range(0,100).Select(i=>new JArray(i,0,0))),["triangles"]=new JArray(new JArray(0,1,2)),["review_status"]="unreviewed_model_inference"}};
        var small=registry.Capture("xr_region_geometry",mesh,Facts());Need(small["geometry"]!["vertices"]==null&&small["geometry"]!["triangles"]==null&&(int)small["geometry"]!["vertex_count"]! == 100,"mesh coordinates leaked into provider context");
        Reject(()=>registry.Capture("xr_region_geometry",mesh,Facts(store:"wrong")),"wrong-bound display artifact");
        registry.Clear();Need(!registry.TryGet(reference,out _)&&registry.Count==0,"source change retained old artifacts");
    }
    static void SeekReferences()
    {
        long start=1792330200551222001;var timeline=new RerunXR.Client.TimelineDefinition{name="log_time",time_type="temporal",range=new[]{start,start+60000000000}};
        Need(AssistantExplicitTimeResolver.TryResolve("Can you go to twenty seconds?",timeline,start,out long time)&&time==start+20000000000,"explicit spoken time was not resolved from original user input");
        Need(AssistantExplicitTimeResolver.TryResolve("跳到二十秒",timeline,start,out time)&&time==start+20000000000,"explicit Mandarin time failed");
        Need(AssistantExplicitTimeResolver.TryResolve("go to 0.000000001 seconds",timeline,start,out time)&&time==start+1,"explicit navigation rounded nanosecond epoch");
        Need(AssistantExplicitTimeResolver.TryResolve("go back five seconds",timeline,start+10000000000,out time)&&time==start+5000000000,"explicit relative navigation failed");
        Need(!AssistantExplicitTimeResolver.TryResolve("Find where the robot was stuck at twenty seconds",timeline,start,out _),"a question/event hypothesis became authorized explicit navigation");
        Need(!AssistantExplicitTimeResolver.TryResolve("go to 90 seconds",timeline,start,out _),"explicit navigation escaped source bounds");
        var sequence=new RerunXR.Client.TimelineDefinition{name="frame",time_type="sequence",range=new long[]{0,100}};
        Need(!AssistantExplicitTimeResolver.TryResolve("go to ten seconds",sequence,0,out _)&&AssistantExplicitTimeResolver.TryResolve("go to twenty frames",sequence,0,out time)&&time==20,"sequence frames were treated as wall time");
        Need(AssistantExplicitTimeResolver.TryResolve("seek to frame twenty",sequence,0,out time)&&time==20&&AssistantExplicitTimeResolver.TryResolve("跳到第二十帧",sequence,0,out time)&&time==20,"explicit frame-prefix/ordinal navigation failed");
        var registry=new AssistantSeekRegistry();var query=new JObject{["binding"]=Binding(),["semantic_revision"]=C,["timeline"]="log_time",["rows"]=new JArray(new JObject{["time"]=start.ToString(),["values"]=new JArray(0.0)})};
        var grounded=registry.CaptureQuery("xr_query_measurements",query,Facts());string reference=(string)grounded["rows"]![0]!["seek_ref"]!;
        Need(registry.TryResolve(reference,Facts(),out var observed)&&observed!.Time==start,"actual query time did not mint a seek reference");
        Need(!registry.TryResolve("invented-time",Facts(),out _)&&!registry.TryResolve(reference,Facts(store:"wrong"),out _),"unregistered/cross-recording time authorized seek");
        var app=new AssistantCoordinator();app.OpenSource(1,Facts());var history=new AttentionHistory();history.Observe(1,1,Facts(start+17),Focus(),AttentionModality.Selection);var locked=history.LockReference(1,1,Facts());var stamp=app.BeginListening(locked);app.TryTranscriptReady(stamp);registry.BeginTurn(app.State,"go to twenty seconds",timeline);
        var refs=registry.ReferenceTimes(stamp);Need(registry.TryResolve((string)refs["utterance_frame"]!["ref"]!,Facts(),out observed)&&observed!.Time==start+17,"utterance seek lost captured original cursor");
        Need(registry.TryResolve((string)refs["explicit_user_time"]!["ref"]!,Facts(),out observed)&&observed!.Time==start+20000000000,"explicit user seek reference lost exact clock");
        app.UserInteraction();Need(registry.ReferenceTimes(app.Stamp)["explicit_user_time"]!.Type==JTokenType.Null,"old turn explicit navigation advertised as current intent");
        var evidence=new JObject{["navigation_confirmed"]=true,["source_payload_exact"]=false,["source_sample_time"]=null};var receipt=new PresentationReceipt("seek",stamp,PresentationStatus.Presented,evidence:evidence);evidence["source_payload_exact"]=true;Need((bool?)receipt.Evidence!["source_payload_exact"]==false,"receipt metadata allowed a forged exact-frame claim");
        registry.Clear();Need(!registry.TryResolve(reference,Facts(),out _),"source change retained seek authority");
    }
    static void Memory()
    {
        var app=new AssistantCoordinator();app.OpenSource(1,Facts());var memory=new AssistantMemory();memory.OpenRecording(Facts());
        var items=new[]{new AssistantMemoryItem(Focus("hippocampus"),1,"purple"),new AssistantMemoryItem(Focus("brainstem"),2,"blue")};
        app.TryRegisterAction(app.Stamp,"regions");
        Need(!memory.RememberPresentedGroup(app.State,"regions","brain",items),"unpresented group entered memory");
        app.TryReceipt(new PresentationReceipt("regions",app.Stamp,PresentationStatus.Presented));
        Need(memory.RememberPresentedGroup(app.State,"regions","brain",items),"presented group omitted");
        Need(memory.ResolveCurrentGroup("2")?.Id=="brainstem"&&memory.ResolveCurrentGroup("blue")?.Id=="brainstem","number/color context failed");
        Need(memory.ResolveCurrentGroup("第二个")?.Id=="brainstem"&&memory.ResolveCurrentGroup("蓝色")?.Id=="brainstem","Mandarin number/color context failed");
        memory.InvalidateCurrentGroup("a-different-visible-group");Need(memory.ResolveCurrentGroup("blue")?.Id=="brainstem","removing an unrelated group invalidated current referents");
        memory.InvalidateCurrentGroup("brain");Need(memory.ResolveCurrentGroup("blue")==null&&((JArray)memory.ToJson()["groups"]!).Count==1,"removed visual group remained current or lost historical context");
        memory.RememberPresentedGroup(app.State,"regions","brain",items);
        var json=memory.ToJson();json["groups"]![0]!["items"]![0]!["target"]!["id"]="wrong";Need(memory.ResolveCurrentGroup("1")!.Id=="hippocampus","memory exported mutable aliases");
        memory.RemoveGroup("brain");Need(memory.ResolveCurrentGroup("blue")==null,"removed color alias retained");
        memory.RememberEvidence(Facts(),"e1","Original component evidence");
        for(int i=0;i<40;i++)memory.RememberTurn("turn"+i,"Question and answer "+i,new[]{"e1"});
        Need(memory.TurnCount==16,"conversation window unbounded");
        Reject(()=>memory.RememberEvidence(Facts(store:"wrong"),"e2","Wrong recording"),"cross-source evidence");
        Reject(()=>memory.RememberTurn("t","Unsupported assertion",new[]{"missing"}),"turn without evidence handle");
        memory.OpenRecording(Facts(store:"new"));Need(memory.EvidenceCount==0&&memory.TurnCount==0,"recording memory leaked");
    }
    static async Task Tools()
    {
        var app=new AssistantCoordinator();app.OpenSource(1,Facts());var stamp=app.BeginListening();app.TryTranscriptReady(stamp);
        var tools=new AssistantToolCatalog();int invoked=0;
        tools.Register("xr_test","Test scoped dispatch",AssistantToolCatalog.ObjectSchema(("ref",AssistantToolCatalog.StringSchema())),(context,args,ct)=>{invoked++;return Task.FromResult<JToken>(new JObject{["ref"]=args["ref"]});});
        var result=await tools.ExecuteAsync(app,stamp,"xr_test",new JObject{["ref"]="robot"},default);Need(result.Succeeded&&invoked==1,"valid tool failed");
        Need(!(await tools.ExecuteAsync(app,stamp,"xr_test",new JObject{["ref"]="robot",["intent_revision"]=3},default)).Succeeded&&invoked==1,"forged app stamp reached handler");
        Need(!(await tools.ExecuteAsync(app,stamp,"xr_test",new JObject(),default)).Succeeded,"missing args reached handler");
        Reject(()=>tools.Register("xr_forge","bad",AssistantToolCatalog.ObjectSchema(("context",AssistantToolCatalog.StringSchema())),(_,_,_)=>Task.FromResult<JToken>(new JObject())),"model-owned context schema");
        var pending=new TaskCompletionSource<JToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        tools.Register("xr_delayed","delayed source query",AssistantToolCatalog.ObjectSchema(),(_,_,_)=>pending.Task);
        var task=tools.ExecuteAsync(app,stamp,"xr_delayed",new JObject(),default);app.UserInteraction(Focus("new"));pending.SetResult(new JObject{["secret_old_source"]="discard"});
        Need((await task).Superseded,"late query crossed user intent");
        Need((await tools.ExecuteAsync(app,stamp,"xr_test",new JObject{["ref"]="robot"},default)).Superseded&&invoked==1,"stale invocation reached handler");
        var seekTools=new AssistantToolCatalog();int seekCalls=0;AssistantPresentationTools.Register(seekTools,new Actions{Execute=(context,request,ct)=>{seekCalls++;context.TryRegisterAction(request.ActionId);return Task.FromResult(new PresentationReceipt(request.ActionId,context.Stamp,PresentationStatus.Presented,evidence:new JObject{["navigation_confirmed"]=true,["source_payload_exact"]=false}));}});
        Need(!(await seekTools.ExecuteAsync(app,app.Stamp,"xr_seek",new JObject{["time"]="1792330200551222001"},default)).Succeeded&&seekCalls==0,"model raw timestamp bypassed seek-reference schema");
        var receipt=await seekTools.ExecuteAsync(app,app.Stamp,"xr_seek",new JObject{["ref"]="opaque-registered-ref"},default);Need(receipt.Succeeded&&(bool?)receipt.Content["evidence"]!["source_payload_exact"]==false,"cursor-only receipt lost its replay-coverage limitation");
    }
    sealed class Handler:HttpMessageHandler
    {
        public Func<HttpRequestMessage,JObject,JObject> Reply=null!;
        public int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Calls++;var body=JObject.Parse(await request.Content!.ReadAsStringAsync(ct));
            Need(request.Headers.Authorization?.Scheme=="Bearer","gateway lacks paired authorization");
            return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(Reply(request,body).ToString(Formatting.None))};
        }
    }
    static async Task Gateway()
    {
        var handler=new Handler();using var http=new HttpClient(handler);using var service=new AssistantServiceClient(http,new Uri("https://paired.example/"),new string('x',32));var stamp=new AssistantStamp(1,2,3,4);
        handler.Reply=(_,body)=>new JObject{["context"]=body["context"]!.DeepClone(),["result"]=new JObject{["binding"]=new JObject{["source_sha256"]=A,["replay_manifest_sha256"]=B,["store_id"]="original-store"},["semantic_revision"]=C,["time"]="1792330200551222001"}};
        var answer=await service.QueryAsync(stamp,"go2","catalog",new JObject(),Facts(),default);Need((string?)answer["time"]=="1792330200551222001","gateway rounded exact time");
        await RejectAsync(()=>service.QueryAsync(stamp,"go2","catalog",new JObject(),Facts(store:"wrong"),default),"wrong registered recording");
        await RejectAsync(()=>service.QueryAsync(stamp,"go2","catalog",new JObject(),new AssistantRecordingFacts("original-store","log_time",0,A,new string('d',64),C),default),"wrong replay package");
        handler.Reply=(_,body)=>new JObject{["context"]=new AssistantStamp(1,999,3,4).ToJson(),["response"]=new JObject{["output"]=new JArray()}};
        await RejectAsync(()=>service.CompleteAsync(stamp,new JArray(new JObject{["role"]="user",["content"]="Hello"}),new JArray(),default),"wrong context echo");
        Reject(()=>new AssistantServiceClient(http,new Uri("http://lan.example/"),new string('x',32)),"unsecured remote gateway");
        var tools=new AssistantToolCatalog();tools.RegisterDefaultQueries(service,()=>"go2");Need(tools.Definitions.OfType<JObject>().Any(t=>(string?)t["name"]=="xr_region_geometry")&&tools.Definitions.OfType<JObject>().Any(t=>(string?)t["name"]=="xr_trajectory_xy"),"default anatomy/analysis tools not registered");
        var manifest=System.Text.Encoding.UTF8.GetBytes("{\"files\":[]}");string manifestHash;
        using(var sha=System.Security.Cryptography.SHA256.Create())manifestHash=string.Concat(sha.ComputeHash(manifest).Select(b=>b.ToString("x2")));
        handler.Reply=(request,body)=>{Need(request.RequestUri!.AbsolutePath=="/v1/assistant/speech","speech download escaped pinned host route");return (string?)body["operation"]=="manifest"?new JObject{["manifest_base64"]=Convert.ToBase64String(manifest),["sha256"]=manifestHash}:new JObject{["path"]=body["path"],["offset"]=body["offset"],["total_bytes"]=4,["bytes_base64"]=Convert.ToBase64String(new byte[]{3,4})};};
        Need((await service.GetSpeechManifestAsync(manifestHash,default)).SequenceEqual(manifest),"trusted speech manifest download failed");
        Need((await service.GetSpeechChunkAsync("stt/model.onnx",2,2,default)).SequenceEqual(new byte[]{3,4}),"speech chunk integrity envelope failed");
        await RejectAsync(()=>service.GetSpeechManifestAsync(A,default),"wrong speech manifest hash");
        await RejectAsync(()=>service.GetSpeechChunkAsync("../secret",0,2,default),"speech path traversal");
        handler.Reply=(_,body)=>new JObject{["path"]=body["path"],["offset"]=0,["total_bytes"]=4,["bytes_base64"]=Convert.ToBase64String(new byte[]{3,4})};
        await RejectAsync(()=>service.GetSpeechChunkAsync("stt/model.onnx",2,2,default),"speech offset mismatch");
        var queryClient=new Queries{Result=new JObject{["binding"]=Binding(),["semantic_revision"]=C,["capabilities"]=new JArray()}};var independentTools=new AssistantToolCatalog();independentTools.RegisterDefaultQueries(queryClient,()=>"go2");var app=new AssistantCoordinator();app.OpenSource(1,Facts());var active=app.BeginListening();app.TryTranscriptReady(active);
        Need((await independentTools.ExecuteAsync(app,active,"xr_coverage",new JObject(),default)).Succeeded&&queryClient.Calls==1,"query capability required a concrete HTTP/provider adapter");
        queryClient.Result["binding"]!["store_id"]="other";Need(!(await independentTools.ExecuteAsync(app,active,"xr_coverage",new JObject(),default)).Succeeded,"substituted query adapter bypassed recording identity validation");
    }
    sealed class Model:IAssistantModelClient
    {
        public Func<AssistantStamp,JArray,JArray,Task<JObject>> Reply=null!;
        public Task<JObject> CompleteAsync(AssistantStamp stamp,JArray input,JArray tools,CancellationToken ct)=>Reply(stamp,input,tools);
    }
    sealed class Queries:IAssistantQueryClient
    {
        public JToken Result=new JObject();public int Calls;
        public Task<JToken> QueryAsync(AssistantStamp stamp,string? recording,string operation,JObject args,AssistantRecordingFacts? facts,CancellationToken cancellation)
        {Calls++;Need(recording=="go2"&&facts?.StoreId=="original-store","query capability lost active recording binding");return Task.FromResult(Result.DeepClone());}
    }
    sealed class Actions:IAssistantPresentationActions
    {
        public Func<AssistantToolContext,AssistantPresentationRequest,CancellationToken,Task<PresentationReceipt>> Execute=null!;
        public Task<PresentationReceipt> ExecuteAsync(AssistantToolContext context,AssistantPresentationRequest request,CancellationToken ct)=>Execute(context,request,ct);
    }
    sealed class Narrations:IAssistantNarrationActions
    {
        public Func<AssistantToolContext,AssistantNarrationRequest,CancellationToken,Task<AssistantNarrationReceipt>> Execute=null!;
        public Task<AssistantNarrationReceipt> NarrateAsync(AssistantToolContext context,AssistantNarrationRequest request,CancellationToken cancellation)=>Execute(context,request,cancellation);
    }
    static async Task NarrationFlow()
    {
        var app=new AssistantCoordinator();app.OpenSource(1,Facts());var stamp=app.BeginListening();app.TryTranscriptReady(stamp);var tools=new AssistantToolCatalog();
        var play=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);var started=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);var end=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var narration=new Narrations{Execute=async(context,request,cancellation)=>
        {
            Need(context.TryFocus(Focus(request.Reference)),"narration focus could not be acquired");string action="focus-"+request.CueId;Need(context.TryRegisterAction(action)&&context.TryReceipt(action,PresentationStatus.Presented),"narration had no actual visual focus acknowledgement");
            Need(app.TryStartSpeech(context.Stamp,new NarrationCue(request.CueId,request.Text,NarrationSource.AgentResponse,focusId:request.Reference,requiredActionId:action)),"focused narration rejected valid visual receipt");
            await play.Task;if(!context.IsCurrent)throw new OperationCanceledException();Need(app.TrySpeechPlaybackStarted(context.Stamp,request.CueId),"narration PCM start rejected");started.SetResult(true);await end.Task;
            if(!context.IsCurrent)throw new OperationCanceledException();Need(app.TryFinishSpeech(context.Stamp,request.CueId),"narration completion lacked consumed PCM");return new AssistantNarrationReceipt(request.CueId,context.Stamp,action,true);
        }};
        AssistantNarrationTools.Register(tools,narration);var task=tools.ExecuteAsync(app,stamp,"xr_narrate_focus",new JObject{["ref"]="hippocampus",["text"]="This estimated region helps form memories."},default);
        Need(!task.IsCompleted&&app.Phase==AssistantPhase.PreparingSpeech&&app.CurrentFocus?.Id=="hippocampus","synthesis admission fabricated narration completion or wrong focus");play.SetResult(true);await started.Task;Need(!task.IsCompleted&&app.Phase==AssistantPhase.Speaking,"narration returned before actual speech completion");end.SetResult(true);var result=await task;Need(result.Succeeded&&(bool?)result.Content["completed"]==true&&app.State.ActiveSpeech==null,"completed focus narration did not report consumed speech");
        stamp=app.BeginListening();app.TryTranscriptReady(stamp);var late=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);var canceled=new AssistantToolCatalog();
        AssistantNarrationTools.Register(canceled,new Narrations{Execute=async(context,request,ct)=>{context.TryFocus(Focus(request.Reference));string action="old-focus";context.TryRegisterAction(action);context.TryReceipt(action,PresentationStatus.Presented);app.TryStartSpeech(context.Stamp,new NarrationCue(request.CueId,request.Text,NarrationSource.AgentResponse,focusId:request.Reference,requiredActionId:action));await late.Task;return new AssistantNarrationReceipt(request.CueId,context.Stamp,action,true);}});
        var obsolete=canceled.ExecuteAsync(app,stamp,"xr_narrate_focus",new JObject{["ref"]="old-region",["text"]="Old narration"},default);app.UserInteraction(Focus("user-choice"));late.SetResult(true);await RejectAsync(async()=>{await obsolete;},"late narration after user interruption");Need(app.CurrentFocus?.Id=="user-choice"&&app.State.ActiveSpeech==null,"late narration reclaimed user focus or voice");
        var forged=new AssistantToolCatalog();AssistantNarrationTools.Register(forged,new Narrations{Execute=(context,request,ct)=>{context.TryRegisterAction("unplayed");context.TryReceipt("unplayed",PresentationStatus.Presented);return Task.FromResult(new AssistantNarrationReceipt(request.CueId,context.Stamp,"unplayed",true));}});
        Need(!(await forged.ExecuteAsync(app,app.Stamp,"xr_narrate_focus",new JObject{["ref"]="user-choice",["text"]="Never played"},default)).Succeeded,"narration claimed completion without actual PCM consumption");
    }
    static async Task MultiFocusNarration()
    {
        var app=new AssistantCoordinator();app.OpenSource(1,Facts());var stamp=app.BeginListening();app.TryTranscriptReady(stamp);var tools=new AssistantToolCatalog();int segments=0,round=0;
        AssistantNarrationTools.Register(tools,new Narrations{Execute=(context,request,ct)=>
        {
            Need(context.TryFocus(Focus(request.Reference)),"multi-part answer could not move its sole focus");string action="visual-"+request.CueId;
            Need(context.TryRegisterAction(action)&&context.TryReceipt(action,PresentationStatus.Presented)&&app.State.ModelPending,"visual receipt settled an unfinished model turn");
            Need(app.TryStartSpeech(context.Stamp,new NarrationCue(request.CueId,request.Text,NarrationSource.AgentResponse,focusId:request.Reference,requiredActionId:action)),"multi-part answer could not start its matched cue");
            Need(app.TrySpeechPlaybackStarted(context.Stamp,request.CueId)&&app.TrySpeechPlaybackPaused(context.Stamp,request.CueId)&&app.State.ModelPending,"inter-segment synthesis pause lost pending model work");
            Need(app.TrySpeechPlaybackStarted(context.Stamp,request.CueId)&&app.TryFinishSpeech(context.Stamp,request.CueId),"multi-part cue did not consume actual PCM");segments++;
            Need(app.State.ModelPending&&app.Phase==AssistantPhase.Thinking,"finished intermediate cue exposed an idle gap");
            Need(!app.TryStartSpeech(context.Stamp,new NarrationCue("pending-screen-"+segments,"Would you like a tour?",NarrationSource.PurpleScreenLine)),"screen voice stole a gap between user explanations");
            return Task.FromResult(new AssistantNarrationReceipt(request.CueId,context.Stamp,action,true));
        }});
        var model=new Model{Reply=(context,input,definitions)=>
        {
            Need(app.State.ModelPending,"model request observed its own turn as settled");round++;
            return Task.FromResult(round<=2?Call("xr_narrate_focus","segment-"+round,new JObject{["ref"]=round==1?"hippocampus":"brainstem",["text"]=round==1?"This estimated region helps form memories.":"This estimated region connects the brain and spinal cord."}):Say("Those are two estimated brain regions."));
        }};
        string answer=await new AssistantModelTurnLoop(model,tools).RunAsync(app,stamp,"Show me some parts of the brain",null,default);
        Need(segments==2&&round==3&&answer.Contains("two")&&!app.State.ModelPending&&app.Phase==AssistantPhase.Idle,"only the final model answer should settle its work fact");
        var navigation=app.UserInteraction();Need(app.TryStartSpeech(navigation,new NarrationCue("new-tour-screen","Would you like a tour?",NarrationSource.PurpleScreenLine)),"new user navigation could not narrate its primary screen copy");
    }
    static async Task ClearLifecycle()
    {
        var app=new AssistantCoordinator();app.OpenSource(1,Facts());app.TrySetFocus(app.Stamp,Focus(),out var original);var memory=new AssistantMemory();memory.OpenRecording(Facts());app.TryRegisterAction(original,"shown");app.TryReceipt(new PresentationReceipt("shown",original,PresentationStatus.Presented));memory.RememberPresentedGroup(app.State,"shown","previous",new[]{new AssistantMemoryItem(Focus(),1,"blue")});
        var frame=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);var tools=new AssistantToolCatalog();int calls=0;
        AssistantPresentationTools.Register(tools,new Actions{Execute=async(context,request,ct)=>
        {
            Need(request.Kind==AssistantPresentationKind.ClearHighlights,"clear dispatched to another presentation kind");Need(context.TryFocus(new AssistantFocus("idle","Narrator",AssistantTargetKind.Idle)),"clear could not settle idle focus before admission");Need(context.TryRegisterAction(request.ActionId),"clear action was stamped before its idle focus");memory.InvalidateCurrentGroup();calls++;await frame.Task;return new PresentationReceipt(request.ActionId,context.Stamp,PresentationStatus.Presented,evidence:new JObject{["plots_retained"]=true,["original_recording_unchanged"]=true});
        }});
        var pending=tools.ExecuteAsync(app,original,"xr_clear_highlights",new JObject(),default);Need(!pending.IsCompleted&&app.CurrentFocus?.Kind==AssistantTargetKind.Idle&&app.Phase==AssistantPhase.Presenting,"clear claimed completed camera presentation before receipt");Need(memory.ResolveCurrentGroup("blue")==null&&((JArray)memory.ToJson()["groups"]!).Count==1,"clear retained visible color aliases or deleted historical context");
        frame.SetResult(true);var first=await pending;Need(first.Succeeded&&(bool?)first.Content["presented"]==true&&(bool?)first.Content["evidence"]!["plots_retained"]==true,"clear lost actual completion/retained-data evidence");Need(app.Stamp.SourceGeneration==original.SourceGeneration&&app.Stamp.IntentRevision==original.IntentRevision&&app.Stamp.FocusRevision>original.FocusRevision,"clear changed source/intent instead of its sole focus");
        Need((await tools.ExecuteAsync(app,app.Stamp,"xr_clear_highlights",new JObject(),default)).Succeeded&&calls==2&&((JArray)memory.ToJson()["groups"]!).Count==1,"repeated clear was not idempotent or erased history");
        Need(!(await tools.ExecuteAsync(app,app.Stamp,"xr_clear_highlights",new JObject{["delete_original_data"]=true},default)).Succeeded&&calls==2,"model extended clear authority to original data");
    }
    static JObject Call(string name,string id,JObject arguments)=>new(){["status"]="completed",["output"]=new JArray(new JObject{["type"]="function_call",["call_id"]=id,["name"]=name,["arguments"]=arguments.ToString(Formatting.None)})};
    static JObject Say(string text)=>new(){["status"]="completed",["output"]=new JArray(new JObject{["type"]="message",["role"]="assistant",["content"]=new JArray(new JObject{["type"]="output_text",["text"]=text})})};
    static async Task BehavioralFlow()
    {
        var app=new AssistantCoordinator();app.OpenSource(1,Facts());var stamp=app.BeginListening();app.TryTranscriptReady(stamp);
        var tools=new AssistantToolCatalog();var artifact=new JObject{["binding"]=Binding(),["semantic_revision"]=C,["world_frame_available"]=false,["vertices"]=new JArray(new JObject{["time"]="1792330200551222001",["xy"]=new JArray(0.0,0.0),["break_before"]=true},new JObject{["time"]="1792330200551222002",["xy"]=new JArray(1.0,2.0),["break_before"]=false})};
        tools.Register("xr_trajectory_xy","Read trusted source-axis observations",AssistantToolCatalog.ObjectSchema(),(_,_,_)=>Task.FromResult<JToken>(artifact.DeepClone()));
        var registered=new AssistantArtifactRegistry();tools.ResultDecorator=(context,name,args,result)=>registered.Capture(name,result,context.Snapshot.Recording);string? artifactRef=null;
        var renderer=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);int rendered=0;
        var actions=new Actions{Execute=async(context,request,ct)=>
        {
            if(request.Kind==AssistantPresentationKind.ShowPath)throw new NotSupportedException("Uncalibrated XY cannot be a world trajectory");
            if(request.Kind!=AssistantPresentationKind.ShowPlot||request.Reference==null||!registered.TryGet(request.Reference,out var data))throw new NotSupportedException("Unknown plot artifact");
            var projection=AssistantPlotProjection.Create(data!,Facts());Need(projection.Points.Count==2,"trusted numeric observations did not reach plot renderer");
            Need(context.TryRegisterAction(request.ActionId),"renderer admission failed");await renderer.Task;rendered++;
            return new PresentationReceipt(request.ActionId,context.Stamp,PresentationStatus.Presented);
        }};
        AssistantPresentationTools.Register(tools,actions);int step=0;
        var model=new Model{Reply=(context,input,definitions)=>
        {
            if(step++==0)return Task.FromResult(Call("xr_trajectory_xy","data",new JObject()));
            var last=input.OfType<JObject>().Last(item=>(string?)item["type"]=="function_call_output");var result=JObject.Parse((string)last["output"]!);
            if(step==2){artifactRef=(string?)result["artifact_ref"];Need(artifactRef?.StartsWith("artifact-",StringComparison.Ordinal)==true,"query did not return trusted artifact handle");return Task.FromResult(Call("xr_show_plot","display",new JObject{["ref"]=artifactRef}));}
            Need((bool?)result["presented"]==true&&rendered==1,"model saw success before actual renderer receipt");return Task.FromResult(Say("Here is the recorded path as a source-axis plot; its world frame is unavailable."));
        }};
        var task=new AssistantModelTurnLoop(model,tools).RunAsync(app,stamp,"Show me its path",null,default);
        Need(!task.IsCompleted&&rendered==0&&app.State.Actions.Values.Single().Status==PresentationStatus.Accepted,"construction mistaken for actual rendering");
        renderer.SetResult(true);string answer=await task;Need(answer.Contains("world frame is unavailable")&&rendered==1,"naive query/data/artifact/action behavior failed");
        var unsupported=await tools.ExecuteAsync(app,app.Stamp,"xr_show_path",new JObject{["ref"]=artifactRef},default);Need(!unsupported.Succeeded&&(string?)unsupported.Content["error"]=="unsupported","uncalibrated scalar axes became a fabricated world path");
        var integerSpeed=new Actions{Execute=(context,request,ct)=>{Need(request.Speed==1&&request.Playing==false,"playback numeric arguments changed");context.TryRegisterAction(request.ActionId);return Task.FromResult(new PresentationReceipt(request.ActionId,context.Stamp,PresentationStatus.Presented));}};
        var playbackTools=new AssistantToolCatalog();AssistantPresentationTools.Register(playbackTools,integerSpeed);
        Need((await playbackTools.ExecuteAsync(app,app.Stamp,"xr_set_playback",new JObject{["playing"]=false,["speed"]=1},default)).Succeeded,"JSON integer speed rejected as different from1.0");
        stamp=app.BeginListening();app.TryTranscriptReady(stamp);int unavailable=0;
        var missingTools=new AssistantToolCatalog();missingTools.Register("xr_coverage","Check available recording coverage",AssistantToolCatalog.ObjectSchema(),(_,_,_)=>{unavailable++;return Task.FromResult<JToken>(new JObject{["anatomy_masks"]="unavailable"});});
        int missingStep=0;var missingModel=new Model{Reply=(context,input,definitions)=>Task.FromResult(missingStep++==0?Call("xr_coverage","coverage",new JObject()):Say("This recording has no identified anatomical regions to highlight."))};
        answer=await new AssistantModelTurnLoop(missingModel,missingTools).RunAsync(app,stamp,"Where is the hippocampus?",null,default);
        Need(unavailable==1&&answer.Contains("no identified")&&app.State.Actions.Count==0,"missing evidence produced invented anatomy/presentation");
    }
    static async Task ModelLoop()
    {
        var app=new AssistantCoordinator();app.OpenSource(1,Facts());var stamp=app.BeginListening();app.TryTranscriptReady(stamp);
        var tools=new AssistantToolCatalog();tools.Register("xr_focus","Resolve existing target",AssistantToolCatalog.ObjectSchema(),(context,args,ct)=>
        {
            Need(context.TryFocus(Focus()),"trusted focus update failed");Need(context.TryRegisterAction("focus-robot"),"presentation registration failed");
            Need(context.TryReceipt("focus-robot",PresentationStatus.Presented),"presentation receipt failed");return Task.FromResult<JToken>(new JObject{["status"]="presented"});
        });
        int calls=0;var model=new Model();model.Reply=(context,input,definitions)=>
        {
            calls++;
            if(calls==1)return Task.FromResult(new JObject{["status"]="completed",["output"]=new JArray(new JObject{["type"]="reasoning",["encrypted_content"]="opaque-provider-state"},new JObject{["type"]="function_call",["call_id"]="call_1",["name"]="xr_focus",["arguments"]="{}"})});
            Need(input.OfType<JObject>().Any(i=>(string?)i["encrypted_content"]=="opaque-provider-state"),"provider reasoning state summarized away");
            Need(input.OfType<JObject>().Any(i=>(string?)i["type"]=="function_call_output"&&(string?)i["call_id"]=="call_1"),"provider call_id lost");
            Need(context.FocusRevision>stamp.FocusRevision,"model facts missed app focus advance");
            return Task.FromResult(new JObject{["status"]="completed",["output"]=new JArray(new JObject{["type"]="message",["role"]="assistant",["content"]=new JArray(new JObject{["type"]="output_text",["text"]="Here is the robot."})})});
        };
        var loop=new AssistantModelTurnLoop(model,tools);string answer=await loop.RunAsync(app,stamp,"Where is the robot?",null,default);Need(answer=="Here is the robot."&&calls==2,"full tool loop failed");
        Need(app.Phase==AssistantPhase.Idle&&!app.State.SpeechPlaying,"text output fabricated audio playback");
        stamp=app.BeginListening();app.TryTranscriptReady(stamp);model.Reply=(context,input,definitions)=>{app.UserInteraction(Focus("chair"));return Task.FromResult(new JObject{["status"]="completed",["output"]=new JArray(new JObject{["type"]="message",["content"]=new JArray(new JObject{["type"]="output_text",["text"]="Outdated answer"})})});};
        await RejectAsync(()=>loop.RunAsync(app,stamp,"Old question",null,default),"late model answer");Need(app.CurrentFocus?.Id=="chair","late model stole manual focus");
        stamp=app.BeginListening();app.TryTranscriptReady(stamp);var provider=new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);model.Reply=(_,_,_)=>provider.Task;
        var failedTurn=loop.RunAsync(app,stamp,"Explain this",null,default);Need(app.TryFail(stamp,"Local voice disconnected")&&!app.State.ModelPending,"fatal failure did not settle pending work");provider.SetResult(Say("Late answer"));
        await RejectAsync(()=>failedTurn,"provider response after fatal failure without a stamp change");Need(app.State.LastError=="Local voice disconnected"&&app.Phase==AssistantPhase.Error,"late provider resurrected a failed turn");
        stamp=app.BeginListening();app.TryTranscriptReady(stamp);var lateTool=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);var interruptedTools=new AssistantToolCatalog();bool acceptedLateReceipt=true;
        interruptedTools.Register("xr_wait_for_frame","Wait for actual display",AssistantToolCatalog.ObjectSchema(),async(context,args,ct)=>{context.TryRegisterAction("late-frame");await lateTool.Task;acceptedLateReceipt=context.TryReceipt("late-frame",PresentationStatus.Presented);return new JObject{["presented"]=acceptedLateReceipt};});
        var pendingTool=interruptedTools.ExecuteAsync(app,stamp,"xr_wait_for_frame",new JObject(),default);app.TryFail(stamp,"Fatal display failure");lateTool.SetResult(true);var discarded=await pendingTool;
        Need(discarded.Superseded&&!acceptedLateReceipt&&app.State.LastError=="Fatal display failure"&&!app.State.ModelPending,"late tool receipt overwrote a fatal turn failure");
        stamp=app.BeginListening();app.TryTranscriptReady(stamp);int pendingStep=0;
        var pendingTools=new AssistantToolCatalog();pendingTools.Register("xr_prepare","Prepare a view",AssistantToolCatalog.ObjectSchema(),(context,args,ct)=>{context.TryRegisterAction("pending-view");return Task.FromResult<JToken>(new JObject{["status"]="Accepted"});});
        var pendingModel=new Model{Reply=(context,input,definitions)=>Task.FromResult(pendingStep++==0?Call("xr_prepare","prepare",new JObject()):Say("Here it is."))};
        await RejectAsync(()=>new AssistantModelTurnLoop(pendingModel,pendingTools).RunAsync(app,stamp,"Show it",null,default),"final answer while renderer has not presented");
        stamp=app.BeginListening();app.TryTranscriptReady(stamp);int queries=0;
        var bounded=new AssistantToolCatalog();bounded.Register("xr_query","Read data",AssistantToolCatalog.ObjectSchema(),(context,args,ct)=>{queries++;return Task.FromResult<JToken>(new JObject());});
        var excessive=new Model{Reply=(context,input,definitions)=>Task.FromResult(new JObject{["output"]=new JArray(Enumerable.Range(0,25).Select(i=>Call("xr_query","query-"+i,new JObject())["output"]![0]!.DeepClone()))})};
        await RejectAsync(()=>new AssistantModelTurnLoop(excessive,bounded).RunAsync(app,stamp,"Explain this",null,default),"unbounded autonomous tool calls");Need(queries==24,"tool budget allowed excess data work");
    }
}
