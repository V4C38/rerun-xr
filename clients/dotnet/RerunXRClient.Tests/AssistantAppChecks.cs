using Newtonsoft.Json.Linq;
using RerunXR.Client.Assistant;

static class AssistantAppChecks
{
    sealed class App:IAssistantAppActions
    {
        public int Menus,Panels,Opens,Recommendations;
        public JObject Information(string topic)=>new(){["topic"]=topic,["recording_open"]=false};
        public Task<JToken> MenuAsync(AssistantToolContext context,string page,string? host,CancellationToken ct){Menus++;return Task.FromResult<JToken>(new JObject{["presented"]=true});}
        public Task<JToken> PanelAsync(AssistantToolContext context,string id,bool visible,CancellationToken ct){Panels++;return Task.FromResult<JToken>(new JObject{["presented"]=true});}
        public Task<JToken> RecordingAsync(AssistantToolContext context,string action,string? id,CancellationToken ct){if(action=="open")Opens++;else Recommendations++;return Task.FromResult<JToken>(new JObject{["opened"]=action=="open"});}
    }
    public static async Task Run(){
        int checks=0;void Need(bool value,string name){checks++;if(!value)throw new Exception("App assistant: "+name);}
        var app=new App();var tools=new AssistantToolCatalog();AssistantAppTools.Register(tools,app);var coordinator=new AssistantCoordinator();coordinator.OpenSource(1,null);var stamp=coordinator.BeginListening();coordinator.TryTranscriptReady(stamp);
        var info=await tools.ExecuteAsync(coordinator,stamp,"xr_app_info",new JObject{["topic"]="state"},default);Need(info.Succeeded&&coordinator.State.Recording==null,"app help depends on an active recording");
        Need((await tools.ExecuteAsync(coordinator,stamp,"xr_app_recording",new JObject{["action"]="recommend",["recording_id"]=null},default)).Succeeded&&app.Recommendations==1&&app.Opens==0,"recommendation auto-opened a recording");
        Need((await tools.ExecuteAsync(coordinator,stamp,"xr_app_menu",new JObject{["page"]="connect",["host_id"]=null},default)).Succeeded&&app.Menus==1,"menu controls require recording evidence");
        Need(!(await tools.ExecuteAsync(coordinator,stamp,"xr_app_menu",new JObject{["page"]="shell",["host_id"]=null},default)).Succeeded,"arbitrary app route admitted");
        Need(!(await tools.ExecuteAsync(coordinator,stamp,"xr_app_menu",new JObject{["page"]="connect",["host_id"]=null,["api_key"]="model-controlled"},default)).Succeeded,"credential argument admitted");
        bool Can(string text,string? recommendation=null)=>AssistantRecordingIntent.CanOpen(text,"go2-moving","Unitree Go2",recommendation,"go2-moving");
        foreach(var text in new[]{"What should I try?","Recommend a recording","Should I open Go2?","Don't open Go2","What is a robot?","yes"})Need(!Can(text),"unrequested recording open: "+text);
        foreach(var text in new[]{"Open Go2","Could you open Unitree?","Please load the first recording","Show me the first example"})Need(Can(text),"explicit open rejected: "+text);
        Need(Can("Yes please","go2-moving")&&Can("Open that one","go2-moving"),"explicit recommendation follow-up rejected");
        Need(!AssistantRecordingIntent.CanOpen("Yes please","dicom-mri","MRI","go2-moving","go2-moving"),"confirmation retargeted to a different recording");
        Need(AssistantRecordingIntent.CanOpen("打开脑扫描","dicom-mri","MRI",null,"go2-moving"),"Mandarin recording command rejected");
        Need(((string?)AssistantAppKnowledge.Read("local-vs-pc")["local_vs_pc"])?.Contains("need internet")==true,"app knowledge claims cloud speech is offline");
        Console.WriteLine("ASSISTANT_APP_PASS assertions="+checks+" no-recording=allowed suggestions=no-auto-open intent=application-checked");
    }
}
