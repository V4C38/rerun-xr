using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        readonly RecoveryQueryIntents recoveryIntents=new RecoveryQueryIntents();
        readonly List<RecoveryQueryIntents.Intent> deferredRecoveryIntents=new List<RecoveryQueryIntents.Intent>();
        string recoveryQueryStatus="No query restore pending";
        Func<bool> recoveryCondition;TaskCompletionSource<bool> recoveryConditionSignal;
        bool sendingDeferredRecoveryIntent;CancellationTokenSource deferredRecoveryCancellation;
        void ClearRecoveryIntents(){recoveryIntents.Clear();deferredRecoveryIntents.Clear();deferredRecoveryCancellation?.Cancel();}
        void RejectRecoveryQuery(string reason){recoveryConditionSignal?.TrySetException(new SourceResumeException("A restored query was rejected: "+reason));}
        void UpdateDeferredRecoveryIntents()
        {
            if(sendingDeferredRecoveryIntent||deferredRecoveryIntents.Count==0||Session==null||!Ready||Loading||RecoveryState!=RecoveryPhase.Connected)return;
            var intent=deferredRecoveryIntents.FirstOrDefault(value=>(Session.Blueprint?["views"]as JArray)?.OfType<JObject>().Any(view=>PanelPreferenceIdentity.ForView(view)==value.ViewIdentity&&WorkspacePanels.VisibleViews.Contains((uint)view["view_id"]))==true);
            if(intent==null)return;deferredRecoveryIntents.Remove(intent);sendingDeferredRecoveryIntent=true;
            _=RestoreDeferredRecoveryIntent(Session,intent);
        }
        async Task RestoreDeferredRecoveryIntent(RerunXRSession session,RecoveryQueryIntents.Intent intent)
        {
            using var cancel=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);cancel.CancelAfter(TimeSpan.FromSeconds(15));deferredRecoveryCancellation=cancel;
            try{await RestoreRecoveryIntent(session,intent,cancel.Token);}
            catch(Exception error){if(Session==session)Status="A retained hidden-panel query could not be restored; choose its controls again: "+error.Message;}
            finally{if(deferredRecoveryCancellation==cancel)deferredRecoveryCancellation=null;sendingDeferredRecoveryIntent=false;}
        }
        void PollRecoveryCondition()
        {
            if(recoveryConditionSignal==null||recoveryConditionSignal.Task.IsCompleted)return;
            try{if(recoveryCondition())recoveryConditionSignal.TrySetResult(true);}catch(Exception error){recoveryConditionSignal.TrySetException(error);}
        }
        async Task WaitRecoveryCondition(Func<bool> accepted,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();if(accepted())return;
            if(recoveryConditionSignal!=null&&!recoveryConditionSignal.Task.IsCompleted)throw new InvalidOperationException("Only one recovery query acknowledgment can wait");
            var signal=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);recoveryCondition=accepted;recoveryConditionSignal=signal;
            try{using(cancellation.Register(()=>signal.TrySetCanceled()))await signal.Task;}
            finally{if(recoveryConditionSignal==signal){recoveryConditionSignal=null;recoveryCondition=null;}}
        }
        string RecoveryView(uint id)=>(Session?.Blueprint?["views"]as JArray)?.OfType<JObject>().Where(view=>(uint)view["view_id"]==id).Select(PanelPreferenceIdentity.ForView).SingleOrDefault();
        void RememberRecoveryIntent(string kind,string path,uint? view,JObject controls)
        {
            var store=(string)Session?.Recording?["store_id"];if(store==null||(kind=="tensor"&&string.IsNullOrEmpty(path)))return;
            var identity=view.HasValue?RecoveryView(view.Value):"";if(identity==null)return;
            recoveryIntents.Set(store,kind,path??"",identity,controls);
        }
        async Task RestoreRecoveryIntents(RerunXRSession session,CancellationToken cancellation)
        {
            deferredRecoveryIntents.Clear();
            foreach(var intent in recoveryIntents.ForStore((string)session.Recording?["store_id"]??""))await RestoreRecoveryIntent(session,intent,cancellation);
            recoveryQueryStatus="All visible user query intents accepted; waiting for GPU and playback acknowledgment";
        }
        async Task RestoreRecoveryIntent(RerunXRSession session,RecoveryQueryIntents.Intent intent,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();if(Session!=session)return;
            var originalStore=(string)session.Recording?["store_id"];
            if(!recoveryIntents.ForStore(originalStore??"").Contains(intent))return;
            async Task Accepted(Func<bool> condition){await WaitRecoveryCondition(()=>{if(Session!=session||(string)session.Recording?["store_id"]!=originalStore)throw new SourceResumeException("The source changed during query restoration");return condition();},cancellation);}
            uint? view=null;uint? entity=null;
            if(intent.ViewIdentity!="")view=(session.Blueprint?["views"]as JArray)?.OfType<JObject>().Where(v=>PanelPreferenceIdentity.ForView(v)==intent.ViewIdentity).Select(v=>(uint?)v["view_id"]).SingleOrDefault();
            if(intent.SourcePath!="")entity=(session.Recording?["entities"]as JArray)?.OfType<JObject>().Where(e=>(string)e["path"]==intent.SourcePath).Select(e=>(uint?)e["entity_idx"]).SingleOrDefault();
            if((intent.ViewIdentity!=""&&!view.HasValue)||(intent.SourcePath!=""&&!entity.HasValue)){Status="A query setting was reset because its original source/view is unavailable";return;}
            if(view.HasValue&&WorkspacePanels!=null&&!WorkspacePanels.VisibleViews.Contains(view.Value)){deferredRecoveryIntents.Add(intent);Status="Hidden panel query choices are retained and will apply when opened";return;}
            recoveryQueryStatus="Awaiting authoritative "+intent.Kind+" "+intent.SourcePath;
            var c=intent.Controls;
            if(intent.Kind=="class_rate"){
                var name=(string)c["name"];var value=(int)c["hz"];SetDesiredLoadRate(name,value);
                bool MatchesRate()=>session.NetworkNegotiated?(int?)session.NetworkStatus?["budget"]?["desired_rates"]?[name]==value:session.Scene.ClassRates.TryGetValue(name,out var rate)&&rate==value;
                if(MatchesRate())return;
                await session.SendAsync(new{type="budget_request",rates=new Dictionary<string,int>{{name,value}}},cancellation);
                await Accepted(MatchesRate);
            }else if(intent.Kind=="entity_rate"){
                var id=++rateSerial;bool acknowledged=false;Action<ulong,uint,EntityRate> observe=(request,index,rate)=>{if(request==id&&index==entity.Value)acknowledged=true;};session.EntityRateReceived+=observe;
                try{await session.SetEntityRateAsync(id,entity.Value,(string)c["class"],c["hz"]?.Type==JTokenType.Null?null:(uint?)c["hz"],cancellation);await Accepted(()=>acknowledged);}finally{session.EntityRateReceived-=observe;}
            }else if(intent.Kind=="tensor"){
                bool Matches(){var part=session.Scene.Representations.FirstOrDefault(e=>e.kind=="tensor_panel"&&e.view_id==view.Value&&e.entity_idx==entity.Value);return part!=null&&JToken.DeepEquals(new TensorParameters(part.Parameters).Controls(),c);}
                if(Matches())return;
                await session.SendAsync(new{type="tensor_slice_request",view_id=view.Value,entity_idx=entity.Value,controls=c},cancellation);await Accepted(Matches);
            }else if(intent.Kind=="map"){
                var id=checked(++geoControl);await session.SetGeoViewportAsync(view.Value,((JArray)c["center"]).Select(v=>(double)v).ToArray(),(double)c["zoom"],id,(bool)c["reset"],cancellation);
                await Accepted(()=>{var part=session.Scene.Representations.FirstOrDefault(e=>e.kind=="geo"&&e.view_id==view.Value);return part!=null&&session.Maps.TryGet(view.Value,StrictJson.Unsigned64(part.Parameters["geo_revision"]),out var panel)&&panel.ControlId==id;});
            }
        }
    }
}
