using System;
using System.Collections.Generic;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Presentation
{
    /// <summary>Persistent user displacement along a panel's arc, independent of recorded layout updates.</summary>
    public sealed class PanelGrabAnchor : MonoBehaviour
    {
        internal static readonly List<PanelGrabAnchor> Active=new List<PanelGrabAnchor>();
        MotionSystem workspace,motion;
        Vector3 sourcePosition,grabPoint,workspaceSlot;
        bool haveSlot;
        Quaternion sourceRotation;
        Vector2 startOffset;
        Plane grabPlane;
        string persistenceKey,applicationIdentity,panelIdentity;
        internal MotionSystem Workspace=>workspace;
        internal MotionSystem Driver=>motion;
        internal string PersistenceKey=>persistenceKey??"";
        internal Vector3 SourcePosition=>sourcePosition;
        internal bool TargetVisible;
        internal int ExplicitOrder;
        public string PreferenceApplication=>applicationIdentity??"";
        public string PreferenceIdentity=>panelIdentity??"";
        public Vector2 ArcOffset {get;private set;}
        public bool Grabbed {get;private set;}
        public bool Interactive=>motion!=null && motion.Interactive;
        void OnEnable(){if(!Active.Contains(this))Active.Add(this);Application.onBeforeRender+=BeforeRender;}
        void OnDisable(){Application.onBeforeRender-=BeforeRender;EndGrab();Active.Remove(this);}
        internal void Configure(MotionSystem owner,MotionSystem driver){workspace=owner;motion=driver;}
        public void SetPersistenceKey(string key)=>ConfigureIdentity(PanelMotion.PersistenceScope,key,key);
        public void SetPersistenceIdentity(string application,string panel)=>ConfigureIdentity(application,panel,application+":"+panel);
        public void SetPersistenceIdentity(string application,string panel,string legacyKey)=>ConfigureIdentity(application,panel,legacyKey);
        void ConfigureIdentity(string application,string panel,string legacyKey)
        {
            if(applicationIdentity==application&&panelIdentity==panel)return;
            applicationIdentity=application;panelIdentity=panel;persistenceKey=legacyKey;
            ReloadSavedOffset();
        }
        public void ReloadSavedOffset()
        {
            var preferences=UnityWorkspacePreferences.Current;
            if(string.IsNullOrEmpty(applicationIdentity)||string.IsNullOrEmpty(panelIdentity)){SetArcOffset(Vector2.zero);return;}
            if(preferences.TryPanelOffset(applicationIdentity,panelIdentity,out var saved)){SetArcOffset(new Vector2(saved.X,saved.Y));return;}
            var x=float.NaN;var y=float.NaN;
            if(preferences.CanMigrateLegacy(applicationIdentity)&&!string.IsNullOrEmpty(persistenceKey)){x=PlayerPrefs.GetFloat("rerunxr.panel."+persistenceKey+".x",float.NaN);y=PlayerPrefs.GetFloat("rerunxr.panel."+persistenceKey+".y",float.NaN);}
            if(!float.IsNaN(x)&&!float.IsInfinity(x)&&!float.IsNaN(y)&&!float.IsInfinity(y))
            {
                saved=new SavedPanelOffset(x,y);preferences.SavePanelOffset(applicationIdentity,panelIdentity,saved);SetArcOffset(new Vector2(saved.X,saved.Y));
            }
            else SetArcOffset(Vector2.zero);
        }
        internal void SetSlot(Vector3 position,Quaternion orientation)
        {
            sourcePosition=position;sourceRotation=orientation;
            workspaceSlot=Quaternion.Inverse(Quaternion.Euler(0,workspace.targetYaw,0))*(position-workspace.transform.position);haveSlot=true;
            Resolve(out var p,out var q);motion.SetFullPose(p,q,motion.targetScale);
        }
        [BeforeRenderOrder(200)]
        void BeforeRender()
        {
            if(workspace==null || motion==null || !haveSlot)return;
            // Panel spacing stays in room metres while the map itself may be scaled.
            var facing=Quaternion.Euler(0,workspace.transform.eulerAngles.y,0);
            sourcePosition=workspace.transform.position+facing*workspaceSlot;
            Resolve(out var p,out var q);motion.SetFullPose(p,q,motion.targetScale);
            motion.manipulating=workspace.manipulating || Grabbed;
            if(motion.manipulating)motion.EvaluateAt(Time.realtimeSinceStartupAsDouble);
        }
        void Resolve(out Vector3 position,out Quaternion orientation)
        {
            var facing=Quaternion.Euler(0,workspace.transform.eulerAngles.y,0);var origin=workspace.transform.position-facing*Vector3.forward*workspace.theme.mapDistance;
            var angle=ArcOffset.x/Mathf.Max(.1f,workspace.theme.panelArcRadius)*Mathf.Rad2Deg;
            position=origin+Quaternion.Euler(0,angle,0)*(sourcePosition-origin)+Vector3.up*ArcOffset.y;
            var camera=Camera.main;var direction=camera!=null?position-camera.transform.position:sourceRotation*Vector3.forward;
            orientation=direction.sqrMagnitude>.000001f?Quaternion.LookRotation(direction,Vector3.up):sourceRotation;
        }
        public bool TitleHit(Ray ray,out float distance)
        {
            distance=0;if(!Interactive)return false;
            var canvas=GetComponent<Canvas>();if(canvas!=null && !canvas.enabled)return false;
            var chrome=GetComponent<RerunPanelChrome>();if(chrome==null)return false;
            if(!new Plane(transform.forward,transform.position).Raycast(ray,out distance) || distance<0 || distance>workspace.theme.grabRayDistance)return false;
            return chrome.TitleRect.Contains((Vector2)transform.InverseTransformPoint(ray.GetPoint(distance)));
        }
        public void BeginGrab(Vector3 point){Grabbed=true;grabPoint=point;startOffset=ArcOffset;grabPlane=new Plane(transform.forward,point);motion.manipulating=true;}
        public void UpdateGrab(Ray ray)
        {
            if(!Grabbed || !grabPlane.Raycast(ray,out var distance) || distance<0)return;
            var delta=ray.GetPoint(distance)-grabPoint;var facing=Quaternion.Euler(0,workspace.targetYaw,0);
            SetArcOffset(startOffset+new Vector2(Vector3.Dot(delta,facing*Vector3.right),delta.y));motion.manipulating=true;
        }
        public void SetArcOffset(Vector2 value){if(float.IsNaN(value.x)||float.IsInfinity(value.x)||float.IsNaN(value.y)||float.IsInfinity(value.y))value=Vector2.zero;ArcOffset=new Vector2(Mathf.Clamp(value.x,-1.1f,1.1f),Mathf.Clamp(value.y,-.5f,.5f));if(motion!=null && workspace!=null){Resolve(out var p,out var q);motion.SetFullPose(p,q,motion.targetScale);}}
        public void EndGrab()
        {
            if(!Grabbed)return;Grabbed=false;if(motion!=null)motion.manipulating=false;
            if(!string.IsNullOrEmpty(applicationIdentity)&&!string.IsNullOrEmpty(panelIdentity))UnityWorkspacePreferences.Current.SavePanelOffset(applicationIdentity,panelIdentity,new SavedPanelOffset(ArcOffset.x,ArcOffset.y));
        }
    }
}
