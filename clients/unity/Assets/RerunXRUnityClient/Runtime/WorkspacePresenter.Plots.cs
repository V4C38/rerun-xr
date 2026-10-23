using System;
using System.Collections.Generic;
using System.Linq;
using RerunXR.Client;
using Newtonsoft.Json.Linq;
namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        readonly Dictionary<uint,(WeakReference<RerunXRSession> Owner,string Timeline)> localPlotContexts=new Dictionary<uint,(WeakReference<RerunXRSession>,string)>();
        void SyncLocalPlotContext(SeriesPanelRenderer panel)
        {
            foreach(uint old in localPlotContexts.Keys.Where(key=>!plotPanels.ContainsKey(key)).ToArray())localPlotContexts.Remove(old);
            panel.DeferredWindowCommit=Session?.IsLocal==true;
            if(Session==null)return;
            string timeline=Session.Timeline.Current.timeline;
            if(!localPlotContexts.TryGetValue(panel.ViewId,out var context)||!context.Owner.TryGetTarget(out var owner)||owner!=Session||context.Timeline!=timeline)
            {panel.ResetRequestedWindow();localPlotContexts[panel.ViewId]=(new WeakReference<RerunXRSession>(Session),timeline);}
        }
        void RejectPlotWindow(uint view,long start,long end)
        {if(plotPanels.TryGetValue(view,out var panel))panel.RejectWindow(start,end);}
        void RestoreCommittedPlotWindow(uint view)
        {
            if(Session?.IsLocal!=true||!plotPanels.TryGetValue(view,out var panel))return;
            var frame=Session.GetLocalPlotFrame(view);
            if(frame!=null){panel.SetWindow(frame.Start,frame.End);return;}
            var entity=Session.Scene.Representations.FirstOrDefault(e=>e.view_id==view&&e.kind=="series");
            if(entity?.Parameters["window"] is JArray window&&window.Count==2)panel.SetWindow(window[0].Value<long>(),window[1].Value<long>());
        }
        void PresentLocalPlot(uint view)
        {
            if(Session==null||!plotPanels.TryGetValue(view,out var panel))return;
            var entity=Session.Scene.Representations.FirstOrDefault(e=>e.view_id==view&&e.kind=="series");
            if(entity!=null)ApplyLocalPlotFrame(panel,entity);
        }
        bool ApplyLocalPlotFrame(SeriesPanelRenderer panel,SceneEntity entity)
        {
            var frame=Session?.GetLocalPlotFrame(entity.view_id);if(frame==null)return false;
            panel.SetTemporal((string)entity.Parameters["time_type"]!="sequence");
            panel.SetChannels(PlotChannelStyle.Read(frame.Channels));panel.SetWindow(frame.Start,frame.End);SyncLocalPlotContext(panel);panel.Apply(frame.ToTile());
            return true;
        }
    }
}
