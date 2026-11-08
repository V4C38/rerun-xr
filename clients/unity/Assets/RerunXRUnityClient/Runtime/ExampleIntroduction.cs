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
        public readonly string Id,Title,Description,Transition,HeroResource;
        public IReadOnlyList<Feature> Features{get;}
        public float InitialYaw=>Id=="arkit-scenes"?0:Id=="dicom-mri"?0:145;
        ExampleIntroduction(string id,string title,string description,string transition,string resource,params Feature[] features){Id=id;Title=title;Description=description;Transition=transition;HeroResource=resource;Features=Array.AsReadOnly(features);}
        public static ExampleIntroduction For(string id)
        {
            switch(id){
            case "go2-moving":return new ExampleIntroduction(id,"This is a Unitree Go2 robot.","A quadruped navigating an apartment using images, laser measurements and maps.","This is what it sees …","Go2Robot",new Feature("LiDAR","Measures distances to build a 3D map.",new Vector3(0,.2741f,.293f),.036f),new Feature("Camera","Records colour images.",new Vector3(.00003f,.37707f,.32715f),.012f));
            case "arkit-scenes":return new ExampleIntroduction(id,"This is an iPad Pro with LiDAR.","Colour and depth measurements reconstruct the room and its furniture.","This is what it captured …","IpadPro",new Feature("Camera","Captures colour images.",new Vector3(-.072f,.232f,-.0032f),.014f),new Feature("LiDAR","Measures the depth of the room.",new Vector3(-.056f,.215f,-.0032f),.012f));
            case "urdf":return new ExampleIntroduction(id,"This is the SO-ARM100 robot arm.","Recorded joint angles animate the arm’s connected links.","This is how it moves …","ArmRobot",new Feature("Shoulder","Turns the upper arm.",new Vector3(-.07932f,.08804f,-.0373f)),new Feature("Elbow","Bends the arm.",new Vector3(.05017f,.30031f,.01649f)),new Feature("Gripper","Opens and closes to hold objects.",new Vector3(.04691f,.41552f,.01509f)));
            case "dicom-mri":return new ExampleIntroduction(id,"This is an MRI scanner.","Magnetic fields and radio waves create images of the inside of the body.","Let’s explore the scan layer by layer …","MriScanner",new Feature("Scanner bore","The scan is captured inside this opening.",new Vector3(0,.15f,-.075f),.08f),new Feature("Patient table","Moves the person into the scanner.",new Vector3(0,.095f,-.20f),.035f));
            case null:return new ExampleIntroduction("local","Explore your recording.","Explore the recorded data in three dimensions.","Let’s explore the recording …",null);
            default:throw new ArgumentException("Unknown bundled example introduction: "+id,nameof(id));
            }
        }
    }
}
