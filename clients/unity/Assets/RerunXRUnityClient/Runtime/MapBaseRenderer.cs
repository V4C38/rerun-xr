using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    /// <summary>Source-independent, bounded map pedestal and in-world replay feedback.</summary>
    public sealed class MapBaseRenderer : MonoBehaviour
    {
        MotionSystem workspace,anchor,statusMotion;
        RerunTheme theme;
        Mesh mesh;
        readonly MeshRenderer[] rims=new MeshRenderer[3];readonly Mesh[] rimMeshes=new Mesh[3];float builtRimRadius=-1,builtRimYaw,builtRimWidth;int hoveredSegment=-1,gazeSegment=-1;bool pointerHovered;
        readonly float[] pointerRimStrength = new float[3];
        float pointerSurfaceStrength; int pointerHoverFrame=-1,nearHandSegment=-1; bool nearHandSurface;
        public void UpdateHover(System.Collections.Generic.IReadOnlyList<ControlHover.Pointer> pointers)
        {
            pointerHoverFrame=Time.frameCount;pointerSurfaceStrength=0;Array.Clear(pointerRimStrength,0,3);
            foreach(var pointer in pointers)
            {
                if(!Raycast(pointer.Ray,out var distance)||distance>pointer.Nearest+.0001f)continue;
                int segment=SegmentAt(pointer.Ray.GetPoint(distance));
                if(segment>=0)pointerRimStrength[segment]=Mathf.Max(pointerRimStrength[segment],pointer.Strength);
                else pointerSurfaceStrength=Mathf.Max(pointerSurfaceStrength,pointer.Strength);
            }
        }
        public Vector3 Center=>transform.position;
        public float RimRadius=>radius+.04f;
        public float RimWidth=>(theme!=null?theme.controlStrokeWidth:.00702f)*2;
        public int SegmentAt(Vector3 point)
        {
            var p=transform.InverseTransformPoint(point);if(Mathf.Abs(new Vector2(p.x,p.z).magnitude-RimRadius)>RimWidth*.5f||Mathf.Abs(p.y)>.03f)return -1;
            float angle=Mathf.Atan2(p.x,p.z)*Mathf.Rad2Deg+transform.eulerAngles.y-(workspace!=null?workspace.LayoutYaw:0);
            for(int i=0;i<3;i++)if(Mathf.Abs(Mathf.DeltaAngle(angle,i*120))<=24)return i;return -1;
        }
        public bool IsRim(Vector3 point)=>SegmentAt(point)>=0;
        public bool RimBand(Vector3 point){var p=transform.InverseTransformPoint(point);return new Vector2(p.x,p.z).magnitude>=radius&&new Vector2(p.x,p.z).magnitude<=RimRadius+.025f&&Mathf.Abs(p.y)<=.06f;}
        public void HoverHands(Vector3 left,bool leftTracked,Vector3 right,bool rightTracked){nearHandSegment=leftTracked?SegmentAt(left):-1;if(nearHandSegment<0&&rightTracked)nearHandSegment=SegmentAt(right);nearHandSurface=(leftTracked&&Contains(left,.03f)&&!IsRim(left))||(rightTracked&&Contains(right,.03f)&&!IsRim(right));hoveredSegment=nearHandSegment>=0?nearHandSegment:gazeSegment;}
        public void PointerHover(Ray ray){if(Raycast(ray,out var d)){var p=ray.GetPoint(d);pointerHovered=!IsRim(p);hoveredSegment=gazeSegment=SegmentAt(p);}else{pointerHovered=false;hoveredSegment=gazeSegment=-1;}}
        public float ScaleGatePreview;
        Material material;
        MeshRenderer surface;
        MaterialPropertyBlock properties;
        GameObject chip;
        Canvas chipCanvas;
        CanvasGroup chipGroup;
        Text label;
        Graphic dot;
        Vector3 center;
        bool haveWorkspacePresentation;
        float radius=.3f,boundsRadius=-1;
        bool hovered,grabbed;
        string status;
        RecordedViewStyle? recordedStyle;
        public void SetRecordedStyle(RecordedViewStyle? style){recordedStyle=style;}
        public bool AuthoredGridVisible=>recordedStyle?.GridVisible??true;
        public int AuthoredBackgroundKind=>recordedStyle?.BackgroundKind??-1;
        public bool Loading {get;private set;}
        public string Error {get;private set;}
        public bool BaseVisible=>surface!=null && surface.enabled;
        public float WorldRadius=>radius*(anchor!=null?anchor.transform.lossyScale.x:1);
        public MotionSystem Motion=>anchor;
        public int VertexCount=>mesh!=null?mesh.vertexCount:0;
        public void Configure(MotionSystem value,RerunTheme colors)
        {
            workspace=value;theme=colors;workspace?.EnsureSpatialPresentation();
            if(anchor==null)anchor=gameObject.AddComponent<MotionSystem>();
            anchor.theme=theme;anchor.ConfigureChoreography(MotionRole.Workspace);
            if(mesh!=null)return;
            properties=new MaterialPropertyBlock();
            mesh=new Mesh {name="Rerun map base"};
            var filter=gameObject.AddComponent<MeshFilter>();filter.sharedMesh=mesh;
            surface=gameObject.AddComponent<MeshRenderer>();surface.shadowCastingMode=ShadowCastingMode.Off;surface.receiveShadows=false;
            var shader=Shader.Find("RerunXR/MapBase");
            if(shader==null)throw new InvalidOperationException("RerunXR/MapBase shader is missing");
            material=new Material(shader);surface.sharedMaterial=material;
            chip=new GameObject("Replay status chip",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));
            chipCanvas=chip.GetComponent<Canvas>();chipCanvas.renderMode=RenderMode.WorldSpace;chipGroup=chip.GetComponent<CanvasGroup>();
            chip.GetComponent<RectTransform>().sizeDelta=new Vector2(320,28);
            RerunPanelChrome.Surface(chip.transform,"Status surface",new Rect(-160,-14,320,28),theme.title,theme.radiusChip);
            dot=RerunPanelChrome.Surface(chip.transform,"State dot",new Rect(-150.5f,-2.5f,5,5),theme.success,2.5f);
            var text=new GameObject("Status",typeof(RectTransform),typeof(Text));text.transform.SetParent(chip.transform,false);
            label=text.GetComponent<Text>();label.font=theme.BodyFont;label.fontSize=Mathf.CeilToInt(theme.smallSize);label.alignment=TextAnchor.MiddleLeft;label.raycastTarget=false;label.supportRichText=false;
            label.rectTransform.sizeDelta=new Vector2(286,24);label.rectTransform.anchoredPosition=new Vector2(7,0);
            statusMotion=chip.AddComponent<MotionSystem>();statusMotion.theme=theme;statusMotion.ConfigureChoreography(MotionRole.Panel);
            for(int i=0;i<3;i++){
                var ring=new GameObject("Rotate segment "+i);ring.transform.SetParent(transform,false);
                rimMeshes[i]=new Mesh{name="Flat annular handle "+i};ring.AddComponent<MeshFilter>().sharedMesh=rimMeshes[i];
                var renderer=ring.AddComponent<MeshRenderer>();renderer.enabled=false;renderer.shadowCastingMode=ShadowCastingMode.Off;renderer.receiveShadows=false;
                renderer.sharedMaterial=new Material(Shader.Find("RerunXR/ControlStroke"));rims[i]=renderer;
            }

            Rebuild();
        }
        public void SetPresentation(Vector3 worldCenter,float worldRadius,bool loading,string error,string message=null)
        {
            center=worldCenter;radius=Mathf.Clamp(worldRadius,.01f,1000f);Loading=loading;Error=error;status=message;
            if(workspace?.SpatialPresentation?.Initialized==true){var clip=workspace.SpatialPresentation.PresentedClip;center=clip.Center;radius=clip.Radius;}
            haveWorkspacePresentation=true;
        }
        public void SetInteraction(bool hover,bool grab) {hovered=hover;grabbed=grab;}
        public bool Contains(Vector3 point,float margin=.025f)
        {
            if(!BaseVisible)return false;
            var p=transform.InverseTransformPoint(point);
            return Mathf.Abs(p.y)<=margin && (new Vector2(p.x,p.z).magnitude<radius||IsRim(point));
        }
        public bool RayInRimGap(Ray ray)=>new Plane(transform.up,transform.position).Raycast(ray,out var d)&&d>=0&&RimBand(ray.GetPoint(d))&&!IsRim(ray.GetPoint(d));
        public bool Raycast(Ray ray,out float distance)
        {
            distance=0;
            if(!BaseVisible || !new Plane(transform.up,transform.position).Raycast(ray,out distance) || distance<0 || distance>5)return false;
            var p=transform.InverseTransformPoint(ray.GetPoint(distance));return new Vector2(p.x,p.z).magnitude<radius||IsRim(ray.GetPoint(distance));
        }
        void OnEnable(){Application.onBeforeRender+=BeforeRender;}
        void OnDisable(){Application.onBeforeRender-=BeforeRender;}
        [BeforeRenderOrder(200)]
        void BeforeRender()
        {
            if(workspace==null || anchor==null || !haveWorkspacePresentation)return;
            var yaw=Quaternion.Euler(0,workspace.transform.eulerAngles.y,0);
            if(workspace.SpatialPresentation?.Initialized==true){var clip=workspace.SpatialPresentation.PresentedClip;center=clip.Center;radius=clip.Radius;yaw=Quaternion.LookRotation(Vector3.ProjectOnPlane(Quaternion.Euler(0,workspace.SpatialPresentation.PlatformYaw,0)*Vector3.forward,clip.Normal),clip.Normal);}
            anchor.manipulating=workspace.manipulating;
            anchor.SetTargetPose(center,yaw.eulerAngles.y,1);
            var now=PresentationTime.Seconds;
            anchor.EvaluateAt(now);anchor.SnapPose(center,yaw,1,true);
            if(statusMotion!=null)
            {
                statusMotion.manipulating=workspace.manipulating;
                statusMotion.SetTargetPose(center+yaw*new Vector3(0,.035f,-radius*.82f),yaw.eulerAngles.y,.000625f*theme.xrScale);
                statusMotion.EvaluateAt(now);
            }
            // Radius is shader geometry, so update it after the final filtered grab pose too.
            bool rebuildRims=builtRimRadius!=RimRadius||builtRimYaw!=workspace.LayoutYaw-transform.eulerAngles.y||builtRimWidth!=RimWidth;
            for(int i=0;i<3;i++){
                var rim=rims[i];if(rim==null)continue;rim.enabled=anchor.Visibility!=WorkspaceVisibility.Hidden&&workspace.MenuVisibility>.001f;
                float gate=Mathf.Clamp01(Mathf.Abs(ScaleGatePreview)/.08f);
                float hover=pointerHoverFrame==Time.frameCount?Mathf.Max(i==nearHandSegment?1:0,pointerRimStrength[i]):(i==hoveredSegment?1:0);var color=grabbed?theme.controlSelected:Color.Lerp(Color.Lerp(theme.textSubdued,theme.controlHover,gate),theme.controlHover,hover);color.a*=workspace.MenuVisibility;
                rim.sharedMaterial.color=color;if(rebuildRims)RebuildRim(i);
            }

            builtRimRadius=RimRadius;builtRimYaw=workspace.LayoutYaw-transform.eulerAngles.y;builtRimWidth=RimWidth;
            if(surface!=null){properties.SetFloat("_Radius",radius);surface.SetPropertyBlock(properties);}
            if(mesh!=null && !Mathf.Approximately(radius,boundsRadius)){mesh.bounds=new Bounds(Vector3.down*theme.baseThickness*.5f,new Vector3(radius*2,theme.baseThickness,radius*2));boundsRadius=radius;}
        }
        public void HideImmediately(){anchor?.HideImmediately();statusMotion?.HideImmediately();if(surface!=null)surface.enabled=false;foreach(var rim in rims)if(rim!=null)rim.enabled=false;if(chip!=null)chip.GetComponent<Canvas>().enabled=false;}
        void LateUpdate()
        {
            if(theme==null || workspace==null)return;
            anchor.MenuSuspended=workspace.MenuSuspended;
            anchor.SetReducedMotion(workspace.reducedMotion);anchor.manipulating=workspace.manipulating;anchor.requested=workspace.requested&&!workspace.OpeningHeld;
            anchor.SetTargetPose(center,workspace.targetYaw,1);
            if(!Mathf.Approximately(radius,boundsRadius)){mesh.bounds=new Bounds(Vector3.down*theme.baseThickness*.5f,new Vector3(radius*2,theme.baseThickness,radius*2));boundsRadius=radius;}
            surface.enabled=anchor.Visibility!=WorkspaceVisibility.Hidden;
            BeforeRender();
            properties.SetFloat("_GatePreview",0);properties.SetFloat("_OpaqueBackground",WorkspacePassthrough.BlackBackground?1:0);
            properties.SetColor("_BaseColor",Color.black);properties.SetColor("_GridColor",theme.stroke.linear);properties.SetInteger("_BackgroundKind",0);properties.SetFloat("_GridVisible",recordedStyle?.GridVisible==false?0:1);properties.SetColor("_EdgeColor",theme.stroke.linear);properties.SetColor("_HoverColor",new Color(.22f,.22f,.22f,1).linear);
            properties.SetColor("_SelectionColor",theme.controlSelected.linear);
            properties.SetFloat("_Radius",radius);properties.SetFloat("_Thickness",theme.baseThickness);properties.SetFloat("_GridSpacing",theme.baseGridSpacing);properties.SetFloat("_GridWidth",theme.baseGridWidth);properties.SetFloat("_EdgeWidth",theme.baseEdgeWidth);
            properties.SetFloat("_Opacity",anchor.Opacity*theme.baseOpacity*workspace.MenuVisibility);properties.SetFloat("_Hovered",theme.baseHoverTint*(pointerHoverFrame==Time.frameCount?Mathf.Max(nearHandSurface?1:0,pointerSurfaceStrength):(hovered||pointerHovered?1:0)));properties.SetFloat("_Grabbed",grabbed?theme.baseGrabTint:0);
            properties.SetFloat("_Loading",Loading && !workspace.reducedMotion?theme.loadingEdgeAmplitude:0);properties.SetFloat("_Phase",(float)(Time.realtimeSinceStartupAsDouble*theme.loadingEdgeSpeed));surface.SetPropertyBlock(properties);
            var message=!string.IsNullOrEmpty(Error)?Error:Loading?UiLocalization.Text("Loading recording…"):status;
            if(message!=null && message.Length>100)message=message.Substring(0,97)+"…";
            label.text=message??"";label.color=!string.IsNullOrEmpty(Error)?theme.error:theme.text;dot.color=!string.IsNullOrEmpty(Error)?theme.error:Loading?theme.warning:theme.success;
            statusMotion.TransitionSpeed=workspace.MenuSuspended||statusMotion.MenuSuspended?2:statusMotion.Visibility==WorkspaceVisibility.Shown?1:statusMotion.TransitionSpeed;statusMotion.MenuSuspended=workspace.MenuSuspended;
            statusMotion.SetReducedMotion(workspace.reducedMotion);statusMotion.manipulating=workspace.manipulating;statusMotion.requested=workspace.requested&&!workspace.OpeningHeld&&!workspace.MenuSuspended && !string.IsNullOrEmpty(message);
            statusMotion.SetTargetPose(center+Quaternion.Euler(0,workspace.targetYaw,0)*new Vector3(0,.035f,-radius*.82f),workspace.targetYaw,.000625f*theme.xrScale);
            chipCanvas.enabled=statusMotion.Visibility!=WorkspaceVisibility.Hidden;chipGroup.alpha=statusMotion.Opacity;
        }
        void RebuildRim(int segment)
        {
            const int steps=24;var vertices=new Vector3[(steps+1)*2];var colors=new Color[vertices.Length];var indices=new int[steps*6];
            float start=(workspace!=null?workspace.LayoutYaw:0)-transform.eulerAngles.y+segment*120-24;
            for(int j=0;j<=steps;j++){
                float a=(start+j*2)*Mathf.Deg2Rad;var direction=new Vector3(Mathf.Sin(a),0,Mathf.Cos(a));
                vertices[j*2]=direction*(RimRadius-RimWidth*.5f)+Vector3.up*.002f;
                vertices[j*2+1]=direction*(RimRadius+RimWidth*.5f)+Vector3.up*.002f;colors[j*2]=colors[j*2+1]=Color.white;
                if(j==steps)continue;int at=j*6,k=j*2;indices[at]=k;indices[at+1]=k+2;indices[at+2]=k+1;indices[at+3]=k+1;indices[at+4]=k+2;indices[at+5]=k+3;
            }
            var mesh=rimMeshes[segment];mesh.Clear();mesh.vertices=vertices;mesh.colors=colors;mesh.triangles=indices;mesh.RecalculateBounds();
        }
        void Rebuild()
        {
            if(mesh==null)return;
            const int segments=96;
            var vertices=new Vector3[2+segments*2];var triangles=new int[segments*12];
            vertices[0]=Vector3.zero;vertices[1]=Vector3.down;
            for(var i=0;i<segments;i++)
            {
                var angle=i*Mathf.PI*2/segments;vertices[2+i]=new Vector3(Mathf.Cos(angle),0,Mathf.Sin(angle));vertices[2+segments+i]=vertices[2+i]+Vector3.down;
                var next=(i+1)%segments;var a=2+i;var b=2+next;var c=a+segments;var d=b+segments;var at=i*12;
                var face=new[]{0,b,a,1,c,d,a,b,c,b,d,c};Array.Copy(face,0,triangles,at,12);
            }
            mesh.Clear();mesh.vertices=vertices;mesh.triangles=triangles;mesh.RecalculateBounds();mesh.RecalculateNormals();
        }
        void OnDestroy(){foreach(var rim in rims)if(rim!=null&&rim.sharedMaterial!=null)Destroy(rim.sharedMaterial);foreach(var rimMesh in rimMeshes)if(rimMesh!=null)Destroy(rimMesh);if(chip!=null)Destroy(chip);if(mesh!=null)Destroy(mesh);if(material!=null)Destroy(material);}
    }
}
