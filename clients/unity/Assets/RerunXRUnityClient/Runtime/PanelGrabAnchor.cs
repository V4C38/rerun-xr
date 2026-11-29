using System;
using System.Collections.Generic;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation
{
    /// <summary>Independent workspace-relative panel pose; old arc offsets migrate on first manipulation.</summary>
    public sealed class PanelGrabAnchor : MonoBehaviour
    {
        internal static readonly List<PanelGrabAnchor> Active=new List<PanelGrabAnchor>();
        MotionSystem workspace,motion;
        Camera head;
        Vector3 grabDirection,filteredDrag,dragVelocity;double dragSampleTime;
        Vector3 standaloneOrigin,sourcePosition,workspaceSlot,placement,grabPoint,grabOrigin,grabStart,resizePivot,resizeVector;
        Quaternion sourceRotation,heldRotation,retainedFacing,standaloneFacing=Quaternion.identity;
        Vector2 legacyOffset;
        Plane grabPlane;
        bool movingResize;
        bool haveSlot,free,depthOrigin,resizing,standalone,haveFacing,turning,wasBaseManipulating;
        float lastWorkspaceScale;
        int initialLayoutSignature;
        bool sessionManualPlacement;bool followingHead;Vector3 followVelocity,latchedDirection,latchedEye,latchedTarget;double outsideSince;bool haveLatch;
        float defaultUniformScale=1;
        float baseScale=1,uniformScale=1,resizeScale,grabDistance;
        string persistenceKey,applicationIdentity,panelIdentity;
        internal Camera HeadView=>head;
        internal MotionSystem Workspace=>workspace;
        internal MotionSystem Driver=>motion;
        internal string PersistenceKey=>persistenceKey??"";
        internal Vector3 SourcePosition=>sourcePosition;
        internal bool TargetVisible;
        public PanelSeat Seat {get;internal set;}
        internal int ExplicitOrder;
        public string PreferenceApplication=>applicationIdentity??"";
        public string PreferenceIdentity=>panelIdentity??"";
        public Vector2 ArcOffset=>free?new Vector2(placement.x,placement.y):legacyOffset;
        public Vector3 FreePosition=>placement;
        public float UniformScale=>uniformScale;
        public void SetDefaultUniformScale(float value){defaultUniformScale=value;SetUniformScale(value);}
        public void SetUniformScale(float value){uniformScale=Mathf.Clamp(value,MinimumUniformScale,3);Apply();ShareDockState();}
        internal string DockGroup;internal string ContentRole;
        internal bool ManualPlacement=>standalone?sessionManualPlacement:free;
        void ShareDockState(){if(string.IsNullOrEmpty(DockGroup))return;foreach(var other in Active)if(other!=null&&other!=this&&other.workspace==workspace&&other.DockGroup==DockGroup){other.free=free;other.placement=placement;other.uniformScale=uniformScale;other.heldRotation=heldRotation;other.ResetFacing();other.Apply();}}
        // Standalone menus keep their existing size; all recording surfaces shrink together.
        public const float RecordingPanelSize = .9f;
        internal float PresentationSizeFactor => (motion!=null&&motion.role==MotionRole.Timeline?.375f:.75f)*(standalone?1:RecordingPanelSize);
        internal Vector2 PhysicalSize {get {var chrome=GetComponent<RerunPanelChrome>();return chrome!=null?chrome.PanelSize*baseScale*uniformScale*PresentationSizeFactor:new Vector2(.45f,.35f);}}

        internal float DockBottomOutset {get {float scale=baseScale*uniformScale*PresentationSizeFactor;var window=GetComponent<PanelWindowController>();float footer=(window!=null?window.FooterHeight:0)*scale;if(!string.IsNullOrEmpty(DockGroup))footer=Mathf.Max(footer,Mathf.Max(.03f,96*scale)+8*scale);return footer+Mathf.Max((workspace!=null?workspace.theme.minimumControlSize:60)*scale,.022f)+8*scale;}}
        public bool Grabbed {get;private set;}
        public bool Interactive=>motion!=null&&(motion.Interactive||(GetComponent<PanelWindowController>()?.Minimized??false))&&!(GetComponent<PanelWindowController>()?.Closed??false);
        Quaternion Facing=>workspace!=null?WorkspacePanelLayout.Heading(workspace):standaloneFacing;
        // Timeline pose bookkeeping retains pitch through slots, dragging and restoration.
        Quaternion SurfaceOrientation(Quaternion value)=>motion!=null&&motion.role==MotionRole.Timeline?UiSurfaceOrientation.FacingViewerNoRoll(value*Vector3.forward,value):UiSurfaceOrientation.Upright(value);
        float AnchorRatio=>1;
        Vector3 Origin=>free&&!standalone?Vector3.zero:workspace!=null?workspace.PanelOrigin:standaloneOrigin;
        void OnEnable(){ResetFacing();if(!Active.Contains(this))Active.Add(this);Application.onBeforeRender+=BeforeRender;}
        void OnDisable(){Application.onBeforeRender-=BeforeRender;EndGrab();Active.Remove(this);}
        internal void Configure(MotionSystem owner,MotionSystem driver)
        {
            workspace=owner;motion=driver;head=Camera.main;motion.smoothRotationWhileManipulating=!resizing;
            var window=GetComponent<PanelWindowController>();if(window!=null)window.Bind(this);
        }
        public void ConfigureStandalone(RerunTheme theme,Camera camera)
        {
            bool fresh=!standalone;standalone=true;head=camera;workspace=null;motion=GetComponent<MotionSystem>();
            if(motion==null)motion=gameObject.AddComponent<MotionSystem>();
            motion.smoothRotationWhileManipulating=true;
            motion.theme=theme;motion.ConfigureChoreography(MotionRole.Panel);motion.SetReducedMotion(false);if(fresh){baseScale=transform.localScale.x*1.25f;standaloneOrigin=camera!=null?camera.transform.position:Vector3.zero;standaloneFacing=camera!=null?Quaternion.Euler(0,camera.transform.eulerAngles.y,0):Quaternion.identity;}
            motion.SetFullPose(transform.position,UiSurfaceOrientation.Upright(transform.rotation),baseScale);motion.SetInitialScale(baseScale);motion.Place(transform.position,transform.eulerAngles.y);motion.requested=true;
            sourcePosition=transform.position;sourceRotation=UiSurfaceOrientation.Upright(transform.rotation);haveSlot=true;Apply();
        }
        public void FollowHead(){followingHead=true;free=false;haveLatch=false;}
        public void RecenterStandalone(Camera camera)
        {
            if(!standalone)return;head=camera;sessionManualPlacement=false;followingHead=true;haveLatch=false;followVelocity=Vector3.zero;free=false;placement=Vector3.zero;legacyOffset=Vector2.zero;uniformScale=defaultUniformScale;
            standaloneOrigin=camera!=null?camera.transform.position:Vector3.zero;standaloneFacing=camera!=null?Quaternion.Euler(0,camera.transform.eulerAngles.y,0):Quaternion.identity;
            sourcePosition=transform.position;sourceRotation=UiSurfaceOrientation.Upright(transform.rotation);ResetFacing();Apply();motion.SnapPose(motion.targetPosition,motion.targetRotation,motion.targetScale);
        }
        public void SetPersistenceKey(string key)=>ConfigureIdentity(PanelMotion.PersistenceScope,key,key);
        public void SetPersistenceIdentity(string application,string panel)=>ConfigureIdentity(application,panel,application+":"+panel);
        public void SetPersistenceIdentity(string application,string panel,string legacyKey)=>ConfigureIdentity(application,panel,legacyKey);
        void ConfigureIdentity(string application,string panel,string legacyKey)
        {
            panel="arc-v2:"+panel;
            if(applicationIdentity==application&&panelIdentity==panel)return;
            ResetFacing();applicationIdentity=application;panelIdentity=panel;persistenceKey=legacyKey;ReloadSavedOffset();
        }
        public void ReloadSavedOffset()
        {
            if(!standalone){free=false;placement=Vector3.zero;legacyOffset=Vector2.zero;uniformScale=defaultUniformScale;ResetFacing();Apply();return;}
            var preferences=UnityWorkspacePreferences.Current;
            if(string.IsNullOrEmpty(applicationIdentity)||string.IsNullOrEmpty(panelIdentity)){SetArcOffset(Vector2.zero);return;}
            if(preferences.TryPanelOffset(applicationIdentity,panelIdentity,out var saved))
            {
                if(saved.FreePlacement){free=true;placement=new Vector3(saved.X,saved.Y,saved.Z);uniformScale=Mathf.Clamp(saved.Scale,MinimumUniformScale,3);Apply();}
                else SetArcOffset(new Vector2(saved.X,saved.Y));return;
            }
            var x=float.NaN;var y=float.NaN;
            if(preferences.CanMigrateLegacy(applicationIdentity)&&!string.IsNullOrEmpty(persistenceKey)){x=PlayerPrefs.GetFloat("rerunxr.panel."+persistenceKey+".x",float.NaN);y=PlayerPrefs.GetFloat("rerunxr.panel."+persistenceKey+".y",float.NaN);}
            if(Finite(x)&&Finite(y)){preferences.SavePanelOffset(applicationIdentity,panelIdentity,new SavedPanelOffset(x,y));SetArcOffset(new Vector2(x,y));}
            else SetArcOffset(Vector2.zero);
        }
        internal void SetSlot(Vector3 position,Quaternion orientation,float? scale=null)
        {
            sourcePosition=position;sourceRotation=SurfaceOrientation(orientation);
            if(scale.HasValue)baseScale=scale.Value;else if(!haveSlot&&motion!=null)baseScale=motion.targetScale;
            workspaceSlot=Quaternion.Inverse(Facing)*(position-Origin);haveSlot=true;Apply();
        }
        [BeforeRenderOrder(200)]
        void BeforeRender()
        {
            if(motion==null||!haveSlot)return;
            if(standalone&&followingHead&&head!=null&&!Grabbed&&!free)
            {
                var direction=Vector3.ProjectOnPlane(head.transform.forward,Vector3.up).normalized;
                if(direction.sqrMagnitude<.001f)direction=Quaternion.Euler(0,head.transform.eulerAngles.y,0)*Vector3.forward;
                sourcePosition=head.transform.position+direction*Connectivity.ConnectWizard.DefaultDistance-Vector3.up*.12f;
                standaloneOrigin=sourcePosition;placement=Vector3.zero;
                sourceRotation=UiSurfaceOrientation.Facing(direction,sourceRotation);


            }
            if(!standalone&&workspace!=null)sourcePosition=Origin+Facing*workspaceSlot;
            Apply();motion.manipulating=Grabbed||motion.role==MotionRole.Timeline&&!free;motion.smoothRotationWhileManipulating=!resizing;
            if(motion.manipulating)motion.EvaluateAt(Time.realtimeSinceStartupAsDouble);
        }
        void Resolve(out Vector3 position,out Quaternion orientation)
        {

            if(motion.role==MotionRole.Timeline){position=free?placement:sourcePosition;var timelineHead=head!=null?head:Camera.main;var delta=position-(timelineHead!=null?timelineHead.transform.position:position-sourceRotation*Vector3.forward);orientation=UiSurfaceOrientation.FacingViewerNoRoll(delta,motion.targetRotation);return;}
            if(free)position=standalone?Origin+Facing*(placement*AnchorRatio):placement;
            else
            {
                var origin=Origin-Facing*Vector3.forward*(workspace?.theme.mapDistance??.9f);
                var angle=legacyOffset.x/Mathf.Max(.1f,workspace?.theme.panelArcRadius??1.1f)*Mathf.Rad2Deg;
                position=origin+Quaternion.Euler(0,angle,0)*(sourcePosition-origin)+Vector3.up*legacyOffset.y;
            }
            ResolveDefaultArc(ref position);
            if(free&&!Grabbed){orientation=UiSurfaceOrientation.Upright(heldRotation);return;}
            var camera=head!=null?head:Camera.main;var direction=camera!=null?position-camera.transform.position:sourceRotation*Vector3.forward;
            var desired=!standalone&&!free?WorkspacePanelLayout.Orientation(this):UiSurfaceOrientation.Facing(direction,sourceRotation);
            bool baseManipulating=workspace!=null&&Mathf.Abs(workspace.targetScale-lastWorkspaceScale)>.00001f;lastWorkspaceScale=workspace!=null?workspace.targetScale:0;
            if(Grabbed){retainedFacing=resizing?heldRotation:desired;haveFacing=true;turning=false;}
            else if(!haveFacing){retainedFacing=desired;haveFacing=true;turning=false;motion.SnapFacing(desired);}
            else if(Quaternion.Angle(retainedFacing,desired)>.01f){retainedFacing=desired;turning=true;}
            else
            {
                // Finish a latched turn even if the user moves again while it settles.
                if(turning&&motion.RotationAtRest&&Quaternion.Angle(motion.transform.rotation,retainedFacing)<.1f)turning=false;

            }
            wasBaseManipulating=baseManipulating;
            orientation=UiSurfaceOrientation.Upright(retainedFacing);
        }
        void ResolveDefaultArc(ref Vector3 position)
        {
            if(standalone||free||workspace==null||motion.role==MotionRole.Timeline)return;
            position=WorkspacePanelLayout.Resolve(this);
        }

        public void PinToDefault(){EndGrab();free=false;sessionManualPlacement=false;followingHead=standalone;legacyOffset=Vector2.zero;ResetFacing();if(standalone){FollowHead();uniformScale=defaultUniformScale;return;}Apply();ShareDockState();}
        public void ResetFacing(){haveFacing=turning=wasBaseManipulating=false;}
        void Apply(){if(motion==null||!haveSlot)return;Resolve(out var p,out var q);var size=baseScale*uniformScale*PresentationSizeFactor;if(!standalone&&!Grabbed&&motion.role==MotionRole.Panel&&motion.requested&&motion.RevealPhase<=0)motion.SnapPose(p,q,size,true);else motion.SetFullPose(p,q,size);PanelMotion.ReserveUiSurface(this,motion);}
        public bool TitleHit(Ray ray,out float distance)
        {
            distance=0;if(!Interactive)return false;
            var canvas=GetComponent<Canvas>();if(canvas!=null&&!canvas.enabled)return false;
            var chrome=GetComponent<RerunPanelChrome>();if(chrome==null)return false;
            if(!new Plane(transform.forward,transform.position).Raycast(ray,out distance)||distance<0||distance>(workspace?.theme.grabRayDistance??5))return false;
            return chrome.GrabRect.Contains((Vector2)transform.InverseTransformPoint(ray.GetPoint(distance)));
        }
        public void BeginGrab(Vector3 point)
        {
            if(motion==null)return;followingHead=false;if(standalone)sessionManualPlacement=true;
            filteredDrag=transform.position;dragVelocity=Vector3.zero;dragSampleTime=Time.realtimeSinceStartupAsDouble;grabStart=transform.position;heldRotation=SurfaceOrientation(transform.rotation);retainedFacing=heldRotation;haveFacing=true;turning=false;Grabbed=true;resizing=depthOrigin=false;
            grabPoint=point;grabPlane=new Plane(transform.forward,point);motion.manipulating=true;motion.smoothRotationWhileManipulating=true;
        }
        public void BeginGrab(Ray ray,float distance){BeginGrab(ray.GetPoint(distance));grabOrigin=ray.origin;grabDirection=ray.direction;grabDistance=distance;depthOrigin=true;}
        float MinimumUniformScale {
            get {
                float minimum=.5f;
                // 0.35 degree em height at the normal 0.7 m reading distance.
                float readable=.7f*Mathf.Tan(.35f*Mathf.Deg2Rad);
                foreach(var label in GetComponentsInChildren<UnityEngine.UI.Text>(true))
                    if(label.fontSize>0&&!string.IsNullOrEmpty(label.text))minimum=Mathf.Max(minimum,readable/(label.fontSize*Mathf.Max(.000001f,baseScale*PresentationSizeFactor)));
                return Mathf.Min(3,minimum);
            }
        }
        public void BeginResize(Ray ray,Vector3 fixedCorner,Vector3 movingCorner)
        {
            movingResize=true;BeginGrab(movingCorner);movingResize=false;resizing=true;resizePivot=fixedCorner;resizeVector=movingCorner-fixedCorner;resizeScale=uniformScale;
            grabPlane=new Plane(transform.forward,movingCorner);
        }
        public void UpdateGrab(Ray ray)
        {
            if(!Grabbed)return;
            if(depthOrigin&&!resizing)
            {SetDragPosition(grabStart+ray.GetPoint(grabDistance)-grabPoint);motion.manipulating=true;return;}
            if(!grabPlane.Raycast(ray,out var distance)||distance<0)return;
            var point=ray.GetPoint(distance);
            if(resizing)
            {
                float ratio=Vector3.Dot(point-resizePivot,resizeVector)/Mathf.Max(.000001f,resizeVector.sqrMagnitude);
                uniformScale=Mathf.Clamp(resizeScale*ratio,MinimumUniformScale,3);
                SetWorldPosition(resizePivot+(grabStart-resizePivot)*(uniformScale/resizeScale));
            }
            else
            {
                var delta=point-grabPoint;
                if(depthOrigin)delta+=grabPlane.normal*Vector3.Dot(ray.origin-grabOrigin,grabPlane.normal);
                SetDragPosition(grabStart+delta);
            }
            motion.manipulating=true;
        }
        public void AdjustDepth(float metres)
        {
            if(!Grabbed||resizing||!Finite(metres))return;
            var camera=head!=null?head:Camera.main;var direction=camera!=null?(motion.targetPosition-camera.transform.position).normalized:transform.forward;
            grabStart+=direction*Mathf.Clamp(metres,-.2f,.2f);SetWorldPosition(motion.targetPosition+direction*Mathf.Clamp(metres,-.2f,.2f));
        }
        internal void BeginContentResize(Vector3 corner){BeginGrab(corner);resizing=true;}
        internal void MoveContentTo(Vector3 position){SetWorldPosition(position);}
        void SetDragPosition(Vector3 position){double now=Time.realtimeSinceStartupAsDouble;float dt=(float)System.Math.Max(.001,System.Math.Min(.05,now-dragSampleTime));dragSampleTime=now;filteredDrag=Vector3.SmoothDamp(filteredDrag,position,ref dragVelocity,.04f,Mathf.Infinity,dt);SetWorldPosition(filteredDrag);}
        void SetWorldPosition(Vector3 position)
        {
            var local=standalone?Quaternion.Inverse(Facing)*(position-Origin)/Mathf.Max(.000001f,AnchorRatio):position;
            if(!Finite(local.x)||!Finite(local.y)||!Finite(local.z))return;placement=local;free=true;Apply();
        }
        public void SetArcOffset(Vector2 value)
        {
            if(!Finite(value.x)||!Finite(value.y))value=Vector2.zero;
            legacyOffset=new Vector2(Mathf.Clamp(value.x,-1.1f,1.1f),Mathf.Clamp(value.y,-.5f,.5f));free=false;uniformScale=defaultUniformScale;Apply();
        }
        public void EndGrab()
        {
            if(!Grabbed)return;if(motion!=null&&!resizing)heldRotation=SurfaceOrientation(motion.targetRotation);Grabbed=false;resizing=false;if(motion!=null){motion.manipulating=false;motion.smoothRotationWhileManipulating=true;}
            ShareDockState();if(standalone&&!string.IsNullOrEmpty(applicationIdentity)&&!string.IsNullOrEmpty(panelIdentity))UnityWorkspacePreferences.Current.SavePanelOffset(applicationIdentity,panelIdentity,free?new SavedPanelOffset(placement.x,placement.y,placement.z,uniformScale):new SavedPanelOffset(legacyOffset.x,legacyOffset.y));
        }
        static bool Finite(float v)=>!float.IsNaN(v)&&!float.IsInfinity(v);
    }
}
