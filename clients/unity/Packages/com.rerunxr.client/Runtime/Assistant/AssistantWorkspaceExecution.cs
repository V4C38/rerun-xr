#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client.Assistant
{
    /// <summary>A validated UI mutation bound by the trusted adapter to one source and requested state.</summary>
    public interface IAssistantWorkspaceUpdate
    {
        bool IsCurrent {get;}
        bool PresentationAdmitted {get;}
        bool TransformSettled {get;}
        bool SourceContentPresented {get;}
        void Apply();
        JObject Evidence();
    }
    public static class AssistantWorkspaceExecution
    {
        public static async Task<JToken> RunAsync(AssistantToolContext context,Func<IAssistantWorkspaceUpdate> prepare,Func<Func<bool>,Func<bool>,CancellationToken,Task<bool>> wait,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();if(!context.IsCurrent)throw new OperationCanceledException(cancellation);
            // Input/overflow/availability rejection is recoverable: no focus/action is
            // registered and no Failed receipt can poison the model turn's LastError.
            var update=prepare();
            cancellation.ThrowIfCancellationRequested();if(!context.IsCurrent||!update.IsCurrent||!update.PresentationAdmitted)throw new OperationCanceledException(cancellation);
            string id="workspace-action-"+Guid.NewGuid().ToString("N");
            if(!context.TryFocus(new AssistantFocus(id,"Recording presentation",AssistantTargetKind.Ui))||!context.TryRegisterAction(id))throw new OperationCanceledException(cancellation);
            context.TryReceipt(id,PresentationStatus.Preparing);
            try{
                cancellation.ThrowIfCancellationRequested();if(!context.IsCurrent||!update.IsCurrent||!update.PresentationAdmitted)throw new OperationCanceledException(cancellation);
                update.Apply();
                bool settled=await wait(()=>update.PresentationAdmitted&&update.TransformSettled,()=>context.IsCurrent&&update.IsCurrent&&update.PresentationAdmitted,cancellation);
                cancellation.ThrowIfCancellationRequested();
                if(!context.IsCurrent||!update.IsCurrent||!update.PresentationAdmitted)throw new OperationCanceledException(cancellation);
                bool content=settled&&update.SourceContentPresented;
                var status=content?PresentationStatus.Presented:PresentationStatus.Applied;
                var evidence=update.Evidence();evidence["transform_applied"]=true;evidence["transform_settled"]=settled;evidence["source_content_presented"]=content;
                evidence["presentation_note"]=content?"The requested transform settled with verified visible source content":settled?"The requested transform settled; visible source content was not verified (it may be outside the circle or view)":"The requested transform was applied but did not settle before the acknowledgement deadline";
                // Applied is terminal without LastError: the assistant can explain the
                // actual outcome or propose a supported correction in the same turn.
                if(!context.TryReceipt(id,status,evidence:evidence))throw new OperationCanceledException(cancellation);
                return new JObject{["action_id"]=id,["status"]=status.ToString(),["presented"]=content,["evidence"]=evidence};
            }catch(OperationCanceledException){if(context.IsCurrent)context.TryReceipt(id,PresentationStatus.Canceled);throw;}
            catch{if(context.IsCurrent)context.TryReceipt(id,PresentationStatus.Failed,"Workspace presentation failed");throw;}
        }
    }
}
