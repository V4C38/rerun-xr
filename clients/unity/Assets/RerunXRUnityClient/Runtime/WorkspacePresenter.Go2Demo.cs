using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation
{
    public sealed partial class WorkspacePresenter
    {
        public Go2NavigationPresentation Go2Navigation{get;private set;}
        public Go2RobotOutlinePresenter Go2Outline{get;private set;}
        public bool Go2DemoEnabled=>Session?.IsLocal==false&&Session.Go2Demo.Enabled&&(string)Session.Recording?["store_id"]==Session.Go2Demo.StoreId;
        RerunXRSession go2Owner;GameObject go2Root;bool go2VisibilitySent,go2LastVisible;double go2Heartbeat;bool go2CommandPending,go2ManipAttached;Go2CameraClient go2Camera;ulong go2Invalidation;
        Go2CostmapPicker.Hit go2FrozenHit;bool haveGo2FrozenHit;
        void UpdateGo2Demo()
        {
            if(go2Owner!=Session){if(go2Root!=null)Destroy(go2Root);go2Owner=Session;Go2Navigation=null;Go2Outline=null;go2VisibilitySent=false;haveGo2FrozenHit=false;go2CommandPending=false;}
            var controls=Session?.Go2Demo;if(!Go2DemoEnabled){Go2Outline?.Invalidate();if(Go2Navigation!=null)Go2Navigation.enabled=false;return;}if(Go2Navigation!=null)Go2Navigation.enabled=true;
            if(go2Root==null)
            {
                go2Root=new GameObject("Go2 stationary robot services");go2Root.transform.SetParent(transform,false);
                Go2Outline=go2Root.AddComponent<Go2RobotOutlinePresenter>();Go2Outline.Initialize(view.transform.parent,controls);
                Go2Navigation=go2Root.AddComponent<Go2NavigationPresentation>();Go2Navigation.Initialize(theme,view,controls);
                Go2Navigation.ConfirmRequested+=()=>{Go2Outline.Invalidate();Go2Outline.SetMotionBlocked(true);RunGo2(controls.ConfirmAsync(lifetime.Token));GetComponent<TimelinePointerInput>()?.RequireInputRelease();};
                Go2Navigation.CancelRequested+=()=>{haveGo2FrozenHit=false;Go2Navigation.ClearMarker();RunGo2(controls.CancelAsync(lifetime.Token));GetComponent<TimelinePointerInput>()?.RequireInputRelease();};
                Go2Navigation.ResumeRequested+=()=>{RunGo2(controls.ResumeAsync(lifetime.Token));GetComponent<TimelinePointerInput>()?.RequireInputRelease();};
                Go2Navigation.StopRequested+=()=>{Go2Outline.Invalidate();RunGo2(controls.StopAsync(lifetime.Token));GetComponent<TimelinePointerInput>()?.RequireInputRelease();};
                go2Camera=go2Root.AddComponent<Go2CameraClient>();go2Camera.Initialize(Session,Go2Outline);
                NavigationMenu?.ConfigureWorkspaceToggle(()=>Go2DemoEnabled,()=>motion.requested,()=>{SetWorkspaceVisible(!motion.requested);GetComponent<TimelinePointerInput>()?.RequireInputRelease();});
                if(!go2ManipAttached){go2ManipAttached=true;Manipulator.GrabStarted+=CancelGo2DraftForManipulation;Manipulator.ScaleStarted+=CancelGo2DraftForManipulation;}
            }
            if(go2Invalidation!=controls.InvalidationGeneration){go2Invalidation=controls.InvalidationGeneration;Go2Outline.Invalidate();}
            Go2Navigation.ServiceStatus=go2Camera?.Status;
            if(controls.Tick()){haveGo2FrozenHit=false;Go2Navigation.ClearMarker();RunGo2(controls.RetireOwnedAsync(lifetime.Token));}
            bool visible=motion.requested;if(!go2VisibilitySent||visible!=go2LastVisible){go2VisibilitySent=true;go2LastVisible=visible;RunGo2(controls.SyncWorkspaceAsync(visible,lifetime.Token));if(!visible){Go2Outline.Invalidate();haveGo2FrozenHit=false;Go2Navigation.ClearMarker();CancelPickInput();}}
            bool localMotion=controls.Phase==Go2CandidatePhase.Submitting||controls.Phase==Go2CandidatePhase.Executing;
            Go2Outline.SetMotionBlocked(!controls.OutlineEligible||controls.MotionUncertain||localMotion);
            if(Time.realtimeSinceStartupAsDouble>=go2Heartbeat&&!go2CommandPending){go2Heartbeat=Time.realtimeSinceStartupAsDouble+.25;RunGo2(controls.HeartbeatAsync(lifetime.Token));}
            if(haveGo2FrozenHit)
            {
                if(controls.Phase==Go2CandidatePhase.None||!visible){haveGo2FrozenHit=false;Go2Navigation.ClearMarker();}
                else PresentGo2Frozen();
            }
        }
        public void SetWorkspaceVisible(bool visible)
        {
            if(visible){Show();return;}motion.requested=false;CancelPickInput();Go2Outline?.Invalidate();Go2Navigation?.ClearMarker();haveGo2FrozenHit=false;
            if(Session?.Go2Demo.Enabled==true){go2LastVisible=false;go2VisibilitySent=true;RunGo2(Session.Go2Demo.WorkspaceAsync(false,lifetime.Token));}
            StopTeleop();
        }
        void CancelGo2DraftForManipulation()
        {
            if(Session?.Go2Demo.Enabled!=true)return;
            if(Session.Go2Demo.Phase==Go2CandidatePhase.Executing||Session.Go2Demo.Phase==Go2CandidatePhase.Submitting){Go2Outline?.Invalidate();RunGo2(Session.Go2Demo.RetireOwnedAsync(lifetime.Token));return;}
            if(Session.Go2Demo.Phase!=Go2CandidatePhase.Checking&&Session.Go2Demo.Phase!=Go2CandidatePhase.Frozen)return;
            haveGo2FrozenHit=false;Go2Navigation?.ClearMarker();RunGo2(Session.Go2Demo.RetireOwnedAsync(lifetime.Token));
        }
        async void RunGo2(Task task)
        {
            go2CommandPending=true;try{await task;}catch(OperationCanceledException){}catch(Exception error){Status="Go2 · "+error.Message;}finally{go2CommandPending=false;}
        }
        void PresentGo2Frozen()
        {
            var p=Session.Go2Demo.CandidatePosition??go2FrozenHit.Position;var context=ViewContext.Read(go2FrozenHit.Entity.Parameters);var root=RoboticsMeshRenderer.Matrix(context.ViewFromRoot).inverse.MultiplyPoint3x4(new Vector3((float)p[0],(float)p[1],(float)p[2]));
            var scene=points.SceneMatrixFor(go2FrozenHit.Entity.view_id);Go2Navigation.PresentMarker(scene.MultiplyPoint3x4(root),Vector3.up,scene.MultiplyVector(Vector3.right).magnitude,true);
        }
        public bool TryGo2Pointer(Ray ray,bool pressed,bool held,float nearestUi)
        {
            if(!Go2DemoEnabled||Go2Navigation==null)return false;
            if(Go2Navigation.Captured||Go2Navigation.RaycastDistance(ray,out var controlsDistance)&&controlsDistance<=nearestUi+.0001f){Go2Navigation.Pointer(ray,pressed,held);return true;}
            if(!motion.requested&&Go2Outline.Raycast(ray,out var outlineDistance)&&outlineDistance<nearestUi)
            {
                if(pressed){Show();GetComponent<TimelinePointerInput>()?.RequireInputRelease();}return true;
            }
            var controls=Session.Go2Demo;
            if(controls.Phase!=Go2CandidatePhase.None)return false;
            if(!Ready||!controls.CanPlan||!motion.Interactive||motion.manipulating){Go2Navigation.ClearMarker();return false;}
            uint id=points.SpatialViews?.HeroView??0;var mapRay=ray;if(points.SpatialViews!=null&&points.SpatialViews.TryPickRay(ray,out var mappedView,out var mappedRay)){id=mappedView;mapRay=mappedRay;}
            if(id!=controls.OfferViewId||!Go2CostmapPicker.TryPick(meshes,id,controls.CostmapPath,mapRay,out var hit)||hit.Distance>=nearestUi){Go2Navigation.ClearMarker();return false;}
            Go2Navigation.PresentMarker(hit.World,Vector3.up,points.SceneMatrixFor(id).MultiplyVector(Vector3.right).magnitude,false);
            if(pressed)
            {
                go2FrozenHit=hit;haveGo2FrozenHit=true;
                var context=ViewContext.Read(hit.Entity.Parameters);
                var offered=controls.OfferViewFromRoot;if(offered!=null&&(offered.Length!=12||context.ViewFromRoot.Where((v,i)=>Math.Abs(v-offered[i])>1e-6*Math.Max(1,Math.Abs(v))).Any())){haveGo2FrozenHit=false;Go2Navigation.ClearMarker();return true;}
                RunGo2(controls.CandidateAsync(controls.OfferId,id,controls.CostmapPath,context.Origin,controls.OfferSampleTime,hit.Position,lifetime.Token));GetComponent<TimelinePointerInput>()?.RequireInputRelease();
            }
            return true;
        }
        async void RetireGo2ForSuspension(Go2DemoSession controls)
        {using(var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(2))){try{await controls.SetLocalTrackingValidAsync(false,deadline.Token);}catch(Exception error){Status="Control retirement · "+error.Message;}}}
        void SuspendGo2Demo()
        {
            Go2Outline?.Invalidate();haveGo2FrozenHit=false;Go2Navigation?.ClearMarker();
            if(Session?.Go2Demo.Enabled==true)RetireGo2ForSuspension(Session.Go2Demo);
        }
    }
}
