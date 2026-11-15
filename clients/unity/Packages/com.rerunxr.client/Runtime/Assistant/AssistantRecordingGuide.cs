#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client.Assistant
{
    /// <summary>Curated exploration questions resolved against a verified local companion.
    /// Suggestions never create observations, references, geometry or event clocks.</summary>
    internal static class AssistantRecordingGuide
    {
        internal static JObject Build(JObject source,string resource)
        {
            string example=resource.Substring(resource.LastIndexOf('/')+1);
            var entities=((JArray)source["catalog"]!["entities"]!).OfType<JObject>().ToArray();
            var streams=((JArray)source["streams"]!).OfType<JObject>().ToArray();
            var knowledge=((JArray)source["knowledge"]!).OfType<JObject>().ToArray();
            var topics=new JArray();
            JObject Call(string tool,JObject arguments)=>new JObject{["tool"]=tool,["arguments"]=arguments};
            void Add(string id,string english,string chinese,string question,string questionZh,string limit,params string[] paths)
            {
                var selected=entities.Where(row=>paths.Any(path=>path.EndsWith("/**",StringComparison.Ordinal)?((string?)row["path"])?.StartsWith(path.Substring(0,path.Length-2),StringComparison.Ordinal)==true:(string?)row["path"]==path)).Take(6).ToArray();
                if(selected.Length==0)return;
                var refs=new JArray(selected.Select(row=>row["ref"]!.DeepClone()));
                var queries=new JArray(selected.Select(row=>Call("xr_inspect",new JObject{["ref"]=row["ref"]!.DeepClone()})));
                var visual=new JArray();
                JObject[] WithKinds(params string[] kinds)=>selected.Where(row=>((JArray?)source["inspect"]![(string)row["ref"]!]?["object"]?["properties"]?["snapshots"])?.OfType<JObject>().Any(snapshot=>kinds.Contains((string?)snapshot["kind"]))==true).ToArray();
                var visibility=new JArray(WithKinds("points","lines","skeleton","mesh","depth","volume","boxes","image","series").Select(row=>Call("xr_set_source_visibility",new JObject{["ref"]=row["ref"]!.DeepClone(),["visible"]=true})));
                // Geometry/panel presence is source evidence; its current visibility is checked by the renderer.
                var highlightable=WithKinds("points","lines","skeleton","mesh","depth","volume","boxes").Take(3).ToArray();
                if(highlightable.Length==1)visual.Add(Call("xr_highlight_source",new JObject{["ref"]=highlightable[0]["ref"]!.DeepClone()}));
                else if(highlightable.Length>1)visual.Add(Call("xr_highlight_group",new JObject{["refs"]=new JArray(highlightable.Select(row=>row["ref"]!.DeepClone()))}));
                var matchingStreams=streams.Where(row=>selected.Any(entity=>(string?)entity["ref"]==(string?)row["entity_ref"])&&(long?)row["row_count"]>0).Take(3).ToArray();
                foreach(var stream in matchingStreams)
                {
                    string reference=(string)stream["ref"]!;
                    queries.Add(Call("xr_query_measurements",new JObject{["stream_ref"]=reference,["start"]=null,["end"]=null,["limit"]=256,["cursor"]=null}));
                    var rows=source["measurements"]?[reference]?["rows"] as JArray;
                    if(rows!=null&&rows.Count>0&&rows.OfType<JObject>().All(row=>row["values"] is JArray values&&values.Count==1)&&(new[]{"f32","f64"}.Contains((string?)stream["encoding"])))
                    {
                        queries.Add(Call("xr_scalar_statistics",new JObject{["stream_ref"]=reference,["start"]=null,["end"]=null}));
                        visual.Add(new JObject{["tool"]="xr_show_plot",["artifact_from_query"]="xr_query_measurements",["stream_ref"]=reference,["instruction"]="Use that query response's artifact_ref as ref; never invent an artifact handle. Page/narrow the interval for more than256 original rows."});
                    }
                }
                topics.Add(new JObject{["id"]=id,["title_en"]=english,["title_zh"]=chinese,["question_en"]=question,["question_zh"]=questionZh,["evidence_refs"]=refs,["source_paths"]=new JArray(selected.Select(row=>row["path"]!.DeepClone())),["queries"]=queries,["visibility_requests"]=visibility,["visualizations"]=visual,["interpretation_limit"]=limit});
            }
            switch(example)
            {
                case "go2-moving":
                    Add("sensor-map","Live sensing versus the prior map","实时感知与先验地图","Compare the current LiDAR scan with the prior map and explain genuine gaps.","比较实时激光雷达与先验地图，并解释真实的数据缺口。","The prior map and authored wire proxy are presentation aids. Missing scan support is unknown space, not an obstacle or an observed empty area; the camera projection is authored, not measured calibration.","/world/instantaneous_lidar","/world/prior_map","/world/go2/body_axes","/world/go2/authored_wire_box");
                    Add("speed","Where motion changes","运动变化","Plot recorded speed and find a low-speed interval, then show the corresponding source time.","绘制记录速度，找出低速区间，并展示对应的源时间。","Use original source clocks and sampled statistics. A slow interval or turn does not establish its physical cause.","/motion/speed","/world/recorded_trajectory");
                    Add("camera","The robot's recorded view","机器人的记录视角","Show the recorded camera view alongside the robot pose.","将记录相机视角与机器人位姿一起展示。","RGB and LiDAR are not independently verified as registered; do not invent camera intrinsics or treat an authored proxy as measured robot geometry.","/world/go2_camera/image","/world/go2/body_axes");break;
                case "ur5-hanoi":
                    Add("robot-state","Arm and gripper signals","机械臂与夹爪信号","Plot gripper position and a joint signal to compare their recorded changes.","绘制夹爪位置和关节信号，比较记录中的变化。","Robot-state values are source observations. Their relationship to visible rings or task success needs separate evidence; camera-to-robot-base registration is unavailable.","/robot/state/gripper_pos","/robot/state/joint_0");
                    Add("rgbd","Depth and two camera views","深度与双相机视角","Compare the side RGB-D workbench with the wrist camera view.","比较侧面彩色深度工作台与腕部相机视角。","Depth geometry is calibrated in the camera frame; do not invent an arm-to-camera registration or timestamps for publisher-described ring moves.","/world/cameras/side/depth","/world/cameras/side/rgb","/panels/wrist/rgb");
                    Add("tool-center","Recorded tool-center signals","记录工具中心信号","Plot tool-center X and Y signals and explain their clock and units.","绘制工具中心 X、Y 信号，并说明时间轴和单位。","A scalar XY trace without qualified camera/world registration may be shown as a plot, never as an aligned world-space robot path.","/robot/state/tcp_x","/robot/state/tcp_y");break;
                case "nuscenes":
                    Add("scene-layers","LiDAR and publisher boxes","激光雷达与发布者标框","Compare static and moving LiDAR with the publisher's annotated boxes.","比较静态、动态激光雷达和发布者标注框。","Publisher boxes share batched geometry: do not claim an individual instance was highlighted. Labels and attributes are annotations, not inferred intent or proof of danger.","/world/lidar/static","/world/lidar/moving","/world/boxes");
                    Add("ego-motion","Recording-vehicle motion","采集车辆运动","Plot the recording vehicle's original X and Y positions.","绘制采集车辆的原始 X、Y 位置。","Keep original world metre coordinates and source clock. Source positions do not prove a collision, crossing intent or driving cause.","/world/ego");
                    Add("radar-camera","Complementary sensors","互补传感器","Inspect compensated radar velocity measurements and compare the front camera.","查看自车运动补偿后的雷达速度测量，并比较前置相机。","Compensated velocity is not interchangeable with raw Doppler velocity. Multi-return radar rows need an explicit reducer; do not run scalar statistics on a vector row.","/world/radars/RADAR_FRONT","/world/cameras/CAM_FRONT/image");break;
                case "hocap":
                    Add("hands","Published left and right hand joints","发布的左右手关节点","Compare the recorded left and right hand annotations around the workbench.","比较工作台周围记录的左右手标注。","These are publisher annotations; joint proximity alone does not prove contact, grasp success or interaction cause. Frame indices do not imply capture FPS.","/world/workbench/annotations/hands/left/joints","/world/workbench/annotations/hands/right/joints");
                    Add("objects","Object identity and pose","物体身份与位姿","Show two annotated objects and inspect their recorded pose rows.","展示两个标注物体，查看其记录位姿。","Use publisher object identities and calibrated coordinates. Do not invent an everyday object class when only a source ID is known.","/world/workbench/annotations/objects/G18_1/identity","/world/workbench/annotations/objects/G18_1","/world/workbench/annotations/objects/G18_2/identity","/world/workbench/annotations/objects/G18_2");
                    Add("views","Compare RGB-D perspectives","比较彩色深度视角","Compare registered depth and RGB perspectives of the same workbench.","比较同一工作台配准后的深度和彩色视角。","Retained RGB-D streams and publisher calibration support comparison; occluded or missing geometry stays unknown.","/world/cameras/105322251225/depth","/world/cameras/105322251225/rgb");break;
                case "openneuro-mri":
                    Add("volume","A real structural volume","真实结构影像体积","Show the T1 volume and explain its source voxel dimensions and defacing.","展示 T1 体积，解释源体素尺寸和去面部处理。","Read dimensions and transforms from inspected source metadata. This is static structural MRI; no diagnosis, disease claim, functional activity or uninstalled anatomical segmentation.","/mri/t1");
                    Add("slices","Volume versus orthogonal slices","体积与正交切片","Compare the 3D volume with its orthogonal slice panels.","比较三维体积与正交切片面板。","Use the application's existing volume/slice views. Do not invent a slice-control tool, anatomical boundary or model-derived region; xr_anatomy_regions must confirm a prepared region before region highlighting.","/mri/t1");break;
                case "mast3r-slam":
                    Add("keyframes","How keyframes build a reconstruction","关键帧如何形成重建","Compare two selected keyframe point clouds and explain their source frame indices.","比较两个选定关键帧点云，并解释其源帧索引。","This is algorithm-derived reconstruction, not LiDAR ground truth. Metric scale, physical accuracy and loop closure are unqualified; never turn frame indices into seconds without source timing.","/world/keyframes/keyframe-0/pointcloud","/world/keyframes/keyframe-20/pointcloud");
                    Add("camera-path","Estimated camera and recorded path","估计相机与记录路径","Show the estimated camera view with the source path representation.","展示估计相机视角和源路径表示。","The recorded path representation may be highlighted; xr_show_path needs a separately qualified trajectory artifact. No original-pose trajectory is implied merely by visible line geometry.","/world/current_camera/pinhole/image","/world/path");break;
            }
            var evidence=new JArray(knowledge.Take(8).Select(row=>new JObject{["ref"]=row["ref"]!.DeepClone(),["concept"]=row["concept"]!.DeepClone(),["scope"]=row["scope"]?.DeepClone()}));
            return new JObject{["ok"]=true,["format"]="rerun-xr-exploration-guide/1",["example_id"]=example,["topics"]=topics,["background_evidence"]=evidence,["coverage"]=source["coverage"]!.DeepClone(),["instructions"]="These are curated exploration questions, not findings. Inspect evidence_refs before narration. When the user asks to show hidden data, use the source-bound visibility_requests before highlighting; do not alter hidden-source choices merely to inspect or answer. A visibility_applied receipt alone does not prove rendering. Use xr_narrate_focus for a short source-focused explanation only after actual presentation receipts. Query tools return original rows/artifact_ref; use those handles for plots/paths and source-clock references for navigation. Never claim a suggestion is already visible, measured or proven."};
        }
    }
}
