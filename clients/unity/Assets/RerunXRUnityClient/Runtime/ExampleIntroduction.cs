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
            case "go2-moving":return new ExampleIntroduction(id,T("Follow a longer Hong Kong office traverse through height-coloured LiDAR and a separate camera view.","通过按高度着色的激光雷达地图和独立相机视图，跟随 Go2 穿行香港办公室。"),"Go2Robot",new Feature(Label("lidar"),T("Laser measurements form the map; colour shows height.","激光测量构成地图，颜色表示高度。"),new Vector3(0,.2741f,.293f),.036f),new Feature(Label("camera"),T("Colour images show the robot’s view separately.","彩色图像独立呈现机器人的视角。"),new Vector3(.00003f,.37707f,.32715f),.012f));
            case "ur5-hanoi":return new ExampleIntroduction(id,T("A robot moves coloured rings on a measured RGB-D workbench, with side and wrist camera views.","机器人在通过 RGB-D 测量的工作台上移动彩色圆环，配有侧面和腕部相机视图。"),"BimanualRig",new Feature(T("Robot arm","机器人手臂"),T("An illustrative arm introduces the recorded manipulation.","示意手臂用于介绍记录中的操作任务。"),new Vector3(-.18125612f,.31939123f,.05669123f),.035f),new Feature(T("Gripper","夹爪"),T("Grasps and releases coloured rings during the task.","在任务中抓取和放开彩色圆环。"),new Vector3(.27273794f,.17220044f,-.05599119f),.026f));
            case "nuscenes":return new ExampleIntroduction(id,T("A moving recording vehicle captures a street with LiDAR, radar and six cameras; the car model is illustrative.","行驶中的记录车辆通过激光雷达、雷达和六台相机采集街道数据；此处的汽车模型仅作示意。"),"SensorVehicle",new Feature(T("Vehicle body","车身"),T("An illustrative car represents the recording platform.","示意汽车模型代表数据采集平台。"),new Vector3(0,.13f,0),.04f),new Feature(T("Recorded motion","记录的运动"),T("Vehicle motion changes the sensor viewpoint.","车辆运动使传感器的观察视角发生变化。"),new Vector3(.12f,.06f,.18f),.03f));
            case "hocap":return new ExampleIntroduction(id,T("A scanned hand model introduces a recording of hands interacting with everyday objects.","通过扫描得到的手部模型，了解双手与日常物体交互的记录。"),"HandCaptureRig",new Feature(T("Hand surface","手部表面"),T("This scanned hand is an illustration, separate from the recorded subject.","此扫描手部模型用于示意，并非记录中的受试者。"),new Vector3(0,.22f,-.015f),.045f),new Feature(T("Joint annotations","关节标注"),T("The recording supplies annotated hand joint positions.","记录提供经过标注的手部关节位置。"),new Vector3(.07f,.33f,-.01f),.035f));
            case "openneuro-mri":return new ExampleIntroduction(id,T("Explore a defaced structural MRI through three perpendicular cuts. Slice positions move independently; colour and contrast settings can be synchronized.","通过三个相互垂直的切面探索已去除面部信息的结构 MRI。切片位置可独立移动，颜色和对比度设置可以同步调整。"),"MriScanner",new Feature(Label("scanner-bore"),T("Images are captured inside the scanner.","扫描仪在内部采集图像。"),new Vector3(0,.15f,-.075f),.08f),new Feature(Label("patient-table"),T("Positions the person for scanning.","帮助受检者就位以进行扫描。"),new Vector3(0,.095f,-.20f),.035f));
            case "mast3r-slam":return new ExampleIntroduction(id,T("Camera images produce an estimated 3D reconstruction; this camera model illustrates the input device without identifying the original camera.","相机图像生成估计的三维重建；此模型用于示意输入设备，并不表示原始拍摄相机。"),"ReconstructionCamera",new Feature(Label("camera"),T("Camera images supply the reconstruction input.","相机图像是重建所使用的输入。"),new Vector3(0,.17f,-.12f),.045f),new Feature(T("Estimated pose","估计位姿"),T("The reconstruction estimates camera motion.","重建算法估计相机的运动。"),new Vector3(.17f,.2f,0),.03f));
            case null:return new ExampleIntroduction("local",UiLocalization.Text("Explore the recorded data in three dimensions."),null);
            default:throw new ArgumentException("Unknown bundled example introduction: "+id,nameof(id));
            }
        }
    }
}
