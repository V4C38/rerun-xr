using RerunXR.Client;
static class PanelPlacementChecks
{
    sealed class Store:IWorkspacePreferenceStore
    {
        readonly Dictionary<string,string> data=new();
        public string? Read(string key)=>data.TryGetValue(key,out var value)?value:null;
        public void Write(string key,string value)=>data[key]=value;
        public void Flush(){}
    }
    public static void Run()
    {
        var store=new Store();var preferences=new WorkspacePreferences(store);
        preferences.SavePanelOffset("room","image",new SavedPanelOffset(6,-5,8,.2f));
        preferences.SaveLayoutYaw("room",135);
        var restored=new WorkspacePreferences(store);
        if(!restored.TryLayoutYaw("room",out var yaw)||yaw!=135)throw new Exception("Layout yaw did not survive preference reload");
        if(!restored.TryPanelOffset("room","image",out var saved)||saved.X!=6||saved.Y!=-5||saved.Z!=8||saved.Scale!=.2f)throw new Exception("Small freely placed window did not survive preference reload");
        Console.WriteLine("PASS: small image panel and free room placement survive preference reload");
    }
}
