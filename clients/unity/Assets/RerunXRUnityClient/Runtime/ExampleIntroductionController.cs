using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using RerunXR.Client;
namespace RerunXR.Presentation
{
    public sealed class ExampleIntroductionController:MonoBehaviour
    {
        enum Phase{Hidden,Preparing,Hero,Transition,Closing,Content}
        Phase phase;WorkspacePresenter owner;NarrativeScreen narration;ExampleHero hero;ExampleIntroduction profile;Action revealed;float seconds;RerunXRSession sourceOwner,preparingOwner;long sourceGeneration,preparingGeneration,request;Task initialSubjectSeek;RerunXRSession initialSubjectOwner;
        bool menuCovered;
        public bool Standalone{get;private set;}
        public float Seconds=>seconds;
        public bool HoldsPanels=>phase==Phase.Preparing||phase==Phase.Hero||phase==Phase.Transition||phase==Phase.Closing;
        public bool Transitioning=>phase==Phase.Transition||phase==Phase.Closing;
        public TutorialStep ReviewStep=>phase==Phase.Preparing?TutorialStep.Preparing:phase==Phase.Hero?TutorialStep.Robot:phase==Phase.Content?TutorialStep.Loading:phase==Phase.Hidden?TutorialStep.Done:TutorialStep.Sees;
        public void Initialize(WorkspacePresenter presenter,NarrativeScreen screen,ExampleHero model){owner=presenter;narration=screen;hero=model;}
        public void PrepareStandalone(){CancelImmediately();Standalone=true;phase=Phase.Preparing;seconds=0;owner.motion.OpeningHeld=true;sourceOwner=null;preparingOwner=owner.Session;preparingGeneration=owner.Session?.SourceGeneration??-1;request=owner.SourcePresentationRequest;}
        public void Show(ExampleIntroduction value,Action afterReveal){profile=value;revealed=afterReveal;sourceOwner=owner.Session;sourceGeneration=owner.Session?.SourceGeneration??-1;phase=Phase.Hero;seconds=0;owner.NavigationMenu.gameObject.SetActive(true);owner.ConnectionWizard.SetNarrativeSuppressed(true);narration.ShowAuthored(profile.TitleNarrationId,UiLocalization.Text("Continue"),Continue,withHero:true);hero.Show(profile);}
        public void Continue(){if(phase!=Phase.Hero)return;owner.AssistantNarrator?.InterruptScreen(narration,narration.NarrationRevision);hero.Hide();owner.motion.OpeningHeld=false;owner.motion.PrepareContentReveal();narration.ShowAuthored(profile.TransitionNarrationId,null,null);phase=Phase.Transition;seconds=0;}
        public bool PrepareInitialSubject()
        {
            if(initialSubjectOwner!=owner.Session){initialSubjectOwner=owner.Session;initialSubjectSeek=null;}
            if(initialSubjectSeek!=null){if(!initialSubjectSeek.IsCompleted)return false;initialSubjectSeek.GetAwaiter().GetResult();initialSubjectSeek=null;}
            if(!owner.Ready||!owner.motion.ContentReady||owner.Loading)return false;
            if(owner.TryRecordedSubjectStart(out var first)&&owner.Session.Timeline.Current.t<first){initialSubjectSeek=owner.Session.SeekAsync(owner.Session.ActiveTimeline.name,first,CancellationToken.None,false);return false;}
            return true;
        }
        public void CancelImmediately(){phase=Phase.Hidden;menuCovered=false;Standalone=false;revealed=null;hero?.HideImmediately();narration?.HideImmediately();if(owner!=null){owner.motion.OpeningHeld=false;owner.ConnectionWizard.SetNarrativeSuppressed(false);}}
        void LateUpdate(){if(phase==Phase.Hidden||owner==null)return;
            if(phase!=Phase.Preparing&&owner.ConnectionWizard.PresentationOpen){if(!menuCovered){menuCovered=true;hero.Hide();narration.Hide();}return;}
            if(menuCovered){menuCovered=false;if(phase==Phase.Hero){narration.ShowAuthored(profile.TitleNarrationId,UiLocalization.Text("Continue"),Continue,withHero:true);hero.Show(profile);}else if(phase==Phase.Transition)narration.ShowAuthored(profile.TransitionNarrationId,null,null);}
            if(owner.PresentationError!=null&&(phase!=Phase.Preparing||preparingOwner!=owner.Session||preparingGeneration!=(owner.Session?.SourceGeneration??-1))){CancelImmediately();owner.ConnectionWizard.ShowNormalHome();owner.ConnectionWizard.ReportFailure(UiLocalization.Text("Replay could not open."));return;}
            seconds+=PresentationTime.DeltaTime;
            if((phase==Phase.Preparing||phase==Phase.Transition)&&seconds>90){CancelImmediately();owner.ConnectionWizard.ShowNormalHome();owner.ConnectionWizard.ReportFailure(UiLocalization.Text("Replay could not open."));return;}
            if(phase!=Phase.Preparing&&(sourceOwner!=owner.Session||sourceGeneration!=(owner.Session?.SourceGeneration??-1))){CancelImmediately();return;}
            if(phase==Phase.Preparing){if(request!=owner.SourcePresentationRequest||owner.ConnectionWizard.LastFailure!=null){CancelImmediately();return;}try{if((preparingOwner!=owner.Session||preparingGeneration!=(owner.Session?.SourceGeneration??-1))&&owner.Session?.Recording!=null&&PrepareInitialSubject()&&!owner.ConnectionWizard.Visible)Show(ExampleIntroduction.For(owner.ActiveExampleId),null);}catch(Exception error){CancelImmediately();owner.ConnectionWizard.ReportFailure(error.Message);}return;}
            if(phase==Phase.Transition&&seconds>=2.6f&&narration.NarrationComplete){narration.Hide();phase=Phase.Closing;}
            if(phase==Phase.Closing&&!narration.Visible&&!hero.Visible){owner.motion.OpeningHeld=false;owner.ConnectionWizard.SetNarrativeSuppressed(false);owner.NavigationMenu.gameObject.SetActive(true);if(Standalone)phase=Phase.Content;else{phase=Phase.Hidden;var action=revealed;revealed=null;action?.Invoke();}}
            if(phase==Phase.Content&&owner.OpeningComplete){if(owner.RecordedLabels.Count>0&&!Array.Exists(owner.GetComponentsInChildren<RecordedSubjectAnnotation>(true),annotation=>annotation.IsFor(owner))){var node=new GameObject("Recorded subject annotation");node.transform.SetParent(owner.transform,false);node.AddComponent<RecordedSubjectAnnotation>().Show(owner,false);}phase=Phase.Hidden;Standalone=false;}
        }
        void OnDestroy(){revealed=null;}
    }
}
