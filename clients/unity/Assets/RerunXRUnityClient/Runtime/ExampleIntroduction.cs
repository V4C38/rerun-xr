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
        public float InitialYaw=>Id=="go2-moving"?145:Id=="nuscenes"?-30:0;
        ExampleIntroduction(string id,string description,string resource,params Feature[] features){Id=id;Description=description;HeroResource=resource;Features=Array.AsReadOnly(features);}
        static string T(string en,string zh)=>UiLocalization.SpeechLanguage=="zh"?zh:en;
        static string Label(string id)=>AuthoredNarrationCatalogue.Current.Get("label."+id).Text;
        public static ExampleIntroduction For(string id)
        {
            switch(id){
            case "go2-moving":return new ExampleIntroduction(id,T("The robot explores an office in Hong Kong, recording its movement and surroundings.","机器人正在探索香港的一间办公室，记录自身运动和周围环境。"),"Go2Robot",new Feature(Label("lidar"),T("Laser measurements form the map; colour shows height.","激光测量构成地图，颜色表示高度。"),new Vector3(0,.2741f,.293f),.036f),new Feature(Label("camera"),T("Colour images show the robot’s view separately.","彩色图像独立呈现机器人的视角。"),new Vector3(.00003f,.37707f,.32715f),.012f));
            case "ur5-hanoi":return new ExampleIntroduction(id,T("The arm picks up and places coloured rings on a workbench, requiring precise positioning and gripping.","机械臂在工作台上抓取和放置彩色圆环，需要精确定位和抓握。"),"BimanualRig",new Feature(T("Robot arm","机器人手臂"),T("An illustrative arm introduces the recorded manipulation.","示意手臂用于介绍记录中的操作任务。"),new Vector3(-.18125612f,.31939123f,.05669123f),.035f),new Feature(T("Gripper","夹爪"),T("Grasps and releases coloured rings during the task.","在任务中抓取和放开彩色圆环。"),new Vector3(.27273794f,.17220044f,-.05599119f),.026f));
            case "nuscenes":return new ExampleIntroduction(id,T("The vehicle moves through a city street, recording traffic and buildings through synchronized sensor measurements.","车辆行驶在城市街道上，通过同步的传感器测量记录交通和建筑物。"),"SensorVehicle",new Feature(Label("lidar"),T("Measures distances to surrounding surfaces.","测量与周围表面之间的距离。"),new Vector3(0,.233f,0),.019f),new Feature(Label("camera"),T("Captures synchronized views around the vehicle.","采集车辆周围的同步图像。"),new Vector3(-.0415f,.205f,0),.009f));
            case "hocap":return new ExampleIntroduction(id,T("A person manipulates everyday objects on a workbench while their hand movements are recorded.","一名参与者在工作台上操作日常物品，同时记录其手部运动。"),"HandCaptureRig",new Feature(T("Hand surface","手部表面"),T("This scanned hand is an illustration, separate from the recorded subject.","此扫描手部模型用于示意，并非记录中的受试者。"),new Vector3(0,.22f,-.015f),.045f),new Feature(T("Joint annotations","关节标注"),T("The recording supplies annotated hand joint positions.","记录提供经过标注的手部关节位置。"),new Vector3(.07f,.33f,-.01f),.035f));
            case "openneuro-mri":return new ExampleIntroduction(id,T("This structural brain scan reveals internal anatomy through three perpendicular slices.","这份脑部结构扫描通过三个相互垂直的切片展示内部解剖结构。"),"MriScanner",new Feature(Label("scanner-bore"),T("Images are captured inside the scanner.","扫描仪在内部采集图像。"),new Vector3(0,.15f,-.075f),.08f),new Feature(Label("patient-table"),T("Positions the person for scanning.","帮助受检者就位以进行扫描。"),new Vector3(0,.095f,-.20f),.035f));
            case "mast3r-slam":return new ExampleIntroduction(id,T("The camera moves through a room, revealing its estimated trajectory and reconstructed surroundings.","相机在房间内移动，展示估计的运动轨迹和重建的周围环境。"),"ReconstructionCamera",new Feature(Label("camera"),T("Camera images supply the reconstruction input.","相机图像是重建所使用的输入。"),new Vector3(0,.17f,-.12f),.045f),new Feature(T("Estimated pose","估计位姿"),T("The reconstruction estimates camera motion.","重建算法估计相机的运动。"),new Vector3(.17f,.2f,0),.03f));
            case null:return new ExampleIntroduction("local",UiLocalization.Text("Explore the recorded data in three dimensions."),null);
            default:throw new ArgumentException("Unknown bundled example introduction: "+id,nameof(id));
            }
        }
    }
}
