using System;
using System.IO;
using System.Linq;
using RerunXR.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    [InitializeOnLoad]
    public static class ReplayVerification
    {
        const string Active = "rerunxr.verification.active", Deadline = "rerunxr.verification.deadline";
        static int frames, rgbdWaits;
        static bool imageGolden;
        static ReplayVerification() { EditorApplication.update += Update; }
        public static void Run()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RERUN_XR_TOKEN"))) throw new InvalidOperationException("RERUN_XR_TOKEN is required");
            EditorSceneManager.OpenScene(WalkingSkeletonBuild.ScenePath);
            foreach (var name in new[] { "RerunXR/Points", "RerunXR/Lines", "RerunXR/Meshes", "RerunXR/Depth", "RerunXR/ImagePlane" })
            {
                var shader = Shader.Find(name);
                if (shader == null || ShaderUtil.GetShaderMessages(shader).Any(m => m.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error))
                    throw new InvalidOperationException(name + " has compile errors");
            }
            var axes = WorkspacePresenter.Axes("RFU");
            if (axes.MultiplyVector(new Vector3(1, 2, 3)) != new Vector3(1, 3, 2)) throw new InvalidOperationException("RFU conversion failed");
            VerifyChunkedLineUpload();
            VerifyChunkedMeshUpload();
            DepthVerification.Golden();
            SessionState.SetBool(Active, true); SessionState.SetString(Deadline, DateTime.UtcNow.AddSeconds(120).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
            EditorApplication.isPlaying = true;
        }
        static void Update()
        {
            if (!SessionState.GetBool(Active, false)) return;
            try
            {
                if (DateTime.UtcNow.Ticks > long.Parse(SessionState.GetString(Deadline, "0"), System.Globalization.CultureInfo.InvariantCulture)) throw new TimeoutException("Unity replay verification timed out");
                if (!EditorApplication.isPlaying) return;
                var presenter = UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();
                var formats = Environment.GetEnvironmentVariable("RERUN_XR_VERIFY_DEPTH_FORMATS") == "1";
                var interaction = Environment.GetEnvironmentVariable("RERUN_XR_VERIFY_TIMELINE") == "1";
                if (interaction && (presenter == null || !TimelineInteractionVerification.Advance(presenter))) return;
                if (presenter == null || !presenter.Ready || presenter.points.Residency == null || presenter.points.Residency.Count != 3) return;
                if (formats && !DepthFormatVerification.Advance(presenter)) return;
                var robotics = Environment.GetEnvironmentVariable("RERUN_XR_VERIFY_ROBOTICS") == "1";
                var meshes = Environment.GetEnvironmentVariable("RERUN_XR_VERIFY_MESHES") == "1";
                var images = Environment.GetEnvironmentVariable("RERUN_XR_VERIFY_IMAGES") == "1";
                var encoded = Environment.GetEnvironmentVariable("RERUN_XR_VERIFY_ENCODED_IMAGES") == "1";
                var cameraImages = Environment.GetEnvironmentVariable("RERUN_XR_VERIFY_CAMERA_IMAGES") == "1";
                var rgbd = Environment.GetEnvironmentVariable("RERUN_XR_VERIFY_RGBD") == "1";
                if (images && !imageGolden) {ImageVerification.Golden(); imageGolden=true;}
                if (encoded && !imageGolden) {ImageVerification.EncodedGolden(); imageGolden=true;}
                if (images && !ImageVerification.Ready(presenter)) return;
                if (encoded && !ImageVerification.EncodedReady(presenter)) return;
                if (cameraImages && !ImageVerification.CameraReady(presenter)) return;
                var depth = Environment.GetEnvironmentVariable("RERUN_XR_VERIFY_DEPTH") == "1";
                if (depth && !DepthVerification.Ready(presenter)) return;
                if (rgbd)
                {
                    presenter.depths.ApplyColor(presenter.Session.Scene.Entities, presenter.images);
                    var reason = DepthVerification.RgbBlockedReason(presenter);
                    if (reason != null)
                    {
                        if (reason == "workspace is still loading" && rgbdWaits++ < 60) return;
                        throw new InvalidOperationException("RGB-D registration did not become ready: " + reason);
                    }
                }
                if (robotics && (presenter.lines.Visible.Count != 2 || presenter.lines.Visible.Any(id => presenter.points.Residency.Line(id) == null))) return;
                if (meshes && (presenter.meshes.Visible.Count != 2 || presenter.meshes.Visible.Any(id => presenter.points.Residency.Mesh(id) == null))) return;
                if (presenter.motion.Opacity < .999f || Mathf.Abs(presenter.motion.transform.localScale.x - presenter.motion.targetScale) > .002f) return;
                if (++frames < 30) return;
                if (presenter.Session.Scene.Entities.Count != (encoded ? 7 : robotics || rgbd ? 6 : meshes || depth || images || cameraImages ? 5 : 3)) throw new InvalidOperationException("Unexpected fixture scene");
                var commands = new uint[presenter.points.Residency.Count * 4];
                presenter.points.IndirectArguments.GetData(commands);
                var vertices = commands[0] + commands[4] + commands[8];
                if (vertices == 0 || vertices > (interaction ? 108 : 36)) throw new InvalidOperationException("GPU LOD produced invalid indirect point counts: " + vertices);
                if (robotics)
                {
                    if (presenter.lines.Visible.Sum(id => presenter.points.Residency.Line(id).Tile.Segments) != 14) throw new InvalidOperationException("Unexpected line/box segments");
                    foreach (var id in presenter.lines.Visible)
                    {
                        var resource = presenter.points.Residency.Line(id); var header = new uint[4]; resource.Buffer.GetData(header);
                        if (header[0] != resource.Tile.Strips || header[1] != resource.Tile.Points) throw new InvalidOperationException("GPU LINE upload mismatch");
                    }
                }
                if (meshes)
                {
                    if (presenter.meshes.Visible.Sum(id => presenter.points.Residency.Mesh(id).Tile.Indices) != 9) throw new InvalidOperationException("Unexpected mesh triangle counts");
                    foreach (var id in presenter.meshes.Visible)
                    {
                        var resource = presenter.points.Residency.Mesh(id); var words = new uint[resource.Tile.Header.PayloadLength / 4]; resource.Buffer.GetData(words);
                        var copy = new byte[resource.Tile.Header.PayloadLength]; Buffer.BlockCopy(words, 0, copy, 0, copy.Length);
                        if (!copy.SequenceEqual(resource.Tile.Frame.Skip(24))) throw new InvalidOperationException("GPU MESH upload mismatch");
                    }
                }
                if (images) ImageVerification.Verify(presenter,interaction);
                if (encoded) ImageVerification.EncodedVerify(presenter,interaction);
                if (cameraImages) ImageVerification.CameraVerify(presenter,interaction);
                if (depth) DepthVerification.Verify(presenter, interaction);
                if (rgbd) DepthVerification.RgbVerify(presenter, interaction);
                var path = Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"), formats ? "depth-formats/verification.json" : rgbd ? "rgbd/verification.json" : cameraImages ? "camera-images/verification.json" : encoded ? "encoded-images/verification.json" : images ? "images/verification.json" : depth ? "depth/verification.json" : meshes ? "meshes/verification.json" : interaction ? "interaction/verification.json" : robotics ? "m2/unity-robotics-verification.json" : "m1/unity-replay-verification.json");
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                Capture(presenter, Path.Combine(Path.GetDirectoryName(path), "local-replay.png"), meshes, depth, images, encoded, cameraImages, rgbd);
                var report = meshes ? Newtonsoft.Json.JsonConvert.SerializeObject(new { result = "passed", entities = 5, point_tiles = 3, mesh_blobs = 2, triangles = 3, chunked_upload_exact = true, rendered_vertex_colors = true, timeline_interaction = interaction }) : interaction ? "{\"result\":\"passed\",\"timeline_cycle\":true,\"ray_scrub\":20,\"hidden_subscription\":true,\"scene_cache_and_gpu_arena_retained\":true,\"reopened\":true}" : robotics ? "{\"result\":\"passed\",\"entities\":6,\"point_tiles\":3,\"line_blobs\":2,\"segments\":14,\"unsupported_cards\":1}" : "{\"result\":\"passed\",\"entities\":3,\"resident_tiles\":3,\"axis_conversion\":\"RFU\",\"frames_after_upload\":30}";
                if (depth) report = Newtonsoft.Json.JsonConvert.SerializeObject(new {result="passed",entities=5,depth_pixels=3072,depth_hz=5,frustum_segments=8,gpu_projection_verified=true,shared_point_budget=1000,timeline_interaction=interaction});
                if (images) report = Newtonsoft.Json.JsonConvert.SerializeObject(new {result="passed",entities=5,image_panels=2,gpu_rows_and_alpha_exact=true,chunked_upload=true,orientation_verified=true,timeline_interaction=interaction});
                if (encoded) report = Newtonsoft.Json.JsonConvert.SerializeObject(new {result="passed",entities=7,image_panels=3,png_alpha_exact=true,jpeg_passthrough=true,chunked_upload=true,orientation_verified=true,timeline_interaction=interaction});
                if (cameraImages) report = Newtonsoft.Json.JsonConvert.SerializeObject(new {result="passed",entities=5,image_panels=1,image_planes=1,shared_texture=true,orientation_verified=true,timeline_interaction=interaction});
                if (formats) report = Newtonsoft.Json.JsonConvert.SerializeObject(new {result="passed",entities=6,depth_pixels=768,source_pixels=3072,sample_stride=2,registered_color=true,clear_reverse_scrub=true,independent_rate_grids=true,timeline_interaction=interaction});
                else if (rgbd) report = Newtonsoft.Json.JsonConvert.SerializeObject(new {result="passed",entities=6,depth_pixels=3072,registered_color=true,shared_texture=true,timeline_interaction=interaction});
                File.WriteAllText(path, report);
                Debug.Log(rgbd ? "RERUN_XR_M2_RGBD_PASS: depth cloud samples the camera image" : cameraImages ? "RERUN_XR_M2_CAMERA_IMAGES_PASS: pinhole image plane, shared panel texture and quadrant orientation" : encoded ? "RERUN_XR_M2_ENCODED_IMAGES_PASS: JPEG/PNG pass-through, decoded PNG alpha, chunked GPU upload and quadrant orientation" : images ? "RERUN_XR_M2_IMAGES_PASS: raw image panels, exact chunked GPU textures, alpha and orientation" : depth ? "RERUN_XR_M2_DEPTH_PASS: calibrated GPU back-projection, depth/frustum replay, shared point budget and rendered depth colors" : meshes ? "RERUN_XR_M2_MESH_PASS: 3 PNTS + 2 complete MESH blobs, 3 triangles, byte-exact chunked GPU uploads and rendered vertex colors" : robotics ? "RERUN_XR_M2_ROBOTICS_PASS: 3 PNTS + box/line GPU blobs + visible unsupported document" : "RERUN_XR_M1_REPLAY_PASS: Rust fixture → WebSocket → Unity scene → 3 resident GPU tiles");
                SessionState.SetBool(Active, false); EditorApplication.Exit(0);
            }
            catch (Exception error) { SessionState.SetBool(Active, false); Debug.LogException(error); EditorApplication.Exit(1); }
        }
        static void VerifyChunkedLineUpload()
        {
            var fixture = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath, "../../../tests/fixtures/lines.json"))));
            var hex = (string)fixture["frame_hex"]; var bytes = new byte[hex.Length / 2];
            for (var i = 0; i < bytes.Length; i++) bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            var tile = new RerunXR.Client.LineTile(bytes); var cache = new RerunXR.Client.BlobCache(4096); cache.Add(tile.Header.BlobId, bytes);
            using (var residency = new GpuResidency(GpuResidency.SlotBytes))
            {
                var ids = new[] { tile.Header.BlobId };
                if (residency.ApplyLines(ids, cache, 16) || residency.Line(ids[0]) != null) throw new InvalidOperationException("Incomplete LINE upload became visible");
                for (var i = 16; i < tile.Header.PayloadLength; i += 16) residency.ApplyLines(ids, cache, 16);
                var resource = residency.Line(ids[0]); if (resource == null) throw new InvalidOperationException("Chunked LINE upload did not finish");
                var words = new uint[tile.Header.PayloadLength / 4]; resource.Buffer.GetData(words); var copy = new byte[tile.Header.PayloadLength]; Buffer.BlockCopy(words, 0, copy, 0, copy.Length);
                if (!copy.SequenceEqual(bytes.Skip(24))) throw new InvalidOperationException("Chunked LINE upload corrupted bytes");
            }
        }
        static void VerifyChunkedMeshUpload()
        {
            var fixture = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath, "../../../tests/fixtures/meshes.json"))));
            var hex = (string)fixture["frame_hex"]; var bytes = new byte[hex.Length / 2];
            for (var i = 0; i < bytes.Length; i++) bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            var tile = new RerunXR.Client.MeshTile(bytes); var cache = new RerunXR.Client.BlobCache(4096); cache.Add(tile.Header.BlobId, bytes);
            using (var residency = new GpuResidency(GpuResidency.SlotBytes))
            {
                var ids = new[] { tile.Header.BlobId };
                if (residency.ApplyMeshes(ids, cache, 16) || residency.Mesh(ids[0]) != null) throw new InvalidOperationException("Incomplete MESH upload became visible");
                for (var i = 16; i < tile.Header.PayloadLength; i += 16) residency.ApplyMeshes(ids, cache, 16);
                var resource = residency.Mesh(ids[0]); if (resource == null) throw new InvalidOperationException("Chunked MESH upload did not finish");
                var words = new uint[tile.Header.PayloadLength / 4]; resource.Buffer.GetData(words); var copy = new byte[tile.Header.PayloadLength]; Buffer.BlockCopy(words, 0, copy, 0, copy.Length);
                if (!copy.SequenceEqual(bytes.Skip(24))) throw new InvalidOperationException("Chunked MESH upload corrupted bytes");
            }
        }
        static void Capture(WorkspacePresenter presenter, string path, bool meshes, bool depth, bool images, bool encoded, bool cameraImages, bool rgbd)
        {
            var target = new RenderTexture(1024, 1024, 24);
            var previous = presenter.view.targetTexture; var active = RenderTexture.active;
            var image = new Texture2D(1024, 1024, TextureFormat.RGB24, false);
            var savedCamera = presenter.view.transform.position;
            try
            {
                // The shared two-column layout keeps the first row in the 90 degree view. The third panel is the next row; raise the capture camera so that JPEG is complete.
                if (encoded) presenter.view.transform.position += Vector3.up * .55f;
                presenter.view.targetTexture = target;
                presenter.depths.SendMessage("LateUpdate"); presenter.points.SendMessage("LateUpdate"); presenter.lines.SendMessage("LateUpdate"); presenter.meshes.SendMessage("LateUpdate");
                presenter.images.SendMessage("LateUpdate");
                if (cameraImages) presenter.images.HidePanels();
                if (rgbd) presenter.images.HidePresentation();
                presenter.view.Render(); RenderTexture.active = target; image.ReadPixels(new Rect(0, 0, 1024, 1024), 0, 0); image.Apply(); File.WriteAllBytes(path, image.EncodeToPNG());
                if (meshes)
                {
                    var pixels = image.GetPixels32();
                    if (pixels.Count(c => c.g > 180 && c.r < 128 && c.b < 128) < 1000 || pixels.Count(c => c.r > 180 && c.g < 128 && c.b < 128) < 1000)
                        throw new InvalidOperationException("Mesh capture did not contain the expected red and green vertex colors");
                }
                if (images) ImageVerification.CaptureCheck(image);
                if (encoded) ImageVerification.EncodedCaptureCheck(image);
                if (cameraImages) ImageVerification.CameraCaptureCheck(image);
                if (rgbd) DepthVerification.RgbCaptureCheck(image);
                if (depth && image.GetPixels32().Count(c => c.g > 80 && c.r > 30 && c.b < 130 && c.g > c.b + 30) < 100)
                    throw new InvalidOperationException("Capture did not contain expected Turbo depth colors");
            }
            finally { presenter.view.transform.position = savedCamera; presenter.view.targetTexture = previous; RenderTexture.active = active; target.Release(); UnityEngine.Object.DestroyImmediate(target); UnityEngine.Object.DestroyImmediate(image); }
        }
    }
}
