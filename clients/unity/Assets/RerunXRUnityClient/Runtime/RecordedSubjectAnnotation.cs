using UnityEngine;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    public sealed class RecordedSubjectAnnotation : MonoBehaviour
    {
        WorkspacePresenter presenter;string recordingIdentity;
        LineRenderer circle, leader;
        Material material;
        Transform label;
        Text caption;
        float age,lookTime,remaining;
        bool hasLooked;Vector2 labelViewport;bool labelPlaced;
        public void Show(WorkspacePresenter owner,bool alreadyLooked,Vector3? labelOrigin=null)
        {
            presenter=owner;recordingIdentity=owner.LocalPackageIdentity;age=alreadyLooked?HighlightAnimation.EntranceSeconds:0;lookTime=0;if(labelOrigin.HasValue){var origin=owner.view.WorldToViewportPoint(labelOrigin.Value);labelViewport=new Vector2(origin.x,origin.y);labelPlaced=true;}hasLooked=alreadyLooked;remaining=3;
            if(circle!=null)return;
            material=new Material(Resources.Load<Shader>("TutorialLine"));
            circle=gameObject.AddComponent<LineRenderer>();circle.sharedMaterial=material;circle.useWorldSpace=true;circle.enabled=false;
            var line=new GameObject("Subject leader");line.transform.SetParent(transform,false);leader=line.AddComponent<LineRenderer>();leader.sharedMaterial=material;leader.useWorldSpace=true;leader.positionCount=2;leader.enabled=false;
            var plate=new GameObject("Subject caption",typeof(RectTransform),typeof(Canvas));plate.transform.SetParent(transform,false);label=plate.transform;plate.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;plate.GetComponent<Canvas>().sortingOrder=2001;plate.GetComponent<Canvas>().overrideSorting=true;
            RerunPanelChrome.Surface(label,"Caption background",new Rect(0,0,260,50),owner.theme.panel,8);
            caption=RerunPanelChrome.Label(label,"",new Rect(12,5,236,40),owner.theme,18);caption.color=owner.theme.tutorialAccent;
            MenuOverlay.Apply(label);
        }
        void LateUpdate()
        {
            if(presenter==null||presenter.LocalPackageIdentity!=recordingIdentity||!presenter.Ready||presenter.motion.OpeningHeld){Destroy(gameObject);return;}
            if(!presenter.TryCameraHighlight(out var point)){circle.enabled=leader.enabled=false;label.gameObject.SetActive(false);return;}
            float dt=PresentationTime.DeltaTime;age+=dt;
            var camera=presenter.view;var direction=(point-camera.transform.position).normalized;
            if(!hasLooked&&age>=1.05f){Ray gaze;if(!presenter.GetComponent<TimelinePointerInput>().EyeRay(out gaze))gaze=new Ray(camera.transform.position,camera.transform.forward);lookTime=Vector3.Angle(gaze.direction,direction)<7?lookTime+dt:0;if(lookTime>=.75f)hasLooked=true;}
            if(hasLooked)remaining-=dt;if(remaining<=-.55f){Destroy(gameObject);return;}
            float opacity=remaining<0?Mathf.Clamp01(1+remaining/.55f):1;
            float distance=Vector3.Distance(camera.transform.position,point),radius=Mathf.Max(.025f,distance*.025f);var color=presenter.theme.tutorialAccent;color.a=opacity;
            int count=Mathf.Max(2,Mathf.CeilToInt(65*Mathf.Clamp01(age/.5f)));circle.positionCount=count;circle.startWidth=circle.endWidth=distance*.002f;circle.startColor=circle.endColor=color;
            for(int i=0;i<count;i++){float angle=i/64f*Mathf.PI*2;circle.SetPosition(i,point+(camera.transform.right*Mathf.Cos(angle)+camera.transform.up*Mathf.Sin(angle))*radius);}circle.enabled=true;
            var viewport=camera.WorldToViewportPoint(point);viewport.x=Mathf.Clamp(viewport.x+.07f,.05f,.65f);viewport.y=Mathf.Clamp(viewport.y+.12f,.12f,.85f);if(!labelPlaced){labelViewport=new Vector2(viewport.x,viewport.y);labelPlaced=true;}else labelViewport=Vector2.Lerp(labelViewport,new Vector2(viewport.x,viewport.y),1-Mathf.Exp(-dt/.2f));viewport.x=labelViewport.x;viewport.y=labelViewport.y;viewport.z=Mathf.Clamp(viewport.z,.5f,2.5f);
            var position=camera.ViewportToWorldPoint(viewport);label.SetPositionAndRotation(position,camera.transform.rotation);float scale=.001f*viewport.z/.8f;label.localScale=new Vector3(scale*Mathf.Max(.00001f,HighlightAnimation.Label(age)),scale,scale);label.gameObject.SetActive(age>=.75f);
            caption.text=(presenter.ActiveExampleTitle??"").ToLowerInvariant().Contains("arkit")?"Phone Camera":"Unitree Go2 robot";caption.color=color;
            leader.startWidth=leader.endWidth=distance*.002f;leader.startColor=leader.endColor=color;leader.SetPosition(0,point);leader.SetPosition(1,Vector3.Lerp(point,position,HighlightAnimation.Leader(age)));leader.enabled=age>=.5f;
        }
        void OnDestroy(){if(material!=null)Destroy(material);}
    }
}
