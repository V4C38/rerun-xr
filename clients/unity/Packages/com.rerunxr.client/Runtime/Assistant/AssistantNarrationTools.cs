#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client.Assistant
{
    public sealed class AssistantNarrationRequest
    {
        public string CueId {get;}
        public string Reference {get;}
        public string Text {get;}
        internal AssistantNarrationRequest(string reference,string text){CueId="narration-"+Guid.NewGuid().ToString("N");Reference=reference;Text=text;}
    }
    public sealed class AssistantNarrationReceipt
    {
        public string CueId {get;}
        public AssistantStamp Stamp {get;}
        public string VisualActionId {get;}
        public bool Completed {get;}
        public string? Reason {get;}
        public AssistantNarrationReceipt(string cueId,AssistantStamp stamp,string visualActionId,bool completed,string? reason=null)
        {CueId=AssistantValidation.Text(cueId,256,nameof(cueId));Stamp=stamp;VisualActionId=AssistantValidation.Text(visualActionId,256,nameof(visualActionId));Completed=completed;Reason=reason==null?null:AssistantValidation.Text(reason,2048,nameof(reason));}
    }
    public interface IAssistantNarrationActions
    {
        Task<AssistantNarrationReceipt> NarrateAsync(AssistantToolContext context,AssistantNarrationRequest request,CancellationToken cancellation);
    }
    public static class AssistantNarrationTools
    {
        public static void Register(AssistantToolCatalog tools,IAssistantNarrationActions actions)
        {
            if(tools==null||actions==null)throw new ArgumentNullException(nameof(actions));AssistantStamp? active=null;int count=0;
            tools.Register("xr_narrate_focus","Explain one visible source/region with one brief sentence while its narrator focus is active. Calls wait for actual speech completion; sequence calls for several highlights, at most six. The final answer should summarize without repeating these spoken explanations.",AssistantToolCatalog.ObjectSchema(("ref",AssistantToolCatalog.StringSchema(256)),("text",AssistantToolCatalog.StringSchema(500))),async(context,args,cancellation)=>
            {
                var stamp=context.Stamp;if(!active.HasValue||active.Value.SourceGeneration!=stamp.SourceGeneration||active.Value.IntentRevision!=stamp.IntentRevision||active.Value.TurnId!=stamp.TurnId){active=stamp;count=0;}
                if(++count>6)throw new NotSupportedException("Narration cue limit reached");
                var request=new AssistantNarrationRequest((string)args["ref"]!,(string)args["text"]!);var receipt=await actions.NarrateAsync(context,request,cancellation);cancellation.ThrowIfCancellationRequested();
                if(!context.IsCurrent)throw new OperationCanceledException(cancellation);
                if(receipt.CueId!=request.CueId||!receipt.Stamp.Equals(context.Stamp)||!context.Snapshot.Actions.TryGetValue(receipt.VisualActionId,out var visual)||!visual.Stamp.Equals(context.Stamp)||visual.Status!=PresentationStatus.Presented)throw new InvalidDataException("Narration omitted its current visual focus receipt");
                if(receipt.Completed&&!context.Snapshot.SpokenCueIds.Contains(request.CueId))throw new InvalidDataException("Narration claimed completion without consumed speech receipt");
                return new JObject{["cue_id"]=request.CueId,["ref"]=request.Reference,["completed"]=receipt.Completed,["visual_action_id"]=receipt.VisualActionId,["reason"]=receipt.Reason};
            });
        }
    }
}
