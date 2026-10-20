using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEngine;
using UnityEngine.Rendering;

namespace RerunXR.Spikes.Editor
{
    public static class ImageVerification
    {
        static void Require(bool value,string message) {if (!value) throw new InvalidOperationException(message);}
        public static void Golden()
        {
            var fixture=JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,"../../../tests/fixtures/images.json"))));
            var hex=(string)fixture["frame_hex"]; var bytes=new byte[hex.Length/2];
            for(var i=0;i<bytes.Length;i++) bytes[i]=Convert.ToByte(hex.Substring(i*2,2),16);
            var tile=new ImageTile(bytes); var cache=new BlobCache(4096); cache.Add(tile.Header.BlobId,bytes);
            var root=new GameObject("Image verification"); var renderer=root.AddComponent<ImagePanelRenderer>(); renderer.applyMilliseconds=1000;
            try
            {
                var ids=new[]{tile.Header.BlobId};
                Require(!renderer.Apply(ids,cache,7) && renderer.LastUploadBytes==0,"Image upload exceeded row budget");
                Require(!renderer.Apply(ids,cache,8) && renderer.Get(ids[0])==null && renderer.LastUploadBytes==8,"Partial image became visible");
                Require(renderer.Apply(ids,cache,8) && renderer.LastUploadBytes==8,"Chunked image did not complete");
                Bytes(renderer.Get(ids[0]));
                var texture=renderer.Get(ids[0]).Texture;
                Require(renderer.Apply(Array.Empty<ulong>(),cache,8) && renderer.Get(ids[0]).Texture==texture,"Hidden texture was discarded");
                Require(renderer.Apply(ids,cache,8) && renderer.LastUploadBytes==0,"Cached image uploaded twice");
            }
            finally {UnityEngine.Object.Destroy(root);}
        }
        static void Bytes(ImagePanelRenderer.Resource resource)
        {
            var request=AsyncGPUReadback.Request(resource.Texture,0,TextureFormat.RGBA32); request.WaitForCompletion();
            Require(!request.hasError,"Image GPU readback failed");
            Require(request.GetData<byte>().ToArray().SequenceEqual(resource.Tile.Frame.Skip(ImageTile.PixelsOffset)),"GPU texture differs from raw image rows/alpha");
        }
        public static bool Ready(WorkspacePresenter presenter) => !presenter.Loading && presenter.images.VisibleCount==2 && presenter.Session.Scene.Entities.Values.Where(e=>e.kind=="image").All(e=>presenter.images.Get(e.blob_ids[0])!=null);
        public static void Verify(WorkspacePresenter presenter,bool interaction)
        {
            Require(Ready(presenter),"Image panels are incomplete");
            foreach(var entity in presenter.Session.Scene.Entities.Values.Where(e=>e.kind=="image"))
            {
                var resource=presenter.images.Get(entity.blob_ids[0]); Bytes(resource);
                Require(resource.Tile.Width==(int)entity.Parameters["resolution"][0] && resource.Tile.Height==(int)entity.Parameters["resolution"][1],"Image scene dimensions mismatch");
                if ((string)entity.Parameters["entity_path"]=="/images/color") Require((long)entity.Parameters["sample_time"]==(interaction?18:0) && entity.rate.delivered_hz==10 && entity.rate.source_hz==30,"Image sampling metadata mismatch");
            }
            Require(presenter.images.ResidentPixels<=16777216 && presenter.images.LastUploadBytes<=256*1024,"Image texture/upload budget exceeded");
        }
        public static void CaptureCheck(Texture2D image)
        {
            // Check orientation in the color panel: red/green above blue/white.
            var pixels=image.GetPixels32();
            var red=pixels.Select((c,i)=>(c,i)).Where(p=>p.c.r>220 && p.c.g<60 && p.c.b<60).Select(p=>p.i).ToArray();
            var green=pixels.Select((c,i)=>(c,i)).Where(p=>p.c.g>220 && p.c.r<60 && p.c.b<60).Select(p=>p.i).ToArray();
            var blue=pixels.Select((c,i)=>(c,i)).Where(p=>p.c.b>220 && p.c.r<60 && p.c.g<60).Select(p=>p.i).ToArray();
            Require(red.Length>100 && green.Length>100 && blue.Length>100,"Capture lacks expected RGB panel quadrants");
            Require((double)green.Length/red.Length > .8 && (double)green.Length/red.Length < 1.25,"Image panels overlap or clip a quadrant");
            Require(red.Average(i=>i/image.width)>blue.Average(i=>i/image.width) && red.Average(i=>i%image.width)<green.Average(i=>i%image.width),"Image panel is flipped or mirrored");
        }
        public static void EncodedGolden()
        {
            var fixture=JObject.Parse(File.ReadAllText(Path.GetFullPath(Path.Combine(Application.dataPath,"../../../tests/fixtures/encoded-images.json"))));
            var hex=(string)fixture["png_frame_hex"]; var bytes=new byte[hex.Length/2];
            for(var i=0;i<bytes.Length;i++) bytes[i]=Convert.ToByte(hex.Substring(i*2,2),16);
            var tile=new ImageTile(bytes); var cache=new BlobCache(1<<20); cache.Add(tile.Header.BlobId,bytes);
            var root=new GameObject("Encoded image verification"); var renderer=root.AddComponent<ImagePanelRenderer>(); renderer.applyMilliseconds=1000;
            try
            {
                var ids=new[]{tile.Header.BlobId};
                Require(!renderer.Apply(ids,cache,7) && renderer.LastUploadBytes==0,"Encoded image upload exceeded row budget");
                var deadline=DateTime.UtcNow.AddSeconds(10);
                while (renderer.LastUploadBytes==0 && DateTime.UtcNow<deadline) { renderer.Apply(ids,cache,8); System.Threading.Thread.Sleep(1); }
                Require(renderer.Get(ids[0])==null && renderer.LastUploadBytes==8,"Partial encoded image became visible");
                Require(renderer.Apply(ids,cache,8) && renderer.Get(ids[0]).Decoded==null && renderer.StagingBytes==0,"Chunked encoded image did not release staging");
                var resource=renderer.Get(ids[0]);
                DecodedBytes(resource);
                Require(renderer.Apply(ids,cache,8) && renderer.LastUploadBytes==0,"Cached encoded image uploaded twice");
            }
            finally {UnityEngine.Object.Destroy(root);}
        }
        static void DecodedBytes(ImagePanelRenderer.Resource resource)
        {
            var request=AsyncGPUReadback.Request(resource.Texture,0,TextureFormat.RGBA32); request.WaitForCompletion();
            Require(!request.hasError,"Encoded image GPU readback failed");
            Require(request.GetData<byte>().ToArray().SequenceEqual(new byte[]{255,0,0,255,0,255,0,128,0,0,255,255,255,255,255,0}),"GPU texture differs from decoded PNG rows/alpha");
        }
        public static bool EncodedReady(WorkspacePresenter presenter) => !presenter.Loading && presenter.Session.Scene.Entities.Count==7 && presenter.images.VisibleCount==3 && presenter.Session.Scene.Entities.Values.Count(e=>e.kind=="unsupported")==1 && presenter.Session.Scene.Entities.Values.Where(e=>e.kind=="image").All(e=>presenter.images.Get(e.blob_ids[0])!=null);
        public static void EncodedVerify(WorkspacePresenter presenter,bool interaction)
        {
            Require(EncodedReady(presenter),"Encoded image panels are incomplete");
            foreach(var entity in presenter.Session.Scene.Entities.Values.Where(e=>e.kind=="image"))
            {
                var resource=presenter.images.Get(entity.blob_ids[0]);
                Require(resource.Tile.Width==(int)entity.Parameters["resolution"][0] && resource.Tile.Height==(int)entity.Parameters["resolution"][1],"Encoded scene dimensions mismatch");
                if ((string)entity.Parameters["entity_path"]=="/images/png")
                {
                    Require(resource.Tile.Format==ImageTile.Png && resource.Decoded==null,"PNG pass-through alpha mismatch");
                    DecodedBytes(resource);
                }
                if ((string)entity.Parameters["entity_path"]=="/images/jpeg")
                    Require(resource.Tile.Format==ImageTile.Jpeg && (string)entity.Parameters["density_method"]=="encoded pass-through" && (long)entity.Parameters["sample_time"]==(interaction?18:0) && entity.rate.delivered_hz==10 && entity.rate.source_hz==30,"JPEG sampling metadata mismatch");
                if ((string)entity.Parameters["entity_path"]=="/images/wide")
                    Require(resource.Tile.Format==ImageTile.Jpeg && (string)entity.Parameters["density_method"]=="encoded pass-through","Quadrant JPEG was re-encoded at the default budget");
            }
            Require(presenter.Session.Scene.Entities.Values.Single(e=>e.kind=="unsupported").Parameters["reason"].ToString().Contains("image/webp"),"Unsupported encoded image is missing");
        }
        public static void EncodedCaptureCheck(Texture2D image)
        {
            // The quadrant JPEG is the only opaque white block. The PNG white quadrant is transparent, and the color stream is solid red.
            var pixels=image.GetPixels32(); var width=image.width;
            var white=pixels.Select((c,i)=>(c,i)).Where(p=>p.i/width>image.height/3 && p.c.r>200 && p.c.g>200 && p.c.b>200).Select(p=>p.i).ToArray();
            Require(white.Length>80,"Capture lacks the opaque JPEG white quadrant");
            var columns=new int[width]; var rows=new int[image.height];
            foreach (var i in white) columns[i%width]++;
            DenseSpan(columns, 20, out var minX, out var maxX);
            foreach (var i in white) if (i%width>=minX && i%width<=maxX) rows[i/width]++;
            DenseSpan(rows, 20, out var minY, out var maxY);
            Require(minX>=0 && minY>=0,"JPEG white quadrant is not a solid block");
            var qw=maxX-minX; var qh=maxY-minY;
            Require(qw>40 && qh>40 && qw<width/2 && qh<image.height/2,"JPEG white quadrant is clipped or merged with another panel");
            var left=minX-qw; var right=maxX; var bottom=minY; var top=maxY+qh;
            Require(left>4 && top<image.height-4,"Quadrant JPEG is outside the capture");
            bool Inside(int i){var x=i%width; var y=i/width; return x>=left && x<=right && y>=bottom && y<=top;}
            var red=pixels.Select((c,i)=>(c,i)).Where(p=>Inside(p.i) && p.c.r>180 && p.c.g<90 && p.c.b<90).Select(p=>p.i).ToArray();
            var green=pixels.Select((c,i)=>(c,i)).Where(p=>Inside(p.i) && p.c.g>180 && p.c.r<90 && p.c.b<90).Select(p=>p.i).ToArray();
            var blue=pixels.Select((c,i)=>(c,i)).Where(p=>Inside(p.i) && p.c.b>180 && p.c.r<90 && p.c.g<90).Select(p=>p.i).ToArray();
            Require(red.Length>80 && green.Length>80 && blue.Length>80,"Capture lacks expected JPEG panel quadrants");
            Require((double)green.Length/red.Length > .6 && (double)green.Length/red.Length < 1.6,"JPEG panels overlap or clip a quadrant");
            Require(red.Average(i=>i/width)>blue.Average(i=>i/width) && red.Average(i=>i%width)<green.Average(i=>i%width),"JPEG panel is flipped or mirrored");
        }
        static void DenseSpan(int[] counts, int minimum, out int min, out int max)
        {
            min = max = -1; var run = -1; var best = 0; var bestMin = 0; var bestMax = 0;
            for (var i = 0; i <= counts.Length; i++)
            {
                if (i < counts.Length && counts[i] >= minimum) { if (run < 0) run = i; }
                else if (run >= 0) { if (i - run > best) { best = i - run; bestMin = run; bestMax = i - 1; } run = -1; }
            }
            if (best > 0) { min = bestMin; max = bestMax; }
        }
        public static bool CameraReady(WorkspacePresenter presenter) => !presenter.Loading && presenter.Session.Scene.Entities.Count==5 && presenter.images.VisibleCount==1 && presenter.Session.Scene.Pinholes.Count==1 && presenter.Session.Scene.Entities.Values.Count(e=>e.kind=="image")==1 && presenter.Session.Scene.Entities.Values.Count(e=>e.kind=="lines")==1 && presenter.Session.Scene.Entities.Values.All(e=>e.kind!="depth") && presenter.Session.Scene.Entities.Values.Where(e=>e.kind=="image").All(e=>presenter.images.Get(e.blob_ids[0])!=null && presenter.images.PlaneVisible(e));
        public static void CameraVerify(WorkspacePresenter presenter, bool interaction)
        {
            Require(CameraReady(presenter),"Camera image plane is incomplete");
            var entity=presenter.Session.Scene.Entities.Values.Single(e=>e.kind=="image");
            Require((string)entity.Parameters["camera_path"]=="/world/camera" && (string)entity.Parameters["entity_path"]=="/world/camera/image","Camera path mismatch");
            var plane=(JArray)entity.Parameters["image_plane"];
            Require(plane.Count==4 && plane.All(corner=>corner is JArray xyz && xyz.Count==3),"Image plane is not four corners");
            Require(presenter.images.PlaneVisible(entity),"Panel and plane do not share one texture");
            var linked=(JArray)presenter.Session.Scene.Pinholes[0]["image_entity_idx"];
            Require(linked.Count==1 && (uint)linked[0]==entity.entity_idx,"Pinhole image index mismatch");
            Require(presenter.Session.Scene.Entities.Values.Count(e=>e.kind=="points")==3,"Camera image fixture lost its point entities");
            if (interaction) Require(presenter.Session.Timeline.Current.t==20,"Camera image timeline did not stay at frame 20");
        }
        public static void CameraCaptureCheck(Texture2D image)
        {
            var pixels=image.GetPixels32(); var width=image.width;
            var white=pixels.Select((c,i)=>(c,i)).Where(p=>p.c.r>200 && p.c.g>200 && p.c.b>200).Select(p=>p.i).ToArray();
            Require(white.Length>80,"Capture lacks the image-plane white quadrant");
            var columns=new int[width]; var rows=new int[image.height];
            foreach (var i in white) columns[i%width]++;
            DenseSpan(columns, 12, out var minX, out var maxX);
            foreach (var i in white) if (i%width>=minX && i%width<=maxX) rows[i/width]++;
            DenseSpan(rows, 12, out var minY, out var maxY);
            Require(minX>=0 && minY>=0,"Image-plane white quadrant is not a solid block");
            var qw=maxX-minX; var qh=maxY-minY;
            Require(qw>24 && qh>24,"Image-plane white quadrant is clipped");
            var left=minX-qw; var right=maxX; var bottom=minY; var top=maxY+qh;
            Require(left>4 && top<image.height-4 && right<width-4,"Image plane is outside the capture");
            bool Inside(int i){var x=i%width; var y=i/width; return x>=left && x<=right && y>=bottom && y<=top;}
            var red=pixels.Select((c,i)=>(c,i)).Where(p=>Inside(p.i) && p.c.r>180 && p.c.g<90 && p.c.b<90).Select(p=>p.i).ToArray();
            var green=pixels.Select((c,i)=>(c,i)).Where(p=>Inside(p.i) && p.c.g>180 && p.c.r<90 && p.c.b<90).Select(p=>p.i).ToArray();
            var blue=pixels.Select((c,i)=>(c,i)).Where(p=>Inside(p.i) && p.c.b>180 && p.c.r<90 && p.c.g<90).Select(p=>p.i).ToArray();
            Require(red.Length>40 && green.Length>40 && blue.Length>40,"Capture lacks expected image-plane quadrants");
            Require((double)green.Length/red.Length > .5 && (double)green.Length/red.Length < 2,"Image plane clips a quadrant");
            Require(red.Average(i=>i/width)>blue.Average(i=>i/width) && red.Average(i=>i%width)<green.Average(i=>i%width),"Image plane is flipped or mirrored");
        }
    }
}
