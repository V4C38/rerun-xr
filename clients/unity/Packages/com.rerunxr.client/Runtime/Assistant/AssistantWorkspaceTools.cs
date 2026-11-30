#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client.Assistant
{
    public enum AssistantWorkspaceOperation { Scale, Move, Pin }
    /// <summary>Presentation coordinates only: never source geometry, robot commands or head movement.</summary>
    public sealed class AssistantWorkspaceRequest
    {
        public AssistantWorkspaceOperation Operation {get;}
        public string Target {get;}
        public bool Relative {get;}
        public double Value {get;}
        public double Right {get;}
        public double Up {get;}
        public double Forward {get;}
        public bool Pinned {get;}
        public AssistantWorkspaceRequest(AssistantWorkspaceOperation operation,string target="data",bool relative=true,double value=1,double right=0,double up=0,double forward=0,bool pinned=false)
        {
            if(target!="data"&&target!="circle")throw new ArgumentException("Unknown workspace target");
            if(!AssistantValidation.Finite(value)||value<=0||!AssistantValidation.Finite(right)||!AssistantValidation.Finite(up)||!AssistantValidation.Finite(forward))throw new ArgumentException("Nonfinite workspace request");
            if(operation==AssistantWorkspaceOperation.Move&&target=="data"&&up!=0)throw new NotSupportedException("Data stays anchored vertically to the circle floor");
            Operation=operation;Target=target;Relative=relative;Value=value;Right=right;Up=up;Forward=forward;Pinned=pinned;
        }
    }
    public interface IAssistantWorkspaceActions
    {
        JObject State();
        Task<JToken> ExecuteAsync(AssistantToolContext context,AssistantWorkspaceRequest request,CancellationToken cancellation);
    }
    public static class AssistantWorkspaceTools
    {
        static JObject Choice(params string[] choices)=>new JObject{["type"]="string",["enum"]=new JArray(choices)};
        public static void Register(AssistantToolCatalog tools,IAssistantWorkspaceActions actions)
        {
            if(tools==null||actions==null)throw new ArgumentNullException(nameof(actions));
            tools.Register("xr_workspace_state","Read actual 3D presentation: requested and presented data scale, content offset, circle placement/radius, subject pin eligibility/status, visibility, world-up cylinder clipping and current control readiness. Inspect before moving or scaling. Settled transforms are not visible-source evidence.",AssistantToolCatalog.ObjectSchema(),(context,args,ct)=>Task.FromResult<JToken>(actions.State()));
            tools.Register("xr_workspace_scale","Scale recorded 3D data or the circle independently. mode factor multiplies its current scale; absolute sets actual data content scale or the circle radius multiplier (1 = fitted radius, maximum 2.5). Data accepts any representable positive finite scale whose transform does not overflow; invalid updates leave state unchanged. Scaling data preserves pin; never changes source units. Applied acknowledges transform only; Presented also verifies current visible source content. Enlarged data may be clipped by the independent circle.",AssistantToolCatalog.ObjectSchema(("target",Choice("data","circle")),("mode",Choice("factor","absolute")),("value",new JObject{["type"]="number"})),(context,args,ct)=>actions.ExecuteAsync(context,new AssistantWorkspaceRequest(AssistantWorkspaceOperation.Scale,(string)args["target"]!,((string)args["mode"]!)=="factor",(double)args["value"]!),ct));
            tools.Register("xr_workspace_move","Translate the existing data or whole circle by explicit metre offsets relative to the viewer's current horizontal right/forward directions and gravity up. Assistant data movement preserves the existing manual height: up_m must be zero and movement releases subject pin. Circle movement carries data and preserves pin. Never moves the user's head, physical objects or recording geometry in source coordinates. Data outside the circle radius is clipped. Applied is transform-only; require Presented plus source_content_presented before claiming a visible change.",AssistantToolCatalog.ObjectSchema(("target",Choice("data","circle")),("right_m",new JObject{["type"]="number"}),("up_m",new JObject{["type"]="number"}),("forward_m",new JObject{["type"]="number"})),(context,args,ct)=>actions.ExecuteAsync(context,new AssistantWorkspaceRequest(AssistantWorkspaceOperation.Move,(string)args["target"]!,right:(double)args["right_m"]!,up:(double)args["up_m"]!,forward:(double)args["forward_m"]!),ct));
            tools.Register("xr_workspace_pin","Set the source-bound permanent subject's horizontal centering PIN. Available for Go2 and nuScenes (default on) and MASt3R (default off); unavailable for UR5e, HO-Cap and MRI. Pin follows recorded subject motion; data translation releases it, circle movement preserves it. Inspect actual eligibility first.",AssistantToolCatalog.ObjectSchema(("pinned",new JObject{["type"]="boolean"})),(context,args,ct)=>actions.ExecuteAsync(context,new AssistantWorkspaceRequest(AssistantWorkspaceOperation.Pin,pinned:(bool)args["pinned"]!),ct));
        }
    }
}
