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
        Vector3 grabDirection;
        Vector3 standaloneOrigin,sourcePosition,workspaceSlot,placement,grabPoint,grabOrigin,grabStart,resizePivot,resizeVector;
        Quaternion sourceRotation,heldRotation,retainedFacing,standaloneFacing=Quaternion.identity;
        Vector2 legacyOffset;
        Plane grabPlane;
        bool movingResize;
        bool haveSlot,free,depthOrigin,resizing,standalone,haveFacing,turning,wasBaseManipulating;
        float lastWorkspaceScale,lastLayoutYaw;bool layoutYawKnown;
        int initialLayoutSignature;
        bool followingHead;Vector3 followVelocity,latchedDirection,latchedEye,latchedTarget;double outsideSince;bool haveLatch;
        float baseScale=1,uniformScale=1,resizeScale;
        string persistenceKey,applicationIdentity,panelIdentity;
        internal MotionSystem Workspace=>workspace;
        internal MotionSystem Driver=>motion;
        internal string PersistenceKey=>persistenceKey??"";
        internal Vector3 SourcePosition=>sourcePosition;
        internal bool TargetVisible;
        public bool ReservedSlot;
        internal int ExplicitOrder;
        public string PreferenceApplication=>applicationIdentity??"";
        public string PreferenceIdentity=>panelIdentity??"";
        public Vector2 ArcOffset=>free?new Vector2(placement.x,placement.y):legacyOffset;
        public Vector3 FreePosition=>placement;
        public float UniformScale=>uniformScale;
        internal bool ManualPlacement=>free;
        internal Vector2 PhysicalSize {get {var chrome=GetComponent<RerunPanelChrome>();return chrome!=null?chrome.PanelSize*baseScale*uniformScale*.75f:new Vector2(.45f,.35f);}}

        public bool Grabbed {get;private set;}
        public bool Interactive=>motion!=null&&(motion.Interactive||(GetComponent<PanelWindowController>()?.Minimized??false))&&!(GetComponent<PanelWindowController>()?.Closed??false);
        Quaternion Facing=>workspace!=null?Quaternion.Euler(0,workspace.LayoutYaw,0):standaloneFacing;
        float AnchorRatio=>1;
        Vector3 Origin=>workspace!=null?workspace.PanelOrigin:standaloneOrigin;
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
            motion.theme=theme;motion.SetReducedMotion(PlayerPrefs.GetInt("rerunxr.reducedMotion",0)!=0);if(fresh){baseScale=transform.localScale.x;standaloneOrigin=camera!=null?camera.transform.position:Vector3.zero;standaloneFacing=camera!=null?Quaternion.Euler(0,camera.transform.eulerAngles.y,0):Quaternion.identity;}
            motion.SetFullPose(transform.position,transform.rotation,baseScale);motion.SetInitialScale(baseScale);motion.Place(transform.position,transform.eulerAngles.y);motion.requested=true;
            sourcePosition=transform.position;sourceRotation=transform.rotation;haveSlot=true;Apply();
        }
        public void FollowHead(){followingHead=true;haveLatch=false;}
        public void RecenterStandalone(Camera camera)
        {
            if(!standalone)return;head=camera;
            standaloneOrigin=camera!=null?camera.transform.position:Vector3.zero;standaloneFacing=camera!=null?Quaternion.Euler(0,camera.transform.eulerAngles.y,0):Quaternion.identity;
            sourcePosition=transform.position;sourceRotation=transform.rotation;ResetFacing();Apply();
        }
        public void SetPersistenceKey(string key)=>ConfigureIdentity(PanelMotion.PersistenceScope,key,key);
        public void SetPersistenceIdentity(string application,string panel)=>ConfigureIdentity(application,panel,application+":"+panel);
        public void SetPersistenceIdentity(string application,string panel,string legacyKey)=>ConfigureIdentity(application,panel,legacyKey);
        void ConfigureIdentity(string application,string panel,string legacyKey)
        {
            panel="arc-v2:"+panel;
            if(applicationIdentity==application&&panelIdentity==panel)return;
            ResetFacing();applicationIdentity=application;panelIdentity=panel;persistenceKey=legacyKey;ReloadSavedOffset();if(!standalone)GetComponent<PanelWindowController>()?.Open();
        }
        public void ReloadSavedOffset()
        {
            if(!standalone){free=false;placement=Vector3.zero;legacyOffset=Vector2.zero;uniformScale=1;ResetFacing();Apply();return;}
            var preferences=UnityWorkspacePreferences.Current;
            if(string.IsNullOrEmpty(applicationIdentity)||string.IsNullOrEmpty(panelIdentity)){SetArcOffset(Vector2.zero);return;}
            if(preferences.TryPanelOffset(applicationIdentity,panelIdentity,out var saved))
            {
                if(saved.FreePlacement){free=true;placement=new Vector3(saved.X,saved.Y,saved.Z);uniformScale=saved.Scale;Apply();}
                else SetArcOffset(new Vector2(saved.X,saved.Y));return;
            }
            var x=float.NaN;var y=float.NaN;
            if(preferences.CanMigrateLegacy(applicationIdentity)&&!string.IsNullOrEmpty(persistenceKey)){x=PlayerPrefs.GetFloat("rerunxr.panel."+persistenceKey+".x",float.NaN);y=PlayerPrefs.GetFloat("rerunxr.panel."+persistenceKey+".y",float.NaN);}
            if(Finite(x)&&Finite(y)){preferences.SavePanelOffset(applicationIdentity,panelIdentity,new SavedPanelOffset(x,y));SetArcOffset(new Vector2(x,y));}
            else SetArcOffset(Vector2.zero);
        }
        internal void SetSlot(Vector3 position,Quaternion orientation,float? scale=null)
        {
            sourcePosition=position;sourceRotation=orientation;
            if(scale.HasValue)baseScale=scale.Value;else if(!haveSlot&&motion!=null)baseScale=motion.targetScale;
            workspaceSlot=Quaternion.Inverse(Facing)*(position-Origin);haveSlot=true;Apply();
        }
        [BeforeRenderOrder(200)]
        void BeforeRender()
        {
            if(motion==null||!haveSlot)return;
            if(standalone&&followingHead&&head!=null&&!Grabbed)
            {
                var direction=head.transform.forward;bool outside=haveLatch&&(Vector3.Angle(latchedDirection,direction)>30||Vector3.Distance(latchedEye,head.transform.position)>.3f);
                if(!outside)outsideSince=Time.realtimeSinceStartupAsDouble;
                bool interacting=GetComponent<RerunXR.Presentation.Connectivity.ConnectWizard>()?.Captured??false;
                if(!interacting&&(!haveLatch||outside&&Time.realtimeSinceStartupAsDouble-outsideSince>.15&&Vector3.Distance(sourcePosition,latchedTarget)<.02f))
                {latchedDirection=direction;latchedEye=head.transform.position;direction.y=Mathf.Clamp(direction.y,-.259f,.259f);direction.Normalize();latchedTarget=latchedEye+direction*.7f-Vector3.up*.12f;haveLatch=true;outsideSince=Time.realtimeSinceStartupAsDouble;}
                if(!interacting)sourcePosition=motion.reducedMotion?latchedTarget:Vector3.SmoothDamp(sourcePosition,latchedTarget,ref followVelocity,.4f,2,Time.unscaledDeltaTime);
                standaloneOrigin=sourcePosition;placement=Vector3.zero;free=true;retainedFacing=Quaternion.Euler(0,Quaternion.LookRotation(Vector3.ProjectOnPlane(sourcePosition-head.transform.position,Vector3.up)).eulerAngles.y,0);haveFacing=true;

            }
            if(!standalone&&workspace!=null)sourcePosition=Origin+Facing*workspaceSlot;
            Apply();motion.manipulating=Grabbed;motion.smoothRotationWhileManipulating=!resizing;
            if(motion.manipulating)motion.EvaluateAt(Time.realtimeSinceStartupAsDouble);
        }
        void Resolve(out Vector3 position,out Quaternion orientation)
        {
            if(workspace!=null){if(layoutYawKnown&&haveFacing)retainedFacing=Quaternion.AngleAxis(Mathf.DeltaAngle(lastLayoutYaw,workspace.LayoutYaw),Vector3.up)*retainedFacing;lastLayoutYaw=workspace.LayoutYaw;layoutYawKnown=true;}

            if(motion.role==MotionRole.Timeline){position=sourcePosition;var timelineHead=head!=null?head:Camera.main;var delta=position-(timelineHead!=null?timelineHead.transform.position:position-sourceRotation*Vector3.forward);orientation=delta.sqrMagnitude>.000001f?Quaternion.LookRotation(Vector3.ProjectOnPlane(delta,Vector3.up).normalized,Vector3.up):sourceRotation;return;}
            if(free)position=Origin+Facing*(placement*AnchorRatio);
            else
            {
                var origin=Origin-Facing*Vector3.forward*(workspace?.theme.mapDistance??.9f);
                var angle=legacyOffset.x/Mathf.Max(.1f,workspace?.theme.panelArcRadius??1.1f)*Mathf.Rad2Deg;
                position=origin+Quaternion.Euler(0,angle,0)*(sourcePosition-origin)+Vector3.up*legacyOffset.y;
            }
            ResolveDefaultArc(ref position);
            var camera=head!=null?head:Camera.main;var direction=camera!=null?position-camera.transform.position:sourceRotation*Vector3.forward;
            var desired=direction.sqrMagnitude>.000001f?Quaternion.LookRotation(Vector3.ProjectOnPlane(direction,Vector3.up).normalized,Vector3.up):sourceRotation;
            bool baseManipulating=workspace!=null&&Mathf.Abs(workspace.targetScale-lastWorkspaceScale)>.00001f;lastWorkspaceScale=workspace!=null?workspace.targetScale:0;
            if(Grabbed){retainedFacing=resizing?heldRotation:desired;haveFacing=true;turning=false;}
            else if(!haveFacing){retainedFacing=desired;haveFacing=true;turning=false;motion.SnapFacing(desired);}
            else if(Quaternion.Angle(retainedFacing,desired)>2){retainedFacing=desired;turning=true;}
            else
            {
                // Finish a latched turn even if the user moves again while it settles.
                if(turning&&motion.RotationAtRest&&Quaternion.Angle(motion.transform.rotation,retainedFacing)<.1f)turning=false;

            }
            wasBaseManipulating=baseManipulating;
            orientation=retainedFacing;
        }
        void ResolveDefaultArc(ref Vector3 position)
        {
            if(standalone||free||workspace==null||motion.role==MotionRole.Timeline)return;
            position=WorkspacePanelLayout.Resolve(this);
        }

        public void ResetFacing(){haveFacing=turning=wasBaseManipulating=false;}
        void Apply(){if(motion==null||!haveSlot)return;Resolve(out var p,out var q);motion.SetFullPose(p,q,baseScale*uniformScale*(motion.role==MotionRole.Timeline ? .375f : .75f));}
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
            if(motion==null||motion.role==MotionRole.Timeline&&!movingResize)return;followingHead=false;
            grabStart=transform.position;heldRotation=transform.rotation;retainedFacing=heldRotation;haveFacing=true;turning=false;Grabbed=true;resizing=depthOrigin=false;
            grabPoint=point;grabPlane=new Plane(transform.forward,point);motion.manipulating=true;motion.smoothRotationWhileManipulating=true;
        }
        public void BeginGrab(Ray ray,float distance){BeginGrab(ray.GetPoint(distance));grabOrigin=ray.origin;grabDirection=ray.direction;depthOrigin=true;}
        public void BeginResize(Ray ray,Vector3 fixedCorner,Vector3 movingCorner)
        {
            movingResize=true;BeginGrab(movingCorner);movingResize=false;resizing=true;resizePivot=fixedCorner;resizeVector=movingCorner-fixedCorner;resizeScale=uniformScale;
            grabPlane=new Plane(transform.forward,movingCorner);
        }
        public void UpdateGrab(Ray ray)
        {
            if(!Grabbed)return;
            if(depthOrigin&&!resizing&&Vector3.Angle(grabDirection,ray.direction)<.001f)
            {SetWorldPosition(grabStart+ray.origin-grabOrigin);motion.manipulating=true;return;}
            if(!grabPlane.Raycast(ray,out var distance)||distance<0)return;
            var point=ray.GetPoint(distance);
            if(resizing)
            {
                float ratio=Vector3.Dot(point-resizePivot,resizeVector)/Mathf.Max(.000001f,resizeVector.sqrMagnitude);
                uniformScale=Mathf.Clamp(resizeScale*ratio,.15f,3);
                SetWorldPosition(resizePivot+(grabStart-resizePivot)*(uniformScale/resizeScale));
            }
            else
            {
                var delta=point-grabPoint;
                if(depthOrigin)delta+=grabPlane.normal*Vector3.Dot(ray.origin-grabOrigin,grabPlane.normal);
                SetWorldPosition(grabStart+delta);
            }
            motion.manipulating=true;
        }
        public void AdjustDepth(float metres)
        {
            if(!Grabbed||resizing||!Finite(metres))return;
            var camera=head!=null?head:Camera.main;var direction=camera!=null?(motion.targetPosition-camera.transform.position).normalized:transform.forward;
            grabStart+=direction*Mathf.Clamp(metres,-.2f,.2f);SetWorldPosition(motion.targetPosition+direction*Mathf.Clamp(metres,-.2f,.2f));
        }
        void SetWorldPosition(Vector3 position)
        {
            var local=Quaternion.Inverse(Facing)*(position-Origin)/Mathf.Max(.000001f,AnchorRatio);
            if(!Finite(local.x)||!Finite(local.y)||!Finite(local.z))return;placement=local;free=true;Apply();
        }
        public void SetArcOffset(Vector2 value)
        {
            if(!Finite(value.x)||!Finite(value.y))value=Vector2.zero;
            legacyOffset=new Vector2(Mathf.Clamp(value.x,-1.1f,1.1f),Mathf.Clamp(value.y,-.5f,.5f));free=false;uniformScale=1;Apply();
        }
        public void EndGrab()
        {
            if(!Grabbed)return;Grabbed=false;resizing=false;if(motion!=null){motion.manipulating=false;motion.smoothRotationWhileManipulating=true;}
            if(standalone&&!string.IsNullOrEmpty(applicationIdentity)&&!string.IsNullOrEmpty(panelIdentity))UnityWorkspacePreferences.Current.SavePanelOffset(applicationIdentity,panelIdentity,free?new SavedPanelOffset(placement.x,placement.y,placement.z,uniformScale):new SavedPanelOffset(legacyOffset.x,legacyOffset.y));
        }
        static bool Finite(float v)=>!float.IsNaN(v)&&!float.IsInfinity(v);
    }
}
