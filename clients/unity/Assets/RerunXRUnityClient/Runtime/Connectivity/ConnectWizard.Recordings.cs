using System;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation.Connectivity
{
    public sealed partial class ConnectWizard
    {
        Func<RecordingBrowser> recordingBrowser;Action<string> chooseRecording;Action cancelRecording;int recordingPage;long recordingRevision=-1;
        public const int RecordingRows=5;
        public void ConfigureRecordings(Func<RecordingBrowser> browser,Action<string> choose,Action cancel){recordingBrowser=browser;chooseRecording=choose;cancelRecording=cancel;}
        public void ShowRecordings(){gameObject.SetActive(true);busy=false;Show("recordings");}
        public void RecordingPresented(){if(page=="recordings")DismissPresented();}
        void FinishConnection(){if(recordingBrowser?.Invoke()?.HasCatalog==true&&recordingBrowser().Choices.Count>1&&recordingBrowser().CurrentStore==null)ShowRecordings();else DismissPresented();}
        void RefreshRecordingPage(){var model=recordingBrowser?.Invoke();if(page=="recordings"&&model!=null&&model.Revision!=recordingRevision)Show("recordings");}
        static string Short(string text,int limit)=>text.Length<=limit?text:text.Substring(0,limit-1)+"…";
        void DrawRecordings()
        {
            var model=recordingBrowser?.Invoke();if(model==null){SetMessage(UiLocalization.Text("Connect to a host to browse its recordings."));Button("recording-connect",UiLocalization.Text("Connect to a host"),new Rect(-330,-212,660,64),()=>Show("connect"));return;}
            recordingRevision=model.Revision;
            SetMessage(model.Diagnostic??(model.Pending?"Opening "+Short(model.DesiredStore??"recording",64)+"…":UiLocalization.Text("Choose a host recording.")));
            var pages=Math.Max(1,(model.Choices.Count+RecordingRows-1)/RecordingRows);recordingPage=Math.Min(recordingPage,pages-1);
            for(var row=0;row<RecordingRows&&recordingPage*RecordingRows+row<model.Choices.Count;row++)
            {
                var choice=model.Choices[recordingPage*RecordingRows+row];var index=recordingPage*RecordingRows+row;
                var prefix=model.CurrentStore==choice.StoreId?"Current · ":"";
                var title=prefix+Short(choice.Name,42)+" · "+choice.Source+"\n"+Short(choice.StoreId,72);
                if(choice.Available)Button("recording-"+index,title,new Rect(-330,176-row*76,660,64),()=>{chooseRecording?.Invoke(choice.StoreId);Show("recordings");});
                else Label(title+" · "+Short(choice.Reason??choice.State,80),new Rect(-330,176-row*76,660,64));
            }
            if(model.Choices.Count==0)Label(UiLocalization.Text("This host has no ready recordings. Waiting for its catalog…"),new Rect(-300,80,600,55));
            Button("recording-previous",UiLocalization.Text("Previous"),new Rect(-330,-300,220,64),()=>{recordingPage=(recordingPage+pages-1)%pages;Show("recordings");});
            Label((recordingPage+1)+" / "+pages,new Rect(-94,-300,188,64));
            Button("recording-next",UiLocalization.Text("Next"),new Rect(110,-300,220,64),()=>{recordingPage=(recordingPage+1)%pages;Show("recordings");});
            if(model.Pending)Button("recording-cancel",UiLocalization.Text("Cancel opening"),new Rect(-330,-212,660,64),()=>cancelRecording?.Invoke());
            else{Button("recording-host",UiLocalization.Text("Host / settings"),new Rect(-300,-248,290,38),()=>Show("home"));Button("recording-close",model.Presentable?UiLocalization.Text("Return to recording"):UiLocalization.Text("Back to connection"),new Rect(10,-248,290,38),()=>{if(model.Presentable)CloseMenu();else Show("home");});}
        }
    }
}
