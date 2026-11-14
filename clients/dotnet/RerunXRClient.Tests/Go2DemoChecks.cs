using Newtonsoft.Json.Linq;
using RerunXR.Client;
static class Go2DemoChecks
{
    static void Need(bool value,string why){if(!value)throw new Exception("Go2 demo: "+why);}
    static JObject State(ulong generation=1)=>new(){["type"]="go2_state",["source_generation"]=generation,["ready"]=true,["reason"]="Ready",["store_id"]="live-go2",["timeline"]="time",["costmap_path"]="/world/global_costmap",["offer_id"]=7UL,["offer_sample_time"]=123L,["motion_phase"]="stationary",["outline_eligible"]=true,["reacquisition_generation"]=1UL,["detector_status"]=new JObject{["available"]=true}};
    static JObject Backend(ulong sequence=4,ulong revision=9,string nav="resolved",string? outcome="succeeded",bool active=false,string confirmation="old",ulong acceptedRevision=8,bool superseded=false)=>new()
    {
        ["generation"]=1UL,["nav_sequence"]=sequence,["nav"]=new JObject{["state"]=nav,["outcome"]=outcome},
        ["interaction"]=new JObject{["epoch"]="epoch",["revision"]=revision,["authority"]=null,["active_goal"]=active?new JObject{["pose"]=new JArray(1,2,0,0)}:null},
        ["last_confirmation"]=new JObject{["request_id"]=confirmation,["status"]="accepted",["epoch"]="epoch",["revision"]=acceptedRevision},
        ["confirmed_goal"]=new JObject{["pose"]=new JArray(1,2,0,0)},["confirmed_goal_revision"]=acceptedRevision,["confirmed_target_superseded"]=superseded
    };
    static JObject FeedbackState(JObject backend,string phase="stationary",ulong reacquisition=1){var value=State();value["backend"]=backend;value["motion_phase"]=phase;value["reacquisition_generation"]=reacquisition;return value;}
    static async Task CheckOutcomes()
    {
        double clock=10;
        (Go2DemoSession Client,List<JObject> Sent) New()
        {
            var sent=new List<JObject>();var client=new Go2DemoSession((value,_)=>{sent.Add(JObject.FromObject(value));return Task.CompletedTask;},()=>clock);
            client.Negotiate(JObject.Parse("{extensions:['go2_demo']}"));client.ReceiveState(FeedbackState(Backend()));client.SetLocalTrackingValidAsync(true,CancellationToken.None).GetAwaiter().GetResult();return(client,sent);
        }
        async Task Submit(Go2DemoSession client,List<JObject> sent)
        {
            await client.CandidateAsync(7,0,"/world/global_costmap","/world",123,new[]{1d,2d,0d},CancellationToken.None);
            client.ReceiveResult(new JObject{["request_id"]=sent.Last()["request_id"],["ok"]=true,["candidate_id"]="feedback-candidate",["expires_in_ms"]=10000});
            await client.ConfirmAsync(CancellationToken.None);client.ReceiveResult(new JObject{["request_id"]=sent.Last()["request_id"],["ok"]=true});
        }
        foreach(var outcome in new[]{"succeeded","failed"})
        {
            var pair=New();using var client=pair.Client;await Submit(client,pair.Sent);
            client.ReceiveState(FeedbackState(Backend(),"reacquiring",2));Need(client.LastOutcome==Go2NavigationOutcome.None,"cached resolved state fabricated completion");
            client.ReceiveState(FeedbackState(Backend(4,11,"resolved","succeeded",false,"new-confirm",10),"reacquiring",2));Need(client.LastOutcome==Go2NavigationOutcome.None,"accepted confirmation relabeled a stale pre-submission nav result");
            // One coalesced snapshot may contain both admission and terminal facts, with no displayed moving frame.
            var terminal=FeedbackState(Backend(6,11,"resolved",outcome,false,"new-confirm",10),"reacquiring",3);client.ReceiveState(terminal);
            Need(client.LastOutcome==(outcome=="succeeded"?Go2NavigationOutcome.Succeeded:Go2NavigationOutcome.Failed),"fresh correlated "+outcome+" was not distinguished");
            Need(client.TerminalFeedbackVisible&&client.Reason.Contains(outcome=="succeeded"?"completed":"failed"),"terminal outcome was not readable during marker reacquisition");
            clock+=1;client.ReceiveState(terminal);Need(client.TerminalFeedbackVisible,"completion vanished on the next snapshot");clock+=2.1;client.ReceiveState(terminal);Need(!client.TerminalFeedbackVisible,"repeated terminal snapshots restarted the feedback timer");
        }
        {
            var pair=New();using var client=pair.Client;await Submit(client,pair.Sent);
            client.ReceiveState(FeedbackState(Backend(5,10,"following_path",null,true,"new-confirm",10),"executing",2));
            await client.StopAsync(CancellationToken.None);client.ReceiveState(FeedbackState(Backend(),"reacquiring",3));Need(client.LastOutcome==Go2NavigationOutcome.None,"cached success was relabeled as Stop completion");
            client.ReceiveState(FeedbackState(Backend(5,11,"idle",null,false,"new-confirm",10),"reacquiring",3));Need(client.LastOutcome==Go2NavigationOutcome.None,"new interaction revision relabeled cached navigation idle as a Stop result");
            client.ReceiveState(FeedbackState(Backend(6,11,"idle",null,false,"new-confirm",10),"reacquiring",3));Need(client.LastOutcome==Go2NavigationOutcome.Stopped&&client.Reason.StartsWith("Robot stopped"),"fresh Stop idle was not distinguished from goal success");
        }
        {
            var pair=New();using var client=pair.Client;
            client.ReceiveState(FeedbackState(Backend(5,10,"following_path",null,false),"reacquiring",2));Need(client.Reason=="Robot moving"&&!client.CanPlan&&!client.OutlineEligible,"foreign following_path was labeled stopped/reacquiring");
            client.ReceiveState(FeedbackState(Backend(5,10,"idle",null,true),"reacquiring",2));Need(client.Reason=="Robot moving","shared active_goal was labeled stopped");
            client.ReceiveState(FeedbackState(Backend(6,11,"resolved","succeeded",false,"foreign",10,true),"reacquiring",3));Need(client.LastOutcome==Go2NavigationOutcome.None&&!client.Reason.Contains("stopped"),"foreign success became local completion/stopping");
        }
        {
            var pair=New();using var client=pair.Client;await Submit(client,pair.Sent);
            client.ReceiveState(FeedbackState(Backend(7,13,"resolved","succeeded",false,"new-confirm",10,true),"reacquiring",3));Need(client.LastOutcome==Go2NavigationOutcome.Superseded,"superseding controller's success was attributed to own goal");
        }
        {
            var sent=new List<JObject>();using var unknown=new Go2DemoSession((value,_)=>{sent.Add(JObject.FromObject(value));return Task.CompletedTask;});unknown.Negotiate(JObject.Parse("{extensions:['go2_demo']}"));unknown.ReceiveState(FeedbackState(Backend()));
            Need(unknown.Ready&&!unknown.LocalTrackingValid&&!unknown.CanPlan&&!unknown.OutlineEligible&&unknown.Reason.Contains("tracking"),"unknown headset tracking was treated as tracked");
        }
        foreach(bool frozen in new[]{false,true})
        {
            var pair=New();using var client=pair.Client;await client.CandidateAsync(7,0,"/world/global_costmap","/world",123,new[]{1d,2d,0d},CancellationToken.None);
            if(frozen)client.ReceiveResult(new JObject{["request_id"]=pair.Sent.Last()["request_id"],["ok"]=true,["candidate_id"]="tracking-draft",["expires_in_ms"]=10000});
            await client.SetLocalTrackingValidAsync(false,CancellationToken.None);await client.SetLocalTrackingValidAsync(false,CancellationToken.None);await client.SetLocalTrackingValidAsync(true,CancellationToken.None);
            Need(pair.Sent.Count(v=>(string?)v["action"]=="retire")==1&&!pair.Sent.Any(v=>(string?)v["action"]=="stop"||(string?)v["action"]=="confirm")&&client.Phase==Go2CandidatePhase.None,"tracking loss did not retire one draft without executing or global Stop");
        }
        {
            // No camera/image stream exists in this managed fixture: independent tracking loss must still stop own execution.
            var pair=New();using var client=pair.Client;await Submit(client,pair.Sent);client.ReceiveState(FeedbackState(Backend(5,10,"following_path",null,true,"new-confirm",10),"executing",2));
            await client.SetLocalTrackingValidAsync(false,CancellationToken.None);Need(!client.CanPlan&&!client.OutlineEligible&&client.Phase==Go2CandidatePhase.None,"tracking loss did not immediately fence control and outline");
            await client.SetLocalTrackingValidAsync(false,CancellationToken.None);int requests=pair.Sent.Count;await client.SetLocalTrackingValidAsync(true,CancellationToken.None);
            Need(pair.Sent.Count(v=>(string?)v["action"]=="retire")==1&&!pair.Sent.Any(v=>(string?)v["action"]=="stop")&&pair.Sent.Count(v=>(string?)v["action"]=="confirm")==1&&pair.Sent.Count==requests,"tracking loss duplicated Stop or recovery replayed a goal");
        }
        {
            var pair=New();using var client=pair.Client;client.ReceiveState(FeedbackState(Backend(5,10,"following_path",null,true),"reacquiring",2));await client.SetLocalTrackingValidAsync(false,CancellationToken.None);await client.SetLocalTrackingValidAsync(true,CancellationToken.None);Need(pair.Sent.Count==0,"passive tracking observer issued global Stop");
        }
        {
            var pair=New();using var client=pair.Client;client.ReceiveState(FeedbackState(Backend(superseded:true)));await Submit(client,pair.Sent);await client.SetLocalTrackingValidAsync(false,CancellationToken.None);Need(pair.Sent.Count(v=>(string?)v["action"]=="retire")==1&&!pair.Sent.Any(v=>(string?)v["action"]=="stop"),"old superseded admission suppressed conditional retirement for an uncertain new submission");
        }
        {
            var pair=New();using var client=pair.Client;await Submit(client,pair.Sent);client.ReceiveState(FeedbackState(Backend(7,13,"following_path",null,true,"new-confirm",10,true),"reacquiring",3));await client.SetLocalTrackingValidAsync(false,CancellationToken.None);Need(!pair.Sent.Any(v=>(string?)v["action"]=="stop"),"known superseded current admission stopped a foreign goal");
        }
        {
            var sent=new List<JObject>();var stopDelivered=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var client=new Go2DemoSession((value,_)=>{var frame=JObject.FromObject(value);sent.Add(frame);return (string?)frame["action"]=="retire"?stopDelivered.Task:Task.CompletedTask;},()=>clock);
            client.Negotiate(JObject.Parse("{extensions:['go2_demo']}"));client.ReceiveState(FeedbackState(Backend()));await client.SetLocalTrackingValidAsync(true,CancellationToken.None);await Submit(client,sent);
            var focusLoss=client.SetLocalTrackingValidAsync(false,CancellationToken.None);var pause=client.SetLocalTrackingValidAsync(false,CancellationToken.None);var disabling=client.SetLocalTrackingValidAsync(false,CancellationToken.None);
            Need(!focusLoss.IsCompleted&&ReferenceEquals(focusLoss,pause)&&ReferenceEquals(focusLoss,disabling)&&sent.Count(v=>(string?)v["action"]=="retire")==1&&!sent.Any(v=>(string?)v["action"]=="stop"),"aggregate focus/pause/disable raced or duplicated the pending owned Stop");
            client.Dispose();stopDelivered.SetResult(true);await focusLoss;Need(sent.Count(v=>(string?)v["action"]=="retire")==1&&!sent.Any(v=>(string?)v["action"]=="stop")&&sent.Count(v=>(string?)v["action"]=="confirm")==1,"disposal replayed pending local intent");
        }
        {
            var pair=New();using var client=pair.Client;await client.CandidateAsync(7,0,"/world/global_costmap","/world",123,new[]{1d,2d,0d},CancellationToken.None);client.ReceiveResult(new JObject{["request_id"]=pair.Sent.Last()["request_id"],["ok"]=true,["candidate_id"]="competing-draft",["expires_in_ms"]=10000});
            client.ReceiveState(FeedbackState(Backend(5,10,"following_path",null,true),"reacquiring",2));Need(client.Phase==Go2CandidatePhase.Frozen&&!client.CanPlan&&client.Reason=="Robot moving","foreign motion did not replace frozen-draft confirmation readiness");
            try{await client.ConfirmAsync(CancellationToken.None);throw new Exception("Foreign motion accepted Confirm");}catch(InvalidOperationException){}
            await client.CancelAsync(CancellationToken.None);Need(!pair.Sent.Any(v=>(string?)v["action"]=="confirm")&&pair.Sent.Count(v=>(string?)v["action"]=="cancel")==1,"foreign motion disabled Cancel or executed a goal");
        }
        foreach(bool frozen in new[]{false,true})
        {
            var pair=New();using var client=pair.Client;await client.CandidateAsync(7,0,"/world/global_costmap","/world",123,new[]{1d,2d,0d},CancellationToken.None);
            if(frozen)client.ReceiveResult(new JObject{["request_id"]=pair.Sent.Last()["request_id"],["ok"]=true,["candidate_id"]="expiring-foreign-draft",["expires_in_ms"]=10000});
            client.ReceiveState(FeedbackState(Backend(5,10,"following_path",null,true),"reacquiring",2));clock+=frozen?10:3;Need(client.Tick(),"planning draft did not expire/time out");await client.RetireOwnedAsync(CancellationToken.None);
            Need(pair.Sent.Count(v=>(string?)v["action"]=="retire")==1&&!pair.Sent.Any(v=>(string?)v["action"]=="stop"||(string?)v["action"]=="confirm"),"automatic planning expiry globally stopped foreign mobile motion");
            client.ReceiveState(FeedbackState(Backend(6,11,"resolved","succeeded",false,"foreign-confirm",10,true),"reacquiring",3));Need(client.LastOutcome==Go2NavigationOutcome.None,"conditional draft retirement claimed a foreign terminal outcome");
        }
        {
            var pair=New();using var client=pair.Client;await client.CandidateAsync(7,0,"/world/global_costmap","/world",123,new[]{1d,2d,0d},CancellationToken.None);client.ReceiveResult(new JObject{["request_id"]=pair.Sent.Last()["request_id"],["ok"]=true,["candidate_id"]="uncertain-own-confirm",["expires_in_ms"]=10000});
            await client.ConfirmAsync(CancellationToken.None);var lateConfirmation=pair.Sent.Last()["request_id"]!.DeepClone();clock+=3;Need(client.Tick(),"uncertain confirmation did not time out");await client.RetireOwnedAsync(CancellationToken.None);client.ReceiveResult(new JObject{["request_id"]=lateConfirmation,["ok"]=true});
            Need(client.MotionUncertain&&client.Phase==Go2CandidatePhase.None&&pair.Sent.Count(v=>(string?)v["action"]=="confirm")==1&&pair.Sent.Count(v=>(string?)v["action"]=="retire")==1&&!pair.Sent.Any(v=>(string?)v["action"]=="stop"),"uncertain own confirmation bypassed actor-conditional retirement or replayed");
        }
        {
            var pair=New();using var client=pair.Client;client.ReceiveState(FeedbackState(Backend(5,10,"following_path",null,true),"reacquiring",2));await client.StopAsync(CancellationToken.None);await client.WorkspaceAsync(false,CancellationToken.None);
            Need(pair.Sent.Count(v=>(string?)v["action"]=="stop")==1&&pair.Sent.Count(v=>(string?)v["action"]=="workspace"&&(bool?)v["visible"]==false)==1&&!pair.Sent.Any(v=>(string?)v["action"]=="retire"),"explicit Stop/Hide lost intentional global semantics");
        }
        {
            var pair=New();using var client=pair.Client;await client.CandidateAsync(7,0,"/world/global_costmap","/world",123,new[]{1d,2d,0d},CancellationToken.None);
            var request=client.LastCandidateRequest!;var id=request["request_id"]!.DeepClone();request["action"]="mutated";
            client.ReceiveResult(new JObject{["request_id"]=id,["ok"]=false,["reason"]="Navigation presentation offer expired"});
            for(int i=0;i<29;i++){clock+=.1;client.ReceiveState(FeedbackState(Backend()));}
            Need(client.CandidateFeedbackVisible&&client.Reason=="Navigation presentation offer expired"&&client.LastOutcome==Go2NavigationOutcome.None,"generic Ready erased bounded candidate rejection or fabricated a navigation outcome");
            await client.HeartbeatAsync(CancellationToken.None);Need((string?)client.LastCandidateRequest?["action"]=="candidate"&&(bool?)client.LastCandidateResult?["ok"]==false,"diagnostic snapshot was caller-mutable or overwritten by heartbeat");
            var result=client.LastCandidateResult!;result["reason"]="mutated";Need((string?)client.LastCandidateResult?["reason"]=="Navigation presentation offer expired","caller mutated stored candidate result");
            clock+=.2;client.ReceiveState(FeedbackState(Backend()));Need(!client.CandidateFeedbackVisible&&client.Reason=="Ready","repeated snapshots extended candidate rejection beyond3s");
            await client.CandidateAsync(7,0,"/world/global_costmap","/world",123,new[]{1d,2d,0d},CancellationToken.None);Need(!client.CandidateFeedbackVisible&&client.LastCandidateResult==null&&client.Reason=="Checking destination…","new user attempt retained previous rejection feedback");
            Need(pair.Sent.Count(v=>(string?)v["action"]=="candidate")==2&&!pair.Sent.Any(v=>(string?)v["action"]=="confirm"),"candidate feedback automatically retried or executed a destination");
        }
        {
            var pair=New();using var client=pair.Client;client.ReceiveState(FeedbackState(Backend(5,10,"following_path",null,true),"reacquiring",2));
            await client.SyncWorkspaceAsync(false,CancellationToken.None);await client.SyncWorkspaceAsync(false,CancellationToken.None);
            Need(pair.Sent.Count==1&&(string?)pair.Sent[0]["action"]=="workspace"&&(bool?)pair.Sent[0]["visible"]==false&&(string?)pair.Sent[0]["stop_scope"]=="owned"&&!client.MotionUncertain,"initial hidden observer globally stopped foreign motion or duplicated visibility reconciliation");
            await client.WorkspaceAsync(false,CancellationToken.None);await client.SyncWorkspaceAsync(false,CancellationToken.None);
            Need(pair.Sent.Count==2&&pair.Sent[1]["stop_scope"]==null&&client.MotionUncertain,"explicit user Hide lost global scope or its next reconciliation sent a duplicate");
            await client.SyncWorkspaceAsync(true,CancellationToken.None);await client.SyncWorkspaceAsync(true,CancellationToken.None);
            Need(pair.Sent.Count==3&&(bool?)pair.Sent[2]["visible"]==true&&(string?)pair.Sent[2]["stop_scope"]=="owned","show reconciliation duplicated or omitted visible state");
            client.ReceiveState(State(2));await client.SyncWorkspaceAsync(true,CancellationToken.None);Need(pair.Sent.Count==4,"new source inherited a previous source's visibility admission");
        }
        {
            var pair=New();using var client=pair.Client;await Submit(client,pair.Sent);await client.SyncWorkspaceAsync(false,CancellationToken.None);
            Need(client.Phase==Go2CandidatePhase.None&&client.MotionUncertain&&(string?)pair.Sent.Last()["stop_scope"]=="owned"&&!pair.Sent.Any(v=>(string?)v["action"]=="stop"),"programmatic hide retained local execution or used global Stop");
            client.ReceiveState(FeedbackState(Backend(6,11,"idle",null,false,"old",8),"stationary",2));await client.SyncWorkspaceAsync(true,CancellationToken.None);
            Need(client.LastOutcome==Go2NavigationOutcome.None&&pair.Sent.Count(v=>(string?)v["action"]=="confirm")==1,"programmatic visibility recovery fabricated Stop success or replayed execution");
        }
        {
            var sent=new List<JObject>();var firstRetirement=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);var secondRetirement=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);int retireCount=0;
            using var client=new Go2DemoSession((value,_)=>{var frame=JObject.FromObject(value);sent.Add(frame);return (string?)frame["action"]=="retire"?(++retireCount==1?firstRetirement.Task:secondRetirement.Task):Task.CompletedTask;},()=>clock);
            client.Negotiate(JObject.Parse("{extensions:['go2_demo']}"));client.ReceiveState(FeedbackState(Backend()));await client.SetLocalTrackingValidAsync(true,CancellationToken.None);await Submit(client,sent);
            var oldRetirement=client.SetLocalTrackingValidAsync(false,CancellationToken.None);var oldRequest=sent.Last()["request_id"]!.DeepClone();Need(!oldRetirement.IsCompleted,"delayed retirement fixture did not remain pending");
            // The host has already retired mission one; its transport/result task is deliberately delayed.
            client.ReceiveState(FeedbackState(Backend(6,11,"idle",null,false,"mission-one",10),"stationary",2));await client.SetLocalTrackingValidAsync(true,CancellationToken.None);Need(client.CanPlan,"a completed host retirement was blocked by an old delayed result");
            await Submit(client,sent);client.ReceiveResult(new JObject{["request_id"]=oldRequest,["ok"]=true});Need(client.Phase==Go2CandidatePhase.Executing,"old retirement result changed the new admission");
            var currentRetirement=client.SetLocalTrackingValidAsync(false,CancellationToken.None);var repeatedLoss=client.SetLocalTrackingValidAsync(false,CancellationToken.None);
            Need(retireCount==2&&!ReferenceEquals(oldRetirement,currentRetirement)&&ReferenceEquals(currentRetirement,repeatedLoss),"retirement coalescing crossed mission boundaries or duplicated one mission");
            firstRetirement.SetResult(true);await oldRetirement;Need(!currentRetirement.IsCompleted&&client.MotionUncertain,"old retirement completion cleared the new mission's pending retirement");
            secondRetirement.SetResult(true);await currentRetirement;Need(sent.Count(v=>(string?)v["action"]=="confirm")==2&&!sent.Any(v=>(string?)v["action"]=="stop"),"new mission retirement replayed or globally stopped");
        }
        Console.WriteLine("PASS automatic expiry/checking/uncertain-confirm retirement and initial/programmatic visibility protect foreign motion; explicit Stop/Hide remain global without duplicate reconciliation");
        Console.WriteLine("PASS independent local tracking fences unknown tracking, retires drafts, conditionally retires own execution once, preserves passive/foreign motion and never replays");
        Console.WriteLine("PASS authoritative Go2 success/failure, three-second feedback, fresh Stop idle, stale resolved rejection, foreign motion and supersession");
    }
    static JObject SafetyState(ulong sequence=1,bool stopped=true,bool canResume=true,string? stopId="stop-one",ulong generation=1)
    {
        var state=FeedbackState(Backend(nav:"idle",outcome:null));state["source_generation"]=generation;var backend=(JObject)state["backend"]!;backend["connected"]=true;backend["safety_sequence"]=sequence;
        backend["safety"]=new JObject{["stopped"]=stopped,["can_resume"]=canResume,["stop_id"]=stopId};return state;
    }
    static async Task CheckResume()
    {
        double clock=10;var sent=new List<JObject>();using var client=new Go2DemoSession((value,_)=>{sent.Add(JObject.FromObject(value));return Task.CompletedTask;},()=>clock);
        client.Negotiate(JObject.Parse("{extensions:['go2_demo']}"));client.ReceiveState(State());await client.SetLocalTrackingValidAsync(true,CancellationToken.None);
        Need(client.CanPlan&&!client.SafetySupported&&!client.CanResume,"legacy protocol inferred a safety latch or Resume");
        await client.CandidateAsync(7,0,"/world/global_costmap","/world",123,new[]{1d,2d,0d},CancellationToken.None);
        client.ReceiveResult(new JObject{["request_id"]=sent.Last()["request_id"],["ok"]=true,["candidate_id"]="pre-stop-draft"});var retiredDraft=client.CandidateId;sent.Clear();
        client.ReceiveState(SafetyState());Need(client.Phase==Go2CandidatePhase.None&&client.CandidateId==null&&retiredDraft!=null,"new Stop did not retire an already frozen destination");await RejectedConfirm();
        async Task RejectedConfirm(){try{await client.ConfirmAsync(CancellationToken.None);throw new Exception("latched Stop accepted Confirm");}catch(InvalidOperationException){}}
        Need(client.Ready&&client.SafetyFresh&&client.SafetyStopped&&client.CanResume&&!client.CanPlan&&client.OutlineEligible,"latched stationary robot lost static outline or allowed navigation");
        async Task Rejected(Func<Task> action){try{await action();throw new Exception("unsafe operation admitted");}catch(InvalidOperationException){}}
        await Rejected(()=>client.CandidateAsync(7,0,"/world/global_costmap","/world",123,new[]{1d,2d,0d},CancellationToken.None));
        await client.HeartbeatAsync(CancellationToken.None);await client.SyncWorkspaceAsync(true,CancellationToken.None);await client.SetLocalTrackingValidAsync(false,CancellationToken.None);await client.SetLocalTrackingValidAsync(true,CancellationToken.None);
        Need(!sent.Any(v=>(string?)v["action"]=="resume"),"heartbeat, reveal or tracking recovery automatically resumed operation");
        await client.ResumeAsync(CancellationToken.None);var request=sent.Last();Need((string?)request["action"]=="resume"&&(string?)request["epoch"]=="epoch"&&(string?)request["stop_id"]=="stop-one"&&(ulong?)request["source_generation"]==1&&client.ResumePending&&!client.CanPlan,"Resume request lost authoritative binding");
        await Rejected(()=>client.ResumeAsync(CancellationToken.None));client.ReceiveResult(new JObject{["request_id"]=request["request_id"],["ok"]=true});
        Need(client.ResumePending&&!client.CanPlan,"send/result acknowledgement alone unlocked navigation");
        client.ReceiveState(SafetyState(2,false,false,null));Need(!client.ResumePending&&!client.SafetyStopped&&client.CanPlan&&client.Phase==Go2CandidatePhase.None&&!sent.Any(v=>(string?)v["action"]=="candidate"||(string?)v["action"]=="confirm"),"fresh canonical resume did not unlock manual planning or replayed a goal");
        client.ReceiveState(SafetyState(3,true,true,"new-stop"));Need(!client.CanPlan&&client.CanResume,"new explicit Stop failed to relatch");
        client.ReceiveState(SafetyState(2,false,false,null));Need(client.SafetyStopped&&!client.CanPlan,"out-of-order safety state released a newer Stop");
        clock+=2.01;client.ReceiveState(SafetyState(3,true,true,"new-stop"));Need(!client.SafetyFresh&&!client.CanResume&&!client.CanPlan,"repeated cached safety refreshed authoritative age");
        client.ReceiveState(SafetyState(4,true,true,"new-stop"));Need(client.CanResume,"fresh safety polling did not recover Resume");
        var leased=SafetyState(5,true,true,"new-stop");leased["backend"]!["interaction"]!["authority"]=new JObject{["controller_id"]="other"};client.ReceiveState(leased);Need(!client.CanResume,"foreign editing lease allowed Resume");
        var staleEpoch=SafetyState(5,true,true,"new-stop");staleEpoch["backend"]!["interaction"]!["epoch"]="different-epoch";client.ReceiveState(staleEpoch);Need(!client.SafetyFresh&&!client.CanResume,"cached safety crossed an interaction epoch without a fresh receipt");
        client.ReceiveState(SafetyState(6,true,false,"new-stop"));Need(!client.CanResume&&client.Reason=="Waiting for robot recovery…","unsafe native stopping did not retain disabled recovery state");
        client.ReceiveState(SafetyState(7,true,true,"new-stop"));await client.ResumeAsync(CancellationToken.None);var staleRequest=sent.Last()["request_id"]!.DeepClone();
        client.ReceiveState(SafetyState(8,true,true,"newer-stop"));client.ReceiveResult(new JObject{["request_id"]=staleRequest,["ok"]=true});Need(!client.ResumePending&&client.SafetyStopId=="newer-stop"&&!client.CanPlan,"late Resume result released a newer Stop");
        await client.ResumeAsync(CancellationToken.None);var timedRequest=sent.Last()["request_id"]!.DeepClone();clock+=Go2DemoSession.ResumeTimeoutSeconds;Need(!client.Tick()&&!client.ResumePending,"Resume timeout was treated as motion and triggered automatic Stop");
        Need(!sent.Any(v=>(string?)v["action"]=="stop"||(string?)v["action"]=="confirm"),"Resume failure/timeout issued global Stop or navigation");
        client.ReceiveResult(new JObject{["request_id"]=timedRequest,["ok"]=true});Need(client.SafetyStopped&&!client.CanPlan,"timed-out result unlocked planning");
        client.ReceiveState(SafetyState(9,true,true,"newer-stop"));await client.ResumeAsync(CancellationToken.None);var failedRequest=sent.Last()["request_id"]!.DeepClone();client.ReceiveResult(new JObject{["request_id"]=failedRequest,["ok"]=false,["reason"]="editing lease"});Need(!client.ResumePending&&client.SafetyStopped&&!client.CanPlan&&client.Reason=="Resume failed. Try again when safe.","silent/rejected Resume fabricated recovery");
        client.ReceiveState(SafetyState(10,true,true,"newer-stop"));await client.ResumeAsync(CancellationToken.None);int resumeCount=sent.Count(v=>(string?)v["action"]=="resume");await client.SetLocalTrackingValidAsync(false,CancellationToken.None);Need(!client.ResumePending&&!client.CanResume,"tracking loss retained a pending Resume gesture");client.ReceiveState(SafetyState(11,false,false,null));await client.SetLocalTrackingValidAsync(true,CancellationToken.None);Need(client.CanPlan&&sent.Count(v=>(string?)v["action"]=="resume")==resumeCount,"tracking restore replayed Resume rather than waiting for canonical state");
        client.ReceiveState(SafetyState(12,true,true,"newer-stop"));await client.ResumeAsync(CancellationToken.None);var oldSourceRequest=sent.Last()["request_id"]!.DeepClone();client.ReceiveState(SafetyState(1,true,true,"new-backend",2));client.ReceiveResult(new JObject{["request_id"]=oldSourceRequest,["ok"]=true});Need(!client.ResumePending&&client.SafetyStopId=="new-backend"&&!client.CanPlan,"reconnect replayed or admitted an old Resume");
        var missing=SafetyState(2,true,true,"new-backend",2);((JObject)missing["backend"]!).Remove("safety");client.ReceiveState(missing);Need(client.SafetySupported&&!client.SafetyFresh&&!client.CanResume&&!client.CanPlan,"advertised policy disappearance silently downgraded safety");
        client.ReceiveState(SafetyState(3,true,true,"new-backend",2));await client.StopAsync(CancellationToken.None);Need((string?)sent.Last()["action"]=="stop"&&!client.ResumePending,"explicit STOP unavailable while Resume was offered");
        var bad=SafetyState(4,true,true,"new-backend",2);bad["backend"]!["safety"]!["stop_id"]="";try{client.ReceiveState(bad);throw new Exception("malformed safety accepted");}catch(System.IO.InvalidDataException){}Need(client.SafetyStopId=="new-backend","malformed safety partially mutated accepted facts");
        Console.WriteLine("PASS explicit identity-bound Resume, canonical safety freshness, legacy compatibility, static latched outline, no automatic resume/replay, timeout/new Stop/source fences");
    }
    public static async Task Run()
    {
        double now=10;var sent=new List<JObject>();using var session=new Go2DemoSession((value,_)=>{sent.Add(JObject.FromObject(value));return Task.CompletedTask;},()=>now);
        session.Negotiate(JObject.Parse("{extensions:['go2_demo']}"));session.ReceiveState(State());await session.SetLocalTrackingValidAsync(true,CancellationToken.None);
        async Task Candidate(){await session.CandidateAsync(7,0,"/world/global_costmap","/world",123,new[]{1d,2d,0d},CancellationToken.None);}
        void Accept(){session.ReceiveResult(new JObject{["type"]="go2_result",["request_id"]=sent.Last()["request_id"],["ok"]=true,["candidate_id"]="one-use",["candidate_position"]=new JArray(1.1,2.1,0),["expires_in_ms"]=10000});}
        await Candidate();Need(sent.Count==1&&(string?)sent[0]["action"]=="candidate","selection executed navigation");Accept();Need(session.Phase==Go2CandidatePhase.Frozen&&session.CandidatePosition![0]==1.1,"effective destination not shown");
        var exposed=session.CandidatePosition!;exposed[0]=900;Need(session.CandidatePosition![0]==1.1,"caller mutated frozen candidate");
        await session.ConfirmAsync(CancellationToken.None);try{await session.ConfirmAsync(CancellationToken.None);throw new Exception("duplicate Confirm admitted");}catch(InvalidOperationException){}
        Need(sent.Count(v=>(string?)v["action"]=="confirm")==1,"Confirm did not execute once");session.ReceiveResult(new JObject{["request_id"]=sent.Last()["request_id"],["ok"]=true});Need(session.Phase==Go2CandidatePhase.Executing,"submission acknowledgement lost");
        session.ReceiveState(State());Need(session.Phase==Go2CandidatePhase.Executing&&session.MotionUncertain,"cached stationary snapshot cleared a submitted goal");
        var moving=State();moving["motion_phase"]="executing";moving["outline_eligible"]=false;session.ReceiveState(moving);Need(!session.OutlineEligible&&session.Phase==Go2CandidatePhase.Executing,"motion did not suppress outline");var stopped=State();stopped["reacquisition_generation"]=2UL;session.ReceiveState(stopped);Need(session.Phase==Go2CandidatePhase.None,"authoritative stop did not release lifecycle");
        var detectorRestart=State();detectorRestart["reacquisition_generation"]=2UL;detectorRestart["detector_status"]=new JObject{["available"]=false,["reason"]="Detector unavailable; restarting"};session.ReceiveState(detectorRestart);Need(session.Ready&&session.CanPlan&&!session.DetectorAvailable&&session.DetectorReason=="Detector unavailable; restarting","worker restart disabled navigation or concealed status");session.ReceiveState(stopped);Need(session.DetectorAvailable,"detector recovery was not observed");
        await Candidate();Accept();await session.CancelAsync(CancellationToken.None);Need(sent.Count(v=>(string?)v["action"]=="confirm")==1,"Cancel executed a goal");
        await Candidate();Accept();now+=10;Need(session.Tick()&&session.Phase==Go2CandidatePhase.None,"10s expiry did not retire candidate");
        await Candidate();var stale=(JToken)sent.Last()["request_id"]!.DeepClone();session.ReceiveState(State(2));session.ReceiveResult(new JObject{["request_id"]=stale,["ok"]=true,["candidate_id"]="stale"});Need(session.Phase==Go2CandidatePhase.None,"backend restart revived a late grant");session.ReceiveState(State(1));Need(session.SourceGeneration==2,"old backend generation returned after restart");
        var stationaryAgain=State(2);stationaryAgain["reacquisition_generation"]=3UL;session.ReceiveState(stationaryAgain);
        await Candidate();Accept();await session.WorkspaceAsync(false,CancellationToken.None);Need(session.Phase==Go2CandidatePhase.None&&(string?)sent.Last()["action"]=="workspace"&&(bool?)sent.Last()["visible"]==false,"hide retained draft");
        var afterHide=State(2);afterHide["reacquisition_generation"]=4UL;session.ReceiveState(afterHide);
        await Candidate();now+=3;Need(session.Tick()&&session.Phase==Go2CandidatePhase.None,"lost request remained pending forever");
        Need(sent.Count(v=>(string?)v["action"]=="confirm")==1,"recovery replayed command");
        await CheckOutcomes();
        await CheckResume();
        Console.WriteLine("PASS Go2 bounded single-use candidates, effective target, cancellation, expiry, motion suppression, backend restart, hiding and lost-response retirement");
    }
}
