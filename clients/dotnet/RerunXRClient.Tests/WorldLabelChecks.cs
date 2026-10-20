using RerunXR.Client;

internal static class WorldLabelChecks
{
    static void Check(bool condition,string message){if(!condition)throw new Exception(message);}
    static void Reject(Action action,string message){try{action();}catch(InvalidDataException){return;}throw new Exception(message);}
    static WorldLabel Label(string text)=>new(){anchor=new[]{1f,2f,3f},rgba=new byte[]{19,37,255,128},text=text,source_instance=17};
    public static void Run()
    {
        var label=Label("<b>plain source</b>");label.Validate();
        Check(label.DisplayText(out var truncated)==label.text&&!truncated,"Short source label changed");
        label=Label(new string('a',254)+"😀tail");
        var display=label.DisplayText(out truncated);
        Check(truncated&&display==new string('a',254)+"😀…"&&label.text.EndsWith("tail"),"Visible text split a Unicode scalar or mutated source");
        label=Label("one\ntwo\nthree\nfour\nfive");
        Check(label.DisplayText(out truncated)=="one\ntwo\nthree\nfour…"&&truncated,"Visible newline cap failed");
        label=Label(new string('é',2049));Reject(()=>label.Validate(),"UTF-8 byte limit treated as UTF-16 count");
        label=Label("x");label.height_world=0;Reject(()=>label.Validate(),"Zero source text height accepted");
        label.height_world=null;label.anchor[0]=float.NaN;Reject(()=>label.Validate(),"Nonfinite label anchor accepted");
        var state=new SceneState();var first=new SceneEntity{entity_idx=2,kind="labels",labels=new[]{Label("old")}};
        state.Apply(new SceneSnapshot{entities=new[]{first},max_labels=8});
        Reject(()=>state.Apply(new SceneSnapshot{entities=new[]{new SceneEntity{entity_idx=3,kind="labels",labels=new[]{label}}},max_labels=9}),"Invalid label scene accepted");
        Check(state.MaximumLabels==8&&ReferenceEquals(state.Entities[first.Key],first),"Invalid labels changed accepted scene");
        var attached=new SceneEntity{entity_idx=7,kind="points",attachments=new[]{new ScenePart{kind="labels",labels=new[]{Label("annotation")}}}};
        state.Apply(new SceneSnapshot{entities=new[]{attached}});
        Check(state.Representations.Count==2&&state.Representations[1].labels[0].text=="annotation"&&state.Representations[1].Key.Equals(attached.Key),"Labels lost geometry identity");
        var excessive=Enumerable.Range(0,4097).Select(i=>Label("x")).ToArray();
        Reject(()=>state.Apply(new SceneSnapshot{entities=new[]{new SceneEntity{entity_idx=3,kind="labels",labels=excessive}}}),"Unbounded label candidates accepted");
        Reject(()=>state.Apply(new SceneSnapshot{max_labels=201}),"Visible label cap exceeded");
        state.Apply(new SceneSnapshot());Check(state.Representations.Count==0,"Clear retained labels");
        Console.WriteLine("PASS: bounded Unicode label display, source heights, attachment identity, clear and atomic scene admission");
    }
}
