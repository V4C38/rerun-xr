using System;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Assistant;
using UnityEngine;

namespace RerunXR.Presentation
{
    /// <summary>App navigation uses actual installed objects and renderer acknowledgements, independently of source evidence.</summary>
    internal sealed class AssistantAppActions:IAssistantAppActions,IDisposable
    {
        readonly WorkspacePresenter owner;readonly NarratorCoordinator narrator;
        string utterance="",recommendation,opening;long actionSerial;bool questionFromMenu;
        readonly Queue<JObject> conversation=new Queue<JObject>();JObject lastOpen;
        readonly CancellationTokenSource lifetime=new CancellationTokenSource();
        public void Dispose(){lifetime.Cancel();lifetime.Dispose();}
        public AssistantAppActions(WorkspacePresenter owner,NarratorCoordinator narrator){this.owner=owner;this.narrator=narrator;}
        public void BeginTurn(string speech){utterance=speech??"";questionFromMenu=owner.ConnectionWizard?.PresentationOpen==true;}
        public void RememberTurn(string user,string answer){conversation.Enqueue(new JObject{["user"]=(user??"").Substring(0,Math.Min(1500,user?.Length??0)),["assistant"]=(answer??"").Substring(0,Math.Min(1500,answer?.Length??0))});while(conversation.Count>6)conversation.Dequeue();}
        public JObject Context()=>new JObject{["active_ui"]=AssistantUiContext.Create(owner.ConnectionWizard?.PresentationOpen==true,owner.ConnectionWizard?.Page,owner.Ready,Recordings(),owner.ConnectionWizard?.PresentedTitle),["response_language"]=UiLocalization.SpeechLanguage,["conversation"] =new JArray(conversation.Select(value=>value.DeepClone())),["recommended_recording_id"]=recommendation,["opening_recording_id"]=opening,["last_open"]=lastOpen?.DeepClone(),["compound_open_policy"]="Opening replaces the active source and retires the old turn. Ask the follow-up question after the new recording opens; old-source visualization actions never continue."};
        JArray Recordings(){
            var values=new JArray();foreach(var item in owner.BundledRecordings.Take(32))values.Add(new JObject{["id"]=item.Id,["title"]=item.Title,["description"]=item.Description,["local"]=true,["bundled"]=true,["preview"]=item.Preview});
            foreach(var item in owner.LocalRecordingLibrary?.List().Take(32)??Enumerable.Empty<RerunXR.Client.Packages.InstalledRecording>())values.Add(new JObject{["id"]=item.Manifest.Identity,["title"]=item.Manifest.ApplicationId,["local"]=true,["compatible"]=item.Compatible});return values;
        }
        PanelWindowController[] Windows()=>PanelWindowController.Windows.Where(w=>w!=null&&w.Target!=null&&(w.Target.IsChildOf(owner.transform)||!w.Standalone&&w.Target.GetComponent<PanelGrabAnchor>()?.Workspace==owner.motion)).Take(48).ToArray();
        static string PanelId(PanelWindowController panel)=>"panel:"+panel.GetInstanceID().ToString(CultureInfo.InvariantCulture);
        public JObject Information(string topic){
            var knowledge=AssistantAppKnowledge.Read(topic);knowledge["actual_state"]=new JObject{
                ["tutorial_complete"]=narrator.VoiceActivationAllowed,["recording_open"]=owner.Ready,["recording_id"]=owner.ActiveExampleId,
                ["recording_title"]=owner.ActiveExampleTitle,["paired_credentials_available"]=owner.AssistantConnectionTarget!=null,["active_source_kind"]=owner.Session==null?"none":owner.Session.IsLocal?"local":"remote",
                ["menu_open"]=owner.ConnectionWizard?.PresentationOpen==true,["menu_page"]=owner.ConnectionWizard?.Page,
                ["speech_ready"]=narrator.SpeechReady,["model_available"]=owner.AssistantAgent?.Ready==true,["recording_queries_ready"]=owner.AssistantAgent?.RecordingReady==true,
                ["internet_reachability_hint"]=Application.internetReachability.ToString(),
                ["workspace"]=owner.AssistantWorkspaceState(),["recordings"]=Recordings(),["panels"]=new JArray(Windows().Select(w=>new JObject{["panel_id"]=PanelId(w),["title"]=w.Title,["closed"]=w.Closed,["minimized"]=w.Minimized,["canvas_enabled"]=w.Target.GetComponent<Canvas>()?.enabled==true})),
                ["nearby_computers"]=new JArray((owner.ConnectionWizard?.Discovered??Array.Empty<RerunXR.Client.Connectivity.DiscoveredHost>()).Take(16).Select(h=>new JObject{["host_id"]=h.Id,["name"]=h.Name,["trust"]= "discovery_locator_only"}))
            };knowledge["app_context"]=Context();return knowledge;
        }
        string Admit(AssistantToolContext context,string description,bool preparing=true){
            string id="app-action:"+checked(++actionSerial).ToString(CultureInfo.InvariantCulture);
            if(!context.TryFocus(new AssistantFocus(id,description,AssistantTargetKind.Ui))||!context.TryRegisterAction(id))throw new OperationCanceledException();
            if(preparing)context.TryReceipt(id,PresentationStatus.Preparing);return id;
        }
        async Task<JToken> Presented(AssistantToolContext context,string id,Func<bool> ready,JObject evidence,CancellationToken cancellation){
            bool shown=await owner.AssistantWaitForFrame(ready,()=>context.IsCurrent,cancellation);
            if(!context.IsCurrent)throw new OperationCanceledException(cancellation);
            context.TryReceipt(id,shown?PresentationStatus.Presented:PresentationStatus.Failed,shown?null:"Presentation was not acknowledged",evidence);
            return new JObject{["action_id"]=id,["presented"]=shown,["evidence"]=evidence};
        }
        public Task<JToken> MenuAsync(AssistantToolContext context,string page,string hostId,CancellationToken cancellation){
            string id=Admit(context,"Application menu");owner.ShowConnectionWizard();var wizard=owner.ConnectionWizard;
            if(!wizard.ShowAssistantPage(page,hostId)){context.TryReceipt(id,PresentationStatus.Failed,"Menu or discovered computer is unavailable");return Task.FromResult<JToken>(new JObject{["presented"]=false,["unavailable"]=true});}
            if(page!="close")wizard.Place(owner.view.transform);
            return Presented(context,id,()=>page=="close"?!wizard.Visible:wizard.Interactive&&(hostId!=null?wizard.Page=="manual":wizard.Page==(page=="host-recordings"?"recordings":page)),new JObject{["menu_page"]=page,["host_pairing_approved"]=false},cancellation);
        }
        public Task<JToken> PanelAsync(AssistantToolContext context,string panelId,bool visible,CancellationToken cancellation){
            var panel=Windows().SingleOrDefault(w=>PanelId(w)==panelId)??throw new NotSupportedException("Unknown panel");
            string id=Admit(context,panel.Title);if(visible){owner.ConnectionWizard?.CloseMenu();panel.Open();}else if(panel.CanClose)panel.Close();else if(!panel.Minimized)panel.ToggleMinimized();
            return Presented(context,id,()=>panel!=null&&(visible?panel.ContentInteractive&&panel.Target.GetComponent<Canvas>()?.enabled==true:panel.Closed||panel.Minimized),new JObject{["panel_id"]=panelId,["visible"]=visible,["recording_data_deleted"]=false},cancellation);
        }
        public Task<JToken> RecordingAsync(AssistantToolContext context,string action,string recordingId,CancellationToken cancellation){
            var inventory=Recordings().OfType<JObject>().ToArray();var first=inventory.FirstOrDefault(r=>(string)r["id"]=="go2-moving")??inventory.FirstOrDefault();
            var target=recordingId==null?first:inventory.SingleOrDefault(r=>(string)r["id"]==recordingId);
            if(target==null)throw new NotSupportedException("Recording is unavailable");
            string id=(string)target["id"],title=(string)target["title"];
            if(action=="recommend"){recommendation=id;return Task.FromResult<JToken>(new JObject{["recommendation"]=target.DeepClone(),["opened"]=false,["reason"]=(string)target["description"]??"Available on this headset"});}
            if(!AssistantRecordingIntent.CanOpen(utterance,id,title,recommendation,(string)first?["id"],questionFromMenu))return Task.FromResult<JToken>(new JObject{["opened"]=false,["needs_explicit_user_request"]=true,["recommendation"]=target.DeepClone()});
            if(opening!=null)return Task.FromResult<JToken>(new JObject{["opening"]=true,["recording_id"]=opening,["presented"]=false});
            if(target["compatible"]?.Type==JTokenType.Boolean&&(bool)target["compatible"]==false)throw new NotSupportedException("Recording needs preparation");
            string actionId=Admit(context,"Open "+title,false);recommendation=null;opening=id;
            RememberTurn(utterance,"Requested opening "+title+". Opening is not yet presentation. Follow-up visualization must wait for a new question after the source opens.");
            lastOpen=new JObject{["recording_id"]=id,["status"]="opening",["loaded"]=false,["presented"]=false};
            _=OpenRecording(id,title,context,actionId,cancellation);
            return Task.FromResult<JToken>(new JObject{["action_id"]=actionId,["accepted"]=true,["opening"]=true,["presented"]=false,["recording_id"]=id,["source_change_will_supersede_this_turn"]=true,["followup"]="Ask the follow-up question after the new recording opens; this turn cannot perform actions against a replacement source."});
        }
        async Task OpenRecording(string id,string title,AssistantToolContext context,string actionId,CancellationToken cancellation){
            await Task.Yield();try{
                cancellation.ThrowIfCancellationRequested();var bundled=owner.BundledRecordings.SingleOrDefault(r=>r.Id==id);
                owner.ConnectionWizard?.CloseMenu();narrator.ShowStatus("Opening "+title+". Ask any follow-up question once it opens.");string expected;
                // Source replacement intentionally retires the requesting model turn; the normal opening UI owns progress.
                if(bundled!=null){expected=bundled.ManifestIdentity;await owner.OpenBundledRecordingAsync(bundled,lifetime.Token);}
                else{var installed=owner.LocalRecordingLibrary?.List().SingleOrDefault(r=>r.Manifest.Identity==id)??throw new NotSupportedException();expected=installed.Manifest.Identity;await owner.OpenInstalledRecordingAsync(installed,lifetime.Token);}
                bool loaded=await owner.AssistantWaitForFrame(()=>owner.Ready&&owner.LocalPackageIdentity==expected,()=>!lifetime.IsCancellationRequested&&owner!=null,lifetime.Token);
                lastOpen=new JObject{["recording_id"]=id,["status"]=loaded?"loaded":"not_acknowledged",["loaded"]=loaded,["presented"]=loaded&&owner.OpeningComplete,["introduction_pending"]=owner.Onboarding?.SampleIntroductionOnly==true};
                if(loaded&&!narrator.Coordinator.State.SpeechPlaying)narrator.ShowStatus(title+" is loaded. You can ask a follow-up when its view is ready.");
                if(context.IsCurrent)context.TryReceipt(actionId,PresentationStatus.Superseded,"Opening is owned by the replacement source; no old-source actions continue",lastOpen);
            }catch(OperationCanceledException){lastOpen=new JObject{["recording_id"]=id,["status"]="canceled",["loaded"]=false};if(context.IsCurrent)context.TryReceipt(actionId,PresentationStatus.Canceled);}
            catch{lastOpen=new JObject{["recording_id"]=id,["status"]="failed",["loaded"]=false};if(context.IsCurrent)context.TryReceipt(actionId,PresentationStatus.Failed,"Recording could not open");narrator.ShowStatus("The recording could not open. Try it from Local replays.");}
            finally{opening=null;}
        }
    }
}
