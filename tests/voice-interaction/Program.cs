using RerunXR.Client.Assistant;
var cases=new[]{
    ("idle begins capture",false,false,false,false,false,AssistantVoiceActivation.StartCapture),
    ("recording tap finishes",false,true,false,false,false,AssistantVoiceActivation.FinishCapture),
    ("endpoint wins before stop tap",false,true,true,false,false,AssistantVoiceActivation.AwaitResult),
    ("transcription ownership survives reducer transition",false,false,true,false,false,AssistantVoiceActivation.AwaitResult),
    ("fast transcription wins before stop tap",false,false,false,true,false,AssistantVoiceActivation.AwaitResult),
    ("answer buffering wins before stop tap",false,false,false,false,true,AssistantVoiceActivation.AwaitResult),
    ("permission request cancellation explicit",true,true,false,false,false,AssistantVoiceActivation.CancelPermission)
};
foreach(var (label,permission,listening,transcribing,model,preparing,expected) in cases){
    var actual=AssistantVoiceActivationPolicy.Resolve(permission,listening,transcribing,model,preparing);
    if(actual!=expected)throw new Exception(label+": "+actual+" != "+expected);
}
Console.WriteLine("VOICE_INTERACTION_POLICY_PASS cases="+cases.Length+" endpoint_stop_race=preserves_result explicit_cancel=permission");
var passiveCases=new[]{
    ("capture",false,false,true,false,false,true),
    ("model or tool narration",false,false,false,true,false,true),
    ("human answer buffering or playback",false,false,false,false,true,true),
    ("transcription owner",true,false,false,false,false,true),
    ("permission owner",false,true,false,false,false,true),
    ("idle authored narration",false,false,false,false,false,false)
};
foreach(var (label,request,permission,listening,model,answer,preserve) in passiveCases)
    if(AssistantVoiceInteractionPolicy.PreserveQuestion(request,permission,listening,model,answer)!=preserve)throw new Exception("Passive UI policy: "+label);
Console.WriteLine("VOICE_PASSIVE_UI_POLICY_PASS cases="+passiveCases.Length+" capture=model=answer=permission=preserved idle_authored=interruptible");

var narration=new AuthoredNarrationLedger();string logical="tour:1:move";
if(!narration.Prepare(logical)||narration.Prepare(logical))throw new Exception("Duplicate cue admitted before PCM starts");
narration.Started(logical);narration.Paused(logical);
if(!narration.IsInFlight(logical)||narration.CanStart(logical))throw new Exception("Pause released narration ownership");
narration.Started(logical);narration.Complete(logical);
if(!narration.Completed(logical)||narration.CanStart(logical))throw new Exception("Completed cue replayed after visual/source revision");
narration.Retire(logical);if(!narration.Completed(logical))throw new Exception("Retirement erased actual completion");
string skipped="tour:1:scale";narration.Prepare(skipped);narration.Retire(skipped);narration.Started(skipped);narration.Complete(skipped);
if(!narration.Finished(skipped)||narration.Completed(skipped)||narration.CanStart(skipped))throw new Exception("Stale callback revived retired step");
narration.Reset();if(!narration.Prepare("tour:2:move"))throw new Exception("Deliberate new tour failed to narrate");
Console.WriteLine("AUTHORED_NARRATION_LEDGER_PASS duplicate_preparation=blocked pause=resumable completion=durable retired_callbacks=ignored new_tour=allowed");
