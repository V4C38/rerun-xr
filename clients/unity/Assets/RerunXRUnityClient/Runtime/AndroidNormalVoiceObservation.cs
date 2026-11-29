using System;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Assistant;
using UnityEngine;

namespace RerunXR.Presentation
{
    /// <summary>Opt-in observation of human use of the normal sphere. Never activates input or changes app navigation.</summary>
    public sealed class AndroidNormalVoiceObservation : MonoBehaviour
    {
#if UNITY_ANDROID && DEVELOPMENT_BUILD && !UNITY_EDITOR
        NarratorCoordinator narrator;
        string runId,stage="awaiting_normal_sphere_flow",lastReport;
        double deadline;
        long observedActivation,captureBaseline,transcriptBaseline,modelBaseline,startBaseline,completionBaseline;
        AssistantStamp turn;
        bool haveTurn,finished,sphereActivated,listening,capture,transcript,modelResponse,thinking,userCaption,statusCaption,responseStarted,responseCaption,responseCompleted;
        int attempts;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Initialize()
        {
            using var unity=new AndroidJavaClass("com.unity3d.player.UnityPlayer");using var activity=unity.GetStatic<AndroidJavaObject>("currentActivity");using var intent=activity.Call<AndroidJavaObject>("getIntent");
            if(!intent.Call<bool>("getBooleanExtra","rerun_xr_observe_normal_voice",false)||Resources.Load<TextAsset>("RerunXRPrivate/OpenAI")==null)return;
            if(FindFirstObjectByType<AndroidNormalVoiceObservation>()!=null)return;
            var host=new GameObject("Normal voice observation");DontDestroyOnLoad(host);var observation=host.AddComponent<AndroidNormalVoiceObservation>();observation.runId=intent.Call<string>("getStringExtra","rerun_xr_private_voice_run_id");
        }
        void Start(){deadline=Time.realtimeSinceStartupAsDouble+360;Report("running");}
        bool SameTurn(AssistantStamp value)=>haveTurn&&value.SourceGeneration==turn.SourceGeneration&&value.IntentRevision==turn.IntentRevision&&value.TurnId==turn.TurnId;
        void StateChanged(AssistantSnapshot state)
        {
            if(finished)return;
            if(state.Listening&&!SameTurn(state.Stamp)){
                turn=state.Stamp;haveTurn=true;attempts++;listening=true;sphereActivated=narrator.SphereActivationReceipt>observedActivation;observedActivation=narrator.SphereActivationReceipt;
                capture=transcript=modelResponse=thinking=userCaption=statusCaption=responseStarted=responseCaption=responseCompleted=false;
                captureBaseline=narrator.CaptureAdmissionReceipt;transcriptBaseline=narrator.TranscriptReceipt;modelBaseline=narrator.ModelResponseReceipt;
                startBaseline=narrator.AgentResponseStartReceipt;completionBaseline=narrator.AgentResponseCompletionReceipt;
                stage="observing_normal_capture";Report("running");
            }else if(haveTurn&&!SameTurn(state.Stamp)){
                haveTurn=false;stage="awaiting_normal_sphere_retry";Report("running");
            }
        }
        void LateUpdate()
        {
            if(finished)return;
            if(Time.realtimeSinceStartupAsDouble>=deadline){finished=true;Report("failed","normal_flow_timeout");return;}
            if(narrator==null){
                narrator=FindFirstObjectByType<NarratorCoordinator>();if(narrator==null)return;
                observedActivation=narrator.SphereActivationReceipt;narrator.Coordinator.Changed+=StateChanged;
            }
            observedActivation=narrator.SphereActivationReceipt;
            if(!haveTurn)return;
            var state=narrator.Coordinator.State;if(!SameTurn(state.Stamp))return;
            capture|=narrator.CaptureAdmissionReceipt>captureBaseline;
            transcript|=narrator.TranscriptReceipt>transcriptBaseline;
            modelResponse|=narrator.ModelResponseReceipt>modelBaseline;
            thinking|=transcript&&state.ModelPending;
            statusCaption|=narrator.StatusCaptionVisible;
            userCaption|=transcript&&state.ModelPending&&narrator.UserTranscriptCaptionVisible&&narrator.TranscriptCaptionLineLimit==2;
            responseStarted|=narrator.AgentResponseStartReceipt>startBaseline;
            responseCaption|=responseStarted&&state.SpeechPlaying&&narrator.VoicePlaybackOrigin=="openai"&&narrator.AgentResponseCaptionVisible&&narrator.TranscriptCaptionLineLimit==2;
            responseCompleted|=responseStarted&&narrator.AgentResponseCompletionReceipt>completionBaseline;
            if(responseStarted)stage="observing_normal_response";else if(transcript)stage="observing_normal_model";
            if(sphereActivated&&listening&&capture&&transcript&&modelResponse&&thinking&&statusCaption&&userCaption&&responseStarted&&responseCaption&&responseCompleted){finished=true;stage="complete";Report("passed");Debug.Log("RERUN_XR_NORMAL_VOICE_OBSERVATION_PASS");}
            else Report("running");
        }
        void Report(string result,string reason=null)
        {
            var evidence=new JObject{["run_id"]=runId,["result"]=result,["stage"]=stage,["reason"]=reason==null?JValue.CreateNull():new JValue(reason),
                ["scope"]="Human normal sphere activation through production capture, narrator, coordinator/model, two-line captions and live PCM playback; observation only",
                ["normal_flow_requested"]=true,["normal_ui_observation"]=true,["sphere_activated"]=sphereActivated,["listening_observed"]=listening,
                ["capture_admitted"]=capture,["transcript_received"]=transcript,["thinking_observed"]=thinking,["model_response_received"]=modelResponse,["status_caption_observed"]=statusCaption,
                ["user_caption_observed"]=userCaption,["agent_response_started"]=responseStarted,["agent_caption_observed"]=responseCaption,["agent_response_completed"]=responseCompleted,
                ["pipeline_status"]=narrator?.VoiceDiagnosticStatus,["caption_line_limit"]=narrator?.TranscriptCaptionLineLimit??0,["attempts"]=attempts,["same_turn_evidence"]=haveTurn,
                ["hardware_verified"]=result=="passed",["android_runtime_verified"]=result=="passed",["utterance_recorded"]=false,["credentials_recorded"]=false};
            string encoded=evidence.ToString(Formatting.Indented);if(encoded==lastReport)return;
            try{File.WriteAllText(Path.Combine(Application.persistentDataPath,"normal-voice-observation.json"),encoded);lastReport=encoded;}catch(IOException){Debug.LogWarning("RERUN_XR_NORMAL_VOICE_REPORT_UNAVAILABLE");}
        }
        void OnDestroy(){if(narrator!=null)narrator.Coordinator.Changed-=StateChanged;}
#endif
    }
}
