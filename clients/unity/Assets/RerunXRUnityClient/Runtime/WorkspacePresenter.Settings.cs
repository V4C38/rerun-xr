using System;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation
{
    public partial class WorkspacePresenter
    {
        bool restoreSavedPlaybackSpeed;
        public string SettingsContext
        {
            get{var name=(string)Session?.Recording?["application_id"];if(string.IsNullOrEmpty(name))return UiLocalization.Text("Open a recording to save its workspace settings.");return UiLocalization.Text("Application: ")+(name.Length>80?name.Substring(0,80)+"…":name);}
        }
        string PreferenceApplication()
        {
            var source=(string)Session?.Recording?["application_id"]??(string)Session?.Recording?["store_id"]??"rerun-xr";
            try{WorkspacePreferences.Identity(source);return source;}
            catch(ArgumentException){return "recording:"+((string)Session?.Recording?["store_id"]??"unknown");}
        }
        void RemoveLegacyEndpoint()
        {
            try{if(PlayerPrefs.HasKey("rerunxr.endpoint")){PlayerPrefs.DeleteKey("rerunxr.endpoint");PlayerPrefs.Save();}}
            catch(PlayerPrefsException){Status=UiLocalization.Text("Old endpoint history could not be cleared on this device.");}
        }
        void SaveDeviceBoolean(string key,bool value)
        {
            try{PlayerPrefs.SetInt(key,value?1:0);PlayerPrefs.Save();}
            catch(PlayerPrefsException){Status=UiLocalization.Text("The setting applies now but could not be saved on this device.");}
        }
        void ConfigureApplicationSettings()
        {
            PanelMotion.PersistenceScope=PreferenceApplication()+":open:"+Guid.NewGuid().ToString("N");
            foreach(var anchor in PanelGrabAnchor.Active)if(anchor.Workspace==motion)anchor.ReloadSavedOffset();
            presentationPreferences=new PresentationPreferences(new UnityPresentationPreferenceStore(),PanelMotion.PersistenceScope);
            restoreSavedPlaybackSpeed=false;
            motion.LayoutYawInitialized=false;
        }
        void ConfigureSettingsWizard()
        {
            ConfigureResourceCacheWizard();
            ConnectionWizard.ConfigureSettings(()=>ReducedMotion,SetReducedMotion,()=>DominantRight,value=>{EndSettingsGrabs();SetDominantHand(value);},ResetCurrentApplicationSettings,ResetAllApplicationSettings,()=>SettingsContext);
        }
        public void SaveMapPresentationScale(){}
        void UpdateSavedSettings()
        {
            if(!restoreSavedPlaybackSpeed||!Ready||Session?.ActiveTimeline==null||presentationPreferences==null)return;
            if(Session.Links.Current.HasValue){restoreSavedPlaybackSpeed=false;return;}
            if(Session.ActiveTimeline.IsNavigation){restoreSavedPlaybackSpeed=false;return;}
            // Do not alter follow-live or interrupt a user who has already started playback.
            if(Session.Timeline.Current.mode=="follow_live")return;
            restoreSavedPlaybackSpeed=false;
            if(Session.Timeline.Current.mode!="paused")return;
            var preferred=presentationPreferences.PlaybackSpeed();
            if(Math.Abs(Session.Timeline.Current.speed-preferred)>.0001)ExecuteReplayControl((session,cancellation)=>session.SetSpeedAsync(preferred,cancellation));
        }
        public void ResetCurrentApplicationSettings()
        {
            if(Session?.Recording==null||presentationPreferences==null){Status=UiLocalization.Text("Open a recording before resetting its settings.");return;}
            EndSettingsGrabs();
            UnityWorkspacePreferences.Current.ResetApplication(PanelMotion.PersistenceScope);ApplySettingsReset();
        }
        public void ResetAllApplicationSettings(){EndSettingsGrabs();UnityWorkspacePreferences.Current.ResetPresentation();ApplySettingsReset();}
        void EndSettingsGrabs(){Manipulator?.Release();foreach(var anchor in PanelGrabAnchor.Active)anchor.EndGrab();}
        void ApplySettingsReset()
        {
            foreach(var anchor in PanelGrabAnchor.Active)anchor.ReloadSavedOffset();
            // A reset changes scale/arc displacements, never the workspace's room position or recording facts.
            if(motion!=null&&fittedExtent>0&&!float.IsNaN(fittedExtent)&&!float.IsInfinity(fittedExtent)){if(SpatialPresentation?.Initialized==true){SpatialPresentation.RestoreDefaultSizes();SpatialPresentation.ApplyRequested(motion);}else motion.SetInitialScale(Mathf.Min(theme.grabMaxScale,.6f/fittedExtent));}
            restoreSavedPlaybackSpeed=false;
            if(Ready&&Session?.ActiveTimeline!=null&&!Session.Links.Current.HasValue&&!Session.ActiveTimeline.IsNavigation&&Session.Timeline.Current.mode!="follow_live")ExecuteReplayControl((session,cancellation)=>session.SetSpeedAsync(1.0,cancellation));
            Status=UiLocalization.Text("Saved application settings reset. The workspace stays in its current room position.");
        }
    }
}
