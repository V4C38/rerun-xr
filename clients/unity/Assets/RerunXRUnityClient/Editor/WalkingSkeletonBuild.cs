using System.Collections.Generic;
using System;
using System.IO;
using System.Linq;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    public static class WalkingSkeletonBuild
    {
        public const string ScenePath = "Assets/RerunXRUnityClient/Replay.unity";
        const string Root = "Assets/RerunXRUnityClient/";
        [MenuItem("Rerun XR/M1/Configure replay")]
        public static void Configure()
        {
            PrepareDecoderPlugins();
            PrepareZstdNotices();
            RerunXR.Presentation.Editor.PresentationAssetImporter.Prepare();
            var labelFontPath=RerunXR.Presentation.Editor.LabelFontAssets.Ensure();
            RerunXR.Presentation.Editor.RecordedPanelFontAssets.Ensure();
            PlatformProbeBuild.Configure();
            PlayerSettings.allowUnsafeCode = true;
            var camera = Camera.main;
            camera.fieldOfView = 90;
            UnityEngine.Object.DestroyImmediate(GameObject.Find("Stereo reference cube"));
            UnityEngine.Object.DestroyImmediate(GameObject.Find("Platform measurements"));
            var theme = AssetDatabase.LoadAssetAtPath<RerunTheme>(Root + "Settings/RerunTheme.asset");
            if (theme == null) { theme = ScriptableObject.CreateInstance<RerunTheme>(); AssetDatabase.CreateAsset(theme, Root + "Settings/RerunTheme.asset"); }
            var material = AssetDatabase.LoadAssetAtPath<Material>(Root + "Settings/Points.mat");
            if (material == null) { material = new Material(Shader.Find("RerunXR/Points")); AssetDatabase.CreateAsset(material, Root + "Settings/Points.mat"); }
            var workspace = new GameObject("WorkspaceRoot"); var motion = workspace.AddComponent<MotionSystem>(); motion.theme = theme;
            var renderer = workspace.AddComponent<PointRenderer>(); renderer.view = camera; renderer.motion = motion; renderer.material = material;
            renderer.lod = AssetDatabase.LoadAssetAtPath<ComputeShader>(Root + "Shaders/PointLod.compute");
            if (renderer.lod == null) throw new InvalidOperationException("Point LOD compute shader is missing");
            var presenter = new GameObject("RerunXRUnityClient").AddComponent<WorkspacePresenter>();
            presenter.gameObject.AddComponent<WorkspacePassthrough>();
            var selectionMaterial = AssetDatabase.LoadAssetAtPath<Material>(Root + "Settings/Selection.mat");
            if (selectionMaterial == null) { selectionMaterial = new Material(Shader.Find("Sprites/Default")); AssetDatabase.CreateAsset(selectionMaterial, Root + "Settings/Selection.mat"); }
            presenter.selection = presenter.gameObject.AddComponent<SelectionBoundsRenderer>(); presenter.selection.material = selectionMaterial;
            var videoMaterial = AssetDatabase.LoadAssetAtPath<Material>(Root + "Settings/Video.mat");
            if(videoMaterial==null){videoMaterial=new Material(Shader.Find("RerunXR/VideoYuv"));AssetDatabase.CreateAsset(videoMaterial,Root+"Settings/Video.mat");}
            presenter.videos=presenter.gameObject.AddComponent<VideoPanelRenderer>();presenter.videos.material=videoMaterial;
            var instanceMaterial = AssetDatabase.LoadAssetAtPath<Material>(Root + "Settings/Instances.mat");
            if (instanceMaterial == null) { instanceMaterial = new Material(Shader.Find("RerunXR/Instances")); AssetDatabase.CreateAsset(instanceMaterial, Root + "Settings/Instances.mat"); }
            instanceMaterial.enableInstancing = true; EditorUtility.SetDirty(instanceMaterial);
            var graphics = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/GraphicsSettings.asset")[0]);
            var stripping = graphics.FindProperty("m_InstancingStripping");
            var keepAll = Array.FindIndex(stripping.enumNames, name => name.Replace(" ", "").Equals("KeepAll", StringComparison.OrdinalIgnoreCase));
            if(keepAll < 0) throw new InvalidOperationException("Could not retain runtime instancing shader variants");
            stripping.enumValueIndex = keepAll;
            var retainedShaders = graphics.FindProperty("m_AlwaysIncludedShaders");
            var baseShader = Shader.Find("RerunXR/MapBase");
            if (baseShader == null) throw new InvalidOperationException("Map base shader is missing");
            var foundBase = false;
            for (var i = 0; i < retainedShaders.arraySize; i++) foundBase |= retainedShaders.GetArrayElementAtIndex(i).objectReferenceValue == baseShader;
            if (!foundBase) { var index = retainedShaders.arraySize; retainedShaders.InsertArrayElementAtIndex(index); retainedShaders.GetArrayElementAtIndex(index).objectReferenceValue = baseShader; }
            foreach(var name in new[]{"RerunXR/GeoFeatures","RerunXR/RecordedViewGrid","RerunXR/RecordedViewBackground"}){var shader=Shader.Find(name);if(shader==null)throw new InvalidOperationException("Recorded view shader missing: "+name);var found=false;for(var i=0;i<retainedShaders.arraySize;i++)found|=retainedShaders.GetArrayElementAtIndex(i).objectReferenceValue==shader;if(!found){var at=retainedShaders.arraySize;retainedShaders.InsertArrayElementAtIndex(at);retainedShaders.GetArrayElementAtIndex(at).objectReferenceValue=shader;}}
            graphics.ApplyModifiedPropertiesWithoutUndo();
            var instanceRenderer = workspace.AddComponent<InstanceRenderer>(); instanceRenderer.material = instanceMaterial; instanceRenderer.points = renderer; instanceRenderer.motion = motion; presenter.instances = instanceRenderer;
            var lineMaterial = AssetDatabase.LoadAssetAtPath<Material>(Root + "Settings/Lines.mat");
            if (lineMaterial == null) { lineMaterial = new Material(Shader.Find("RerunXR/Lines")); AssetDatabase.CreateAsset(lineMaterial, Root + "Settings/Lines.mat"); }
            var lines = workspace.AddComponent<RoboticsLineRenderer>(); lines.points = renderer; lines.motion = motion; lines.material = lineMaterial;
            presenter.lines = lines;
            var meshMaterial = AssetDatabase.LoadAssetAtPath<Material>(Root + "Settings/Meshes.mat");
            if (meshMaterial == null) { meshMaterial = new Material(Shader.Find("RerunXR/Meshes")); AssetDatabase.CreateAsset(meshMaterial, Root + "Settings/Meshes.mat"); }
            var meshes = workspace.AddComponent<RoboticsMeshRenderer>(); meshes.points = renderer; meshes.motion = motion; meshes.material = meshMaterial;
            presenter.meshes = meshes;
            var voxelMaterial=AssetDatabase.LoadAssetAtPath<Material>(Root+"Settings/Voxels.mat");
            if(voxelMaterial==null){voxelMaterial=new Material(Shader.Find("RerunXR/Voxels"));AssetDatabase.CreateAsset(voxelMaterial,Root+"Settings/Voxels.mat");}
            var voxels=workspace.AddComponent<VoxelBrickRenderer>();voxels.material=voxelMaterial;voxels.points=renderer;voxels.motion=motion;presenter.voxels=voxels;
            var gridMaterial=AssetDatabase.LoadAssetAtPath<Material>(Root+"Settings/GridMap.mat");
            if(gridMaterial==null){gridMaterial=new Material(Shader.Find("RerunXR/GridMap"));AssetDatabase.CreateAsset(gridMaterial,Root+"Settings/GridMap.mat");}
            var grids=workspace.AddComponent<GridMapSurfaceRenderer>();grids.material=gridMaterial;grids.points=renderer;grids.motion=motion;presenter.grids=grids;
            var labels=workspace.AddComponent<LabelPresenter>();labels.points=renderer;labels.motion=motion;labels.theme=theme;labels.view=camera;labels.font=AssetDatabase.LoadAssetAtPath<TMPro.TMP_FontAsset>(labelFontPath);presenter.labels=labels;
            var depthMaterial = AssetDatabase.LoadAssetAtPath<Material>(Root + "Settings/Depth.mat");
            if (depthMaterial == null) { depthMaterial = new Material(Shader.Find("RerunXR/Depth")); AssetDatabase.CreateAsset(depthMaterial, Root + "Settings/Depth.mat"); }
            var depths = workspace.AddComponent<DepthCloudRenderer>(); depths.points = renderer; depths.motion = motion; depths.material = depthMaterial;
            presenter.depths = depths;
            var splatMaterial=AssetDatabase.LoadAssetAtPath<Material>(Root+"Settings/Splats.mat");if(splatMaterial==null){splatMaterial=new Material(Shader.Find("RerunXR/Splats"));AssetDatabase.CreateAsset(splatMaterial,Root+"Settings/Splats.mat");}
            var splats=workspace.AddComponent<SplatRenderer>();splats.material=splatMaterial;splats.points=renderer;splats.motion=motion;presenter.splats=splats;presenter.geoFeatureShader=Shader.Find("RerunXR/GeoFeatures");if(presenter.geoFeatureShader==null)throw new InvalidOperationException("Map feature shader is missing");presenter.pickShader=AssetDatabase.LoadAssetAtPath<ComputeShader>(Root+"Shaders/Pick.compute");if(presenter.pickShader==null)throw new InvalidOperationException("Picking GPU shader is missing");presenter.splatSort=AssetDatabase.LoadAssetAtPath<ComputeShader>(Root+"Shaders/SplatSort.compute");if(presenter.splatSort==null)throw new InvalidOperationException("Splat GPU radix shader is missing");splats.sorter=presenter.splatSort;
            var volumeMaterial=AssetDatabase.LoadAssetAtPath<Material>(Root+"Settings/Volume.mat");
            if(volumeMaterial==null){volumeMaterial=new Material(Shader.Find("RerunXR/Volume"));AssetDatabase.CreateAsset(volumeMaterial,Root+"Settings/Volume.mat");}
            var volumes=workspace.AddComponent<VolumeRenderer>();volumes.points=renderer;volumes.motion=motion;volumes.material=volumeMaterial;presenter.volumes=volumes;presenter.volumeUpload=AssetDatabase.LoadAssetAtPath<ComputeShader>(Root+"Shaders/VolumeUpload.compute");
            if(presenter.volumeUpload==null)throw new InvalidOperationException("Volume upload compute shader is missing");
            var tensorMaterial=AssetDatabase.LoadAssetAtPath<Material>(Root+"Settings/TensorPanel.mat");
            if(tensorMaterial==null){tensorMaterial=new Material(Shader.Find("RerunXR/TensorPanel"));AssetDatabase.CreateAsset(tensorMaterial,Root+"Settings/TensorPanel.mat");}
            presenter.tensorMaterial=tensorMaterial;
            var depthPanelMaterial = AssetDatabase.LoadAssetAtPath<Material>(Root + "Settings/DepthPanel.mat");
            if (depthPanelMaterial == null) { depthPanelMaterial = new Material(Shader.Find("RerunXR/DepthPanel")); AssetDatabase.CreateAsset(depthPanelMaterial, Root + "Settings/DepthPanel.mat"); }
            var depthPanels = presenter.gameObject.AddComponent<DepthPanelRenderer>(); depthPanels.points = renderer; depthPanels.motion = motion; depthPanels.theme = theme; depthPanels.material = depthPanelMaterial; presenter.depthPanels = depthPanels;
            var planeMaterial = AssetDatabase.LoadAssetAtPath<Material>(Root + "Settings/ImagePlane.mat");
            if (planeMaterial == null) { planeMaterial = new Material(Shader.Find("RerunXR/ImagePlane")); AssetDatabase.CreateAsset(planeMaterial, Root + "Settings/ImagePlane.mat"); }
            var filteredImageMaterial=AssetDatabase.LoadAssetAtPath<Material>(Root+"Settings/ImagePanel.mat");
            if(filteredImageMaterial==null){filteredImageMaterial=new Material(Shader.Find("RerunXR/ImagePanel"));AssetDatabase.CreateAsset(filteredImageMaterial,Root+"Settings/ImagePanel.mat");}
            var images = presenter.gameObject.AddComponent<ImagePanelRenderer>(); images.filteredMaterial=filteredImageMaterial; images.motion = motion; images.theme = theme; images.points = renderer; images.material = planeMaterial; presenter.images = images;
            presenter.view = camera; presenter.points = renderer; presenter.motion = motion; presenter.theme = theme;
            var input = presenter.gameObject.AddComponent<WorkspaceManipulator>(); input.presenter = presenter; input.motion = motion; input.view = camera;
            PlayerSettings.productName = "Rerun XR";
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, "com.rerunxr.client");
            PlayerSettings.insecureHttpOption = InsecureHttpOption.DevelopmentOnly;
            EditorSceneManager.SaveScene(EditorSceneManager.GetActiveScene(), ScenePath);
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
            AssetDatabase.SaveAssets();
        }
        static void PrepareZstdNotices()
        {
            const string source = "Assets/Plugins/RerunXR/Zstd/";
            const string target = "Assets/StreamingAssets/rerun-codec-notices/";
            Directory.CreateDirectory(target);
            foreach (var name in new[] { "Unsafe-LICENSE-MIT.txt", "ZstdSharp-LICENSE-MIT.txt", "zstd-LICENSE-BSD.txt", "PROVENANCE.json" })
            {
                var bytes = File.ReadAllBytes(source + name);
                if (!File.Exists(target + name) || !File.ReadAllBytes(target + name).SequenceEqual(bytes))
                    File.WriteAllBytes(target + name, bytes);
            }
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        }
        public static void PrepareDecoderPlugins()
        {
            foreach (var path in new[] { "Assets/Plugins/macOS/librerun_image_decoder.dylib", "Assets/Plugins/Android/arm64-v8a/librerun_image_decoder.so" })
            {
                if (!File.Exists(path)) throw new InvalidOperationException("Native image decoder missing. Run scripts/dev run -- python3 scripts/build-image-decoder.py");
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                var plugin = (PluginImporter)AssetImporter.GetAtPath(path);
                bool android = path.EndsWith(".so", StringComparison.Ordinal);
                plugin.SetCompatibleWithAnyPlatform(false);
                plugin.SetCompatibleWithEditor(!android);
                plugin.SetCompatibleWithPlatform(BuildTarget.Android, android);
                if (android) plugin.SetPlatformData(BuildTarget.Android, "CPU", "ARM64");
                else { plugin.SetEditorData("OS", "OSX"); plugin.SetEditorData("CPU", "ARM64"); }
                plugin.SaveAndReimport();
            }
        }
        [MenuItem("Rerun XR/M1/Build Android replay")]
        public static void Android() { Build("m1"); }
        [MenuItem("Rerun XR/M2/Build Android robotics replay")]
        public static void RoboticsAndroid() { Build("m2"); }
        [MenuItem("Rerun XR/M1/Build Android timeline controls")]
        public static void InteractionAndroid() { Build("interaction"); }
        [MenuItem("Rerun XR/M2/Build Android mesh replay")]
        public static void MeshAndroid() { Build("meshes"); }
        [MenuItem("Rerun XR/M2/Build Android depth replay")]
        public static void DepthAndroid() { Build("depth"); }
        [MenuItem("Rerun XR/M2/Build Android image replay")]
        public static void ImageAndroid() { Build("images"); }
        [MenuItem("Rerun XR/M2/Build Android encoded image replay")]
        public static void EncodedImageAndroid() { Build("encoded-images"); }
        [MenuItem("Rerun XR/M2/Build Android camera image replay")]
        public static void CameraImageAndroid() { Build("camera-images"); }
        [MenuItem("Rerun XR/M2/Build Android RGB-D replay")]
        public static void RgbdAndroid() { Build("rgbd"); }
        public static void GridsAndroid() { Build("grids"); }
        public static void VideoAndroid() { Build("video"); }
        public static void Go2Android() { Build("go2"); }
        public static void PresentationAndroid() { Build("m3"); }
        public static void GraphsAndroid(){Build("graph");}
        public static void SplatsAndroid(){Build("splats");}
        public static void PickingAndroid(){Build("picking");}
        public static void TablesAndroid(){Build("table");}
        public static void PagingAndroid(){Build("paging");}
        public static void ConnectivityAndroid(){Build("connectivity");}
        public static void PlacementAndroid(){Build("placement");}
        public static void CategoricalAndroid(){Build("categorical");}
        public static void GeoAndroid(){Build("geo");}
        public static void AudioAndroid(){Build("audio");}
        public static void VolumesAndroid() { Build("volumes"); }
        public static void TensorsAndroid() { Build("tensors"); }
        public static void PanelsAndroid() { Build("panels"); }
        public static void LoadAndroid() { Build("m4-load"); }
        static void Build(string milestone)
        {
            Configure();
            var root = Environment.GetEnvironmentVariable("RERUN_XR_BUILD_OUTPUT") ?? Environment.GetEnvironmentVariable("RERUN_XR_BUILDS");
            if (string.IsNullOrEmpty(root)) throw new InvalidOperationException("Run through scripts/dev build unity");
            var oldCompiler = PlayerSettings.GetIl2CppCompilerConfiguration(NamedBuildTarget.Android);
            var oldKey = PlayerSettings.Android.keystoreName; var oldAlias = PlayerSettings.Android.keyaliasName;
            var oldKeyPass = PlayerSettings.Android.keystorePass; var oldAliasPass = PlayerSettings.Android.keyaliasPass;
            try
            {
                PlayerSettings.Android.keystoreName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".android/debug.keystore");
                PlayerSettings.Android.keystorePass = "android"; PlayerSettings.Android.keyaliasName = "androiddebugkey"; PlayerSettings.Android.keyaliasPass = "android";
                // Optimize generated native code while retaining Development player semantics
                // (including Debug.isDebugBuild and local preview-package admission).
                PlayerSettings.SetIl2CppCompilerConfiguration(NamedBuildTarget.Android, Il2CppCompilerConfiguration.Release);
                Debug.Log("RERUN_XR_ANDROID_BUILD development=true il2cpp_compiler=Release");
                PlatformProbeBuild.Validate();
                EditorSceneManager.OpenScene(ScenePath);
                Directory.CreateDirectory(Path.Combine(root, milestone));
                using var privateAssistant=PrivateAssistantBuildCredentials.InjectForAndroidBuild();
                var result = BuildPipeline.BuildPlayer(new[] { ScenePath }, Path.Combine(root, milestone, "rerun-xr-replay.apk"), BuildTarget.Android, BuildOptions.Development | BuildOptions.CleanBuildCache | ((milestone=="volumes"||milestone=="splats"||milestone=="tensors"||milestone=="graph"||milestone=="picking"||milestone=="table"||milestone=="paging"||milestone=="connectivity"||milestone=="placement"||milestone=="categorical"||milestone=="geo"||milestone=="audio")?BuildOptions.DetailedBuildReport:BuildOptions.None));
                if (result.summary.result != BuildResult.Succeeded) throw new InvalidOperationException("Replay Android build failed");
                privateAssistant.VerifyPacked(result);
                if(milestone=="geo"||milestone=="audio"){var packed=result.packedAssets.SelectMany(entry=>entry.contents).Select(entry=>entry.sourceAssetPath).ToHashSet(StringComparer.Ordinal);var path=Root+"Shaders/GeoFeatures.shader";if(!packed.Contains(path))throw new InvalidOperationException("Geo shader missing from packed build");Debug.Log("RERUN_XR_GEO_PACKED "+path);}
                if(milestone=="picking"||milestone=="table"||milestone=="paging"||milestone=="connectivity"||milestone=="placement"||milestone=="categorical"||milestone=="geo"||milestone=="audio"){var packed=result.packedAssets.SelectMany(entry=>entry.contents).Select(entry=>entry.sourceAssetPath).ToHashSet(StringComparer.Ordinal);if(!packed.Contains(Root+"Shaders/Pick.compute"))throw new InvalidOperationException("Pick compute missing from packed build");Debug.Log("RERUN_XR_PICK_PACKED "+Root+"Shaders/Pick.compute");}
                if(milestone=="splats"||milestone=="graph"||milestone=="picking"||milestone=="table"||milestone=="paging"||milestone=="connectivity"||milestone=="placement"||milestone=="categorical"||milestone=="geo"||milestone=="audio"){var packed=result.packedAssets.SelectMany(entry=>entry.contents).Select(entry=>entry.sourceAssetPath).ToHashSet(StringComparer.Ordinal);foreach(var path in new[]{Root+"Shaders/Splats.shader",Root+"Shaders/SplatSort.compute"}){if(!packed.Contains(path))throw new InvalidOperationException("Splat asset missing from packed build: "+path);Debug.Log("RERUN_XR_SPLAT_PACKED "+path);}}
                if(milestone=="volumes"||milestone=="tensors"||milestone=="splats"||milestone=="graph"||milestone=="picking"||milestone=="table"||milestone=="paging"||milestone=="connectivity"||milestone=="placement"||milestone=="categorical"||milestone=="geo"||milestone=="audio"){
                    var packed=result.packedAssets.SelectMany(entry=>entry.contents).Select(entry=>entry.sourceAssetPath).ToHashSet(StringComparer.Ordinal);
                    var assets=new List<string>{Root+"Shaders/Volume.shader",Root+"Shaders/VolumeUpload.compute"};
                    if(milestone!="volumes")assets.AddRange(new[]{Root+"Shaders/TensorPanel.shader",Root+"Shaders/RecordedViewBackground.shader",Root+"Shaders/RecordedViewGrid.shader"});
                    foreach(var path in assets){if(!packed.Contains(path))throw new InvalidOperationException("Rendering asset missing from actual packed build report: "+path);Debug.Log("RERUN_XR_"+(milestone=="volumes"?"VOLUME":"TENSOR")+"_PACKED "+path);}
                }
            }
            finally
            {
                PlayerSettings.SetIl2CppCompilerConfiguration(NamedBuildTarget.Android, oldCompiler);
                PlayerSettings.Android.keystoreName = oldKey; PlayerSettings.Android.keyaliasName = oldAlias;
                PlayerSettings.Android.keystorePass = oldKeyPass; PlayerSettings.Android.keyaliasPass = oldAliasPass; AssetDatabase.SaveAssets();
            }
        }
    }
}
