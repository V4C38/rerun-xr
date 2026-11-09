using System;
using System.Threading;
using System.Threading.Tasks;
using RerunXR.Client.Assistant;

namespace RerunXR.Presentation
{
    /// <summary>One stamped visible focus followed by one consumed local speech cue. No narration queue.</summary>
    internal sealed class AssistantNarrationAdapter:IAssistantNarrationActions
    {
        readonly AssistantPresentationAdapter presentation;readonly NarratorCoordinator narrator;
        public AssistantNarrationAdapter(AssistantPresentationAdapter presentation,NarratorCoordinator narrator){this.presentation=presentation;this.narrator=narrator;}
        public async Task<AssistantNarrationReceipt> NarrateAsync(AssistantToolContext context,AssistantNarrationRequest request,CancellationToken cancellation)
        {
            string action="narration-focus-"+request.CueId;
            var visual=await presentation.ExecuteAsync(context,AssistantPresentationRequest.Focus(action,request.Reference),cancellation);
            if(!context.IsCurrent)throw new OperationCanceledException(cancellation);
            if(visual.ActionId!=action||!visual.Stamp.Equals(context.Stamp)||!context.TryReceipt(action,visual.Status,visual.Reason,visual.Evidence)||visual.Status!=PresentationStatus.Presented)throw new NotSupportedException("Narration source has not been presented");
            var cue=new NarrationCue(request.CueId,request.Text,NarrationSource.AgentResponse,narrator.Language,request.Reference,action);
            bool completed=await narrator.SpeakCueAsync(context.Stamp,cue,cancellation);
            return new AssistantNarrationReceipt(request.CueId,context.Stamp,action,completed,completed?null:"Local narration did not complete");
        }
    }
}
