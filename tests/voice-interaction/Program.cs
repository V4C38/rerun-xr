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
