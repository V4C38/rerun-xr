using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEditor;
using UnityEngine;

namespace RerunXR.Spikes.Editor
{
    public static class DepthVerification
    {
        public static bool Ready(WorkspacePresenter presenter) => presenter.depths.Visible.Count == 1 && presenter.lines.Visible.Count == 1 &&
            presenter.depths.Visible.All(c => presenter.points.Residency.Depth(c.Blob) != null) && presenter.lines.Visible.All(id => presenter.points.Residency.Line(id) != null);
        public static void Golden()
        {
            var fixture = JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath, "../../../tests/fixtures/depth.json"))));
            var hex = (string)fixture["frame_hex"]; var bytes = new byte[hex.Length / 2];
            for (var i = 0; i < bytes.Length; i++) bytes[i] = Convert.ToByte(hex.Substring(i*2,2),16);
            var tile = new DepthTile(bytes); var cache = new BlobCache(4096); cache.Add(tile.Header.BlobId,bytes);
            using (var residency = new GpuResidency(GpuResidency.SlotBytes))
            {
                var ids = new[] {tile.Header.BlobId};
                if (residency.ApplyDepth(ids,cache,8) || residency.Depth(ids[0]) != null) throw new InvalidOperationException("Incomplete depth upload became visible");
                while (!residency.ApplyDepth(ids,cache,8)) { }
                var resource = residency.Depth(ids[0]); var words = new uint[tile.Header.PayloadLength/4]; resource.Buffer.GetData(words);
                var copy = new byte[tile.Header.PayloadLength]; Buffer.BlockCopy(words,0,copy,0,copy.Length);
                if (!copy.SequenceEqual(bytes.Skip(24))) throw new InvalidOperationException("Chunked DPTH upload corrupted bytes");
                var source = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/RerunXRUnityClient/Shaders/DepthVerify.compute");
                if (source == null) throw new InvalidOperationException("Depth verification shader missing");
                var shader = UnityEngine.Object.Instantiate(source);
                try
                {
                    using (var output = new GraphicsBuffer(GraphicsBuffer.Target.Structured,3,16))
                    {
                        shader.SetBuffer(0,"_Depth",resource.Buffer); shader.SetBuffer(0,"_Output",output);
                        shader.SetVector("_Intrinsics",new Vector4(2,4,1,0)); shader.SetMatrix("_CameraToRoot",Matrix4x4.Translate(new Vector3(10,20,30)));
                        shader.Dispatch(0,3,1,1); var values = new Vector4[3]; output.GetData(values);
                        if (values[0] != Vector4.zero || (values[1]-new Vector4(10,20,31,1)).sqrMagnitude > .000001f || (values[2]-new Vector4(11.25f,20,32.5f,1)).sqrMagnitude > .000001f)
                            throw new InvalidOperationException("GPU depth back-projection disagrees with independent calibration fixture");
                    }
                }
                finally { UnityEngine.Object.DestroyImmediate(shader); }
            }
        }
        public static void Verify(WorkspacePresenter presenter, bool interaction)
        {
            if (presenter.Session.Scene.Pinholes.Count != 1 || presenter.lines.Visible.Sum(id => presenter.points.Residency.Line(id).Tile.Segments) != 8)
                throw new InvalidOperationException("Pinhole metadata/frustum mismatch");
            var cloud = presenter.depths.Visible.Single(); var resource = presenter.points.Residency.Depth(cloud.Blob);
            var words = new uint[resource.Tile.Header.PayloadLength/4]; resource.Buffer.GetData(words); var copy = new byte[resource.Tile.Header.PayloadLength]; Buffer.BlockCopy(words,0,copy,0,copy.Length);
            if (!copy.SequenceEqual(resource.Tile.Frame.Skip(24))) throw new InvalidOperationException("Depth GPU payload mismatch");
            var entity = presenter.Session.Scene.Entities.Values.Single(e => e.kind == "depth");
            if (resource.Tile.Pixels != 3072 || resource.Tile.Value(0) != 0 || presenter.depths.DrawnPixels != 3072 || (long)entity.Parameters["sample_time"] != (interaction ? 18 : 0) || entity.rate.delivered_hz != 5)
                throw new InvalidOperationException("Depth rate/invalid pixel/draw count mismatch");
            var priorBudget = presenter.points.maxVisiblePoints;
            try
            {
                presenter.points.maxVisiblePoints = 1000; presenter.depths.SendMessage("LateUpdate"); presenter.points.SendMessage("LateUpdate");
                var pointArgs = new uint[12]; presenter.points.IndirectArguments.GetData(pointArgs);
                var depthArgs = new uint[4]; presenter.points.Residency.DepthDraw(cloud.Entity).GetData(depthArgs);
                var pointVertices=pointArgs[0]+pointArgs[4]+pointArgs[8];
                if (presenter.depths.DrawnPixels != 500 || presenter.points.ReservedDepthPoints != 500 || depthArgs[0] != 3000 || pointVertices == 0 || pointVertices + depthArgs[0] > 6000)
                    throw new InvalidOperationException("Depth and point draws exceeded the shared point budget");
            }
            finally { presenter.points.maxVisiblePoints = priorBudget; presenter.depths.SendMessage("LateUpdate"); presenter.points.SendMessage("LateUpdate"); }
        }
        public static string RgbBlockedReason(WorkspacePresenter presenter)
        {
            if (!Ready(presenter)) return "depth cloud or frustum is not resident";
            if (presenter.Loading) return "workspace is still loading";
            if (presenter.Session.Scene.Entities.Count != 6) return "scene has " + presenter.Session.Scene.Entities.Count + " entities";
            if (presenter.images.VisibleCount != 1) return "image panels: " + presenter.images.VisibleCount;
            var depth = presenter.Session.Scene.Entities.Values.Single(e => e.kind == "depth");
            var image = presenter.Session.Scene.Entities.Values.Single(e => e.kind == "image");
            var link = depth.Parameters["color_entity_idx"];
            if (link == null || link.Type == JTokenType.Null) return "depth has no color_entity_idx";
            if (link.Value<uint>() != image.entity_idx) return "color_entity_idx " + link + " does not match image " + image.entity_idx;
            var resource = presenter.images.Get(image.blob_ids[0]);
            if (resource == null) return "color image texture is incomplete";
            if (presenter.depths.Visible.Single().ColorTexture != resource.Texture) return "depth cloud is not sampling the image texture";
            return null;
        }
        public static bool RgbReady(WorkspacePresenter presenter) => RgbBlockedReason(presenter) == null;
        public static void RgbVerify(WorkspacePresenter presenter, bool interaction)
        {
            if (!RgbReady(presenter)) throw new InvalidOperationException("RGB-D color registration is incomplete");
            var depth = presenter.Session.Scene.Entities.Values.Single(e => e.kind == "depth");
            var image = presenter.Session.Scene.Entities.Values.Single(e => e.kind == "image");
            if ((string)depth.Parameters["camera_path"] != "/world/camera" || (string)image.Parameters["camera_path"] != "/world/camera")
                throw new InvalidOperationException("RGB-D entities do not share the pinhole");
            var stride = Environment.GetEnvironmentVariable("RERUN_XR_VERIFY_DEPTH_FORMATS") == "1" ? 2 : 1;
            if ((int)depth.Parameters["sample_stride"] != stride || (int)depth.Parameters["source_resolution"][0] != 64)
                throw new InvalidOperationException("RGB-D source sample mapping is missing");
            if (presenter.images.Get(image.blob_ids[0]).Tile.Format != ImageTile.Rgba8)
                throw new InvalidOperationException("RGB-D color image was re-encoded");
            if (interaction && ((long)depth.Parameters["sample_time"] != 18 || presenter.Session.Timeline.Current.t != 20))
                throw new InvalidOperationException("RGB-D timeline did not keep the depth sample");
        }
        public static void RgbCaptureCheck(Texture2D image)
        {
            var pixels = image.GetPixels32();
            var red = pixels.Count(c => c.r > 180 && c.g < 80 && c.b < 80);
            var green = pixels.Count(c => c.g > 180 && c.r < 80 && c.b < 80);
            var blue = pixels.Count(c => c.b > 180 && c.r < 80 && c.g < 80);
            if (red < 40 || green < 40 || blue < 40) throw new InvalidOperationException("RGB-D capture did not show registered image colors");
        }
    }
}
