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
        bool haveSlot,free,depthOrigin,resizing,standalone,haveFacing,turning,wasBaseManipulating;
        float lastWorkspaceScale;
        int initialLayoutSignature;
        bool followingHead;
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
        public bool Grabbed {get;private set;}
        public bool Interactive=>motion!=null&&(motion.Interactive||(GetComponent<PanelWindowController>()?.Minimized??false))&&!(GetComponent<PanelWindowController>()?.Closed??false);
        Quaternion Facing=>workspace!=null?Quaternion.Euler(0,workspace.transform.eulerAngles.y,0):standaloneFacing;
        float AnchorRatio=>workspace!=null&&workspace.PanelAnchorReferenceScale>0?workspace.targetScale/workspace.PanelAnchorReferenceScale:1;
        Vector3 Origin=>workspace!=null?workspace.transform.position:standaloneOrigin;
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
            motion.theme=theme;motion.SetReducedMotion(false);if(fresh){baseScale=transform.localScale.x;standaloneOrigin=camera!=null?camera.transform.position:Vector3.zero;standaloneFacing=camera!=null?Quaternion.Euler(0,camera.transform.eulerAngles.y,0):Quaternion.identity;}
            motion.SetFullPose(transform.position,transform.rotation,baseScale);motion.SetInitialScale(baseScale);motion.Place(transform.position,transform.eulerAngles.y);motion.requested=true;
            sourcePosition=transform.position;sourceRotation=transform.rotation;haveSlot=true;Apply();
        }
        public void FollowHead()=>followingHead=true;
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
            ResetFacing();applicationIdentity=application;panelIdentity=panel;persistenceKey=legacyKey;ReloadSavedOffset();
        }
        public void ReloadSavedOffset()
        {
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
                var direction=head.transform.forward;direction.y=Mathf.Clamp(direction.y,-.35f,.35f);direction.Normalize();
                sourcePosition=head.transform.position+direction*.55f;standaloneOrigin=sourcePosition;placement=Vector3.zero;free=true;ResetFacing();
            }
            if(!standalone&&workspace!=null)sourcePosition=Origin+Facing*workspaceSlot;
            Apply();motion.manipulating=(workspace?.manipulating??false)||Grabbed;motion.smoothRotationWhileManipulating=!resizing;
            if(motion.manipulating)motion.EvaluateAt(Time.realtimeSinceStartupAsDouble);
        }
        void Resolve(out Vector3 position,out Quaternion orientation)
        {
            if(free)position=Origin+Facing*(placement*AnchorRatio);
            else
            {
                var origin=Origin-Facing*Vector3.forward*(workspace?.theme.mapDistance??.9f);
                var angle=legacyOffset.x/Mathf.Max(.1f,workspace?.theme.panelArcRadius??1.1f)*Mathf.Rad2Deg;
                position=origin+Quaternion.Euler(0,angle,0)*(sourcePosition-origin)+Vector3.up*legacyOffset.y;
            }
            ResolveDefaultArc(ref position);
            var camera=head!=null?head:Camera.main;var direction=camera!=null?position-camera.transform.position:sourceRotation*Vector3.forward;
            var desired=direction.sqrMagnitude>.000001f?Quaternion.LookRotation(direction,Vector3.up):sourceRotation;
            bool baseManipulating=workspace!=null&&Mathf.Abs(workspace.targetScale-lastWorkspaceScale)>.00001f;lastWorkspaceScale=workspace!=null?workspace.targetScale:0;
            if(Grabbed){retainedFacing=resizing?heldRotation:desired;haveFacing=true;turning=false;}
            else if(!haveFacing){retainedFacing=desired;haveFacing=true;turning=false;motion.SnapFacing(desired);}
            else if(baseManipulating&&Vector3.Angle(retainedFacing*Vector3.forward,desired*Vector3.forward)>60){retainedFacing=desired;turning=true;}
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
            if(standalone||free||ReservedSlot||workspace==null||motion.role==MotionRole.Timeline)return;
            var siblings=Active.FindAll(a=>a.Workspace==workspace&&a.TargetVisible&&!a.ReservedSlot&&a.Driver.role!=MotionRole.Timeline);
            siblings.Sort((a,b)=>StringComparer.Ordinal.Compare(a.PersistenceKey,b.PersistenceKey));
            int index=siblings.IndexOf(this);if(index<0)return;
            int row=index/5,column=index%5,count=Mathf.Min(5,siblings.Count-row*5);
            float angle=count<=1?0:Mathf.Lerp(-65,65,column/(float)(count-1));
            float width=.45f,height=.35f;
            foreach(var sibling in siblings)
            {
                var chrome=sibling.GetComponent<RerunPanelChrome>();if(chrome==null)continue;
                width=Mathf.Max(width,chrome.PanelSize.x*sibling.baseScale*sibling.uniformScale*.75f);
                height=Mathf.Max(height,chrome.PanelSize.y*sibling.baseScale*sibling.uniformScale*.75f);
            }
            int signature=siblings.Count*397+Mathf.RoundToInt(width*1000)*17+Mathf.RoundToInt(height*1000);
            foreach(var sibling in siblings)signature=unchecked(signature*31+sibling.PersistenceKey.GetHashCode());
            if(signature!=initialLayoutSignature){initialLayoutSignature=signature;haveFacing=false;}
            float radius=Mathf.Max(workspace.theme.mapDistance+workspace.theme.baseRadius*AnchorRatio,(width+.08f)*count/(130*Mathf.Deg2Rad));
            var arcCenter=Origin-Facing*Vector3.forward*workspace.theme.mapDistance;
            position=arcCenter+Facing*(Quaternion.Euler(0,angle,0)*Vector3.forward*radius)+Vector3.up*(.3f+row*(height+.12f));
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
            if(motion==null)return;followingHead=false;
            grabStart=transform.position;heldRotation=transform.rotation;retainedFacing=heldRotation;haveFacing=true;turning=false;Grabbed=true;resizing=depthOrigin=false;
            grabPoint=point;grabPlane=new Plane(transform.forward,point);motion.manipulating=true;motion.smoothRotationWhileManipulating=true;
        }
        public void BeginGrab(Ray ray,float distance){BeginGrab(ray.GetPoint(distance));grabOrigin=ray.origin;grabDirection=ray.direction;depthOrigin=true;}
        public void BeginResize(Ray ray,Vector3 fixedCorner,Vector3 movingCorner)
        {
            BeginGrab(movingCorner);resizing=true;resizePivot=fixedCorner;resizeVector=movingCorner-fixedCorner;resizeScale=uniformScale;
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
            if(!string.IsNullOrEmpty(applicationIdentity)&&!string.IsNullOrEmpty(panelIdentity))UnityWorkspacePreferences.Current.SavePanelOffset(applicationIdentity,panelIdentity,free?new SavedPanelOffset(placement.x,placement.y,placement.z,uniformScale):new SavedPanelOffset(legacyOffset.x,legacyOffset.y));
        }
        static bool Finite(float v)=>!float.IsNaN(v)&&!float.IsInfinity(v);
    }
}
