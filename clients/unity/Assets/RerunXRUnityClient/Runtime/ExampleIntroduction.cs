using System;
using System.Collections.Generic;
using UnityEngine;
namespace RerunXR.Presentation
{
    public sealed class ExampleIntroduction
    {
        public sealed class Feature
        {
            public readonly string Title,Description;
            public readonly Vector3 Position;
            public readonly float Radius;
            public Feature(string title,string description,Vector3 position,float radius=.025f){Title=title;Description=description;Position=position;Radius=radius;}
        }
        public readonly string Id,Description,HeroResource;
        public string TitleNarrationId=>"example."+Id+".title";
        public string TransitionNarrationId=>"example."+Id+".transition";
        public string Title=>AuthoredNarrationCatalogue.Current.Get(TitleNarrationId).Text;
        public string Transition=>AuthoredNarrationCatalogue.Current.Get(TransitionNarrationId).Text;
        public IReadOnlyList<Feature> Features{get;}
        public float InitialYaw=>Id=="arkit-scenes"?0:Id=="dicom-mri"?0:145;
        ExampleIntroduction(string id,string description,string resource,params Feature[] features){Id=id;Description=description;HeroResource=resource;Features=Array.AsReadOnly(features);}
        static string Label(string id)=>AuthoredNarrationCatalogue.Current.Get("label."+id).Text;
        public static ExampleIntroduction For(string id)
        {
            switch(id){
            case "go2-moving":return new ExampleIntroduction(id,UiLocalization.Text("A quadruped navigating an apartment using images, laser measurements and maps."),"Go2Robot",new Feature(Label("lidar"),UiLocalization.Text("Measures distances to build a 3D map."),new Vector3(0,.2741f,.293f),.036f),new Feature(Label("camera"),UiLocalization.Text("Records colour images."),new Vector3(.00003f,.37707f,.32715f),.012f));
            case "arkit-scenes":return new ExampleIntroduction(id,UiLocalization.Text("Colour and depth measurements reconstruct the room and its furniture."),"IpadPro",new Feature(Label("camera"),UiLocalization.Text("Captures colour images."),new Vector3(-.072f,.232f,-.0032f),.014f),new Feature(Label("lidar"),UiLocalization.Text("Measures the depth of the room."),new Vector3(-.056f,.215f,-.0032f),.012f));
            case "urdf":return new ExampleIntroduction(id,UiLocalization.Text("Recorded joint angles animate the arm’s connected links."),"ArmRobot",new Feature(Label("shoulder"),UiLocalization.Text("Turns the upper arm."),new Vector3(-.07932f,.08804f,-.0373f)),new Feature(Label("elbow"),UiLocalization.Text("Bends the arm."),new Vector3(.05017f,.30031f,.01649f)),new Feature(Label("gripper"),UiLocalization.Text("Opens and closes to hold objects."),new Vector3(.04691f,.41552f,.01509f)));
            case "dicom-mri":return new ExampleIntroduction(id,UiLocalization.Text("Magnetic fields and radio waves create images of the inside of the body."),"MriScanner",new Feature(Label("scanner-bore"),UiLocalization.Text("The scan is captured inside this opening."),new Vector3(0,.15f,-.075f),.08f),new Feature(Label("patient-table"),UiLocalization.Text("Moves the person into the scanner."),new Vector3(0,.095f,-.20f),.035f));
            case null:return new ExampleIntroduction("local",UiLocalization.Text("Explore the recorded data in three dimensions."),null);
            default:throw new ArgumentException("Unknown bundled example introduction: "+id,nameof(id));
            }
        }
    }
}
