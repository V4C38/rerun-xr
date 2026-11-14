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
        public float InitialYaw=>Id=="go2-moving"?145:0;
        ExampleIntroduction(string id,string description,string resource,params Feature[] features){Id=id;Description=description;HeroResource=resource;Features=Array.AsReadOnly(features);}
        static string T(string en,string zh)=>UiLocalization.SpeechLanguage=="zh"?zh:en;
        static string Label(string id)=>AuthoredNarrationCatalogue.Current.Get("label."+id).Text;
        public static ExampleIntroduction For(string id)
        {
            switch(id){
            case "go2-moving":return new ExampleIntroduction(id,T("A Go2 explores a Hong Kong office with camera images, laser scans and an accumulated map.","Go2 通过相机图像、激光扫描和累计地图探索香港办公室。"),"Go2Robot",new Feature(Label("lidar"),UiLocalization.Text("Measures distances to build a 3D map."),new Vector3(0,.2741f,.293f),.036f),new Feature(Label("camera"),UiLocalization.Text("Records colour images."),new Vector3(.00003f,.37707f,.32715f),.012f));
            case "aist":return new ExampleIntroduction(id,T("Two robot arms fold a towel with overhead and wrist camera views.","双臂机器人折叠毛巾，配有俯视和腕部相机视角。"),"BimanualRig",new Feature(T("Grippers","夹爪"),T("Two grippers handle the towel together.","两个夹爪配合操作毛巾。"),new Vector3(-.085f,.19f,-.06f),.035f),new Feature(T("Wrist cameras","腕部相机"),T("Show the fold close to each tool.","近距离观察每个工具附近的折叠过程。"),new Vector3(.085f,.25f,-.086f),.024f));
            case "pandaset":return new ExampleIntroduction(id,T("A sensor vehicle records street images and laser measurements.","传感器车辆记录街道图像和激光测量数据。"),"SensorVehicle",new Feature(Label("lidar"),T("Measures the street in three dimensions.","测量街道的三维形状。"),new Vector3(0,.34f,0),.045f),new Feature(T("Cameras","相机"),T("Capture views around the vehicle.","拍摄车辆周围的画面。"),new Vector3(0,.285f,-.12f),.025f));
            case "hocap":return new ExampleIntroduction(id,T("Multiple cameras record hands interacting with everyday objects.","多台相机记录双手与日常物体的交互。"),"HandCaptureRig",new Feature(T("RGB-D cameras","RGB-D 相机"),T("Record colour and calibrated depth.","记录彩色图像和经过标定的深度。"),new Vector3(.25f,.37f,.115f),.03f),new Feature(T("Hand joints","手部关节"),T("Published annotations locate hands and objects.","发布的标注提供手部和物体的位置。"),new Vector3(-.10f,.145f,-.02f),.04f));
            case "openneuro-mri":return new ExampleIntroduction(id,T("Explore a defaced structural MRI in three orthogonal slice views.","通过三个正交切片视图探索已去除面部信息的结构 MRI。"),"MriScanner",new Feature(Label("scanner-bore"),T("Images are captured inside the scanner.","扫描仪在内部采集图像。"),new Vector3(0,.15f,-.075f),.08f),new Feature(Label("patient-table"),T("Positions the person for scanning.","帮助受检者就位以进行扫描。"),new Vector3(0,.095f,-.20f),.035f));
            case "mast3r-slam":return new ExampleIntroduction(id,T("Camera images produce an estimated 3D reconstruction.","相机图像生成估计的三维重建结果。"),"ReconstructionCamera",new Feature(Label("camera"),T("Images supply the reconstruction input.","图像是重建所使用的输入。"),new Vector3(0,.17f,-.105f),.05f),new Feature(T("Estimated pose","估计位姿"),T("The reconstruction estimates camera motion.","重建算法估计相机的运动。"),new Vector3(0,.09f,.015f),.025f));
            case null:return new ExampleIntroduction("local",UiLocalization.Text("Explore the recorded data in three dimensions."),null);
            default:throw new ArgumentException("Unknown bundled example introduction: "+id,nameof(id));
            }
        }
    }
}
