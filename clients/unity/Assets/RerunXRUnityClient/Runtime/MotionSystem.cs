using RerunXR.Client;
using UnityEngine;

namespace RerunXR.Presentation
{
    public enum WorkspaceVisibility { Hidden, Opening, Shown, Closing }
    public enum MotionRole { Workspace, Panel, Timeline, Wrist }
    /// <summary>The sole writer of an animated anchor's position, rotation and scale.</summary>
    public sealed class MotionSystem : MonoBehaviour
    {
        public RerunTheme theme;
        public Vector3 targetPosition;
        public Vector3 PresentedPosition {get;private set;}
        public Quaternion PresentedRotation {get;private set;}=Quaternion.identity;
        public float PresentedScale {get;private set;}=1;
        public float targetYaw, targetScale = 1;
        public float PanelAnchorReferenceScale;public float PanelDiscRadius;
        public WorkspaceSpatialPresentation SpatialPresentation {get;private set;}
        public WorkspaceSpatialPresentation EnsureSpatialPresentation()=>SpatialPresentation??(SpatialPresentation=new WorkspaceSpatialPresentation());
        public bool HasLayoutCenter;public Vector3 LayoutCenter;
        public Vector3 PanelOrigin=>SpatialPresentation?.Initialized==true?SpatialPresentation.PresentedClip.Center:HasLayoutCenter?LayoutCenter:transform.position;
        public float LayoutYaw;public bool LayoutYawInitialized;
        public float CircleScaleRatio => SpatialPresentation?.Initialized==true?SpatialPresentation.RadiusMultiplier:1;
        public bool requested, manipulating, reducedMotion;
        bool contentCaptured;
        public void HoldContentPose(bool held){if(held&&!contentCaptured)SnapPose(transform.position,transform.rotation,transform.localScale.x);contentCaptured=held;}
        // Panels follow positional manipulation directly while their facing turn settles independently.
        public bool smoothRotationWhileManipulating;bool havePresentedPose;
        public bool MenuSuspended;
        public float TransitionSpeed=1;
        public float MenuVisibility=1;
        float requestVisibility=1;
        public bool ContentReady=true;
        public bool OpeningHeld;
        public MotionRole role;
        public Quaternion targetRotation=Quaternion.identity;
        bool fullRotation;
        readonly QuaternionSpring rotation=new QuaternionSpring();
        public int order, panelCount;
        public float Opacity => role==MotionRole.Workspace?(OpeningHeld?0:(float)fade.Value):PanelReveal.Ease(revealPhase);
        public WorkspaceVisibility Visibility => role==MotionRole.Workspace&&OpeningHeld?WorkspaceVisibility.Hidden:requested
            ? (Opacity >= .999 ? WorkspaceVisibility.Shown : WorkspaceVisibility.Opening)
            : (Opacity <= .001 ? WorkspaceVisibility.Hidden : WorkspaceVisibility.Closing);
        public bool PoseAtRest => x.AtRest && y.AtRest && z.AtRest && yaw.AtRest && scale.AtRest && (!fullRotation || rotation.AtRest);
        public bool RotationAtRest => !fullRotation || rotation.AtRest;
        public bool Interactive => !MenuSuspended && (role!=MotionRole.Workspace||MenuVisibility>=.999f) && requested && (role==MotionRole.Workspace?Opacity>.05f:Opacity>=.999f);
        public float RevealPhase=>revealPhase;
        public bool OpeningComplete=>requested&&Visibility==WorkspaceVisibility.Shown&&PoseAtRest;
        public MotionSystem TimelineDriver;
        public bool TutorialPanelsHeld;
        public bool TimelineRequired=true;
        bool surfaceRevealAdmitted;
        public bool SurfaceRevealReady {get {if(TutorialPanelsHeld||!PanelsReady)return false;if(!surfaceRevealAdmitted)surfaceRevealAdmitted=!TimelineRequired||TimelineDriver==null||TimelineDriver.Visibility==WorkspaceVisibility.Shown;return surfaceRevealAdmitted;}}
        bool panelsReady;
        public bool PanelsReady=>!MenuSuspended&&MenuVisibility>=.999f&&!OpeningHeld&&ContentReady&&requested&&(contentReveal<0||panelsReady);
        float contentReveal=-1;
        float revealPhase;
        public bool UiSurfaceRevealHeld {get;private set;}
        /// <summary>Reserve an incoming UI surface without interrupting any surface already being shown.</summary>
        public void SetUiSurfaceRevealReady(bool ready){UiSurfaceRevealHeld=requested&&role!=MotionRole.Workspace&&revealPhase<=0&&!ready;}
        readonly Spring x = new Spring(), y = new Spring(), z = new Spring(), yaw = new Spring(), scale = new Spring(1), fade = new Spring();
        double last, transition;
        bool initialized, observedRequest;
        bool closingPoseLatched;Vector3 closingPosition;Quaternion closingRotation;float closingScale;
        bool suspendedPoseLatched;Vector3 suspendedPosition;float suspendedYaw,suspendedScale;Quaternion suspendedRotation;
        public void ConfigureChoreography(MotionRole value, int index = 0, int count = 0) { role=value; order=Mathf.Max(0,index); panelCount=Mathf.Max(0,count); }
        public void SetReducedMotion(bool value) { reducedMotion=value; }
        public void SetTargetPose(Vector3 position, float angle, float size) { targetPosition=position; targetYaw=angle; targetScale=size; fullRotation=false; }
        Quaternion SurfaceOrientation(Quaternion value)=>role==MotionRole.Timeline?UiSurfaceOrientation.FacingViewerNoRoll(value*Vector3.forward,value):value;
        public void SetFullPose(Vector3 position,Quaternion orientation,float size){orientation=SurfaceOrientation(orientation);targetPosition=position;targetRotation=orientation;targetYaw=orientation.eulerAngles.y;targetScale=size;fullRotation=true;}
        public void SnapFacing(Quaternion facing){facing=SurfaceOrientation(facing);targetRotation=facing;fullRotation=true;rotation.Reset(facing);transform.rotation=facing;}
        public void SetInitialScale(float value)
        {
            targetScale=value;
            if (!initialized || Visibility==WorkspaceVisibility.Hidden) {scale.Value=scale.Target=value;scale.Velocity=0;}
        }
        /// <summary>Prepare a newly resident scene while its renderers are still disabled.
        /// The separate base anchor keeps its existing loading presentation.</summary>
        public void PrepareContentReveal()
        {
            var orientation=fullRotation?targetRotation:Quaternion.Euler(0,targetYaw,0);
            contentReveal=0;requestVisibility=1;panelsReady=false;surfaceRevealAdmitted=false;closingPoseLatched=suspendedPoseLatched=false;
            var offset=Vector3.zero;
            var size=1f;
            var position=targetPosition+offset;
            x.Value=x.Target=position.x;y.Value=y.Target=position.y;z.Value=z.Target=position.z;
            yaw.Value=yaw.Target=targetYaw;scale.Value=scale.Target=targetScale*size;
            x.Velocity=y.Velocity=z.Velocity=yaw.Velocity=scale.Velocity=0;
            fade.Value=fade.Target=fade.Velocity=0;
            rotation.Reset(targetRotation);initialized=true;
            last=transition=Time.realtimeSinceStartupAsDouble;observedRequest=requested;
            transform.SetPositionAndRotation(position,fullRotation?rotation.Value:orientation);
            transform.localScale=Vector3.one*.00001f;
        }
        public void RestartReveal(){revealPhase=0;}
        void OnEnable() { if(role!=MotionRole.Workspace)revealPhase=0;last=Time.realtimeSinceStartupAsDouble; Application.onBeforeRender+=Advance; }
        void OnDisable() { Application.onBeforeRender-=Advance; }
        public void HideImmediately(){requestVisibility=0;closingPoseLatched=suspendedPoseLatched=false;contentReveal=-1;panelsReady=false;surfaceRevealAdmitted=false;UiSurfaceRevealHeld=false;requested=observedRequest=false;revealPhase=0;fade.Value=fade.Target=fade.Velocity=0;manipulating=false;}
        public void SnapPose(Vector3 position,Quaternion facing,float size,bool preserveClock=false)
        {
            facing=SurfaceOrientation(facing);SetFullPose(position,facing,size);x.Value=x.Target=position.x;y.Value=y.Target=position.y;z.Value=z.Target=position.z;yaw.Value=yaw.Target=targetYaw;scale.Value=scale.Target=size;
            x.Velocity=y.Velocity=z.Velocity=yaw.Velocity=scale.Velocity=0;rotation.Reset(facing);initialized=true;havePresentedPose=true;if(!preserveClock)last=Time.realtimeSinceStartupAsDouble;
            PresentedPosition=position;PresentedRotation=facing;PresentedScale=size;transform.SetPositionAndRotation(position,facing);transform.localScale=Vector3.one*size;
        }
        /// <summary>Rebase the workspace integrator without writing a different rendered content pose.</summary>
        public void AcquirePresentedWorkspacePose()
        {
            if(SpatialPresentation?.Initialized!=true)return;
            var spatial=SpatialPresentation;spatial.ApplyRequested(this);
            x.Value=x.Target=targetPosition.x;y.Value=y.Target=targetPosition.y;z.Value=z.Target=targetPosition.z;
            yaw.Value=yaw.Target=targetYaw;scale.Value=scale.Target=targetScale;
            x.Velocity=y.Velocity=z.Velocity=yaw.Velocity=scale.Velocity=0;fullRotation=false;initialized=true;last=PresentationTime.Seconds;
        }
        public void Place(Vector3 position, float angle)
        {
            targetPosition=position;targetYaw=angle;if(role==MotionRole.Workspace&&!LayoutYawInitialized){LayoutYaw=angle;LayoutYawInitialized=true;}
            if (initialized && Visibility!=WorkspaceVisibility.Hidden) return;
            var start=position;
            if(theme!=null && !reducedMotion)start+=role==MotionRole.Workspace ? Vector3.down*theme.motionAppearY : Vector3.zero;
            x.Value=start.x;x.Target=position.x;y.Value=start.y;y.Target=position.y;z.Value=start.z;z.Target=position.z;
            yaw.Value=yaw.Target=angle;x.Velocity=y.Velocity=z.Velocity=yaw.Velocity=0;
            if(fullRotation)rotation.Reset(targetRotation);
            initialized=true;
        }
        void LateUpdate() { Advance(); }
        [BeforeRenderOrder(100)]
        void Advance() { EvaluateAt(PresentationTime.Seconds); }
        /// <summary>Deterministic clock entry point for editor verification and before-render evaluation.</summary>
        public void EvaluateAt(double now)
        {
            if(theme==null)return;
            if(role==MotionRole.Workspace&&SpatialPresentation?.Initialized==true){
                // Spatial presentation owns a world-up platform yaw. SnapPose may
                // have seeded a full quaternion; it must not retain rotation ownership.
                fullRotation=false;SpatialPresentation.ApplyRequested(this);
            }
            // Freeze the current platform and spatial settling for either kind of
            // collapse. Requested placement remains intact for the next reveal.
            if(role==MotionRole.Workspace&&(MenuSuspended||!requested)&&!suspendedPoseLatched&&initialized&&havePresentedPose){
                suspendedPoseLatched=true;suspendedPosition=new Vector3((float)x.Value,(float)y.Value,(float)z.Value);
                suspendedYaw=(float)yaw.Value;suspendedScale=(float)scale.Value;suspendedRotation=rotation.Value;
            }
            if(!MenuSuspended&&requested)suspendedPoseLatched=false;
            if(contentCaptured&&!MenuSuspended&&MenuVisibility>=.999f&&requested&&initialized&&Visibility==WorkspaceVisibility.Shown){last=now;return;}
            if(now<last)last=now;
            var elapsed=System.Math.Max(0,now-last);var dt=System.Math.Min(elapsed,.1);last=now;
            if(requested!=observedRequest){
                if(!requested&&role!=MotionRole.Workspace&&havePresentedPose){closingPoseLatched=true;closingPosition=PresentedPosition;closingRotation=PresentedRotation;closingScale=PresentedScale;}
                if(requested)closingPoseLatched=false;
                if(requested&&Opacity<=.001f&&role!=MotionRole.Workspace){x.Value=x.Target=targetPosition.x;y.Value=y.Target=targetPosition.y;z.Value=z.Target=targetPosition.z;scale.Value=scale.Target=targetScale;x.Velocity=y.Velocity=z.Velocity=scale.Velocity=0;rotation.Reset(targetRotation);havePresentedPose=false;}
                observedRequest=requested;transition=now;
            }
            if(!initialized){Place(targetPosition,targetYaw);scale.Value=scale.Target=targetScale;scale.Velocity=0;rotation.Reset(targetRotation);}
            if(role==MotionRole.Workspace){MenuVisibility=Mathf.MoveTowards(MenuVisibility,MenuSuspended?0:1,(float)elapsed/.45f);requestVisibility=Mathf.MoveTowards(requestVisibility,requested?1:0,(float)elapsed/.45f);}
            if(role!=MotionRole.Workspace)revealPhase=Mathf.MoveTowards(revealPhase,requested&&!UiSurfaceRevealHeld?1:0,(float)elapsed*TransitionSpeed/RerunTheme.PanelRevealSeconds);
            fade.Target=requested?1:0;
            var response=manipulating ? .12f : role==MotionRole.Wrist?theme.motionManipulate:requested?(role==MotionRole.Panel||role==MotionRole.Timeline?theme.panelFollowResponse:theme.settle):theme.exit;
            var f=(float)fade.Value;
            var orientation=fullRotation?targetRotation:Quaternion.Euler(0,targetYaw,0);
            var offset=Vector3.zero;var size=1f;
            if(!reducedMotion&&role==MotionRole.Workspace&&contentReveal<0)
            {
                if(requested)
                {
                    offset=role==MotionRole.Panel ? orientation*Vector3.forward*(theme.motionPanelDistance*(1-f)) : role==MotionRole.Workspace ? Vector3.down*(theme.motionAppearY*(1-f)) : Vector3.zero;
                    size=Mathf.Lerp(role==MotionRole.Workspace?theme.motionAppearScale:1,1,f);
                }
                else {if(SpatialPresentation?.Initialized!=true)offset=orientation*Vector3.forward*(theme.motionExitDistance*(1-f));size=Mathf.Lerp(theme.motionExitScale,1,f);}
            }
            x.Target=targetPosition.x+offset.x;y.Target=targetPosition.y+offset.y;z.Target=targetPosition.z+offset.z;
            yaw.Target=yaw.Value+Mathf.DeltaAngle((float)yaw.Value,targetYaw);scale.Target=targetScale*size;
            if(reducedMotion || manipulating&&role!=MotionRole.Workspace)
            {
                // Reduced motion removes all decorative pose animation, including retarget easing.
                x.Value=x.Target;y.Value=y.Target;z.Value=z.Target;yaw.Value=yaw.Target;scale.Value=scale.Target;
                x.Velocity=y.Velocity=z.Velocity=yaw.Velocity=scale.Velocity=0;
            }
            else {x.Step(dt,response);y.Step(dt,response);z.Step(dt,response);yaw.Step(dt,response);scale.Step(dt,response);}
            if(fullRotation){if(reducedMotion || manipulating&&role!=MotionRole.Workspace&&!smoothRotationWhileManipulating)rotation.Reset(targetRotation);else rotation.Step(targetRotation,dt,role==MotionRole.Panel||role==MotionRole.Timeline?theme.panelFacingSettle:response);}
            if(suspendedPoseLatched){
                x.Value=x.Target=suspendedPosition.x;y.Value=y.Target=suspendedPosition.y;z.Value=z.Target=suspendedPosition.z;
                yaw.Value=yaw.Target=suspendedYaw;scale.Value=scale.Target=suspendedScale;
                x.Velocity=y.Velocity=z.Velocity=yaw.Velocity=scale.Velocity=0;rotation.Reset(suspendedRotation);
            }
            fade.Step(dt,reducedMotion?theme.motionReduced:requested?theme.settle:theme.exit);
            var poseRotation=fullRotation?rotation.Value:Quaternion.Euler(0,(float)yaw.Value,0);var posePosition=new Vector3((float)x.Value,(float)y.Value,(float)z.Value);
            if(!reducedMotion&&havePresentedPose&&!manipulating&&(role==MotionRole.Panel||role==MotionRole.Timeline))posePosition=Vector3.MoveTowards(PresentedPosition,posePosition,theme.panelFollowSpeed*(float)dt);havePresentedPose=true;
            float presentedSize=(float)scale.Value;
            // Closing surfaces keep the last full-size presented pose, independent
            // of layout retargets and the top-edge collapse applied below.
            if(closingPoseLatched&&!requested){
                posePosition=closingPosition;poseRotation=closingRotation;presentedSize=closingScale;
                x.Value=x.Target=closingPosition.x;y.Value=y.Target=closingPosition.y;z.Value=z.Target=closingPosition.z;
                scale.Value=scale.Target=closingScale;yaw.Value=yaw.Target=closingRotation.eulerAngles.y;
                x.Velocity=y.Velocity=z.Velocity=scale.Velocity=yaw.Velocity=0;rotation.Reset(closingRotation);
            }
            if(role==MotionRole.Workspace&&SpatialPresentation?.Initialized==true){
                SpatialPresentation.FreezePresentation(suspendedPoseLatched);
                SpatialPresentation.Evaluate(posePosition,poseRotation,(float)scale.Value,suspendedPoseLatched?0:(float)dt,reducedMotion&&!suspendedPoseLatched,!OpeningHeld&&ContentReady&&Opacity>.001f&&MenuVisibility>.001f&&requestVisibility>.001f,theme.modelGatePreviewRatio,out posePosition,out poseRotation,out presentedSize);
                LayoutCenter=SpatialPresentation.PresentedClip.Center;HasLayoutCenter=true;PanelDiscRadius=SpatialPresentation.PresentedClip.Radius;
            }
            // Apply after latched closing/suspended poses too: the rendered and hit-test frame
            // retains vertical facing while its horizontal baseline stays free of roll.
            poseRotation=SurfaceOrientation(poseRotation);
            PresentedPosition=posePosition;PresentedRotation=poseRotation;PresentedScale=presentedSize;
            transform.SetPositionAndRotation(posePosition,poseRotation);
            transform.localScale=Vector3.one*PresentedScale;
            if(role==MotionRole.Workspace&&contentReveal>=0){
                contentReveal=Mathf.MoveTowards(contentReveal,1,(float)elapsed/.9f);
                transform.localScale*=Mathf.Max(.00001f,PanelReveal.Ease(contentReveal));
            }
            if(role==MotionRole.Workspace)transform.localScale*=Mathf.Max(.00001f,PanelReveal.Ease(Mathf.Min(MenuVisibility,requestVisibility)));
            if(role==MotionRole.Workspace&&SpatialPresentation?.Initialized==true){transform.position=SpatialPresentation.ContentOriginForScale(transform.localScale.x,poseRotation);PresentedPosition=transform.position;PresentedScale=transform.localScale.x;}
            if(role==MotionRole.Workspace)panelsReady=ContentReady&&requested&&(contentReveal<0||contentReveal>=1)&&Visibility==WorkspaceVisibility.Shown;
            if(role!=MotionRole.Workspace){
                var canvas=GetComponent<Canvas>();if(canvas==null)canvas=GetComponentInChildren<Canvas>();
                if(canvas!=null){var group=canvas.GetComponent<CanvasGroup>();if(group==null)group=canvas.gameObject.AddComponent<CanvasGroup>();group.alpha=Opacity;}
                var rect=GetComponent<RectTransform>();
                if(rect==null&&canvas!=null)rect=canvas.GetComponent<RectTransform>();
                if(rect!=null){var top=rect.TransformPoint(new Vector3(0,rect.rect.yMax,0));var full=transform.localScale;var chrome=GetComponentInChildren<RerunPanelChrome>();var dimensions=PanelReveal.ScaleAt(revealPhase,chrome!=null?rect.rect.height:0);if(chrome!=null)chrome.ApplyHeaderReveal(dimensions.y);transform.localScale=new Vector3(full.x*Mathf.Max(.00001f,dimensions.x),full.y*dimensions.y,full.z);transform.position+=top-rect.TransformPoint(new Vector3(0,rect.rect.yMax,0));}
            }
        }
    }
}
