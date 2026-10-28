using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RerunXR.Client.Packages;
using UnityEngine;

namespace RerunXR.Presentation.Connectivity
{
    public sealed partial class ConnectWizard
    {
        Func<CancellationToken,Task<RecordingCatalogue>> loadCatalogue;
        Func<RecordingCatalogueEntry,CancellationToken,IProgress<float>,Task<InstalledRecording>> installCatalogueEntry;
        ISet<string> catalogueFeatures;
        RecordingCatalogue catalogue;
        int cataloguePage;
        RecordingCatalogueEntry catalogueDetails;
        string catalogueStatus="Browse prepared examples, download once, then open them offline.";
        public void ConfigureCatalogue(Func<CancellationToken,Task<RecordingCatalogue>> load,
            Func<RecordingCatalogueEntry,CancellationToken,IProgress<float>,Task<InstalledRecording>> install,ISet<string> features)
        {loadCatalogue=load;installCatalogueEntry=install;catalogueFeatures=new HashSet<string>(features);}
        public void ShowCatalogue(){Reopen();Show("recording-catalogue");if(catalogue==null)RefreshCatalogue();}
        void DrawCatalogue()
        {
            SetMessage(catalogueStatus);
            if(busy){Button("catalogue-cancel","Cancel",new Rect(-330,-300,660,64),()=>{CancelOperation();catalogueStatus="Canceled. Verified download files are kept for retry.";Show("recording-catalogue");});return;}
            var entries=catalogue?.Entries??Array.Empty<RecordingCatalogueEntry>();
            var installed=new HashSet<string>((installedRecordings?.Invoke()??Array.Empty<InstalledRecording>()).Select(r=>r.Manifest.Identity));
            int pages=Math.Max(1,(entries.Count+2)/3);cataloguePage=Math.Min(cataloguePage,pages-1);
            for(int row=0;row<3&&cataloguePage*3+row<entries.Count;row++){
                int index=cataloguePage*3+row;var entry=entries[index];var issue=entry.CompatibilityIssue(catalogueFeatures);
                bool offline=installed.Contains(entry.Identity);
                Button("catalogue-details-"+index,Short(entry.Title,40)+"\n"+Short(entry.Description,66)+"\n"+Short(entry.License,30)+" · "+(entry.DownloadBytes/(1024m*1024m)).ToString("0.0",System.Globalization.CultureInfo.InvariantCulture)+" MiB",new Rect(-330,132-row*124,460,112),()=>{catalogueDetails=entry;Show("recording-details");});
                if(issue!=null)Label(Short(issue,50),new Rect(142,132-row*124,188,112));
                else Button("catalogue-install-"+index,offline?"Installed":"Download",new Rect(142,132-row*124,188,112),()=>{if(offline)Show("local-library");else InstallCatalogue(entry);});
            }
            if(entries.Count==0){var empty=Label("No examples loaded. Refresh to browse available recordings.",new Rect(-300,-40,600,100));empty.alignment=TextAnchor.MiddleCenter;}
            if(pages>1){
            Button("catalogue-previous","Previous",new Rect(-330,-300,220,64),()=>{cataloguePage=(cataloguePage+pages-1)%pages;Show("recording-catalogue");});
            Label((cataloguePage+1)+" / "+pages,new Rect(-94,-300,188,64));
            Button("catalogue-next","Next",new Rect(110,-300,220,64),()=>{cataloguePage=(cataloguePage+1)%pages;Show("recording-catalogue");});
            }
            Button("catalogue-refresh","Refresh examples",new Rect(-330,-212,660,64),RefreshCatalogue);
            Button("catalogue-back","Installed recordings",new Rect(-330,-300,660,64),()=>Show("local-library"));
        }
        void DrawCatalogueDetails()
        {
            var entry=catalogueDetails;if(entry==null){Show("recording-catalogue");return;}
            SetMessage(entry.Title);
            Label(Short(entry.Description,520),new Rect(-330,0,660,240));
            Label("License: "+entry.License+"\nSource: "+Short(entry.Source.AbsoluteUri,140),new Rect(-330,-156,660,136));
            Button("catalogue-copy-source","Copy source URL",new Rect(-330,-300,660,64),()=>{GUIUtility.systemCopyBuffer=entry.Source.AbsoluteUri;SetMessage("Source URL copied.");});
            Button("catalogue-details-back","Back to examples",new Rect(-330,-300,660,64),()=>Show("recording-catalogue"));
        }
        async void RefreshCatalogue()
        {
            if(busy||loadCatalogue==null)return;
            int version=BeginOperation();catalogueStatus="Loading examples…";Show("recording-catalogue");
            try {var loaded=await loadCatalogue(operation.Token);if(version==generation){catalogue=loaded;cataloguePage=0;busy=false;catalogueStatus=loaded.Entries.Count==0?"No examples are currently offered.":"Download once, then open from installed recordings offline.";Show("recording-catalogue");}}
            catch(OperationCanceledException){if(version==generation){busy=false;catalogueStatus="Catalogue request timed out. Retry or open an installed recording.";Show("recording-catalogue");}}
            catch(Exception error){LastFailure=error;if(version==generation){busy=false;catalogueStatus="Could not load examples: "+error.Message;Show("recording-catalogue");}}
        }
        async void InstallCatalogue(RecordingCatalogueEntry entry)
        {
            if(busy||installCatalogueEntry==null)return;
            int version=BeginOperation(TimeSpan.FromMinutes(30));catalogueStatus="Downloading "+entry.Title+"…";Show("recording-catalogue");
            var progress=new Progress<float>(fraction=>{if(version==generation&&busy&&page=="recording-catalogue")SetMessage("Downloading "+entry.Title+" · "+Mathf.RoundToInt(Mathf.Clamp01(fraction)*100)+"%");});
            try {await installCatalogueEntry(entry,operation.Token,progress);if(version==generation){busy=false;catalogueStatus=entry.Title+" is available offline. Open it from installed recordings.";Show("recording-catalogue");}}
            catch(OperationCanceledException){if(version==generation){busy=false;catalogueStatus="Download canceled. Verified files are kept for retry.";Show("recording-catalogue");}}
            catch(Exception error){LastFailure=error;if(version==generation){busy=false;catalogueStatus="Download failed: "+error.Message;Show("recording-catalogue");}}
        }
    }
}
