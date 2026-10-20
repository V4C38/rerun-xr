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
            var root=new GameObject("Image verification"); var renderer=root.AddComponent<ImagePanelRenderer>();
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
    }
}
