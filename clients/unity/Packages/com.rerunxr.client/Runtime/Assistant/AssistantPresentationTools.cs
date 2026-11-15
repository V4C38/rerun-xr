#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client.Assistant
{
    public enum AssistantPresentationKind { FocusSource, HighlightSource, Seek, SetPlayback, ShowPath, ShowPlot, HighlightGroup, HighlightRegion, ClearHighlights, SetSourceVisibility }
    public sealed class AssistantPresentationRequest
    {
        public string ActionId { get; }
        public AssistantPresentationKind Kind { get; }
        public string? Reference { get; }
        public IReadOnlyList<string> References { get; }
        public bool? Playing { get; }
        public bool? Visible { get; }
        public double? Speed { get; }
        internal AssistantPresentationRequest(string actionId,AssistantPresentationKind kind,string? reference=null,bool? playing=null,double? speed=null,IEnumerable<string>? references=null,bool? visible=null)
        {ActionId=actionId;Kind=kind;Reference=reference;References=Array.AsReadOnly(references?.ToArray()??Array.Empty<string>());Playing=playing;Speed=speed;Visible=visible;}
        public static AssistantPresentationRequest Focus(string actionId,string reference)=>new AssistantPresentationRequest(AssistantValidation.Text(actionId,256,nameof(actionId)),AssistantPresentationKind.FocusSource,AssistantValidation.Text(reference,256,nameof(reference)));
    }
    /// <summary>Trusted application adapter: resolve handles, optionally context.TryFocus, register ActionId, then
    /// execute on the owner thread and return an actual renderer/clock receipt. Never accept model coordinates.</summary>
    public interface IAssistantPresentationActions
    {
        Task<PresentationReceipt> ExecuteAsync(AssistantToolContext context,AssistantPresentationRequest request,CancellationToken cancellation);
    }
    public static class AssistantPresentationTools
    {
        public static void Register(AssistantToolCatalog catalog,IAssistantPresentationActions actions)
        {
            if(catalog==null||actions==null)throw new ArgumentNullException(nameof(actions));
            void Add(string name,string description,AssistantPresentationKind kind,JObject schema)
            {
                catalog.Register(name,description,schema,async(context,args,cancellation)=>
                {
                    string id="assistant-action-"+Guid.NewGuid().ToString("N");
                    string? reference=(string?)args["ref"];
                    string[]? references=(args["refs"] as JArray)?.Values<string>().Select(v=>v!).ToArray();
                    if(references!=null&&references.Distinct(StringComparer.Ordinal).Count()!=references.Length)throw new ArgumentException("Highlight group cannot contain duplicate references");
                    var request=new AssistantPresentationRequest(id,kind,reference,(bool?)args["playing"],(double?)args["speed"],references,(bool?)args["visible"]);
                    PresentationReceipt receipt;
                    try{receipt=await actions.ExecuteAsync(context,request,cancellation);}
                    catch(OperationCanceledException){if(context.IsCurrent&&context.Snapshot.Actions.ContainsKey(id))context.TryReceipt(id,PresentationStatus.Canceled);throw;}
                    catch{if(context.IsCurrent&&context.Snapshot.Actions.ContainsKey(id))context.TryReceipt(id,PresentationStatus.Failed,"Presentation adapter failed");throw;}
                    cancellation.ThrowIfCancellationRequested();
                    if(!context.IsCurrent)throw new OperationCanceledException("Presentation intent superseded",cancellation);
                    if(receipt.ActionId!=id||!receipt.Stamp.Equals(context.Stamp)||!context.Snapshot.Actions.ContainsKey(id))throw new InvalidDataException("Presentation adapter omitted or mismatched its registered action receipt");
                    if(!context.TryReceipt(id,receipt.Status,receipt.Reason,receipt.Evidence))throw new InvalidDataException("Invalid presentation receipt transition");
                    return new JObject{["action_id"]=id,["status"]=receipt.Status.ToString(),["presented"]=receipt.Status==PresentationStatus.Presented,["reason"]=receipt.Reason,["evidence"]=receipt.Evidence};
                });
            }
            var reference=AssistantToolCatalog.ObjectSchema(("ref",AssistantToolCatalog.StringSchema(256)));
            Add("xr_set_source_visibility","Show or hide one canonical source reference through the same owner as the entity browser. Hidden actionable sources remain available. Does not restore separately closed views; visibility_applied alone does not prove rendered content. Require source_content_presented and a Presented receipt before claiming shown.",AssistantPresentationKind.SetSourceVisibility,AssistantToolCatalog.ObjectSchema(("ref",AssistantToolCatalog.StringSchema(256)),("visible",new JObject{["type"]="boolean"})));
            Add("xr_focus_source","Focus an existing recording semantic source reference, without inventing geometry or changing the user's head pose.",AssistantPresentationKind.FocusSource,reference);
            Add("xr_highlight_source","Highlight an existing visible source or semantic region; success requires actual presented highlight evidence.",AssistantPresentationKind.HighlightSource,reference);
            Add("xr_highlight_region","Show a registered source-bound inferred region surface artifact. This is approximate, unreviewed model inference; include that qualifier when describing it.",AssistantPresentationKind.HighlightRegion,reference);
            Add("xr_clear_highlights","Clear assistant-created region surfaces, source highlight labels and trajectory overlays before starting a new highlight set. Original recording data and plots remain. Current color/number aliases retire; historical context remains.",AssistantPresentationKind.ClearHighlights,AssistantToolCatalog.ObjectSchema());
            Add("xr_highlight_group","Show a few existing validated recording references with stable numbered and colored labels. Prefer three; the narrator retains only one focus at a time.",AssistantPresentationKind.HighlightGroup,AssistantToolCatalog.ObjectSchema(("refs",new JObject{["type"]="array",["minItems"]=1,["maxItems"]=6,["items"]=AssistantToolCatalog.StringSchema(256)})));
            Add("xr_seek","Navigate using a registered seek_ref from a source query or xr_reference_times. Success confirms cursor navigation only; inspect evidence.source_payload_exact before claiming an original event frame was displayed.",AssistantPresentationKind.Seek,reference);
            Add("xr_set_playback","Set recording playback with supported speed. Report success only after clock/renderer acknowledgement.",AssistantPresentationKind.SetPlayback,AssistantToolCatalog.ObjectSchema(("playing",new JObject{["type"]="boolean"}),("speed",new JObject{["type"]="number",["enum"]=new JArray(.5,1.0,2.0)})));
            Add("xr_show_path","Display a registered typed trajectory artifact only when its original source frame and units are verified. An uncalibrated scalar XY trace is not a world path.",AssistantPresentationKind.ShowPath,reference);
            Add("xr_show_plot","Display a registered typed measurement/analysis plot artifact with source clock, labels and units.",AssistantPresentationKind.ShowPlot,reference);
            catalog.Register("xr_action_status","Read current action acceptance/preparation/presentation status; acceptance alone never means visible.",AssistantToolCatalog.ObjectSchema(("action_id",AssistantToolCatalog.StringSchema(256))),(context,args,cancellation)=>
            {
                string id=(string)args["action_id"]!;
                if(!context.Snapshot.Actions.TryGetValue(id,out var receipt)||!receipt.Stamp.Equals(context.Stamp))return Task.FromResult<JToken>(new JObject{["error"]="unknown_action"});
                return Task.FromResult<JToken>(new JObject{["action_id"]=id,["status"]=receipt.Status.ToString(),["presented"]=receipt.Status==PresentationStatus.Presented,["reason"]=receipt.Reason,["evidence"]=receipt.Evidence});
            });
            catalog.Register("xr_context","Read current application-owned recording, locked utterance references, focus, speech and actual presentation receipts.",AssistantToolCatalog.ObjectSchema(),(context,args,cancellation)=>Task.FromResult<JToken>(AssistantSessionFacts.Derive(context.Snapshot)));
        }
    }
}
