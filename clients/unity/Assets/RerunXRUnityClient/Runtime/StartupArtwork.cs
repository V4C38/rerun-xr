using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    /// <summary>Original motion composition using official wordmark textures and real recording excerpts.</summary>
    public sealed class StartupArtwork : MonoBehaviour
    {
        GameObject logoRoot,examplesRoot;Material logoMaterial;CanvasGroup logoGroup;AudioSource audioSource;
        readonly System.Collections.Generic.List<Mesh> meshes=new System.Collections.Generic.List<Mesh>();
        readonly System.Collections.Generic.List<Material> exampleMaterials=new System.Collections.Generic.List<Material>();
        readonly System.Collections.Generic.List<Material> materials=new System.Collections.Generic.List<Material>();
        readonly System.Collections.Generic.List<Mesh[]> clips=new System.Collections.Generic.List<Mesh[]>();
        readonly System.Collections.Generic.List<MeshFilter> filters=new System.Collections.Generic.List<MeshFilter>();
        public void Initialize(Transform anchor,RerunTheme theme){
            transform.SetParent(anchor,false);logoRoot=new GameObject("Rerun XR startup",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));logoRoot.transform.SetParent(transform,false);logoRoot.transform.localScale=Vector3.one*.001f;logoRoot.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;logoGroup=logoRoot.GetComponent<CanvasGroup>();
            logoMaterial=new Material(Resources.Load<Shader>("StartupWordmark"));materials.Add(logoMaterial);
            AddLogo("RerunWordmark",new Rect(-240,-30,372,90));AddLogo("XRWordmark",new Rect(156,-30,172.8f,90));
            var glow=new GameObject("Brand gradient strokes",typeof(RectTransform),typeof(CanvasRenderer),typeof(RawImage));glow.transform.SetParent(logoRoot.transform,false);glow.transform.SetAsFirstSibling();var image=glow.GetComponent<RawImage>();image.rectTransform.sizeDelta=new Vector2(850,500);image.material=new Material(Resources.Load<Shader>("StartupStrokes"));materials.Add(image.material);image.raycastTarget=false;
            var lidar=new GameObject("Soft LiDAR backdrop",typeof(RectTransform),typeof(CanvasRenderer),typeof(RawImage));lidar.transform.SetParent(logoRoot.transform,false);lidar.transform.SetAsFirstSibling();var dots=lidar.GetComponent<RawImage>();dots.texture=Resources.Load<Texture2D>("RerunXR/Brand/StartupLidar");dots.rectTransform.sizeDelta=new Vector2(2550,1500);dots.material=new Material(Resources.Load<Shader>("StartupLidar"));materials.Add(dots.material);dots.raycastTarget=false;
            audioSource=gameObject.AddComponent<AudioSource>();audioSource.clip=Resources.Load<AudioClip>("RerunXR/Brand/Startup");audioSource.spatialBlend=0;audioSource.playOnAwake=false;audioSource.volume=.65f;
        }
        void AddLogo(string name,Rect rect){var go=new GameObject(name,typeof(RectTransform),typeof(CanvasRenderer),typeof(RawImage));go.transform.SetParent(logoRoot.transform,false);var image=go.GetComponent<RawImage>();image.texture=Resources.Load<Texture2D>("RerunXR/Brand/"+name);image.material=logoMaterial;image.rectTransform.anchoredPosition=rect.center;image.rectTransform.sizeDelta=rect.size;image.raycastTarget=false;}
        public void BeginBoot(){audioSource.Stop();audioSource.loop=false;audioSource.volume=.65f;audioSource.Play();}
        public void Boot(float seconds){logoRoot.SetActive(seconds<3.5f);float appear=Mathf.SmoothStep(0,1,seconds/2f),exit=1-Mathf.SmoothStep(0,1,seconds-2.5f);logoGroup.alpha=appear*exit;logoMaterial.SetFloat("_Progress",appear);foreach(var material in materials)material.SetFloat("_TimeProgress",seconds/3.5f);logoRoot.transform.localScale=Vector3.one*(.001f*Mathf.Lerp(.985f,1,appear));}
        public void BeginExamples(){
            EndExamples();logoRoot.SetActive(false);examplesRoot=new GameObject("Recorded introduction excerpts");examplesRoot.transform.SetParent(transform,false);
            foreach(var name in new[]{"go2-moving"}){
                var asset=Resources.Load<TextAsset>("RerunXR/Brand/"+name+"-intro");if(asset==null)throw new InvalidDataException("Missing introductory source excerpt: "+name);
                using(var reader=new BinaryReader(new MemoryStream(asset.bytes,false))){if(reader.ReadUInt32()!=0x31525854)throw new InvalidDataException("Invalid introductory excerpt");int count=(int)reader.ReadUInt32();if(count<1||count>24)throw new InvalidDataException("Unbounded introductory excerpt");var frames=new Mesh[count];
                    for(int frame=0;frame<count;frame++){int n=(int)reader.ReadUInt32(),indices=(int)reader.ReadUInt32();if(n<1||n>100000||indices<0||indices>300000)throw new InvalidDataException("Introductory geometry exceeds allowance");var vertices=new Vector3[n];var colors=new Color32[n];for(int i=0;i<n;i++)vertices[i]=new Vector3(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle());for(int i=0;i<n;i++)colors[i]=new Color32(reader.ReadByte(),reader.ReadByte(),reader.ReadByte(),reader.ReadByte());var triangles=new int[indices];for(int i=0;i<indices;i++)triangles[i]=reader.ReadInt32();var mesh=new Mesh{indexFormat=IndexFormat.UInt32};
                        if(indices==0){var quad=new Vector3[n*4];var col=new Color32[n*4];var uv=new Vector2[n*4];triangles=new int[n*6];for(int i=0;i<n;i++){for(int k=0;k<4;k++){quad[i*4+k]=vertices[i];col[i*4+k]=colors[i];uv[i*4+k]=new Vector2((k==1||k==2)?1:-1,k>=2?1:-1);}int a=i*4,b=i*6;triangles[b]=a;triangles[b+1]=a+1;triangles[b+2]=a+2;triangles[b+3]=a;triangles[b+4]=a+2;triangles[b+5]=a+3;}var reveal=new Vector2[n*4];for(int j=0;j<n;j++)for(int k=0;k<4;k++)reveal[j*4+k]=new Vector2((j*0.61803398875f)%1,0);mesh.vertices=quad;mesh.colors32=col;mesh.uv=uv;mesh.uv2=reveal;}else{mesh.vertices=vertices;mesh.colors32=colors;}
                        mesh.triangles=triangles;mesh.RecalculateBounds();frames[frame]=mesh;meshes.Add(mesh);
                    }
                    audioSource.loop=true;audioSource.volume=0;audioSource.Play();clips.Add(frames);var go=new GameObject(name+" source excerpt",typeof(MeshFilter),typeof(MeshRenderer));go.transform.SetParent(examplesRoot.transform,false);var head=Camera.main.transform;var direction=Vector3.ProjectOnPlane(head.forward,Vector3.up).normalized;float floor=head.position.y-1.65f;var subsystem=new System.Collections.Generic.List<UnityEngine.XR.XRInputSubsystem>();SubsystemManager.GetSubsystems(subsystem);if(subsystem.Exists(x=>x.GetTrackingOriginMode()==UnityEngine.XR.TrackingOriginModeFlags.Floor)&&head.parent!=null)floor=head.parent.position.y;go.transform.SetPositionAndRotation(new Vector3(head.position.x,floor,head.position.z),Quaternion.LookRotation(direction));filters.Add(go.GetComponent<MeshFilter>());var material=new Material(Resources.Load<Shader>("TutorialExcerpt"));material.SetFloat("_PointRadius",name=="go2-moving"?.012f:0);exampleMaterials.Add(material);go.GetComponent<MeshRenderer>().sharedMaterial=material;go.GetComponent<MeshRenderer>().shadowCastingMode=ShadowCastingMode.Off;
                }
            }
        }
        public void Examples(float seconds,float opacity){for(int i=0;i<filters.Count;i++){filters[i].sharedMesh=clips[i][0];var material=filters[i].GetComponent<Renderer>().sharedMaterial;material.SetFloat("_Opacity",opacity);material.SetFloat("_Build",Mathf.Clamp01(seconds/1.5f));}audioSource.volume=.3f*opacity;}
        public void EndExamples(){if(audioSource!=null&&audioSource.loop){audioSource.Stop();audioSource.loop=false;}if(examplesRoot!=null)Destroy(examplesRoot);foreach(var mesh in meshes)Destroy(mesh);meshes.Clear();clips.Clear();filters.Clear();foreach(var material in exampleMaterials)if(material!=null)Destroy(material);exampleMaterials.Clear();}
        void OnDestroy(){if(audioSource!=null)audioSource.Stop();EndExamples();foreach(var material in materials)if(material!=null)Destroy(material);}
    }
}
