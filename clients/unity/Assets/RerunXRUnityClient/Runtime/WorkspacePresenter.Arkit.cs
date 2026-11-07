using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Client.Packages;
namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        DerivedPosePlot arkitPosePlot;LocalPlotFrame arkitPoseFrame;JObject arkitBlueprint;
        public bool ArkitExtraPresentation=>arkitPosePlot!=null;
        JObject PresentationBlueprint=>arkitPosePlot==null?Session.Blueprint:ArkitBlueprint();
        JObject ArkitBlueprint(){
            if(arkitBlueprint!=null)return arkitBlueprint;
            var value=(JObject)Session.Blueprint.DeepClone();var views=(JArray)value["views"];
            if(views.OfType<JObject>().Any(view=>(uint)view["view_id"]==DerivedPosePlot.ViewId))throw new InvalidOperationException("ARKit presentation view collision");
            views.Add(new JObject{{"view_id",DerivedPosePlot.ViewId},{"class","TimeSeries"},{"name","Camera position (m)"},{"space_origin","/"},{"visible",true},{"titlebar",true}});
            JObject Child(uint id)=>new JObject{{"view_id",id},{"share",1}};
            JObject Group(uint id,string kind,JArray children)=>new JObject{{"container_id",id},{"kind",kind},{"children",children},{"visible",true}};
            value["containers"]=new JArray(Group(1000,"Horizontal",new JArray(new JObject{{"container_id",1001},{"share",1}},Child(2),new JObject{{"container_id",1002},{"share",1}})),Group(1001,"Vertical",new JArray(Child(1),Child(0))),Group(1002,"Vertical",new JArray(Child(4),Child(3))));
            value["xr_camera_stack"]=new JArray(3,DerivedPosePlot.ViewId);value["root_container"]=1000;value["active_views"]=new JArray(0,1,2,3,4);arkitBlueprint=value;return value;
        }
        SceneEntity[] PresentationEntities(){
            var entities=Session.Scene.Representations.ToList();if(arkitPosePlot==null)return entities.ToArray();
            var depth=entities.FirstOrDefault(entity=>entity.kind=="depth"&&(string)entity.Parameters["entity_path"]=="/world/camera_lowres/depth");
            if(depth!=null&&!entities.Any(entity=>entity.view_id==3&&entity.kind=="depth_panel")){
                var parameters=(JObject)depth.Parameters.DeepClone();parameters["panel_visible"]=true;parameters["view_name"]="Depth";
                entities.Add(new SceneEntity{view_id=3,entity_idx=depth.entity_idx,kind="depth_panel",blob_ids=depth.blob_ids,resource_blob_ids=depth.resource_blob_ids,Parameters=parameters,rate=depth.rate,density=depth.density});
            }
            var bounds=Session.ActiveTimeline.Bounds;
            entities.Add(new SceneEntity{view_id=DerivedPosePlot.ViewId,entity_idx=9,kind="series",Parameters=new JObject{{"name","Camera position (m)"},{"units","Derived from recorded camera poses · RFU"},{"window",new JArray(bounds.Start,Math.Min(bounds.End,bounds.Start+10000000000))},{"time_type","temporal"}}});
            return entities.ToArray();
        }
        bool PresentDerivedPlot(SeriesPanelRenderer panel){
            if(arkitPosePlot==null||panel.ViewId!=DerivedPosePlot.ViewId)return false;
            if(arkitPoseFrame==null){var bounds=Session.ActiveTimeline.Bounds;arkitPoseFrame=arkitPosePlot.Query(bounds.Start,Math.Min(bounds.End,bounds.Start+10000000000),640);}
            panel.SetTemporal(true);panel.SetChannels(PlotChannelStyle.Read(arkitPoseFrame.Channels));panel.SetWindow(arkitPoseFrame.Start,arkitPoseFrame.End);SyncLocalPlotContext(panel);panel.Apply(arkitPoseFrame.ToTile());return true;
        }
    }
}
