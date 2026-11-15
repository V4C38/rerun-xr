#nullable enable
using System;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client.Assistant
{
    public interface IAssistantAppActions
    {
        JObject Information(string topic);
        Task<JToken> MenuAsync(AssistantToolContext context,string page,string? hostId,CancellationToken cancellation);
        Task<JToken> PanelAsync(AssistantToolContext context,string panelId,bool visible,CancellationToken cancellation);
        Task<JToken> RecordingAsync(AssistantToolContext context,string action,string? recordingId,CancellationToken cancellation);
    }
    public static class AssistantAppTools
    {
        static JObject Choices(params string[] values)=>new JObject{["type"]="string",["enum"]=new JArray(values)};
        public static void Register(AssistantToolCatalog tools,IAssistantAppActions app)
        {
            tools.Register("xr_app_info","Read actual app state, available local recordings, panels, nearby computers and factual app help. Works in menus and without an active recording. Never infer connected/installed state from general help.",AssistantToolCatalog.ObjectSchema(("topic",Choices("overview","controls","recordings","computer","local-vs-pc","state"))),(context,args,ct)=>Task.FromResult<JToken>(app.Information((string)args["topic"]!)));
            tools.Register("xr_app_menu","Show an app menu or close it, waiting for actual UI presentation. For a nearby computer use only a host_id returned by xr_app_info; this opens verified PIN pairing UI and never approves pairing or supplies credentials.",AssistantToolCatalog.ObjectSchema(("page",Choices("home","local-library","connect","settings","panels","host-recordings","close")),("host_id",AssistantToolCatalog.NullableSchema(AssistantToolCatalog.StringSchema(256)))),(context,args,ct)=>app.MenuAsync(context,(string)args["page"]!,(string?)args["host_id"],ct));
            tools.Register("xr_app_panel","Show/restore or hide an existing app panel, including the timeline. Use only a panel_id from xr_app_info. This does not delete recording data.",AssistantToolCatalog.ObjectSchema(("panel_id",AssistantToolCatalog.StringSchema(256)),("visible",new JObject{["type"]="boolean"})),(context,args,ct)=>app.PanelAsync(context,(string)args["panel_id"]!,(bool)args["visible"]!,ct));
            tools.Register("xr_app_recording","Recommend an available local recording without opening it, or open one only when the latest user explicitly requested opening it. Null recording_id recommends the first suitable bundled example. Never open a recommendation automatically.",AssistantToolCatalog.ObjectSchema(("action",Choices("recommend","open")),("recording_id",AssistantToolCatalog.NullableSchema(AssistantToolCatalog.StringSchema(256)))),(context,args,ct)=>app.RecordingAsync(context,(string)args["action"]!,(string?)args["recording_id"],ct));
        }
    }
    /// <summary>Application checks the original speech; model arguments cannot manufacture opening permission.</summary>
    public static class AssistantRecordingIntent
    {
        public static bool CanOpen(string speech,string id,string title,string? recommendation,string? firstId)
        {
            string text=(speech??"").Trim().TrimEnd('.','!','?','。','！','？').ToLowerInvariant();
            if(string.IsNullOrEmpty(text))return false;
            if(recommendation==id&&Regex.IsMatch(text,@"^(yes( please)?|okay|ok|go ahead|do it|是的|好的|好|打开吧)$",RegexOptions.CultureInvariant))return true;
            bool explicitVerb=Regex.IsMatch(text,@"^(please\s+)?(open|load|start|show|try|launch)\b|^(can|could|would)\s+you\s+(please\s+)?(open|load|start|show|try|launch)\b|^i\s+(want|would like)\s+to\s+(open|load|start|show|try)\b",RegexOptions.CultureInvariant)||Regex.IsMatch(text,@"^(请|帮我|请帮我)?(打开|加载|开始播放|让我看看)",RegexOptions.CultureInvariant);
            if(!explicitVerb)return false;
            if(text.Contains(id.ToLowerInvariant())||text.Contains(title.ToLowerInvariant()))return true;
            string alias=id.Contains("go2")?@"\b(go\s?2|go two|unitree)\b":id.Contains("so100")?@"\b(so[- ]?100|so one hundred|robot arm)\b":id.Contains("mri")?@"\b(mri|brain)\b|脑|磁共振":id.Contains("arkit")?@"\b(arkit|ipad|room scan)\b":"(?!)";
            if(Regex.IsMatch(text,alias,RegexOptions.CultureInvariant))return true;
            if(recommendation==id&&Regex.IsMatch(text,@"\b(it|that|this|recommended)\b|那个|这个|推荐的",RegexOptions.CultureInvariant))return true;
            return firstId==id&&Regex.IsMatch(text,@"\b(first|one)\s+(recording|example|replay)\b|第一个",RegexOptions.CultureInvariant);
        }
    }
    public static class AssistantAppKnowledge
    {
        public static JObject Read(string topic)=>new JObject{
            ["topic"]=topic,["product"]="Rerun XR: explore recorded data in spatial views; this assistant never commands a physical robot",
            ["controls"]="After finishing or skipping the tutorial, select the persistent sphere to speak. Select it again to finish your question. Use the wrist/main menu for examples, computer connection, settings and panel restoration. Pinch with both hands and move them apart/together to scale data. Move data within its circle; use the flat circle handles to move or resize the circle independently (maximum 250%). Eligible permanent labels offer PIN to keep the subject horizontally centred; dragging data releases PIN, moving the circle preserves it. You can also ask the AI sphere to adjust data/circle scale and placement or subject PIN. Move, resize, minimize and restore individual panels.",
            ["recordings"]="Bundled examples and compatible installed replays open on the headset. Read the actual recording list before recommending. Offer an example first; open it only after an explicit user request. Other recordings may need preparation or a paired host.",
            ["computer"]="Run Rerun XR Desktop on the computer and keep both devices on a reachable network. Open Connect, choose a discovered computer, and enter its current six-digit PIN or scan its current QR code. Discovery is a locator, not proof of trust. The user approves the real pairing UI; the assistant never requests or inserts credentials.",
            ["local_vs_pc"]="Bundled and installed replay data and the six recording knowledge layers run on the headset. OpenAI reasoning, speech recognition and dynamic speech synthesis need internet in this private build; authored tutorial audio is bundled. A private APK can include an explicitly authorized OpenAI credential. Live/remote recordings and unprepared sources may still require a paired computer. Use actual state for availability, not these general descriptions.",
            ["timeline"]="Play/pause and seek change the recording timeline. A confirmed cursor does not prove that an original event frame exists at that time; inspect the source coverage. MRI slice selection and recording time are different controls. Measurements and inferred anatomy must retain their source evidence and qualifications."
        };
    }
}
