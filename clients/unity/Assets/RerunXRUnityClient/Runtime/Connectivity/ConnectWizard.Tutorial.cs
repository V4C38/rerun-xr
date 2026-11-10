using System;
using System.Linq;
using UnityEngine;
namespace RerunXR.Presentation.Connectivity
{
    public sealed partial class ConnectWizard
    {
        bool tourWelcome;public bool TutorialExamples;
        Action continueTour,skipTour;
        public void ShowWelcome(Action next,Action skip){continueTour=next;skipTour=skip;tourWelcome=true;Reopen();}
        public void ShowNormalHome(){tourWelcome=false;Reopen();}
        public bool TryTutorialControl(string name,out Transform frame,out Rect bounds){frame=transform;return TryControlRect(name,out bounds);}
        public void PrepareTutorialLibrary(){TutorialExamples=true;localLibraryPage=0;ShowLocalLibrary();}
        public void EndTutorialLibrary(){TutorialExamples=false;}
        void DrawTourWelcome(){
            chromeRoot.GetComponent<RerunPanelChrome>().Title.text=UiLocalization.Text("Welcome to Rerun");SetMessage(UiLocalization.Text("Would you like to take a tour?"));message.rectTransform.anchoredPosition=new Vector2(0,-15);HeroImage();
            CreateButton("tour-continue",UiLocalization.Text("Continue"),new Rect(-330,-144,322,64),()=>continueTour?.Invoke());
            CreateButton("tour-skip",UiLocalization.Text("Skip"),new Rect(8,-144,322,64),()=>skipTour?.Invoke());
        }
    }
}
