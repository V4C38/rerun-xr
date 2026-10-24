using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RerunXR.Client.Packages;
using UnityEngine;

namespace RerunXR.Presentation.Connectivity
{
    public sealed partial class ConnectWizard
    {
        Func<IReadOnlyList<InstalledRecording>> installedRecordings;
        Func<InstalledRecording,CancellationToken,Task> openInstalledRecording;
        Func<string,CancellationToken,Task> deleteInstalledRecording;
#if DEVELOPMENT_BUILD || UNITY_EDITOR
        Func<CancellationToken,Task> openDevelopmentRecording;
        public void ConfigureDevelopmentRecording(Func<CancellationToken,Task> open) { openDevelopmentRecording=open; }
#endif
        int localLibraryPage;
        string deletingIdentity;
        public void ConfigureLocalLibrary(Func<IReadOnlyList<InstalledRecording>> list,
            Func<InstalledRecording,CancellationToken,Task> open, Func<string,CancellationToken,Task> delete)
        { installedRecordings=list; openInstalledRecording=open; deleteInstalledRecording=delete; }
        public void ShowLocalLibrary() { Reopen(); Show("local-library"); }
        void DrawLocalLibrary()
        {
            SetMessage("Installed recordings · available offline. Open a recording or return to connect to a host.");
            if(busy)
            {
                SetMessage("Opening recording…");
                Button("local-cancel","Cancel opening",new Rect(-300,-248,600,38),CancelOperation);return;
            }
            try
            {
                var recordings=installedRecordings?.Invoke()??Array.Empty<InstalledRecording>();
                int count=recordings.Count;
#if DEVELOPMENT_BUILD || UNITY_EDITOR
                if(openDevelopmentRecording!=null)count++;
#endif
                int pages=Math.Max(1,(count+3)/4);localLibraryPage=Math.Min(localLibraryPage,pages-1);
                for(int row=0;row<4&&localLibraryPage*4+row<count;row++)
                {
                    int index=localLibraryPage*4+row;
#if DEVELOPMENT_BUILD || UNITY_EDITOR
                    if(index==recordings.Count)
                    {
                        Button("development-recording","Preloaded development recording\nIncomplete export · playback preview",new Rect(-300,118-row*64,600,58),()=>OpenRecording(openDevelopmentRecording));
                        continue;
                    }
#endif
                    var recording=recordings[index];
                    string title=Short(recording.Manifest.ApplicationId,38)+"\n"+(recording.Compatible?recording.Manifest.Identity.Substring(0,12)+" · Available offline":Short(recording.CompatibilityIssue,66));
                    if(recording.Compatible)Button("local-open-"+index,title,new Rect(-300,118-row*64,450,58),()=>OpenInstalled(recording));
                    else Label(title,new Rect(-300,118-row*64,450,58));
                    Button("local-delete-"+index,deletingIdentity==recording.Manifest.Identity?"Confirm delete":"Delete",new Rect(160,118-row*64,140,58),()=>{
                        if(deletingIdentity!=recording.Manifest.Identity){deletingIdentity=recording.Manifest.Identity;Show("local-library");}
                        else DeleteInstalled(recording.Manifest.Identity);
                    });
                }
                if(count==0)Label("No recordings installed yet.",new Rect(-300,65,600,55));
                Button("local-previous","Previous",new Rect(-300,-175,180,34),()=>{localLibraryPage=(localLibraryPage+pages-1)%pages;deletingIdentity=null;Show("local-library");});
                Label((localLibraryPage+1)+" / "+pages,new Rect(-110,-175,200,34));
                Button("local-next","Next",new Rect(120,-175,180,34),()=>{localLibraryPage=(localLibraryPage+1)%pages;deletingIdentity=null;Show("local-library");});
            }
            catch(Exception error){SetMessage("Recording library: "+error.Message);}
            Button("browse-recordings","Browse examples",new Rect(-300,-210,600,30),ShowCatalogue);
            Button("back","Connect to host / settings",new Rect(-300,-248,600,38),()=>{deletingIdentity=null;Show("home");});
        }
        void OpenInstalled(InstalledRecording recording)
        { if(openInstalledRecording!=null)OpenRecording(cancellation=>openInstalledRecording(recording,cancellation)); }
        async void OpenRecording(Func<CancellationToken,Task> open)
        {
            if(busy||open==null)return;
            int version=BeginOperation();Show("local-library");
            try { await open(operation.Token);if(version==generation){busy=false;SetMessage("Preparing recording…");} }
            catch(OperationCanceledException) { }
            catch(Exception error){LastFailure=error;if(version==generation){busy=false;Show("local-library");SetMessage(error.Message);}}
        }
        async void DeleteInstalled(string identity)
        {
            if(busy||deleteInstalledRecording==null)return;
            int version=BeginOperation();Show("local-library");
            try { await deleteInstalledRecording(identity,operation.Token);if(version==generation){busy=false;deletingIdentity=null;Show("local-library");} }
            catch(OperationCanceledException) { }
            catch(Exception error){LastFailure=error;if(version==generation){busy=false;Show("local-library");SetMessage(error.Message);}}
        }
    }
}
