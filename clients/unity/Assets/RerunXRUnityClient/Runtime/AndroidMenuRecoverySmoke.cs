using System;
using System.Collections;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;

namespace RerunXR.Presentation
{
    /// <summary>Opt-in development check of recovery controls while scene content is hidden.</summary>
    public sealed class AndroidMenuRecoverySmoke : MonoBehaviour
    {
#if UNITY_ANDROID && DEVELOPMENT_BUILD
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Initialize()
        {
            using var player=new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity=player.GetStatic<AndroidJavaObject>("currentActivity");
            using var intent=activity.Call<AndroidJavaObject>("getIntent");
            if(intent.Call<bool>("getBooleanExtra","rerun_xr_verify_menu",false))
                FindFirstObjectByType<WorkspacePresenter>()?.gameObject.AddComponent<AndroidMenuRecoverySmoke>();
        }
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException(message);}
        IEnumerator Start()
        {
            yield return null;
            var presenter=GetComponent<WorkspacePresenter>();var deadline=Time.realtimeSinceStartupAsDouble+90;
            Exception failure=null;
            var open=presenter.OpenBundledRecordingAsync(presenter.BundledRecordings.Single(item=>item.Id=="go2-moving"),default);
            while(!open.IsCompleted&&Time.realtimeSinceStartupAsDouble<deadline)yield return null;
            try{Need(open.IsCompletedSuccessfully,"Local recording did not open");}catch(Exception error){failure=error;}
            while(failure==null&&(!presenter.Timeline.Interactive||presenter.motion.Opacity<.99f)&&Time.realtimeSinceStartupAsDouble<deadline)yield return null;
            if(failure==null)
            {
                try{Need(presenter.Timeline.Interactive,"Timeline never became interactive");presenter.ConnectionWizard.CloseMenu();presenter.Toggle();}catch(Exception error){failure=error;}
                yield return new WaitForSecondsRealtime(2);
            }
            try
            {
                if(failure!=null)throw failure;
                Need(!presenter.motion.requested&&presenter.motion.Opacity<.01f,"3D content stayed visible");
                Need(presenter.Timeline.Interactive,"Hide 3D disabled Show 3D control");
                Need(presenter.NavigationMenu.Interactive,"Hide 3D disabled menu button");
                var navigation=presenter.NavigationMenu;
                var ray=new Ray(navigation.transform.position-navigation.transform.forward*.3f,navigation.transform.forward);
                var pointer=FindFirstObjectByType<TimelinePointerInput>();
                pointer.SubmitRay(ray,false);pointer.SubmitRay(ray,true);pointer.SubmitRay(ray,false);
                Need(presenter.ConnectionWizard.Interactive,"Recovery button did not reopen menu through production pointer routing");
                Need(pointer.LastTargetKind==AppNavigationPanel.PointerKind,"Recovery button press reached scene content");
                ScreenCapture.CaptureScreenshot("menu-recovery-hidden.png");
            }
            catch(Exception error){failure=error;}
            yield return new WaitForSecondsRealtime(1);
            if(failure==null)
            {
                presenter.ConnectionWizard.CloseMenu();
                var rect=TimelinePanel.HideRect;var target=presenter.Timeline.transform.TransformPoint(new Vector3(rect.center.x,rect.center.y,0));
                var ray=new Ray(target-presenter.Timeline.transform.forward*.3f,presenter.Timeline.transform.forward);
                presenter.Timeline.Pointer(ray,true,true);presenter.Timeline.Pointer(ray,false,false);
                if(!presenter.motion.requested)failure=new InvalidOperationException("Show 3D control did not restore content");
            }
            yield return new WaitForSecondsRealtime(2);
            if(failure==null&&presenter.motion.Opacity<.99f)failure=new InvalidOperationException("Restored 3D content stayed hidden");
            presenter.ShowMainMenu();
            File.WriteAllText(Path.Combine(Application.persistentDataPath,"menu-recovery-smoke.json"),JsonConvert.SerializeObject(new{result=failure==null?"passed":"failed",error=failure?.ToString(),menu_visible=presenter.NavigationMenu.Interactive,timeline_interactive=presenter.Timeline.Interactive,scene_restored=presenter.motion.requested,hardware_verified=false},Formatting.Indented));
            Debug.Log(failure==null?"RERUN_XR_MENU_RECOVERY_PASS":"RERUN_XR_MENU_RECOVERY_FAILED "+failure.Message);
        }
#endif
    }
}
