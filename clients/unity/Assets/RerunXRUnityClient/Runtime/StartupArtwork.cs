using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
namespace RerunXR.Presentation
{
    /// <summary>Original motion composition using official wordmark textures and real recording excerpts.</summary>
    public sealed class StartupArtwork : MonoBehaviour
    {
        readonly PreviewRotation interaction=new PreviewRotation{AutoRotate=false};Quaternion excerptHeading;Transform excerptModel,exampleView;float exampleOpacity,exampleBuild;int excerptPointCount;
        public bool Captured=>interaction.Captured;
        GameObject logoRoot,examplesRoot;Material logoMaterial;CanvasGroup logoGroup;AudioSource audioSource;
        readonly System.Collections.Generic.List<Mesh> meshes=new System.Collections.Generic.List<Mesh>();
        readonly System.Collections.Generic.List<Material> exampleMaterials=new System.Collections.Generic.List<Material>();
        readonly System.Collections.Generic.List<Material> materials=new System.Collections.Generic.List<Material>();
        byte[] excerptBytes;int[] frameOffsets;int currentFrame=-1;Mesh animatedMesh;Vector3[] positions;Color32[] pointColors;Vector2[] pointUv,pointReveal;int[] pointIndices;
        readonly System.Collections.Generic.List<MeshFilter> filters=new System.Collections.Generic.List<MeshFilter>();
        public void Initialize(Transform anchor,RerunTheme theme){
            transform.SetParent(anchor,false);logoRoot=new GameObject("Rerun XR startup",typeof(RectTransform),typeof(Canvas),typeof(CanvasGroup));logoRoot.transform.SetParent(transform,false);logoRoot.layer=NarrativeBackdropFeature.Layer;logoRoot.transform.localScale=Vector3.one*.001f;logoRoot.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;logoGroup=logoRoot.GetComponent<CanvasGroup>();
            logoMaterial=new Material(Resources.Load<Shader>("StartupWordmark"));materials.Add(logoMaterial);
            AddLogo("RerunWordmark",new Rect(-240,-30,372,90));AddLogo("XRWordmark",new Rect(138,-30,168,90));
            BuildBackdrop(logoRoot.transform);
            audioSource=gameObject.AddComponent<AudioSource>();audioSource.clip=Resources.Load<AudioClip>("RerunXR/Brand/Startup");audioSource.spatialBlend=0;audioSource.playOnAwake=false;audioSource.volume=1f;
        }
        void AddLogo(string name,Rect rect){var go=new GameObject(name,typeof(RectTransform),typeof(CanvasRenderer),typeof(RawImage));go.transform.SetParent(logoRoot.transform,false);go.layer=NarrativeBackdropFeature.Layer;var image=go.GetComponent<RawImage>();image.texture=Resources.Load<Texture2D>("RerunXR/Brand/"+name);image.material=logoMaterial;image.rectTransform.anchoredPosition=rect.center;image.rectTransform.sizeDelta=rect.size;image.raycastTarget=false;}
        public void EndBoot(){if(logoRoot!=null)logoRoot.SetActive(false);if(audioSource!=null){audioSource.Stop();audioSource.loop=false;}}
        public void BeginBoot(){logoRoot.SetActive(true);logoGroup.alpha=0;audioSource.Stop();audioSource.loop=false;audioSource.volume=1f;audioSource.Play();}
        public void Boot(float seconds){logoRoot.SetActive(seconds<3.5f);float appear=Mathf.SmoothStep(0,1,seconds/2f),exit=1-Mathf.SmoothStep(0,1,seconds-2.5f);logoGroup.alpha=appear*exit;logoMaterial.SetFloat("_Progress",appear);foreach(var material in materials){material.SetFloat("_TimeProgress",seconds/2.5f);material.SetFloat("_Opacity",appear*(1-Mathf.SmoothStep(0,1,(seconds-2f)/.75f)));}logoRoot.transform.localScale=Vector3.one*(.001f*Mathf.Lerp(.985f,1,appear));}
        void BuildBackdrop(Transform parent){
            var asset=Resources.Load<TextAsset>("RerunXR/Brand/StartupPoints");
            using(var reader=new BinaryReader(new MemoryStream(asset.bytes,false))){int count=(int)reader.ReadUInt32();if(count<1||count>2048)throw new InvalidDataException("Invalid startup point count");var v=new Vector3[count*4];var uv=new Vector2[count*4];var c=new Color[count*4];var reveal=new Vector2[count*4];var indices=new int[count*6];
                for(int i=0;i<count;i++){float x=reader.ReadSingle(),y=reader.ReadSingle(),depth=reader.ReadSingle(),seed=reader.ReadSingle();var sourceColor=new Color32(reader.ReadByte(),reader.ReadByte(),reader.ReadByte(),reader.ReadByte());float z=Mathf.Clamp(depth+3.8f,.4f,7);float coc=Mathf.Clamp((z-.4f)*3,2,24);float zOffset=(z-.4f)*500;float perspective=(.85f+zOffset*.001f)/.85f;for(int k=0;k<4;k++){var corner=new Vector2(k==1||k==2?1:-1,k>=2?1:-1);v[i*4+k]=new Vector3((x*230+corner.x*coc)*perspective,((y-.6f)*380+corner.y*coc)*perspective,zOffset);uv[i*4+k]=corner;c[i*4+k]=sourceColor;reveal[i*4+k]=new Vector2(seed,z);}int a=i*4,b=i*6;indices[b]=a;indices[b+1]=a+1;indices[b+2]=a+2;indices[b+3]=a;indices[b+4]=a+2;indices[b+5]=a+3;}
                var mesh=new Mesh{vertices=v,colors=c,uv=uv,uv2=reveal,triangles=indices};meshes.Add(mesh);var go=new GameObject("Soft LiDAR backdrop",typeof(MeshFilter),typeof(MeshRenderer));go.transform.SetParent(parent,false);go.GetComponent<MeshFilter>().sharedMesh=mesh;var material=new Material(Resources.Load<Shader>("StartupLidar"));materials.Add(material);go.GetComponent<MeshRenderer>().sharedMaterial=material;
            }
        }
        public int ExcerptFrame=>currentFrame;
        public int ExcerptFrameCount=>frameOffsets?.Length??0;
        public void BeginExamples(){
            EndExamples();logoRoot.SetActive(false);examplesRoot=new GameObject("Recorded introduction excerpts");examplesRoot.transform.SetParent(transform,false);
            excerptBytes=Resources.Load<TextAsset>("RerunXR/Brand/go2-moving-intro").bytes;
            using(var reader=new BinaryReader(new MemoryStream(excerptBytes,false))){if(reader.ReadUInt32()!=0x31525854)throw new InvalidDataException("Invalid introductory excerpt");int count=(int)reader.ReadUInt32();if(count!=60)throw new InvalidDataException("Expected six seconds of timed LiDAR");frameOffsets=new int[count];int maximum=0;for(int i=0;i<count;i++){frameOffsets[i]=(int)reader.BaseStream.Position;int n=(int)reader.ReadUInt32(),indices=(int)reader.ReadUInt32();if(n<1||n>50000||indices!=0)throw new InvalidDataException("Intro geometry exceeds allowance");maximum=Mathf.Max(maximum,n);reader.BaseStream.Seek(n*16,System.IO.SeekOrigin.Current);}if(reader.BaseStream.Position!=excerptBytes.Length)throw new InvalidDataException("Truncated intro frames");
                positions=new Vector3[maximum*4];pointColors=new Color32[maximum*4];pointUv=new Vector2[maximum*4];pointReveal=new Vector2[maximum*4];pointIndices=new int[maximum*6];for(int i=0;i<maximum;i++){for(int k=0;k<4;k++){pointUv[i*4+k]=new Vector2(k==1||k==2?1:-1,k>=2?1:-1);pointReveal[i*4+k]=new Vector2((i*.61803398875f)%1,0);}int a=i*4,b=i*6;pointIndices[b]=a;pointIndices[b+1]=a+1;pointIndices[b+2]=a+2;pointIndices[b+3]=a;pointIndices[b+4]=a+2;pointIndices[b+5]=a+3;}
            }
            animatedMesh=new Mesh{indexFormat=IndexFormat.UInt32};animatedMesh.MarkDynamic();var go=new GameObject("go2-moving source excerpt",typeof(MeshFilter),typeof(MeshRenderer));go.transform.SetParent(examplesRoot.transform,false);var head=Camera.main.transform;exampleView=head;var direction=Vector3.ProjectOnPlane(head.forward,Vector3.up).normalized;float floor=head.position.y-.8f;var subsystem=new System.Collections.Generic.List<UnityEngine.XR.XRInputSubsystem>();SubsystemManager.GetSubsystems(subsystem);if(subsystem.Exists(x=>x.GetTrackingOriginMode()==UnityEngine.XR.TrackingOriginModeFlags.Floor)&&head.parent!=null)floor=head.position.y-.8f;go.transform.SetPositionAndRotation(new Vector3(head.position.x,floor,head.position.z),Quaternion.LookRotation(direction)*Quaternion.Euler(0,-75,0));go.GetComponent<MeshFilter>().sharedMesh=animatedMesh;go.transform.localScale=Vector3.one*1.2f;filters.Add(go.GetComponent<MeshFilter>());var material=new Material(Resources.Load<Shader>("TutorialExcerpt"));material.SetFloat("_PointRadius",.008f);exampleMaterials.Add(material);go.GetComponent<MeshRenderer>().sharedMaterial=material;go.GetComponent<MeshRenderer>().shadowCastingMode=ShadowCastingMode.Off;
            excerptModel=go.transform;excerptHeading=Quaternion.LookRotation(direction);interaction.Reset(-75);audioSource.Stop();audioSource.loop=false;Examples(0,0);
        }
        public void Examples(float seconds,float opacity){
            exampleOpacity=opacity;exampleBuild=Mathf.Clamp01(seconds/1.5f);interaction.Advance(PresentationTime.DeltaTime);if(excerptModel!=null)excerptModel.rotation=excerptHeading*Quaternion.Euler(0,interaction.Yaw,0);
            if(frameOffsets==null)return;int frame=Mathf.FloorToInt(seconds*5)%frameOffsets.Length;
            if(frame!=currentFrame){using(var reader=new BinaryReader(new MemoryStream(excerptBytes,false))){reader.BaseStream.Position=frameOffsets[frame];int n=reader.ReadInt32();excerptPointCount=n;reader.ReadInt32();for(int i=0;i<n;i++){var point=new Vector3(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle());for(int k=0;k<4;k++)positions[i*4+k]=point;}for(int i=0;i<n;i++){var color=new Color32(reader.ReadByte(),reader.ReadByte(),reader.ReadByte(),reader.ReadByte());for(int k=0;k<4;k++)pointColors[i*4+k]=color;}animatedMesh.Clear();animatedMesh.SetVertices(positions,0,n*4);animatedMesh.SetColors(pointColors,0,n*4);animatedMesh.SetUVs(0,pointUv,0,n*4);animatedMesh.SetUVs(1,pointReveal,0,n*4);animatedMesh.SetIndices(pointIndices,0,n*6,MeshTopology.Triangles,0);animatedMesh.RecalculateBounds();}currentFrame=frame;}
            foreach(var material in exampleMaterials){material.SetFloat("_Opacity",opacity);material.SetFloat("_PointRadius",PointRadius);material.SetFloat("_Build",Mathf.Clamp01(seconds/1.5f));}
        }
        const float ExcerptPointRadius=.008f,NearDistance=.06f;
        float PointRadius=>ExcerptPointRadius*interaction.HoverScale;
        Bounds InteractionBounds(){return excerptModel.GetComponent<Renderer>().bounds;}
        bool VisibleSample(int vertex)=>pointColors[vertex].a>0&&pointReveal[vertex].x<=exampleBuild;
        bool InteractiveExcerpt=>examplesRoot!=null&&excerptModel!=null&&exampleView!=null&&exampleOpacity>.99f&&excerptPointCount>0;
        public bool Raycast(Ray ray,out float distance){
            distance=float.PositiveInfinity;if(!InteractiveExcerpt)return false;var bounds=InteractionBounds();bounds.Expand(PointRadius*2);if(!bounds.IntersectRay(ray))return false;
            // Shader discs expand in world units after TRS. Preserve the ray's
            // world-metre parameter when transforming it into source space.
            var localOrigin=excerptModel.InverseTransformPoint(ray.origin);
            var localDirection=excerptModel.InverseTransformVector(ray.direction);
            var normal=excerptModel.InverseTransformDirection(exampleView.forward).normalized;
            float denominator=Vector3.Dot(localDirection,normal);if(Mathf.Abs(denominator)<.000001f)return false;
            float radius=PointRadius/Mathf.Max(.000001f,Mathf.Abs(excerptModel.lossyScale.x));
            for(int i=0;i<excerptPointCount;i++){
                int vertex=i*4;if(!VisibleSample(vertex))continue;
                float t=Vector3.Dot(positions[vertex]-localOrigin,normal)/denominator;
                if(t<0||t>5||t>=distance)continue;
                if((localOrigin+localDirection*t-positions[vertex]).sqrMagnitude<=radius*radius)distance=t;
            }
            return !float.IsPositiveInfinity(distance);
        }
        public bool Pointer(Ray ray,bool held,Transform head){
            if(!InteractiveExcerpt)return false;bool hit=Raycast(ray,out var distance);
            return interaction.Pointer(ray,held,hit,distance,InteractionBounds().size.magnitude*.6f,head);
        }
        public bool TryNear(Vector3 tip,Transform head,out Ray ray,out float distance){
            ray=default;distance=float.PositiveInfinity;if(!InteractiveExcerpt)return false;
            if(Vector3.Distance(InteractionBounds().ClosestPoint(tip),tip)>NearDistance+PointRadius)return false;
            var local=excerptModel.InverseTransformPoint(tip);float nearestSquared=float.PositiveInfinity;Vector3 nearest=default;
            for(int i=0;i<excerptPointCount;i++){
                int vertex=i*4;if(!VisibleSample(vertex))continue;
                float d=(positions[vertex]-local).sqrMagnitude;if(d<nearestSquared){nearestSquared=d;nearest=positions[vertex];}
            }
            if(float.IsPositiveInfinity(nearestSquared))return false;
            distance=Mathf.Max(0,Mathf.Sqrt(nearestSquared)*Mathf.Abs(excerptModel.lossyScale.x)-PointRadius);
            if(distance>=NearDistance)return false;
            var point=excerptModel.TransformPoint(nearest);var direction=point-tip;
            if(direction.sqrMagnitude<.000001f)direction=head.forward;else direction.Normalize();
            ray=new Ray(point-direction*.1f,direction);return true;
        }
        public void UpdateHover(System.Collections.Generic.IReadOnlyList<ControlHover.Pointer> pointers){
            float strength=0;foreach(var pointer in pointers)if(Raycast(pointer.Ray,out var distance)&&distance<=pointer.Nearest+.0001f)strength=Mathf.Max(strength,pointer.Strength);
            interaction.SetHoverStrength(strength);
        }
        public void CancelInteraction()=>interaction.Cancel();
        public void EndExamples(){interaction.Cancel();excerptModel=exampleView=null;exampleOpacity=0;excerptPointCount=0;if(audioSource!=null&&audioSource.loop){audioSource.Stop();audioSource.loop=false;}if(examplesRoot!=null)Destroy(examplesRoot);if(animatedMesh!=null)Destroy(animatedMesh);animatedMesh=null;excerptBytes=null;frameOffsets=null;positions=null;pointColors=null;pointUv=pointReveal=null;pointIndices=null;currentFrame=-1;filters.Clear();foreach(var material in exampleMaterials)if(material!=null)Destroy(material);exampleMaterials.Clear();}
        void OnDestroy(){if(audioSource!=null)audioSource.Stop();EndExamples();foreach(var mesh in meshes)Destroy(mesh);foreach(var material in materials)if(material!=null)Destroy(material);}
    }
}
