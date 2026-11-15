#if UNITY_EDITOR
#nullable enable
using System;
using System.IO;
using System.Collections.Generic;
using RerunXR.Client;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEditor;
namespace RerunXR.Presentation.Editor
{
    /// <summary>Production region-upload compute and proxy raymarch graphics,
    /// independent homogeneous Beer-Lambert oracle. Genuine MRI is tested
    /// separately; this synthetic supplement proves exact bounded behavior.</summary>
    public static class VolumeRenderingVerification
    {
        /// <summary>Independent publisher NIfTI RAS+ affine, in millimetres; no anatomical labels inferred.</summary>
        public static void VerifyOpenNeuroGrid(JObject parameters,int[] dimensions)
        {
            Require(dimensions.Length==3&&dimensions[0]==256&&dimensions[1]==156&&dimensions[2]==256,"OpenNeuro source grid differs");
            var affine=new double[,]{{.9991319179534912,-.05162918195128441,.01251270156353712,-125.26386260986328},{.040772195905447006,1.2920204401016235,-.09811791777610779,-73.13301086425781},{-.00854506902396679,.12804429233074188,.9950961470603943,-177.55429077148438}};
            var world=(JArray)parameters["world_from_volume"];Require(world!=null&&world.Count==16,"Missing MRI source transform");
            var probes=new List<int[]>();for(int x=0;x<=1;x++)for(int y=0;y<=1;y++)for(int z=0;z<=1;z++)probes.Add(new[]{x*(dimensions[0]-1),y*(dimensions[1]-1),z*(dimensions[2]-1)});probes.Add(new[]{128,78,128});
            foreach(var voxel in probes)for(int axis=0;axis<3;axis++){
                double actual=(double)world[12+axis],expected=affine[axis,3];
                for(int d=0;d<3;d++){actual+=(double)world[d*4+axis]*(voxel[d]+.5)/dimensions[d];expected+=affine[axis,d]*voxel[d];}
                Require(Math.Abs(actual-expected*.001)<2e-7,"MRI voxel-centre orientation/laterality differs from original NIfTI RAS+ affine");
            }
            Debug.Log("RERUN_XR_OPENNEURO_AFFINE_PASS original_grid=256x156x256 probes=9 units=metres RAS_affine_preserved=true anatomy_inferred=false");
        }
        public static void Run(){try{var upload=AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/RerunXRUnityClient/Shaders/VolumeUpload.compute");if(upload==null)throw new InvalidOperationException("Missing volume compute asset");VerifyCameraTargets();Verify(upload);RenderingRegressionVerification.Verify();WristOverlayVerification.Check();EditorApplication.Exit(0);}catch(Exception error){Debug.LogException(error);EditorApplication.Exit(1);}}
        public static void RunFast(){try{Verify(AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/RerunXRUnityClient/Shaders/VolumeUpload.compute"),true);Debug.Log("RERUN_XR_FAST_VOLUME_PASS continuous palette lookup, analytic categorical bins, original scalar texture");EditorApplication.Exit(0);}catch(Exception error){Debug.LogException(error);EditorApplication.Exit(1);}}
        public static void VerifyCameraTargets()
        {
            var camera=new RenderTextureDescriptor(1024,768){dimension=TextureDimension.Tex2DArray,volumeDepth=2,vrUsage=VRTextureUsage.TwoEyes,useDynamicScale=true,useDynamicScaleExplicit=true,msaaSamples=4,bindMS=true,useMipMap=true,autoGenerateMips=true,memoryless=RenderTextureMemoryless.Color,enableRandomWrite=true};
            var color=AdaptiveVolumeFeature.CreateColorTargetDescriptor(camera,512,384,UnityEngine.Experimental.Rendering.GraphicsFormat.R16G16B16A16_SFloat);
            Require(color.dimension==camera.dimension&&color.slices==2&&color.vrUsage==camera.vrUsage&&color.useDynamicScale&&color.useDynamicScaleExplicit,"private volume target dropped XR/dynamic-resolution identity");
            Require(color.width==512&&color.height==384&&color.msaaSamples==UnityEngine.Rendering.MSAASamples.None&&!color.bindTextureMS&&!color.useMipMap&&!color.autoGenerateMips&&!color.enableRandomWrite&&color.memoryless==RenderTextureMemoryless.None&&color.depthBufferBits==DepthBits.None,"private volume target is not a sampled single-sample color surface");
            Debug.Log("RERUN_XR_VOLUME_XR_DESCRIPTOR_PASS stereo arrays, eye slices, VR usage and dynamic resolution preserved");
        }
        public static void Verify(ComputeShader upload,bool fastTransfer=false)
        {
            var cameraRoot=new GameObject("Volume pixel oracle camera",typeof(Camera));var camera=cameraRoot.GetComponent<Camera>();
            camera.transform.position=new Vector3(.5f,.5f,-2);camera.orthographic=true;camera.orthographicSize=.6f;camera.aspect=1;camera.nearClipPlane=.01f;camera.farClipPlane=10;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.black;camera.cullingMask=1<<29;
            var target=new RenderTexture(128,128,24,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear);target.Create();camera.targetTexture=target;
            var capture=new Texture2D(128,128,TextureFormat.RGBAFloat,false,true);
            var material=new Material(Shader.Find("RerunXR/Volume"));var cube=Cube();GameObject? occluder=null;Material? opaque=null;
            var residency=new VolumeResidency(upload){BudgetBytes=8L*1024*1024};
            var priorDepthLeases=VolumeDepthRequirement.CameraCount;
            VolumeResidency.Resource current=null!;var bindings=new MaterialPropertyBlock();float currentOpacity=1,currentHeight=1;bool currentManipulating=false;var currentCircle=WorkspaceCircleClipSnapshot.Disabled;
            using var transfer=fastTransfer?new VolumeTransferLookup():null;
            if(transfer!=null)bindings.SetTexture("_VolumeTransfer",transfer.Texture);
            try
            {
                var tile=new VolumeTile(Frame());residency.Retain(new[]{tile.Header.BlobId});
                Require(residency.Admit(tile,out var reason),reason??"admission failed");
                Require(residency.Get(tile.Header.BlobId)==null,"Partial texture was published before upload");
                Require(residency.Pump(0,1000)==0,"Zero aggregate allowance advanced transfer");
                Require(residency.Pump(4096,1000)==4096,"First region transfer was not exactly4096bytes");
                Require(residency.Get(tile.Header.BlobId)==null,"Half-uploaded volume was published");
                Require(residency.Pump(4096,1000)==4096,"Final region transfer was not exactly4096bytes");
                var resource=residency.Get(tile.Header.BlobId)??throw new InvalidOperationException("Completed volume was not published");Require(resource.Complete,"Published partial texture");
                Require(residency.TotalUploadBytes==8192&&residency.CompletedUploads==1,"Actual transfer accounting mismatch");
                var readback=AsyncGPUReadback.Request(resource.Texture,0,TextureFormat.RFloat);readback.WaitForCompletion();Require(!readback.hasError,"3D scalar GPU readback failed");
                var samples=ReadScalars(readback);Require(samples.Length==4096,"3D GPU sample count");for(var i=0;i<samples.Length;i++)Require(Mathf.Abs(samples[i]-.5f)<.00001f,$"Region voxel{i} differs from original f16");
                var mixed=new VolumeTile(Frame(true));residency.Retain(new[]{tile.Header.BlobId,mixed.Header.BlobId});
                Require(residency.Admit(mixed,out reason),reason??"Mixed f16 admission failed");Require(residency.Pump(16,1000)==16,"Mixed f16 transfer accounting");
                var mixedResource=residency.Get(mixed.Header.BlobId)??throw new InvalidOperationException("Mixed f16 upload incomplete");
                var mixedRead=AsyncGPUReadback.Request(mixedResource.Texture,0,TextureFormat.RFloat);mixedRead.WaitForCompletion();Require(!mixedRead.hasError,"Mixed f16 GPU readback failed");
                var mixedValues=ReadScalars(mixedRead);var expectedMixed=new[]{0f,.5f,-1f,2f,float.PositiveInfinity,float.NegativeInfinity,float.NaN,-0f};
                for(var i=0;i<8;i++)Require(float.IsNaN(expectedMixed[i])?float.IsNaN(mixedValues[i]):mixedValues[i].Equals(expectedMixed[i]),$"Signed/nonfinite f16 texel{i} differs");
                residency.Retain(new[]{tile.Header.BlobId});
                current=resource;
                material.SetTexture("_Density",resource.Texture);material.SetVector("_Dimensions",new Vector4(16,16,16,0));material.SetVector("_Range",new Vector4(0,1,0,0));material.SetFloat("_Gamma",1);material.SetFloat("_OpticalDensity",2);material.SetFloat("_Opacity",1);material.SetInteger("_Colormap",1);material.SetInteger("_MaximumSteps",128);
                VolumeDepthRequirement.Set(residency,camera,true);
                var oracle=JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,"../../../tests/fixtures/volumes/pinned-volume-raymarch.json"))));
                var fixture=(JObject)oracle["textures"]![0]!;
                foreach(var entry in fixture["cases"]!)
                {
                    var origin=(JArray)entry["origin_max_distance"]!;var direction=(JArray)entry["direction"]!;var style=(JArray)entry["range_gamma_density"]!;
                    if((float)origin[0]!=.5f||(float)origin[1]!=.5f||(float)direction[0]!=0||(float)direction[1]!=0||(float)origin[2]!=-1||(float)origin[3]!=10||(float)direction[2]!=1||(float)style[0]!=0||(float)style[1]!=1||(float)style[2]!=1||(float)style[3]!=1)continue;
                    var palette=(byte)entry["colormap"]!;var paletteTile=new VolumeTile(Frame(false,800UL+palette,0x3800,palette,1));
                    residency.Retain(new[]{tile.Header.BlobId,paletteTile.Header.BlobId});Require(residency.Admit(paletteTile,out reason),reason??"palette admission");residency.Pump(8192,1000);
                    current=residency.Get(paletteTile.Header.BlobId)??throw new InvalidOperationException("Palette texture incomplete");Draw(Matrix4x4.identity);
                    var actual=capture.GetPixel(64,64);var wanted=(JArray)entry["linear_premultiplied_rgba"]!;
                    Require(Mathf.Abs(actual.r-(float)wanted[0])<.012f&&Mathf.Abs(actual.g-(float)wanted[1])<.012f&&Mathf.Abs(actual.b-(float)wanted[2])<.012f,$"Original WGSL palette{entry["colormap"]}: actual{actual} expected{wanted}");
                }
                current=resource;
                material.SetInteger("_Colormap",1);material.SetFloat("_OpticalDensity",2);
                foreach(var reflected in new[]{false,true})
                {
                    var matrix=reflected?Matrix4x4.TRS(Vector3.right,Quaternion.identity,new Vector3(-1,1,1)):Matrix4x4.identity;
                    Draw(matrix);Check(.5f,1,null,reflected?"reflected":"regular");
                }
                foreach(var matrix in new[]{Matrix4x4.identity,Matrix4x4.TRS(Vector3.right,Quaternion.Euler(0,0,90),Vector3.one),Matrix4x4.TRS(Vector3.up,Quaternion.identity,new Vector3(1,-1,1))})
                {
                    currentHeight=1f/3;Draw(matrix);
                    Require(capture.GetPixel(64,30).r>.01f,"Bottom third of volume was clipped away");
                    Require(capture.GetPixel(64,80).r<.001f,"Volume above one-third height remains visible");
                    currentHeight=0;Draw(matrix);Require(capture.GetPixel(64,30).r<.001f,"Zero-height volume remains visible");
                }
                currentHeight=1;Draw(Matrix4x4.identity);Check(.5f,1,null,"height-clip-full-restoration");
                currentCircle=new WorkspaceCircleClipSnapshot(new Vector3(.5f,0,.5f),Vector3.up,.25f,true,1);
                foreach(var matrix in new[]{Matrix4x4.identity,Matrix4x4.TRS(Vector3.right,Quaternion.identity,new Vector3(-1,1,1))}){
                    Draw(matrix);Check(.5f,.5f,null,"circle-clipped volume ray interval");Require(capture.GetPixel(112,64).g<.001f,"volume outside circle survived clipping");Require(capture.GetPixel(64,100).g>.01f,"circle incorrectly clipped vertical data height");
                }
                foreach(float floorHeight in new[]{-10f,10f}){
                    currentCircle=new WorkspaceCircleClipSnapshot(new Vector3(.5f,floorHeight,.5f),Vector3.right,.25f,true,2);
                    Draw(Matrix4x4.identity);Check(.5f,.5f,null,"world-up cylinder volume interval independent of requested normal/floor height");
                    Require(capture.GetPixel(64,112).g>.01f,"world-up cylinder incorrectly capped upper volume data");
                    Require(capture.GetPixel(64,16).g>.01f,"world-up cylinder incorrectly capped lower volume data");
                    Require(capture.GetPixel(112,64).g<.001f,"world-up cylinder failed lateral volume rejection");
                }
                currentCircle=WorkspaceCircleClipSnapshot.Disabled;

                Debug.Log("RERUN_XR_VOLUME_HEIGHT_CLIP_PASS bottom-third, zero, full, rotated and reflected");
                currentOpacity=.5f;Draw(Matrix4x4.identity);Check(.5f,1,null,"premultiplied-workspace-opacity");currentOpacity=1;
                var stepping=new VolumeTile(Frame(false,750,0x3c00,1,8,false,256));residency.Retain(new[]{tile.Header.BlobId,stepping.Header.BlobId});Require(residency.Admit(stepping,out reason),reason??"step-cap admission");residency.Pump(131072,1000);current=residency.Get(750)??throw new InvalidOperationException("Step-cap texture incomplete");
                foreach(var steps in new[]{128,32})
                {
                    currentManipulating=steps==32;Draw(Matrix4x4.identity);var used=Mathf.CeilToInt(Mathf.Log(10)*steps/8);var wanted=1-Mathf.Exp(-8f*used/steps);var actual=capture.GetPixel(64,64);
                    Require(Mathf.Abs(actual.r-wanted)<.001f&&Mathf.Abs(actual.g-wanted)<.001f&&Mathf.Abs(actual.b-wanted)<.001f,$"Production step cap{steps}: expected{wanted} actual{actual}");
                }
                currentManipulating=false;current=resource;
                var legacy=new VolumeTile(Frame(false,701,32768,1,2,true));residency.Retain(new[]{tile.Header.BlobId,legacy.Header.BlobId});Require(residency.Admit(legacy,out reason),reason??"legacy admission");residency.Pump(8192,1000);
                current=residency.Get(legacy.Header.BlobId)??throw new InvalidOperationException("Legacy texture incomplete");Draw(Matrix4x4.identity);Check(32768f/65535,1,null,"legacy-normalized-r16");current=resource;
                foreach(var range in new[]{new[]{.5f,.5f},new[]{1f,0f}}){var frame=Frame(false,660+(ulong)(range[0]*2));BitConverter.GetBytes(range[0]).CopyTo(frame,44);BitConverter.GetBytes(range[1]).CopyTo(frame,48);var degenerateRange=new VolumeTile(frame);residency.Retain(new[]{degenerateRange.Header.BlobId});Require(residency.Admit(degenerateRange,out reason),reason??"Raw nonascending range admission");residency.Pump(8192,1000);current=residency.Get(degenerateRange.Header.BlobId)??throw new InvalidOperationException("Nonascending range texture incomplete");Draw(Matrix4x4.identity);Check(0,1,null,"pinned-equal-descending-transparent");}current=resource;
                camera.orthographic=false;camera.transform.position=new Vector3(.5f,.5f,.25f);Draw(Matrix4x4.identity);Check(.5f,.75f,null,"camera-inside");
                camera.orthographic=true;camera.transform.position=new Vector3(.5f,.5f,-2);
                opaque=new Material(Shader.Find("Universal Render Pipeline/Unlit"));opaque.SetColor("_BaseColor",Color.red);
                occluder=GameObject.CreatePrimitive(PrimitiveType.Cube);occluder.name="Known opaque half-volume occluder";occluder.layer=29;occluder.transform.position=new Vector3(.5f,.5f,.5005f);occluder.transform.localScale=new Vector3(2,2,.001f);occluder.GetComponent<Renderer>().sharedMaterial=opaque;
                Draw(Matrix4x4.identity);Check(.5f,.5f,Color.red,"opaque-depth-termination");
                var adaptiveObject=new GameObject("Adaptive volume oracle");var adaptive=adaptiveObject.AddComponent<VolumeRenderer>();adaptive.RenderCamera=camera;if(!VolumeRenderer.Active.Contains(adaptive))VolumeRenderer.Active.Add(adaptive);typeof(VolumeRenderer).GetProperty("ResolutionScale").GetSetMethod(true).Invoke(adaptive,new object[]{.5f});
                try{VolumeRenderer.Bind(bindings,current,Matrix4x4.identity,1,false);bindings.SetFloat("_VolumeRenderResolution",.5f);adaptive.LowResolutionDraws.Add(new VolumeRenderer.LowDraw{Mesh=cube,Material=material,Properties=bindings,Camera=camera,Layer=29});camera.Render();AsyncGPUReadback.WaitAllRequests();var prior=RenderTexture.active;RenderTexture.active=target;capture.ReadPixels(new Rect(0,0,128,128),0,0);capture.Apply();RenderTexture.active=prior;Debug.Log("ADAPTIVE_TRACE added="+AdaptiveVolumeFeature.Added+" recorded="+AdaptiveVolumeFeature.Recorded+" composite="+AdaptiveVolumeFeature.Composited+" drawn="+AdaptiveVolumeFeature.Drawn+" active="+VolumeRenderer.Active.Count+" compatibility="+GraphicsSettings.GetRenderPipelineSettings<UnityEngine.Rendering.Universal.RenderGraphSettings>().enableRenderCompatibilityMode);Check(.5f,.5f,Color.red,"adaptive-depth-composite");Debug.Log("RERUN_XR_ADAPTIVE_VOLUME_PASS reduced target, scalar retention, opaque depth composite");
                    for(int frame=0;frame<80;frame++){
                        int before=AdaptiveVolumeFeature.Drawn;camera.Render();
                        Require(AdaptiveVolumeFeature.Drawn-before==1,"Pooled volume pass accumulated draws at repeated render "+frame+": "+(AdaptiveVolumeFeature.Drawn-before));
                    }
                    Debug.Log("RERUN_XR_VOLUME_BOUNDED_PASS_DATA_PASS renders=80 draws_per_render=1");
                    VolumeRenderer.BindHeightClip(bindings,Matrix4x4.identity,1f/3);camera.Render();AsyncGPUReadback.WaitAllRequests();var oldTarget=RenderTexture.active;RenderTexture.active=target;capture.ReadPixels(new Rect(0,0,128,128),0,0);capture.Apply();RenderTexture.active=oldTarget;
                    Require(capture.GetPixel(64,90).g<.001f&&capture.GetPixel(64,90).r>.99f,"Adaptive volume did not clip its upper portion");
                    Require(capture.GetPixel(64,30).g>.01f,"Adaptive volume lost its retained bottom portion");
                    occluder.SetActive(false);VolumeRenderer.BindHeightClip(bindings,Matrix4x4.identity,1);
                    var reducedCircle=new WorkspaceCircleClipSnapshot(new Vector3(.5f,0,.5f),Vector3.up,.25f,true,3);WorkspaceCircleClipBinding.Bind(bindings,reducedCircle);adaptive.LowResolutionDraws[0].Clip=reducedCircle;adaptive.LowResolutionDraws[0].WorldFromVolume=Matrix4x4.identity;
                    ReadAdaptive();Check(.5f,.5f,null,"reduced circle ray/composite coverage");
                    for(int y=32;y<96;y++)for(int x=0;x<128;x++){float worldX=.5f+(x+.5f-64)*1.2f/128;if(Mathf.Abs(worldX-.5f)>.25001f)Require(capture.GetPixel(x,y).g<.001f,"reduced volume upsample leaked beyond the circle");}
                    WorkspaceCircleClipBinding.Bind(bindings,WorkspaceCircleClipSnapshot.Disabled);adaptive.LowResolutionDraws[0].Clip=WorkspaceCircleClipSnapshot.Disabled;
                    Debug.Log("RERUN_XR_VOLUME_CIRCLE_PASS native/reduced intervals, reflection, tilted axis, vertical extent and full-resolution boundary coverage");
                    // Real opaque recording-panel geometry must terminate rays at its
                    // spatial depth in both native and reduced volume targets.
                    occluder.SetActive(false);VolumeRenderer.BindHeightClip(bindings,Matrix4x4.identity,1);
                    var ui=new GameObject("MRI spatial panel oracle",typeof(RectTransform),typeof(Canvas));var workspaceNode=new GameObject("MRI panel workspace",typeof(MotionSystem));var theme=ScriptableObject.CreateInstance<RerunTheme>();
                    try{
                        var chrome=ui.AddComponent<RerunPanelChrome>();chrome.Initialize(theme,PanelIcon.Image,"",new Vector2(1000,1000));
                        var surface=(RoundedPanelGraphic)typeof(RerunPanelChrome).GetProperty("DepthSurface",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(chrome);
                        foreach(Transform child in ui.transform)child.gameObject.SetActive(child==surface.transform);
                        surface.color=Color.red;surface.Radius=150;
                        ui.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;ui.transform.localScale=Vector3.one*.0008f;
                        var workspace=workspaceNode.GetComponent<MotionSystem>();workspace.theme=theme;workspace.ConfigureChoreography(MotionRole.Panel);workspace.SetReducedMotion(true);workspace.requested=true;for(int frame=0;frame<150;frame++)workspace.EvaluateAt(Time.realtimeSinceStartupAsDouble+frame*.02);var anchor=ui.AddComponent<PanelGrabAnchor>();typeof(PanelGrabAnchor).GetMethod("Configure",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).Invoke(anchor,new object[]{workspace,workspace});
                        foreach(var node in ui.GetComponentsInChildren<Transform>(true))node.gameObject.layer=29;
                        PanelWindowController.PresentCanvas(ui.GetComponent<Canvas>(),workspace);
                        foreach(float scale in new[]{1f,.5f})foreach(float z in new[]{-.1f,.5f,1.1f}){
                            typeof(VolumeRenderer).GetProperty("ResolutionScale").GetSetMethod(true).Invoke(adaptive,new object[]{scale});
                            ui.transform.position=new Vector3(.5f,.5f,z);Canvas.ForceUpdateCanvases();
                            AdaptiveVolumeFeature.DiagnosticSkipRaymarch=true;ReadAdaptive();AdaptiveVolumeFeature.DiagnosticSkipRaymarch=false;
                            var baseline=capture.GetPixel(64,64);Require(baseline.r>.99f&&baseline.g<.001f,"Recording panel fixture is not visible before volume: "+baseline+" canvas="+ui.GetComponent<Canvas>().enabled+" driver="+workspace.Visibility);
                            ReadAdaptive();
                            if(z<0){var pixel=capture.GetPixel(64,64);Require(pixel.r>.99f&&pixel.g<.001f,"MRI covered a front recording panel at resolution "+scale+" actual="+pixel+" baseline="+baseline);}
                            else Check(.5f,z<1?.5f:1f,Color.red,"spatial-ui-depth-"+scale+"-"+z);
                            Require(capture.GetPixel(24,24).g>.01f,"Transparent rounded panel corner blocked MRI");
                        }
                        // Overlay affordances remain readable even when placed behind MRI.
                        MenuOverlay.Apply(ui.transform);ui.transform.position=new Vector3(.5f,.5f,1.1f);Canvas.ForceUpdateCanvases();ReadAdaptive();
                        Require(capture.GetPixel(64,64).r>.99f&&capture.GetPixel(64,64).g<.001f,"MRI covered overlay menu affordance");
                        // Exercise an actual recording close control outside its body.
                        var window=ui.GetComponent<PanelWindowController>();var fields=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
                        typeof(PanelWindowController).GetMethod("OnDisable",fields).Invoke(window,null); // Manual camera fixture owns placement; do not run the production follow callback.
                        var widgets=(GameObject)typeof(PanelWindowController).GetField("widgets",fields).GetValue(window);var close=(RoundedPanelGraphic)typeof(PanelWindowController).GetField("close",fields).GetValue(window);
                        widgets.SetActive(true);widgets.GetComponent<Canvas>().enabled=true;widgets.GetComponent<CanvasGroup>().alpha=1;
                        foreach(Transform child in widgets.transform)child.gameObject.SetActive(child==close.transform);
                        foreach(Transform child in close.transform)child.gameObject.SetActive(false);
                        close.rectTransform.anchoredPosition=Vector2.zero;close.rectTransform.sizeDelta=new Vector2(200,100);close.color=Color.blue;
                        foreach(var node in widgets.GetComponentsInChildren<Transform>(true))node.gameObject.layer=29;
                        widgets.transform.localScale=Vector3.one*.001f;ui.transform.position=new Vector3(-2,.5f,1.1f);
                        foreach(float scale in new[]{1f,.5f})foreach(float z in new[]{-.1f,1.1f}){
                            typeof(VolumeRenderer).GetProperty("ResolutionScale").GetSetMethod(true).Invoke(adaptive,new object[]{scale});widgets.transform.position=new Vector3(.5f,.5f,z);Canvas.ForceUpdateCanvases();
                            AdaptiveVolumeFeature.DiagnosticSkipRaymarch=true;ReadAdaptive();AdaptiveVolumeFeature.DiagnosticSkipRaymarch=false;var baseline=capture.GetPixel(64,64);Require(baseline.b>.99f&&baseline.r<.001f,"Actual recording control fixture did not render outside its body");
                            ReadAdaptive();if(z<0){var pixel=capture.GetPixel(64,64);Require(pixel.b>.99f&&pixel.r<.001f,"MRI covered a front recording close control");}else Check(.5f,1,Color.blue,"MRI in front of recording close control at "+scale);
                        }
                        Debug.Log("RERUN_XR_VOLUME_UI_DEPTH_PASS native/reduced, front/intersecting/behind recording panels, rounded corners, menu overlay and spatial window controls");
                    }finally{UnityEngine.Object.DestroyImmediate(ui);UnityEngine.Object.DestroyImmediate(workspaceNode);UnityEngine.Object.DestroyImmediate(theme);}
                    void ReadAdaptive(){camera.Render();AsyncGPUReadback.WaitAllRequests();var previous=RenderTexture.active;RenderTexture.active=target;capture.ReadPixels(new Rect(0,0,128,128),0,0);capture.Apply();RenderTexture.active=previous;var builds=Environment.GetEnvironmentVariable("RERUN_XR_BUILDS");if(!string.IsNullOrEmpty(builds)){var output=Environment.GetEnvironmentVariable("RERUN_XR_VOLUME_VERIFY_OUTPUT")??Path.Combine(builds,"ui-audit");Directory.CreateDirectory(output);File.WriteAllBytes(Path.Combine(output,"mri-ui-depth-fixture.png"),capture.EncodeToPNG());}}
                }finally{VolumeRenderer.Active.Remove(adaptive);UnityEngine.Object.DestroyImmediate(adaptiveObject);}
                VerifyEpochs(residency,material);
                var cached=residency.Get(655)??throw new InvalidOperationException("Completed epoch cache missing");var beforeUploads=residency.CompletedUploads;
                residency.BudgetBytes=residency.StagingBytes+resource.Bytes*2;residency.Retain(Array.Empty<ulong>());
                Require(residency.ResidentBytes+residency.StagingBytes<=residency.BudgetBytes&&residency.ResourceCount<=2,"Unrequired LRU textures did not evict under actual storage budget");Require(ReferenceEquals(cached,residency.Get(655))&&residency.CompletedUploads==beforeUploads,"Cached immutable source was duplicated/evicted ahead of older textures");
                var retained=residency.ResidentBytes;Require(retained>0&&retained+residency.StagingBytes<=residency.BudgetBytes,"GPU aggregate residency exceeds admission");
                residency.Clear();Require(residency.ResourceCount==0&&residency.ResidentBytes==0,"Eviction failed to dispose GPU texture");residency.Dispose();Require(residency.StagingBytes==0,"Disposed upload staging still counted live");
                Debug.Log($"RERUN_XR_VOLUME_PRODUCTION_GPU_PASS actual_upload_bytes={residency.TotalUploadBytes} values4104 palettes12 variants=regular,reflection,camera-inside,opaque-depth snapshot_epoch_lifetimes=true");
            }
            finally
            {
                VolumeDepthRequirement.Release(residency);residency.Dispose();camera.targetTexture=null;target.Release();
                foreach(var item in new UnityEngine.Object?[]{cameraRoot,target,capture,material,cube,occluder,opaque})if(item!=null)UnityEngine.Object.DestroyImmediate(item);
                Require(VolumeDepthRequirement.CameraCount==priorDepthLeases,"Depth input lease was not restored");
            }
            void Draw(Matrix4x4 matrix)
            {
                if(fastTransfer&&current.Tile.Colormap<10)material.EnableKeyword("VOLUME_FAST_TRANSFER");else material.DisableKeyword("VOLUME_FAST_TRANSFER");
                VolumeRenderer.Bind(bindings,current,matrix,currentOpacity,currentManipulating);VolumeRenderer.BindHeightClip(bindings,matrix,currentHeight);WorkspaceCircleClipBinding.Bind(bindings,currentCircle);
                var render=new RenderParams(material){camera=camera,layer=29,matProps=bindings,worldBounds=new Bounds(Vector3.one*.5f,Vector3.one*2),shadowCastingMode=ShadowCastingMode.Off,receiveShadows=false};Graphics.RenderMesh(render,cube,0,Matrix4x4.identity);camera.Render();
                var previous=RenderTexture.active;try{RenderTexture.active=target;capture.ReadPixels(new Rect(0,0,128,128),0,0);capture.Apply();}finally{RenderTexture.active=previous;}
            }
            void Check(float scalar,float distance,Color? background,string name)
            {
                var alpha=(1-Mathf.Exp(-2*scalar*distance))*currentOpacity;var expected=Color.gray.linear*alpha+(background??Color.black)*(1-alpha);var actual=capture.GetPixel(64,64);
                Require(Mathf.Abs(actual.r-expected.r)<.012f&&Mathf.Abs(actual.g-expected.g)<.012f&&Mathf.Abs(actual.b-expected.b)<.012f,$"{name}: expected{expected} actual{actual}");
            }
        }
        static void VerifyEpochs(VolumeResidency residency,Material material)
        {
            var root=new GameObject("Volume immutable epoch regression");var renderer=root.AddComponent<VolumeRenderer>();renderer.material=material;renderer.Initialize(residency);
            var frames=new Dictionary<ulong,byte[]>();
            try
            {
                renderer.SetScene(new[]{Scene(651,0)},1);renderer.Apply(_=>null,0,1000);Require(renderer.Visible.Count==1&&renderer.Visible[0].Blob==651,"Existing completed epoch failed reuse");
                renderer.Playing=true;renderer.SetScene(new[]{Scene(653,10)},2);renderer.Apply(_=>null,4096,1000);
                Require(renderer.Visible[0].Blob==651&&Contains(renderer.RequiredBlobIds,653),"Missing-byte pending epoch was not pinned before arrival");
                frames[653]=Frame(false,653,0x3a00);renderer.Apply(id=>frames.TryGetValue(id,out var data)?data:null,4096,1000);Require(renderer.Visible[0].Blob==651,"Partial next texture replaced last complete epoch");
                renderer.SetScene(new[]{Scene(654,20)},3);renderer.Apply(id=>frames.TryGetValue(id,out var data)?data:null,4096,1000);
                Require(renderer.Visible[0].Blob==653&&renderer.Visible[0].Parameters.world_from_volume[12]==10,"Completed pinned sample used newer sample calibration");
                Require(Contains(renderer.RequiredBlobIds,654),"Latest pending epoch did not advance after prior completion");
                frames[654]=Frame(false,654,0x3c00);renderer.Apply(id=>frames.TryGetValue(id,out var data)?data:null,4096,1000);Require(renderer.Visible[0].Blob==653,"Second partial epoch leaked into presentation");renderer.Apply(id=>frames.TryGetValue(id,out var data)?data:null,4096,1000);Require(renderer.Visible[0].Blob==654&&renderer.Visible[0].Parameters.world_from_volume[12]==20,"Newest complete epoch did not replace prior snapshot");
                renderer.Playing=false;renderer.SetScene(new[]{Scene(652,30,true)},4);Require(renderer.Visible.Count==0,"Paused seek showed obsolete epoch");renderer.Apply(_=>null,0,1000);Require(renderer.Visible[0].Blob==652&&renderer.Visible[0].Parameters.world_from_volume[12]==30,"Cached paused seek failed exact identity/calibration");
                renderer.Playing=true;renderer.SetScene(new[]{Scene(655,40)},5);renderer.Apply(_=>null,4096,1000);renderer.CancelUnavailable(655);renderer.Apply(_=>null,4096,1000);
                Require(renderer.Visible[0].Blob==652&&!Contains(renderer.RequiredBlobIds,655)&&!renderer.Loading,"Terminal missing candidate resurrected or froze streaming");
                renderer.Playing=false;renderer.SetScene(new[]{Scene(655,40)},6);frames[655]=Frame(false,655,0x3400);renderer.Apply(id=>frames.TryGetValue(id,out var data)?data:null,4096,1000);Require(renderer.Visible.Count==0,"Paused retry showed stale source");renderer.Apply(id=>frames.TryGetValue(id,out var data)?data:null,4096,1000);Require(renderer.Visible[0].Blob==655,"New explicit seek did not retry a previously unavailable epoch");
                renderer.ResetScene();Require(renderer.Visible.Count==0&&!renderer.Loading,"Reset retained visible/pending work");
            }
            finally{UnityEngine.Object.DestroyImmediate(root);}
        }
        static float[] ReadScalars(AsyncGPUReadbackRequest request)
        {
            var count=0;for(var layer=0;layer<request.layerCount;layer++)count+=request.GetData<float>(layer).Length;
            var values=new float[count];var offset=0;
            for(var layer=0;layer<request.layerCount;layer++){var source=request.GetData<float>(layer);for(var i=0;i<source.Length;i++)values[offset++]=source[i];}
            return values;
        }
        static bool Contains(IEnumerable<ulong> source,ulong wanted){foreach(var value in source)if(value==wanted)return true;return false;}
        static SceneEntity Scene(ulong id,int x,bool mixed=false)
        {
            var matrix=new JArray(1,0,0,0,0,1,0,0,0,0,1,0,x,0,0,1);var side=mixed?2:16;
            return new SceneEntity{kind="volume",entity_idx=1,view_id=0,blob_ids=new[]{id},Parameters=new JObject{["world_from_volume"]=matrix,["source_dimensions"]=new JArray(side,side,side),["source_voxels"]=side*side*side,["source_sample_time"]=x,["sample_time"]=x}};
        }
        static byte[] Frame(bool mixed=false,ulong id=651,ushort bits=0x3800,byte palette=1,float density=2,bool legacy=false,int depth=16)
        {
            using(var stream=new MemoryStream())using(var writer=new BinaryWriter(stream))
            {
                writer.Write(new byte[]{86,79,76,77});writer.Write((ushort)(legacy?0:1));writer.Write((ushort)0);writer.Write(mixed?652UL:id);writer.Write(1u);writer.Write((uint)(36+(mixed?8:16*16*depth)*2));
                for(var axis=0;axis<3;axis++)writer.Write((ushort)(mixed?2:axis==2?depth:16));writer.Write((byte)(legacy?1:2));writer.Write(palette);
                for(var i=0;i<3;i++)writer.Write(1f/(mixed?2:i==2?depth:16));writer.Write(0f);writer.Write(legacy?5000f:1f);writer.Write(1f);writer.Write(density);if(mixed){foreach(var value in new ushort[]{0,0x3800,0xbc00,0x4000,0x7c00,0xfc00,0x7e01,0x8000})writer.Write(value);}else{for(var i=0;i<16*16*depth;i++)writer.Write(bits);}return stream.ToArray();
            }
        }
        static Mesh Cube(){var mesh=new Mesh();var v=new Vector3[8];for(var i=0;i<8;i++)v[i]=new Vector3(i&1,(i>>1)&1,(i>>2)&1);mesh.vertices=v;mesh.triangles=new[]{0,2,1,1,2,3,4,5,6,5,7,6,0,1,4,1,5,4,2,6,3,3,6,7,0,4,2,2,4,6,1,3,5,3,7,5};mesh.RecalculateBounds();return mesh;}
        static void Require(bool condition,string message){if(!condition)throw new InvalidOperationException("Volume production GPU: "+message);}
    }
}
#endif
