#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Assistant;
using RerunXR.Presentation;
using TMPro;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;

namespace RerunXR.Spikes.Editor
{
    /// <summary>Production renderer qualification. Speech envelope and chart inputs are explicitly software fixtures.</summary>
    public static class AssistantNarratorVerification
    {
        const BindingFlags Fields=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
        static void Need(bool condition,string message){if(!condition)throw new InvalidOperationException("Assistant presentation: "+message);}
        static byte[] GlyphAlphas(TMP_Text text)=>text.textInfo.characterInfo.Take(text.textInfo.characterCount).Where(character=>character.isVisible).Select(character=>text.textInfo.meshInfo[character.materialReferenceIndex].colors32[character.vertexIndex].a).ToArray();
        static void VerifyReadingPreservesReveal(NarrativeScreen screen,TMP_Text text)
        {
            var before=GlyphAlphas(text);Need(before.Length>0,"narration fixture has no glyph geometry");
            Need(screen.TryReadingPosition(.35f,out _),"visible narration has no reading position");var protectedUi=new List<RectTransform>();screen.CollectNarrationProtectedUi(protectedUi);
            Need(protectedUi.Count>0&&before.SequenceEqual(GlyphAlphas(text)),"reading anchor/UI protection rebuilt and exposed hidden or revealing glyphs");
        }
        static void VerifyNarrationReceipts(NarratorCoordinator narrator,JObject report)
        {
            // Explicit coordinator receipt fixture. Availability comes from verified bundled cloud PCM,
            // so no private credential, HTTP request, or local inference is needed. Receipt transitions
            // below are software inputs; actual playback completion is qualified by the DSP walkthrough.
            var authored=AuthoredNarrationCatalogue.Current.Get("tour.introduction");
            Need(AuthoredNarrationCatalogue.Current.TryGet(authored.Text,authored.Language,out var recording)&&recording.Clip.samples>0&&recording.PcmSha256.Length==64,"receipt fixture lacks verified bundled PCM");
            long priorStart=narrator.VoicePlaybackStartReceipt,priorCompletion=narrator.VoicePlaybackCompletionReceipt;
            var previous=SynchronizationContext.Current;SynchronizationContext.SetSynchronizationContext(null);
            try{
                var stamp=narrator.Coordinator.Stamp;var cue=new NarrationCue("fixture:exact-voice",authored.Text,NarrationSource.AgentResponse,authored.Language);var pending=narrator.SpeakCueAsync(stamp,cue,CancellationToken.None);
                Need(!pending.IsCompleted,"synthesis acceptance completed narration task");Need(narrator.Coordinator.TrySpeechPlaybackStarted(stamp,cue.Id),"playback receipt fixture rejected");Need(!pending.IsCompleted,"playback start completed narration task");Need(narrator.Coordinator.TryFinishSpeech(stamp,cue.Id),"completion receipt fixture rejected");Need(SpinWait.SpinUntil(()=>pending.IsCompleted,1000)&&pending.GetAwaiter().GetResult(),"exact completed cue did not resolve narration task");
                Need(narrator.VoicePlaybackStartReceipt==priorStart&&narrator.VoicePlaybackCompletionReceipt==priorCompletion,"coordinator software receipts fabricated audio playback receipts");
                using var canceled=new CancellationTokenSource();stamp=narrator.Coordinator.Stamp;var old=narrator.SpeakCueAsync(stamp,new NarrationCue("fixture:old-voice",authored.Text,NarrationSource.AgentResponse,authored.Language),canceled.Token);canceled.Cancel();Need(SpinWait.SpinUntil(()=>old.IsCompleted,1000)&&old.IsCanceled,"caller cancellation did not cancel narration task");
                narrator.InterruptVoice();var newerStamp=narrator.Coordinator.Stamp;var newer=narrator.SpeakCueAsync(newerStamp,new NarrationCue("fixture:new-voice",authored.Text,NarrationSource.AgentResponse,authored.Language),CancellationToken.None);typeof(NarratorCoordinator).GetMethod("Update",Fields).Invoke(narrator,null);Need(narrator.Coordinator.State.ActiveSpeech?.Id=="fixture:new-voice","stale cancellation canceled newer cue");
                var rejected=narrator.SpeakCueAsync(newerStamp,new NarrationCue("fixture:busy-voice",authored.Text,NarrationSource.AgentResponse,authored.Language),CancellationToken.None);Need(rejected.IsCompleted&&!rejected.GetAwaiter().GetResult(),"busy narration queued another cue");narrator.InterruptVoice();Need(SpinWait.SpinUntil(()=>newer.IsCompleted,1000)&&newer.IsCanceled,"intent supersession did not cancel narration task");report["exact_narration_completion_software_fixture"]=true;report["receipt_fixture_bundled_pcm"]=new JObject{["id"]=authored.Id,["frames"]=recording.Clip.samples,["pcm_sha256"]=recording.PcmSha256,["network_required"]=false};
            }finally{SynchronizationContext.SetSynchronizationContext(previous);}
        }
        static void VerifyActivityContinuity(NarratorCoordinator narrator,Camera camera,JObject report){
            var orb=(NarratorOrbPresenter)typeof(NarratorCoordinator).GetField("orb",Fields).GetValue(narrator);var exclusions=Array.Empty<RectTransform>();
            for(int i=0;i<120;i++)orb.Advance(camera,null,1f/60,0,false,false,false);
            float idle=orb.InteriorActivity,before=orb.InteriorPhase;orb.Advance(camera,null,1f/60,0,false,true,false);
            Need(orb.InteriorActivity>idle&&orb.InteriorActivity-idle<.1f,"active interior brightness jumps on selection");Need(orb.InteriorPhase>before&&orb.InteriorPhase-before<.035f,"active interior resets its phase");
            for(int i=0;i<120;i++)orb.Advance(camera,null,1f/60,.5f,false,true,false);
            Need(orb.InteriorActivity>.99f,"active interior does not reach its brighter state");float active=orb.InteriorActivity;before=orb.InteriorPhase;
            for(int i=0;i<120;i++)orb.Advance(camera,null,1f/60,0,false,true,false);
            float low=float.PositiveInfinity,high=0;for(int i=0;i<180;i++){orb.Advance(camera,null,1f/60,0,false,true,false);low=Mathf.Min(low,orb.Scale);high=Mathf.Max(high,orb.Scale);}
            Need(high-low>.008f&&low>1.33f&&high<1.37f,"silent listening lacks its restrained smooth scale pulse");active=orb.InteriorActivity;before=orb.InteriorPhase;
            orb.Advance(camera,null,1f/60,0,false,false,false);
            Need(active-orb.InteriorActivity<.1f&&orb.InteriorActivity>.85f,"interior activity disappears abruptly");Need(orb.InteriorPhase>before&&orb.InteriorPhase-before<.08f,"deactivation jumps interior phase");
            before=orb.InteriorPhase;orb.Advance(camera,null,.02f,1,true,true,false);Need(orb.InteriorPhase==before,"Reduced Motion advances the interior currents");
            report["interior_activity_continuous_software_fixture"]=true;
        }
        static void VerifySphereDrag(TimelinePointerInput input,NarratorCoordinator narrator,Camera camera,JObject report)
        {
            var sphereGuard=(ButtonActivationGuard)typeof(NarratorCoordinator).GetField("sphereAdmission",Fields).GetValue(narrator);
            void AgeAdmission(){typeof(ButtonActivationGuard).GetField("visible",Fields).SetValue(sphereGuard,true);typeof(ButtonActivationGuard).GetField("appeared",Fields).SetValue(sphereGuard,Time.realtimeSinceStartupAsDouble-1);}
            var stamp=narrator.Coordinator.Stamp;Ray At()=>new Ray(camera.transform.position,(narrator.SpherePosition-camera.transform.position).normalized);
            typeof(ButtonActivationGuard).GetField("visible",Fields).SetValue(sphereGuard,false);
            input.SubmitRay(At(),true,4,1);Need(input.WaitingForInputRelease&&!(bool)typeof(TimelinePointerInput).GetField("spherePressed",Fields).GetValue(input),"early sphere press bypassed shared admission");
            AgeAdmission();input.SubmitRay(At(),true,4,2);Need(input.WaitingForInputRelease&&narrator.Coordinator.Stamp.Equals(stamp),"holding rejected sphere press activated after delay");
            input.SubmitRay(At(),false,4,3);input.SubmitRay(At(),true,4,4);Need((bool)typeof(TimelinePointerInput).GetField("spherePressed",Fields).GetValue(input),"fresh sphere press after physical release was not admitted");input.CancelCapturedInput();
            report["sphere_admission_early_press_requires_physical_release"]=true;
            input.SubmitRay(At(),true,4,10);input.SubmitRay(At(),true,4,12.99);
            Need(narrator.Coordinator.Stamp.Equals(stamp)&&!narrator.Coordinator.State.Listening,"holding the sphere activated voice before release");
            input.SubmitRay(At(),true,4,13.01);var before=narrator.SpherePosition;
            var moved=new Ray(camera.transform.position+Vector3.right*.25f,(before-camera.transform.position).normalized);
            input.SubmitRay(moved,true,4,13.1);Need(Vector3.Distance(narrator.SpherePosition,before)<.00001f,"sphere drag bypassed presentation smoothing");
            for(int frame=0;frame<300;frame++)narrator.AdvanceVisuals(1f/60,0);
            Need(narrator.SpherePosition.x>before.x+.2f,"three-second hold did not drag the sphere");input.SubmitRay(moved,false,4,13.2);
            for(int frame=0;frame<300;frame++)narrator.AdvanceVisuals(1f/60,0);var placed=narrator.SpherePosition;
            for(int frame=0;frame<120;frame++)narrator.AdvanceVisuals(1f/60,0);
            Need(Vector3.Distance(placed,narrator.SpherePosition)<.00001f&&narrator.Coordinator.Stamp.Equals(stamp),"released drag moved or activated voice");
            input.SubmitRay(At(),true,4,20);input.SubmitRay(At(),true,4,23.01);input.CancelCapturedInput();
            var canceled=narrator.SpherePosition;input.SubmitRay(new Ray(camera.transform.position,Vector3.back),false,4,23.2);
            Need(narrator.Coordinator.Stamp.Equals(stamp)&&Vector3.Distance(canceled,narrator.SpherePosition)<.00001f,"tracking loss converted drag into a tap");
            input.SubmitRay(At(),true,4,30);input.SubmitRay(At(),true,2,30.1);input.SubmitRay(At(),false,2,30.2);
            Need(narrator.Coordinator.Stamp.Equals(stamp),"input-source switch leaked a pending sphere tap");
            input.SubmitRay(At(),true,4,40);
            typeof(TimelinePointerInput).GetMethod("OnApplicationFocus",Fields).Invoke(input,new object[]{false});
            Need(input.WaitingForInputRelease,"focus loss did not fence pending sphere tap");
            typeof(TimelinePointerInput).GetMethod("OnApplicationFocus",Fields).Invoke(input,new object[]{true});
            input.SubmitRay(At(),true,4,41);input.SubmitRay(At(),false,4,41.1);
            Need(narrator.Coordinator.Stamp.Equals(stamp)&&!input.WaitingForInputRelease,"focus recovery converted interrupted sphere press into voice activation");
            report["sphere_focus_loss_cancels_without_activation"]=true;
            report["three_second_drag_no_voice_activation_and_cancel_safe"]=true;
        }
        static void VerifyCaptureAdmission(NarratorCoordinator narrator,JObject report)
        {
            var client=(LocalSpeechClient)typeof(NarratorCoordinator).GetField("speech",Fields).GetValue(narrator);
            var type=typeof(LocalSpeechClient);var receive=type.GetMethod("Receive",Fields);var check=type.GetMethod("CheckedCapture",Fields);var read=type.GetMethod("ReadCapture",BindingFlags.Static|BindingFlags.NonPublic);
            void Deliver(JObject value){value["configuration_id"]="fixture";receive.Invoke(client,new object[]{value});}
            string root=Path.Combine(Path.GetTempPath(),"rerun-capture-check-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
            try{
                type.GetField("cacheRoot",Fields).SetValue(client,root);type.GetField("captureIdentity",Fields).SetValue(client,"fixture");
                long generation=(long)type.GetField("generation",Fields).GetValue(client);string owned=Path.Combine(root,"capture-fixture-"+generation+".wav");
                File.WriteAllBytes(owned,new byte[44]);Need((string)check.Invoke(client,new object[]{owned,generation})==owned,"owned canonical capture rejected");
                foreach(string invalid in new[]{Path.Combine(root,"capture-other-"+generation+".wav"),Path.Combine(root,"..",Path.GetFileName(owned)),owned+".wav"}){
                    bool rejected=false;try{check.Invoke(client,new object[]{invalid,generation});}catch(TargetInvocationException error){rejected=error.InnerException is InvalidDataException;}Need(rejected,"capture ownership/path admitted unrelated file");
                }
                bool malformed=false;try{read.Invoke(null,new object[]{owned});}catch(TargetInvocationException error){malformed=error.InnerException is InvalidDataException||error.InnerException is AssistantProviderException;}Need(malformed,"malformed WAV reached transcription");
                // Stale and duplicate terminal events cannot enter transcription or delete current capture.
                Deliver(new JObject{["type"]="recording",["generation"]=generation-1,["path"]=owned});
                Deliver(new JObject{["type"]="recording",["generation"]=generation,["path"]=owned});
                Need(File.Exists(owned)&&!client.Transcribing,"stale/unsolicited result altered active capture");
                var decode=type.GetMethod("DecodeCaptureEvent",BindingFlags.Static|BindingFlags.NonPublic);
                foreach(string invalid in new[]{"{",new string('x',4097),"{\"type\":3,\"generation\":0}","{\"type\":\"recording\",\"generation\":\"0\"}"}){bool rejected=false;try{decode.Invoke(null,new object[]{invalid});}catch(TargetInvocationException){rejected=true;}Need(rejected,"malformed capture event decoded");}
                // A duplicate delivery while transcription owns a capture must leave it untouched.
                type.GetProperty("Transcribing").SetValue(client,true);
                Deliver(new JObject{["type"]="recording",["generation"]=generation,["path"]=owned});
                Need(File.Exists(owned),"duplicate result deleted a capture being transcribed");Deliver(new JObject{["type"]="input_empty",["generation"]=generation});Need(client.Transcribing&&File.Exists(owned),"duplicate empty terminal event canceled owned transcription");type.GetProperty("Transcribing").SetValue(client,false);
                using(var canceled=new CancellationTokenSource()){
                    canceled.Cancel();var transcribe=type.GetMethod("TranscribeCapture",Fields);
                    var task=(Task<string>)transcribe.Invoke(client,new object[]{null,owned,generation,canceled.Token});
                    Need(SpinWait.SpinUntil(()=>task.IsCompleted,1000)&&task.IsCanceled&&!File.Exists(owned),"canceled transcription leaked its owned capture");
                }
                // Reconfiguration cannot redirect cleanup away from the immutable admitted owner.
                File.WriteAllBytes(owned,new byte[44]);var ownedType=type.GetNestedType("OwnedCapture",BindingFlags.NonPublic);
                var ownership=Activator.CreateInstance(ownedType,BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{root,"fixture",owned,generation},null);
                type.GetField("captureIdentity",Fields).SetValue(client,"replacement");ownedType.GetMethod("Delete",Fields).Invoke(ownership,null);
                Need(!File.Exists(owned),"reconfiguration leaked an earlier owned capture");type.GetField("captureIdentity",Fields).SetValue(client,"fixture");
                // Metadata rejection must delete only its independently verified owned path.
                File.WriteAllBytes(owned,new byte[44]);type.GetProperty("Listening").SetValue(client,true);
                bool metadataRejected=false;try{Deliver(new JObject{["type"]="recording",["generation"]=generation,["path"]=owned,["sample_rate"]=8000,["samples"]=3200,["speech_frames"]=3200,["has_speech"]=true});}catch(TargetInvocationException error){metadataRejected=error.InnerException is InvalidDataException;}
                Need(metadataRejected&&!File.Exists(owned),"metadata rejection leaked owned WAV");
                type.GetProperty("Listening").SetValue(client,false);
                File.WriteAllBytes(owned,new byte[44]);receive.Invoke(client,new object[]{new JObject{["configuration_id"]="previous",["type"]="recording",["generation"]=generation,["path"]=owned}});
                Need(File.Exists(owned)&&!client.Transcribing,"old configuration delivered into current capture owner");
                // Callback failure cleans the admitted capture before returning to the bounded pump error.
                File.WriteAllBytes(owned,new byte[44]);type.GetProperty("Listening").SetValue(client,true);
                Action fail=()=>throw new InvalidOperationException("fixture");client.CaptureStopped+=fail;
                try{bool rejected=false;try{Deliver(new JObject{["type"]="recording",["generation"]=generation,["path"]=owned,["sample_rate"]=16000,["samples"]=3200,["speech_frames"]=3200,["has_speech"]=true});}catch(TargetInvocationException){rejected=true;}Need(rejected&&!File.Exists(owned),"callback failure leaked admitted capture");}
                finally{client.CaptureStopped-=fail;client.Cancel();}
                foreach(string errorType in new[]{"transport_error","decoding_error","unavailable"}){
                    long current=(long)type.GetField("generation",Fields).GetValue(client);type.GetProperty("Listening").SetValue(client,true);
                    Deliver(new JObject{["type"]=errorType,["generation"]=current-1});Need(client.Listening,"stale native error canceled current listening");
                    Deliver(new JObject{["type"]=errorType,["generation"]=current});Need(!client.Listening,"current native error waited for the capture timeout");
                    Need(client.Status==UiLocalization.Text(errorType=="transport_error"?"Microphone capture transport failed":errorType=="decoding_error"?"Microphone result decoding failed":"The microphone is unavailable"),"native error lost its bounded category");
                }
                var accepted=(JObject)decode.Invoke(null,new object[]{new JObject{["configuration_id"]="fixture",["type"]="recording",["generation"]=1}.ToString()});Need((string)accepted["configuration_id"]=="fixture","fenced native event decoding failed");
                report["microphone_canonical_ownership_malformed_duplicate_cancel_callback_software_fixture"]=true;
                report["microphone_reconfigure_cleanup_metadata_reject_and_native_errors"]=true;
            }finally{Directory.Delete(root,true);type.GetField("cacheRoot",Fields).SetValue(client,null);type.GetField("captureIdentity",Fields).SetValue(client,null);}
        }
        static void VerifyVoiceStopProgress(NarratorCoordinator narrator,JObject report)
        {
            var client=(LocalSpeechClient)typeof(NarratorCoordinator).GetField("speech",Fields).GetValue(narrator);var type=typeof(LocalSpeechClient);
            client.Cancel();type.GetProperty("Listening").SetValue(client,true);type.GetField("captureDeadline",Fields).SetValue(client,Time.realtimeSinceStartupAsDouble+35);
            long generation=(long)type.GetField("generation",Fields).GetValue(client);client.FinishListening();double deadline=(double)type.GetField("captureDeadline",Fields).GetValue(client);client.FinishListening();
            Need(client.FinishRequested&&(long)type.GetField("generation",Fields).GetValue(client)==generation&&deadline<=Time.realtimeSinceStartupAsDouble+5.01,"stop request canceled capture or lacked bounded terminal deadline");
            type.GetProperty("Listening").SetValue(client,false);type.GetProperty("Transcribing").SetValue(client,true);var stamp=narrator.Coordinator.BeginListening();
            narrator.ActivateVoice();Need(narrator.Coordinator.IsCurrent(stamp)&&client.Transcribing&&(long)type.GetField("generation",Fields).GetValue(client)==generation,"stop tap canceled automatically ended capture while transcribing");
            type.GetProperty("Transcribing").SetValue(client,false);Need(narrator.Coordinator.TryTranscriptReady(stamp),"model progress fixture rejected");narrator.ActivateVoice();Need(narrator.Coordinator.IsCurrent(stamp)&&narrator.Coordinator.State.ModelPending,"late stop tap restarted capture after fast transcription");
            SetField("voiceRequestActive",true);SetField("voiceRequestStamp",stamp);SetField("voiceRequestStage","model");SetField("voiceStageDeadline",Time.realtimeSinceStartupAsDouble-1);typeof(NarratorCoordinator).GetMethod("ObserveVoiceProgress",Fields).Invoke(narrator,null);
            Need(narrator.Coordinator.State.LastError!=null&&narrator.StatusCaptionVisible&&!(bool)typeof(NarratorCoordinator).GetField("voiceRequestActive",Fields).GetValue(narrator),"orphaned model progress timed out without a visible error");
            narrator.InterruptVoice();report["stop_tap_preserves_transcribing_and_model_progress"]=true;report["native_finish_and_orphan_progress_have_bounded_errors"]=true;
            void SetField(string name,object value)=>typeof(NarratorCoordinator).GetField(name,Fields).SetValue(narrator,value);
        }
        static void VerifyPassiveVoiceInteraction(NarratorCoordinator narrator,JObject report)
        {
            narrator.InterruptVoice(fadeSeconds:0);var type=typeof(NarratorCoordinator);var client=(LocalSpeechClient)type.GetField("speech",Fields).GetValue(narrator);var local=typeof(LocalSpeechClient);
            var stamp=narrator.Coordinator.BeginListening();local.GetProperty("Transcribing").SetValue(client,true);
            long generation=(long)local.GetField("generation",Fields).GetValue(client);narrator.UserInteraction();
            Need(narrator.Coordinator.IsCurrent(stamp)&&client.Transcribing&&(long)local.GetField("generation",Fields).GetValue(client)==generation,"passive panel gesture canceled transcription");
            local.GetProperty("Transcribing").SetValue(client,false);Need(narrator.Coordinator.TryTranscriptReady(stamp),"passive model fixture admission failed");narrator.ShowTranscript("What am I seeing here?");narrator.UserInteraction(new AssistantFocus("ui-moved","Panel moved",AssistantTargetKind.Ui));
            Need(narrator.Coordinator.IsCurrent(stamp)&&narrator.Coordinator.State.ModelPending&&narrator.UserTranscriptCaptionVisible,"passive selection, gesture or authored focus retirement revoked frozen model/caption");
            var router=narrator.gameObject.AddComponent<TimelinePointerInput>();router.enabled=false;router.presenter=narrator.GetComponent<WorkspacePresenter>();
            try{
                var emptyRay=new Ray(new Vector3(100,100,100),Vector3.up);router.SubmitRay(emptyRay,false,3);router.SubmitRay(emptyRay,true,3);router.SubmitRay(emptyRay,false,3);
                Need(narrator.Coordinator.IsCurrent(stamp)&&narrator.Coordinator.State.ModelPending&&narrator.UserTranscriptCaptionVisible,"actual empty hand pinch routing revoked the model/question caption");
            }finally{UnityEngine.Object.DestroyImmediate(router);}
            report["actual_empty_hand_pointer_press_release_preserves_question"]=true;
            long receipt=narrator.ModelResponseReceipt;Need(!narrator.RecordModelResponse(stamp),"pending model was credited as complete");
            narrator.Coordinator.TrySetPhase(stamp,AssistantPhase.Idle);Need(narrator.RecordModelResponse(stamp)&&narrator.ModelResponseReceipt==receipt+1,"completed model receipt missing");
            Need(narrator.Coordinator.TryStartSpeech(stamp,new NarrationCue("fixture:passive-answer","Answer",NarrationSource.AgentResponse,"en")),"passive answer fixture admission failed");narrator.UserInteraction();
            Need(narrator.Coordinator.IsCurrent(stamp)&&narrator.Coordinator.State.ActiveSpeech?.Id=="fixture:passive-answer","ordinary UI canceled pending answer");
            narrator.InterruptVoice(new AssistantFocus("selected-object","Selected object",AssistantTargetKind.Entity),0,AssistantVoiceInterruption.SelectedFocusChanged);
            Need(!narrator.Coordinator.IsCurrent(stamp)&&narrator.Coordinator.State.ActiveSpeech==null&&!narrator.RecordModelResponse(stamp),"explicit selected focus did not revoke old model/audio receipt");
            report["passive_ui_preserves_transcription_model_caption_answer_explicit_focus_revokes"]=true;report["completed_model_receipt_stale_and_pending_rejected"]=true;
        }
        static void VerifyPermissionAndBeforeRender(NarratorCoordinator narrator,Camera camera,GameObject root,JObject report)
        {
            var type=typeof(NarratorCoordinator);var stamp=narrator.Coordinator.BeginListening();
            type.GetField("permissionPending",Fields).SetValue(narrator,true);type.GetField("permissionGranted",Fields).SetValue(narrator,false);type.GetField("permissionStamp",Fields).SetValue(narrator,stamp);type.GetField("permissionDeadline",Fields).SetValue(narrator,Time.realtimeSinceStartupAsDouble+90);
            type.GetMethod("OnApplicationFocus",Fields).Invoke(narrator,new object[]{false});Need(narrator.Coordinator.State.Listening&&!narrator.SphereInteractionAllowed,"OS permission focus loss lost its request or left sphere interactive");
            type.GetMethod("OnApplicationFocus",Fields).Invoke(narrator,new object[]{true});Need(narrator.Coordinator.State.Listening,"permission request resumed without its grant");
            narrator.InterruptVoice();type.GetField("permissionPending",Fields).SetValue(narrator,true);type.GetField("permissionStamp",Fields).SetValue(narrator,stamp);type.GetMethod("TryStartPermissionCapture",Fields).Invoke(narrator,null);Need(!(bool)type.GetField("permissionPending",Fields).GetValue(narrator),"obsolete permission callback survived user cancellation");
            narrator.InterruptVoice();narrator.AdvanceVisuals(.016f,0);var point=narrator.SpherePosition;
            var focus=new AssistantFocus("fixture:caption-attachment","Fixture",AssistantTargetKind.Ui);narrator.SetAnchor(focus.Id,()=>point);narrator.Coordinator.TrySetFocus(narrator.Coordinator.Stamp,focus,out _);narrator.AdvanceVisuals(.016f,0);narrator.ShowTranscript("Caption attachment fixture");narrator.AdvanceVisuals(.016f,0);
            var caption=root.GetComponentsInChildren<TMP_Text>(true).Single(text=>text.name=="Assistant caption text").transform.parent;
            point+=Vector3.right*.2f;type.GetMethod("BeforeRender",Fields).Invoke(narrator,null);var captionOwner=(NarratorCaptionPresenter)type.GetField("captions",Fields).GetValue(narrator);Need(Vector3.Distance(caption.position,captionOwner.PresentedAnchor)<.00001f,"before-render attachment left captions one presented frame behind sphere");var actualOrb=(NarratorOrbPresenter)type.GetField("orb",Fields).GetValue(narrator);Need(Vector3.Distance(captionOwner.RequestedAnchor,narrator.SpherePosition-Vector3.up*(actualOrb.VisualRadius+NarratorCaptionPresenter.SphereGap))<.00001f,"caption anchor ignores presented sphere radius");
            point-=Vector3.right*.2f;type.GetMethod("BeforeRender",Fields).Invoke(narrator,null);narrator.InterruptVoice(new AssistantFocus("idle","Narrator",AssistantTargetKind.Idle));
            report["permission_focus_request_preserved_cancel_fenced"]=true;report["caption_before_render_attachment"]=true;
        }
        public static void Run()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
            string output=Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"assistant-presentation");Directory.CreateDirectory(output);
            var cameraObject=new GameObject("Assistant qualification camera",typeof(Camera));cameraObject.tag="MainCamera";var camera=cameraObject.GetComponent<Camera>();camera.enabled=false;camera.cullingMask=(1<<29)|(1<<NarrativeBackdropFeature.Layer);camera.fieldOfView=60;camera.aspect=1.6f;camera.nearClipPlane=.01f;camera.farClipPlane=10;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.04f,.05f,.065f);
            var root=new GameObject("Assistant production presentation");var theme=ScriptableObject.CreateInstance<RerunTheme>();var owner=root.AddComponent<WorkspacePresenter>();owner.enabled=false;owner.theme=theme;owner.view=camera;
            var narrator=root.AddComponent<NarratorCoordinator>();typeof(WorkspacePresenter).GetProperty("AssistantNarrator").SetValue(owner,narrator);narrator.Initialize(owner);
            var target=new RenderTexture(1440,900,24);target.Create();var pixels=new Texture2D(1440,900,TextureFormat.RGB24,false);camera.targetTexture=target;
            var report=new JObject{["scope"]="actual Unity production render; simulated audio envelope, availability/receipt policy and chart fixtures; no speech synthesis, headset or scientific-anatomy claim",["captures"]=new JArray()};
            void Advance(float envelope=0){for(int i=0;i<60;i++)narrator.AdvanceVisuals(.02f,envelope);}
            void Capture(string name){foreach(var node in root.GetComponentsInChildren<Transform>(true))node.gameObject.layer=29;foreach(var narrative in root.GetComponentsInChildren<NarrativeScreen>(true))NarrativeBackdropFeature.SetLayer(narrative.transform);foreach(var brush in root.GetComponentsInChildren<NarrativeBrushVolume>(true)){EditModeLifecycle.Invoke(brush,"OnEnable");brush.RefreshVisibility();}Canvas.ForceUpdateCanvases();camera.Render();var before=RenderTexture.active;RenderTexture.active=target;pixels.ReadPixels(new Rect(0,0,target.width,target.height),0,0);pixels.Apply();RenderTexture.active=before;File.WriteAllBytes(Path.Combine(output,name+".png"),pixels.EncodeToPNG());((JArray)report["captures"]).Add(name);}
            try
            {
                ButtonActivation3DVerification.Verify();AssistantWorkspaceVerification.Check();VerifyCaptureAdmission(narrator,report);VerifyVoiceStopProgress(narrator,report);VerifyPassiveVoiceInteraction(narrator,report);VerifyPermissionAndBeforeRender(narrator,camera,root,report);
                Need(SpeechLanguagePolicy.Resolve("海马体在这里。","en")=="zh","Mandarin reply selected English voice");Need(SpeechLanguagePolicy.Resolve("海马体 hippocampus","zh")=="zh","mixed anatomy label lost Mandarin preference");Need(SpeechLanguagePolicy.Resolve("The robot is highlighted.","zh")=="en","English reply selected Mandarin voice");narrator.Coordinator.OpenSource(1,null);Advance();Need(narrator.PlacementClear,"idle orb has no legal position");Need(Mathf.Abs(narrator.SphereScale-1)<.001f,"idle scale");Capture("idle");
                var narratorBody=root.GetComponentsInChildren<MeshRenderer>().Single(r=>r.name=="Assistant narrator");
                var orbParts=narratorBody.GetComponentsInChildren<MeshRenderer>();Need(orbParts.Length==3&&orbParts.All(part=>part.enabled),"persistent glass/core/wisp renderers are missing");
                int triangles=narratorBody.GetComponentsInChildren<MeshFilter>().Sum(part=>part.sharedMesh.triangles.Length/3);Need(triangles<=5000,"orb exceeds bounded geometry budget");report["orb_triangles"]=triangles;report["orb_draw_calls"]=orbParts.Length;
                var savedCameraPosition=camera.transform.position;float savedFov=camera.fieldOfView;var savedBackground=camera.backgroundColor;
                try{
                    camera.transform.position=narrator.SpherePosition-camera.transform.forward*.30f;camera.fieldOfView=45;
                    foreach(var part in orbParts){part.sharedMaterial.SetFloat("_Phase",0);part.sharedMaterial.SetFloat("_Envelope",0);part.sharedMaterial.SetFloat("_Motion",1);}
                    Capture("glass-core-wisps-closeup");var first=pixels.GetPixels32();var fixedPose=narratorBody.transform.position;
                    foreach(var part in orbParts)part.sharedMaterial.SetFloat("_Phase",6);
                    Capture("interior-flow-after-six-seconds");var later=pixels.GetPixels32();int changed=0;
                    for(int i=0;i<first.Length;i++)if(Mathf.Abs(first[i].r-later[i].r)+Mathf.Abs(first[i].g-later[i].g)+Mathf.Abs(first[i].b-later[i].b)>12)changed++;
                    Need(changed>250&&narratorBody.transform.position==fixedPose,"interior has no visible life without moving the orb body");report["interior_animated_pixels_at_six_seconds"]=changed;
                    foreach(var part in orbParts){part.sharedMaterial.SetFloat("_Phase",0);part.sharedMaterial.SetFloat("_Motion",0);}
                    Capture("interior-reduced-motion-start");first=pixels.GetPixels32();
                    foreach(var part in orbParts)part.sharedMaterial.SetFloat("_Phase",6);
                    Capture("interior-reduced-motion-later");later=pixels.GetPixels32();changed=0;
                    for(int i=0;i<first.Length;i++)if(Mathf.Abs(first[i].r-later[i].r)+Mathf.Abs(first[i].g-later[i].g)+Mathf.Abs(first[i].b-later[i].b)>3)changed++;
                    Need(changed<5,"Reduced Motion still animates the interior");report["interior_reduced_motion_static"]=true;
                    foreach(var part in orbParts){part.sharedMaterial.SetFloat("_Phase",0);part.sharedMaterial.SetFloat("_Motion",1);}
                    camera.backgroundColor=new Color(.9f,.9f,.9f);Capture("glass-core-wisps-light-background");
                }
                finally{camera.transform.position=savedCameraPosition;camera.fieldOfView=savedFov;camera.backgroundColor=savedBackground;}
                VerifyActivityContinuity(narrator,camera,report);Advance();
                var router=root.AddComponent<TimelinePointerInput>();router.presenter=owner;
                var ray=new Ray(camera.transform.position,(narrator.SpherePosition-camera.transform.position).normalized);
                // Measure the sphere's screen region: whole-frame energy is dominated
                // by the clear color and changes when the qualification camera framing changes.
                RectInt OrbRegion(){var center=camera.WorldToScreenPoint(narrator.SpherePosition);float radius=(camera.WorldToScreenPoint(narrator.SpherePosition+camera.transform.up*NarratorOrbPresenter.MaximumVisualRadius*1.2f)-center).magnitude+4;return new RectInt(Mathf.Clamp(Mathf.FloorToInt(center.x-radius),0,target.width-1),Mathf.Clamp(Mathf.FloorToInt(center.y-radius),0,target.height-1),Mathf.Min(Mathf.CeilToInt(radius*2),target.width),Mathf.Min(Mathf.CeilToInt(radius*2),target.height));}
                var hoverRegion=OrbRegion();
                double RegionEnergy(){double total=0;for(int y=hoverRegion.yMin;y<Mathf.Min(target.height,hoverRegion.yMax);y++)for(int x=hoverRegion.xMin;x<Mathf.Min(target.width,hoverRegion.xMax);x++){var color=pixels.GetPixel(x,y);total+=color.r+color.g+color.b;}return total;}
                Capture("before-hover");double beforeHover=RegionEnergy();int beforeWhite=pixels.GetPixels32().Count(c=>c.r>180&&Math.Abs(c.r-c.g)<18&&Math.Abs(c.g-c.b)<18);
                Need(orbParts.All(part=>part.sharedMaterial.GetFloat("_Hover")<.01f),"hover baseline was already highlighted");
                router.SubmitRay(ray,false,4,0);Advance();Need(Mathf.Abs(narrator.SphereScale-1.08f)<.009f,"hover scale did not settle near108percent with restrained pulse");Capture("hover");
                double hoverEnergy=RegionEnergy();int hoverWhite=pixels.GetPixels32().Count(c=>c.r>180&&Math.Abs(c.r-c.g)<18&&Math.Abs(c.g-c.b)<18);
                Need(orbParts.All(part=>part.sharedMaterial.GetFloat("_Hover")>.99f),"hover did not reach every production sphere material");
                Need(hoverEnergy>beforeHover*1.02,"hover did not visibly lighten sphere materials and rim");Need(hoverWhite>beforeWhite,"hover produced no additional soft white rim pixels");
                report["hover_region_energy_ratio"]=hoverEnergy/beforeHover;report["hover_white_rim_pixels_before"]=beforeWhite;report["hover_white_rim_pixels_after"]=hoverWhite;router.CancelCapturedInput();
                VerifySphereDrag(router,narrator,camera,report);router.CancelCapturedInput();
                // Manual placement intentionally persists after release. This next set
                // qualifies automatic semantic placement, so leave the manual fixture explicitly.
                ((NarratorOrbPresenter)typeof(NarratorCoordinator).GetField("orb",Fields).GetValue(narrator)).UseAutomaticPlacement();
                narrator.Coordinator.BeginListening();Advance();Need(narrator.SphereScale>1.33f&&narrator.SphereScale<1.37f,"selected135percent baseline pulse escaped its restrained range");Capture("selected-software-state");narrator.Coordinator.Cancel();
                var cue=new NarrationCue("qualification:audio","Software playback envelope fixture",NarrationSource.AgentResponse);
                Need(narrator.Coordinator.TryStartSpeech(narrator.Coordinator.Stamp,cue),"speech preparation receipt rejected");Need(narrator.Coordinator.TrySpeechPlaybackStarted(narrator.Coordinator.Stamp,cue.Id),"playback fixture receipt rejected");Advance(.65f);var orb=root.GetComponentsInChildren<MeshRenderer>().Single(r=>r.name=="Assistant narrator");Need(orb.sharedMaterial.GetFloat("_Envelope")>.6f,"speaking envelope was not applied");Capture("speaking-software-envelope");
                typeof(WorkspacePresenter).GetProperty("ReducedMotion").SetValue(owner,true);Advance(.65f);Need(orb.sharedMaterial.GetFloat("_Envelope")==0&&orb.sharedMaterial.GetFloat("_Motion")==0,"Reduced Motion still animates orb");Capture("reduced-motion");
                var background=GameObject.CreatePrimitive(PrimitiveType.Cube);background.name="Permitted background occluder fixture";background.transform.SetParent(root.transform,false);background.transform.position=narrator.SpherePosition*.5f;background.transform.localScale=Vector3.one*.15f;var backgroundMaterial=new Material(Shader.Find("Universal Render Pipeline/Unlit"));backgroundMaterial.SetColor("_BaseColor",Color.red);background.GetComponent<MeshRenderer>().sharedMaterial=backgroundMaterial;
                try{Capture("background-overlap");var projected=camera.WorldToViewportPoint(narrator.SpherePosition);var center=pixels.GetPixel(Mathf.Clamp((int)(projected.x*target.width),0,target.width-1),Mathf.Clamp((int)(projected.y*target.height),0,target.height-1));Need(center.g+center.b>.2f,"nearer permitted background geometry hid the orb");report["background_overlap_visible"]=true;}
                finally{UnityEngine.Object.DestroyImmediate(background);UnityEngine.Object.DestroyImmediate(backgroundMaterial);}
                report["orb_render_priority"]=NarratorOcclusionVerification.Verify(camera,narrator,root.transform,theme,pixels,Capture);
                typeof(WorkspacePresenter).GetProperty("ReducedMotion").SetValue(owner,false);narrator.Coordinator.Cancel();
                narrator.ShowTranscript("海马体是大脑的一部分。 你好，欢迎查看记录。");Advance();var caption=root.GetComponentsInChildren<TMP_Text>().Single(t=>t.name=="Assistant caption text");caption.ForceMeshUpdate();Need(caption.textInfo.characterInfo.Count(c=>c.character>127&&c.isVisible)>=15,"Chinese caption lacks visible glyphs");Need(caption.maxVisibleLines==2,"transcript is not bounded to two lines");
                var captionRoot=caption.transform.parent;Need(Mathf.Abs(Vector3.Dot(captionRoot.up,Vector3.up)-1)<.0001f,"sphere captions tilt away from gravity");
                var captionOwner=(NarratorCaptionPresenter)typeof(NarratorCoordinator).GetField("captions",Fields).GetValue(narrator);Need(Vector3.Distance(captionRoot.position,captionOwner.PresentedAnchor)<.00001f,"captions are detached from sphere");Capture("chinese-caption");
                var silentNode=new GameObject("Persistent label stays silent");silentNode.transform.SetParent(root.transform,false);
                var persistent=silentNode.AddComponent<FeatureAnnotation>();persistent.NarrateOnPresentation=false;
                persistent.Initialize(camera,theme,"Unitree Go2 robot",null,()=>new Vector3(.1f,0,1.2f),.02f,()=>Vector3.up*.1f);
                var priorFocus=narrator.Coordinator.CurrentFocus?.Id;long priorPlayback=narrator.VoicePlaybackStartReceipt;
                persistent.Show();persistent.Advance(HighlightAnimation.EntranceSeconds+.1f);persistent.Advance(.02f);
                Need(narrator.Coordinator.CurrentFocus?.Id==priorFocus&&narrator.VoicePlaybackStartReceipt==priorPlayback&&narrator.Coordinator.State.ActiveSpeech==null,"persistent subject label stole narrator focus or speech");
                UnityEngine.Object.DestroyImmediate(silentNode);report["persistent_labels_silent_without_focus_theft"]=true;
                var screenObject=new GameObject("Purple narration proof",typeof(RectTransform));screenObject.transform.SetParent(root.transform,false);var screen=screenObject.AddComponent<NarrativeScreen>();screen.Initialize(camera,theme);var spoken=new List<string>();Action<NarrativeScreen,long,string> onPrimary=(s,r,text)=>{if(s==screen)spoken.Add(text);};NarrativeScreen.PrimaryPresented+=onPrimary;
                bool wasCapturing=PresentationTime.Capturing;double savedCaptureSeconds=PresentationTime.CaptureSeconds;PresentationTime.Capturing=true;
                try{
                    var screenCanvas=screen.GetComponent<Canvas>();var screenGroup=screen.GetComponent<CanvasGroup>();var motion=screen.GetComponent<MotionSystem>();var copy=(TMP_Text)typeof(NarrativeScreen).GetField("copy",Fields).GetValue(screen);
                    void TickScreen(int count=1){for(int i=0;i<count;i++){EditModeLifecycle.Invoke(screen,"LateUpdate");PresentationTime.CaptureSeconds+=1.0/30;}}
                    TickScreen(5);Need(!screen.Visible&&!screenCanvas.enabled&&screenGroup.alpha==0&&spoken.Count==0,"initially hidden screen reappeared before Show");
                    int actionCount=0;screen.Show("Would you like to take a quick tour?","BUTTON MUST NOT BE SPOKEN",()=>actionCount++,body:"SECONDARY COPY MUST NOT BE SPOKEN");long firstRevision=screen.NarrationRevision;TickScreen();
                    Need(spoken.SequenceEqual(new[]{"Would you like to take a quick tour?"}),"primary line was delayed or included buttons/secondary text");
                    Need(!screen.RevealStarted&&GlyphAlphas(copy).All(alpha=>alpha==0),"primary glyphs appeared before playback-start reveal");VerifyReadingPreservesReveal(screen,copy);
                    screen.BeginNarrationReveal(firstRevision-1);Need(!screen.RevealStarted,"stale revision revealed the current primary line");
                    // Explicit playback-start visual seam. Real PCM timing is qualified by the walkthrough DSP/ASR capture.
                    screen.BeginNarrationReveal(firstRevision);TickScreen();var partial=GlyphAlphas(copy);Need(screen.RevealStarted&&partial.Max()>0&&partial.Max()<255,"matching playback-start reveal did not begin a gradual glyph fade");VerifyReadingPreservesReveal(screen,copy);
                    TickScreen(16);Need(GlyphAlphas(copy).All(alpha=>alpha==255),"primary glyph reveal did not finish");
                    for(int i=0;i<100;i++)motion.EvaluateAt(i*.02);Advance();Capture("purple-line-only");Need(NarrativeBrushVolume.RefractionVisible,"narrative renderer lifecycle was not registered");Need(pixels.GetPixels32().Count(c=>c.r>100&&c.b>140&&c.b>c.g+20)>40,"purple primary text produced no visible pixels");var localSpeech=(LocalSpeechClient)typeof(NarratorCoordinator).GetField("speech",Fields).GetValue(narrator);
                    try{typeof(LocalSpeechClient).GetProperty("Ready").SetValue(localSpeech,true);typeof(NarratorCoordinator).GetMethod("Update",Fields).Invoke(narrator,null);Need(!screen.NarrationComplete,"unplayed screen synthesis was declared complete");narrator.InterruptVoice();Need(!screen.NarrationComplete,"interrupted screen was falsely marked complete");narrator.Coordinator.BeginListening();Need(!screen.NarrationComplete,"introduction advanced during user question");narrator.Coordinator.Cancel();Need(!screen.NarrationComplete,"canceled question falsely completed unplayed narration");report["interrupted_screen_policy_software_fixture"]=true;VerifyNarrationReceipts(narrator,report);}
                    finally{typeof(LocalSpeechClient).GetProperty("Ready").SetValue(localSpeech,false);}
                    var screenCue=screen.NarrationCueId(screen.NarrationRevision);var receiptFocus=new AssistantFocus(screenCue,screen.Text,AssistantTargetKind.Ui);
                    Need(narrator.Coordinator.TrySetFocus(narrator.Coordinator.Stamp,receiptFocus,out var screenStamp),"screen receipt focus");
                    Need(narrator.Coordinator.TryStartSpeech(screenStamp,new NarrationCue(screenCue,screen.Text,NarrationSource.PurpleScreenLine,"en",screenCue)),"screen receipt cue");
                    Need(narrator.Coordinator.TrySpeechPlaybackStarted(screenStamp,screenCue),"screen playback receipt");TickScreen();Need(actionCount==0,"playback start executed early primary action");
                    typeof(NarrativeScreen).GetMethod("RequestPrimary",Fields).Invoke(screen,null);Need(actionCount==1,"Continue waited for the voice instead of accepting the action");
                    Need(!narrator.Coordinator.TryFinishSpeech(screenStamp,screenCue)&&!narrator.Coordinator.State.SpokenCueIds.Contains(screenCue),"interrupted line acquired a fabricated completion receipt");TickScreen(2);Need(actionCount==1,"canceled narration retriggered accepted action");report["early_primary_interrupts_without_false_completion"]=true;
                    screen.Show("Let us explore the recording.","Continue",()=>{});TickScreen();Need(spoken.Count==2&&spoken[1]=="Let us explore the recording.","replacement screen did not publish exact new primary copy");
                    screen.BeginNarrationReveal(firstRevision);TickScreen();Need(!screen.RevealStarted&&GlyphAlphas(copy).All(alpha=>alpha==0),"old playback revision revealed a replacement line");VerifyReadingPreservesReveal(screen,copy);
                    screen.BeginNarrationReveal(screen.NarrationRevision);TickScreen(17);Need(GlyphAlphas(copy).All(alpha=>alpha==255),"replacement primary failed to reveal");
                    screen.Hide();TickScreen(5);var fading=GlyphAlphas(copy);Need(screen.Visible&&fading.Max()>0&&fading.Max()<255&&screenGroup.alpha>0&&screenGroup.alpha<1,"primary glyphs/group did not fade out gradually");TickScreen(12);Need(!screen.Visible&&!screenCanvas.enabled&&screenGroup.alpha==0,"faded screen remained visible");
                    screen.Show("Hidden screen regression","Continue",()=>{});TickScreen();screen.HideImmediately();TickScreen(12);Need(!screen.Visible&&!screenCanvas.enabled&&screenGroup.alpha==0,"HideImmediately screen reappeared on later updates");
                    report["playback_started_glyph_reveal_software_fixture"]=true;report["stale_reveal_revision_rejected"]=true;report["reading_collection_preserves_glyph_alpha"]=true;report["hidden_screen_does_not_reappear"]=true;
                }
                finally{NarrativeScreen.PrimaryPresented-=onPrimary;screen.HideImmediately();PresentationTime.Capturing=wasCapturing;PresentationTime.CaptureSeconds=savedCaptureSeconds;}
                var subjectPoint=new Vector3(-.18f,.1f,1.2f);var focus=new AssistantFocus("qualification:subject","Subject fixture",AssistantTargetKind.Entity,new AssistantVector3(subjectPoint.x,subjectPoint.y,subjectPoint.z));narrator.SetAnchor(focus.Id,()=>subjectPoint);narrator.Coordinator.TrySetFocus(narrator.Coordinator.Stamp,focus,out _);for(int settle=0;settle<450;settle++)narrator.AdvanceVisuals(1f/90,0);Need(narrator.PlacementClear,"highlight orb overlaps protected subject");Need(Vector3.Distance(narrator.SpherePosition,subjectPoint)<.45f,"orb did not move beside highlighted subject");Capture("highlight-focus-fixture");

                var plotObject=new GameObject("Trusted chart renderer fixture",typeof(RectTransform),typeof(Canvas));plotObject.transform.SetParent(root.transform,false);plotObject.transform.localScale=Vector3.one*.001f;plotObject.transform.position=new Vector3(0,0,1.2f);plotObject.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;var chrome=plotObject.AddComponent<RerunPanelChrome>();chrome.Initialize(theme,PanelIcon.Plot,"QUALIFICATION FIXTURE — not recording data",new Vector2(640,420));var chart=new GameObject("Evidence series fixture",typeof(RectTransform),typeof(CanvasRenderer),typeof(AssistantEvidencePlot)).GetComponent<AssistantEvidencePlot>();chart.transform.SetParent(plotObject.transform,false);chart.rectTransform.sizeDelta=new Vector2(510,250);chart.color=theme.selection;chart.SetSamples(new[]{new Vector2(0,0),new Vector2(1,1),new Vector2(2,.2f),new Vector2(3,.4f)},new[]{true,false,true,false});Need(chart.RangeLabel.Contains("3"),"source range label missing");Canvas.ForceUpdateCanvases();var mesh=chart.canvasRenderer.GetMesh();Need(mesh!=null&&mesh.vertexCount==16,"chart failed to preserve explicit gap");foreach(var node in root.GetComponentsInChildren<Transform>(true))node.gameObject.layer=28;ReviewPanelCapture.Save(plotObject.transform,new Vector2(640,420),Path.Combine(output,"trusted-chart-renderer-fixture.png"));((JArray)report["captures"]).Add("trusted-chart-renderer-fixture");
                report["navigation_motion"]=NarratorMotionVerification.Verify(camera);report["result"]="passed";report["purple_line_only"]=true;report["blocked_viewport_retains_orb"]=true;report["chinese_visible_glyphs"]=true;report["chart_fixture_gap_preserved"]=true;File.WriteAllText(Path.Combine(output,"verification.json"),report.ToString());Debug.Log("RERUN_XR_ASSISTANT_PRESENTATION_PASS "+output);
            }
            finally{camera.targetTexture=null;target.Release();UnityEngine.Object.DestroyImmediate(pixels);UnityEngine.Object.DestroyImmediate(target);UnityEngine.Object.DestroyImmediate(root);UnityEngine.Object.DestroyImmediate(cameraObject);UnityEngine.Object.DestroyImmediate(theme);}
        }
    }
}
#endif
