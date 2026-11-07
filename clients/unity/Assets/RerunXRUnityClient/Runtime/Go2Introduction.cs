using System;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
using TMPro;
namespace RerunXR.Presentation
{
    /// <summary>Pinned Unitree model, with persistent illustrative sensor callouts.</summary>
    public sealed class Go2Introduction:MonoBehaviour
    {
        Mesh mesh;Material material,lineMaterial;Transform robot;Canvas[] labels=new Canvas[2];LineRenderer[] rings=new LineRenderer[2];NarrativeScreen screen;RerunTheme theme;float age,opacity;bool shown;
        public static Mesh LoadMesh(){var asset=Resources.Load<TextAsset>("RerunXR/Brand/Go2Robot");using(var reader=new BinaryReader(new MemoryStream(asset.bytes,false))){if(reader.ReadUInt32()!=0x31525854||reader.ReadUInt32()!=1)throw new InvalidDataException("Invalid Go2 model");int n=reader.ReadInt32(),count=reader.ReadInt32();if(n<1||n>600000||count!=n)throw new InvalidDataException("Unbounded Go2 model");var v=new Vector3[n];var c=new Color32[n];var indices=new int[count];for(int i=0;i<n;i++)v[i]=new Vector3(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle());for(int i=0;i<n;i++)c[i]=new Color32(reader.ReadByte(),reader.ReadByte(),reader.ReadByte(),reader.ReadByte());for(int i=0;i<count;i++)indices[i]=reader.ReadInt32();var mesh=new Mesh{indexFormat=IndexFormat.UInt32,vertices=v,colors32=c,triangles=indices};mesh.RecalculateBounds();return mesh;}}
        public bool Visible=>opacity>.001f;
        public void Initialize(NarrativeScreen narration,RerunTheme colors){screen=narration;theme=colors;var go=new GameObject("Unitree Go2 model",typeof(MeshFilter),typeof(MeshRenderer));robot=go.transform;robot.SetParent(transform,false);mesh=LoadMesh();go.GetComponent<MeshFilter>().sharedMesh=mesh;material=new Material(Resources.Load<Shader>("TutorialRobot"));material.SetFloat("_Build",1);material.SetFloat("_Opacity",0);go.GetComponent<MeshRenderer>().sharedMaterial=material;go.GetComponent<MeshRenderer>().shadowCastingMode=ShadowCastingMode.Off;lineMaterial=new Material(Resources.Load<Shader>("TutorialLine"));
            for(int i=0;i<2;i++){var root=new GameObject(i==0?"LiDAR sensor highlight":"Camera sensor highlight");root.transform.SetParent(transform,false);rings[i]=root.AddComponent<LineRenderer>();rings[i].sharedMaterial=lineMaterial;rings[i].useWorldSpace=true;rings[i].positionCount=65;rings[i].startWidth=rings[i].endWidth=.002f;var label=new GameObject("Sensor annotation",typeof(RectTransform),typeof(Canvas));label.transform.SetParent(transform,false);label.transform.localScale=Vector3.one*.001f;labels[i]=label.GetComponent<Canvas>();labels[i].renderMode=RenderMode.WorldSpace;RerunPanelChrome.Surface(label.transform,"Annotation",new Rect(-62,-22,124,44),theme.panel,theme.radiusChip);var title=new GameObject("Sensor label",typeof(RectTransform),typeof(CanvasRenderer),typeof(TextMeshProUGUI));title.transform.SetParent(label.transform,false);var text=title.GetComponent<TextMeshProUGUI>();text.font=Resources.Load<TMP_FontAsset>("RerunXR/Fonts/Inter-Medium-SDF");text.fontSize=20;text.text=i==0?"LiDAR":"Camera";text.alignment=TextAlignmentOptions.Center;text.rectTransform.sizeDelta=new Vector2(116,40);text.raycastTarget=false;text.color=theme.tutorialAccent;}
        }
        public void Show(){shown=true;age=0;}
        public void Hide(){shown=false;}
        public void HideImmediately(){shown=false;opacity=0;if(material!=null)material.SetFloat("_Opacity",0);foreach(var r in rings)if(r!=null)r.enabled=false;foreach(var c in labels)if(c!=null)c.enabled=false;}
        void LateUpdate(){if(robot==null||screen==null)return;float dt=Time.unscaledDeltaTime;age+=dt;opacity=Mathf.MoveTowards(opacity,shown?1:0,dt/.6f);material.SetFloat("_Opacity",opacity);robot.SetPositionAndRotation(screen.HeroPosition,screen.transform.rotation*Quaternion.Euler(0,145,0));robot.localScale=Vector3.one*.65f;
            for(int i=0;i<2;i++){float reveal=Mathf.SmoothStep(0,1,(age-(i==0?.8f:1.4f))/.5f)*opacity;var point=robot.TransformPoint(new Vector3(0,i==0?.2741f:.3441f,i==0?.293f:.285f));var label=labels[i];label.enabled=reveal>.001f;label.transform.SetPositionAndRotation(point+screen.transform.right*(i==0?-.22f:.22f)+Vector3.up*(i==0?-.06f:.09f),screen.transform.rotation);var group=label.GetComponent<CanvasGroup>();if(group==null)group=label.gameObject.AddComponent<CanvasGroup>();group.alpha=reveal;var ring=rings[i];ring.enabled=reveal>.001f;var color=theme.tutorialAccent;color.a=reveal;ring.startColor=ring.endColor=color;float radius=i==0?.036f:.022f;for(int j=0;j<65;j++){float a=j/64f*Mathf.PI*2;ring.SetPosition(j,point+(screen.transform.right*Mathf.Cos(a)+Vector3.up*Mathf.Sin(a))*radius);}MenuOverlay.Apply(label.transform);}
        }
        void OnDestroy(){if(mesh!=null)Destroy(mesh);if(material!=null)Destroy(material);if(lineMaterial!=null)Destroy(lineMaterial);}
    }
}
