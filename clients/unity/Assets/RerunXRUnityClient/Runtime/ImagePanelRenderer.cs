using System;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace RerunXR.Presentation
{
    /// <summary>Bounded texture LRU. Row uploads stay hidden until the complete image is resident.</summary>
    public sealed class ImagePanelRenderer : MonoBehaviour
    {
        public readonly HashSet<uint> ComposedViews=new HashSet<uint>();
        public MotionSystem motion;
        public RerunTheme theme;
        public PointRenderer points;
        public Material material;
        public Material filteredMaterial;
        Material ownedFilteredMaterial;
        public sealed class Resource
        {
            public ImageTile Tile;
            public byte[] Decoded;
            public RenderTexture Texture;
            public int Rows;
            public bool Complete => Rows == Tile.Height;
        }
        sealed class Panel
        {
            public GameObject Root;
            public Canvas Canvas;
            public CanvasGroup Group;
            public RawImage Image;
            public Text Caption;
            public RerunPanelChrome Chrome;
            public SceneEntity Entity;
            public SceneEntity PresentedEntity;
            public ulong PresentedId;
            public ImageComposition Composition,PresentedComposition,PendingComposition;
            public SceneEntity PendingEntity;
            public ImageLayerPresenter Layers;
            public ImageRasterPlanes RasterPlanes=new ImageRasterPlanes();
            public GameObject Plane;
            public Mesh PlaneMesh;
            public MeshRenderer PlaneRenderer;
            public Texture PlaneTexture;
        }
        readonly Dictionary<ulong, Resource> resources = new Dictionary<ulong, Resource>();
        readonly LinkedList<ulong> lru = new LinkedList<ulong>();
        readonly Dictionary<object,HashSet<ulong>> priorities=new Dictionary<object,HashSet<ulong>>();
        public void SetPriorityReferences(object owner,IEnumerable<ulong> references)
        {
            if(!priorities.TryGetValue(owner,out var ids))priorities[owner]=ids=new HashSet<ulong>();ids.Clear();ids.UnionWith(references);if(ids.Count==0)priorities.Remove(owner);
        }
        readonly Dictionary<object,HashSet<ulong>> borrowers=new Dictionary<object,HashSet<ulong>>();
        /// <summary>Borrow an immutable completed texture until the owner releases its frame.</summary>
        public Resource Borrow(object owner,ulong id)
        {
            var resource=Get(id);if(resource==null)return null;
            if(!borrowers.TryGetValue(owner,out var ids))borrowers[owner]=ids=new HashSet<ulong>();ids.Add(id);return resource;
        }
        public void ReleaseBorrowed(object owner)=>borrowers.Remove(owner);
        public bool TryPresentedComposition(PresentationKey key,out ImageComposition composition){composition=panels.TryGetValue(key,out var panel)?panel.PresentedComposition:null;return composition!=null;}
        public bool TryPresentedCanvas(PresentationKey key,out SceneEntity snapshot){snapshot=panels.TryGetValue(key,out var panel)?panel.PresentedEntity:null;return snapshot!=null;}
        public bool TryPresented(PresentationKey key,out ulong id,out Resource resource,out SceneEntity snapshot)
        {
            id=0;resource=null;snapshot=null;if(!panels.TryGetValue(key,out var panel)||panel.PresentedId==0)return false;
            id=panel.PresentedId;resource=Get(id);snapshot=panel.PresentedEntity;return resource!=null&&snapshot!=null;
        }

        readonly Dictionary<uint, Rect> viewRects = new Dictionary<uint, Rect>();
        public Func<PresentationKey,bool> CameraAvailable;
        public event Action<PresentationKey> FocusRequested,CameraRequested;
        public event Action<PresentationKey> SelectionRequested;
        public event Action<PresentationKey?> HoverChanged;
        PresentationKey? selected, hovered;
        public void SetSelected(PresentationKey? key){selected=key;RefreshChrome();}
        void RefreshChrome(){foreach(var panel in panels.Values)panel.Chrome?.SetState(hovered.HasValue&&hovered.Value.Equals(panel.Entity.Key),selected.HasValue&&selected.Value.EntityIndex==panel.Entity.entity_idx);}
        public bool Captured { get; private set; }
        bool Hit(Panel panel,Ray ray,out float distance)
        {
            distance=0;if(!panel.Canvas.enabled||panel.Group.alpha<.8f||!panel.Root.activeInHierarchy)return false;
            return new Plane(panel.Root.transform.forward,panel.Root.transform.position).Raycast(ray,out distance)&&distance>=0&&distance<=5&&new Rect(-320,-240,640,480).Contains((Vector2)panel.Root.transform.InverseTransformPoint(ray.GetPoint(distance)));
        }
        public bool CameraActionHit(Ray ray){foreach(var panel in panels.Values)if(CameraAvailable?.Invoke(panel.Entity.Key)==true&&Hit(panel,ray,out var distance)){var local=(Vector2)panel.Root.transform.InverseTransformPoint(ray.GetPoint(distance));if(panel.Chrome.TitleRect.Contains(local)&&local.x>170)return true;}return false;}
        public bool RaycastDistance(Ray ray,out float distance){distance=float.PositiveInfinity;foreach(var panel in panels.Values)if(Hit(panel,ray,out var hit)&&hit<distance)distance=hit;return !float.IsPositiveInfinity(distance);}
        public RerunPanelChrome PanelChrome(PresentationKey key)=>panels.TryGetValue(key,out var panel)?panel.Chrome:null;
        public bool TryNearSurface(Vector3 tip,out Ray ray,out float distance)
        {
            ray=default;distance=float.PositiveInfinity;
            foreach(var panel in panels.Values){if(!panel.Canvas.enabled||panel.Group.alpha<.8f)continue;var surface=panel.Root.transform;var delta=Mathf.Abs(Vector3.Dot(tip-surface.position,surface.forward));if(delta>.012f||delta>=distance||!new Rect(-320,-240,640,480).Contains((Vector2)surface.InverseTransformPoint(tip)))continue;distance=delta;ray=new Ray(tip-surface.forward*.1f,surface.forward);}
            return !float.IsPositiveInfinity(distance);
        }
        public bool NearSurface(Vector3 point) => panels.Values.Any(panel=>panel.Canvas.enabled&&panel.Group.alpha>.8f&&Mathf.Abs(Vector3.Dot(point-panel.Root.transform.position,panel.Root.transform.forward))<.012f&&new Rect(-320,-240,640,480).Contains((Vector2)panel.Root.transform.InverseTransformPoint(point)));
        public void Pointer(Ray ray,bool pressed,bool held)
        {
            Panel target=null;float nearest=float.PositiveInfinity;
            foreach(var panel in panels.Values)if(Hit(panel,ray,out var distance)&&distance<nearest){nearest=distance;target=panel;}
            var key=target==null?(PresentationKey?)null:target.Entity.Key;
            if(!Nullable.Equals(hovered,key)){hovered=key;RefreshChrome();HoverChanged?.Invoke(key);}
            if(!held){Captured=false;return;}if(!pressed||target==null)return;
            Captured=true;SelectionRequested?.Invoke(target.Entity.Key);
            var local=(Vector2)target.Root.transform.InverseTransformPoint(ray.GetPoint(nearest));
            if(target.Chrome.TitleRect.Contains(local)&&local.x>170&&CameraAvailable?.Invoke(target.Entity.Key)==true)CameraRequested?.Invoke(target.Entity.Key);else FocusRequested?.Invoke(target.Entity.Key);
        }
        public void Release(){Captured=false;hovered=null;RefreshChrome();HoverChanged?.Invoke(null);}
        public ImageLayerPresenter PanelLayers(PresentationKey key)=>panels.TryGetValue(key,out var panel)?panel.Layers:null;
        public bool PanelVisible(PresentationKey key) => panels.TryGetValue(key,out var panel) && panel.Canvas.enabled;
        public Vector3[] PanelWorldCorners(PresentationKey key)
        {
            if(!panels.TryGetValue(key,out var panel))return Array.Empty<Vector3>();
            var corners=new Vector3[4];panel.Root.GetComponent<RectTransform>().GetWorldCorners(corners);return corners;
        }
        public void SetViewRect(uint viewId, Rect rectangle) { viewRects[viewId] = rectangle; }
        readonly Dictionary<PresentationKey, Panel> panels = new Dictionary<PresentationKey, Panel>();
        Texture2D staging;
        const long UploadScratchLimit=4*1024*1024;
        readonly Dictionary<(int,int),Texture2D> stagingPool=new Dictionary<(int,int),Texture2D>();
        readonly List<(Texture2D Texture,long Bytes)> retiredScratch=new List<(Texture2D,long)>();
        void CollectScratch(){retiredScratch.RemoveAll(entry=>entry.Texture==null);}
        long ScratchBytes {get{CollectScratch();return stagingPool.Values.Sum(texture=>(long)texture.width*texture.height*4)+retiredScratch.Sum(entry=>entry.Bytes);}}
        void RetireScratch(Texture2D texture){retiredScratch.Add((texture,(long)texture.width*texture.height*4));Destroy(texture);}
        readonly Dictionary<ulong,ImageTile> pendingInputs=new Dictionary<ulong,ImageTile>();
        readonly Dictionary<uint,ulong> pendingBySource=new Dictionary<uint,ulong>(), completedBySource=new Dictionary<uint,ulong>();
        readonly Dictionary<(PresentationKey,ulong),SceneEntity> snapshots=new Dictionary<(PresentationKey,ulong),SceneEntity>();
        readonly HashSet<ulong> decodeAhead = new HashSet<ulong>();
        /// <summary>Decode the bounded second local candidate without changing visible resources.</summary>
        public void PrepareAheadImages(IEnumerable<ulong> ids, BlobCache cache)
        {
            decodeAhead.Clear();
            if(cache==null)return;
            foreach(var id in ids)
            {
                if(Get(id)!=null||Failure(id)!=null)continue;
                var bytes=cache.Get(id);
                if(bytes==null||BinaryHeader.Read(bytes).FourCC!="IMG "||bytes[BinaryHeader.Size+4]==ScalarImageTile.Format)continue;
                decodeAhead.Add(id);
                if(decoder.Get(id)==null)decoder.Enqueue(id,new ImageTile(bytes));
            }
        }
        readonly ImageSourceDemands imageDemands=new ImageSourceDemands();
        long imageDemandRevision=-1;bool imageDemandPlaying;
        bool playing;
        public bool Playing {get=>playing;set {if(playing==value)return;playing=value;pendingBySource.Clear();pendingInputs.Clear();completedBySource.Clear();foreach(var panel in panels.Values){panel.PendingEntity=null;panel.PendingComposition=null;SetPriorityReferences(panel,Array.Empty<ulong>());}}}
        public IEnumerable<ulong> RetainedBlobIds => pendingBySource.Values.Concat(pendingInputs.Keys).Concat(priorities.Values.SelectMany(ids=>ids)).Concat(panels.Values.Where(panel=>panel.PresentedComposition!=null).SelectMany(panel=>panel.PresentedComposition.RequiredIds)).Concat(borrowers.Values.SelectMany(ids=>ids)).Distinct();
        public ulong PresentedBlobId(PresentationKey key)=>panels.TryGetValue(key,out var panel)?panel.PresentedId:0;
        public void CancelObsoletePlayback(){pendingBySource.Clear();pendingInputs.Clear();completedBySource.Clear();foreach(var panel in panels.Values){ResetPanelPresentation(panel);}}
        /// <summary>Owner-thread terminal response for a retained image candidate evicted upstream.</summary>
        public void CancelUnavailable(ulong id)
        {
            if(!pendingBySource.Values.Contains(id)&&!pendingInputs.ContainsKey(id)&&!resources.ContainsKey(id)&&!panels.Values.Any(panel=>panel.Entity.blob_ids.Contains(id)||panel.PendingComposition?.RequiredIds.Contains(id)==true||panel.Composition?.RequiredIds.Contains(id)==true))return;
            foreach(var source in pendingBySource.Where(entry=>entry.Value==id).Select(entry=>entry.Key).ToArray())pendingBySource.Remove(source);
            pendingInputs.Remove(id);
            // SetRequired releases queued reservations and invalidates a running result.
            // Forget alone would leave a cancelled queued job's reservation charged.
            var keep=new HashSet<ulong>(pendingBySource.Values.Concat(pendingInputs.Keys).Concat(resources.Keys).Concat(panels.Values.SelectMany(panel=>panel.Entity.blob_ids)).Where(value=>value!=id));
            decodeQueue?.SetRequired(keep);decodeQueue?.Release(id);decodeQueue?.Forget(id);
            foreach(var panel in panels.Values)if(panel.PendingComposition?.RequiredIds.Contains(id)==true){panel.PendingEntity=null;panel.PendingComposition=null;SetPriorityReferences(panel,panel.Composition.RequiredIds);}
            if(resources.TryGetValue(id,out var resource)&&resource.Complete)return;
            if(resources.ContainsKey(id))RemoveResource(id);
            foreach(var key in snapshots.Keys.Where(key=>key.Item2==id).ToArray())snapshots.Remove(key);
            failures[id]="Image blob is no longer available from recording replay; a newer frame will replace it";
        }
        Texture2D Staging(int width,int rows)
        {
            var key=(width,rows);
            if(stagingPool.TryGetValue(key,out var texture))return texture;
            if(stagingPool.Count==4){var victim=stagingPool.First();RetireScratch(victim.Value);stagingPool.Remove(victim.Key);}
            if(ScratchBytes+(long)width*rows*4>UploadScratchLimit){
                // Retired native textures remain charged through Unity's deferred destruction.
                if(stagingPool.Count>0){var victim=stagingPool.First();RetireScratch(victim.Value);stagingPool.Remove(victim.Key);}return null;
            }
            texture=new Texture2D(width,rows,TextureFormat.RGBA32,false,false){name="IMG row staging"};stagingPool.Add(key,texture);return texture;
        }
        Material ownedMaterial;
        long pixels;
        ImageDecodeQueue decodeQueue;
        ImageDecodeQueue decoder => decodeQueue ?? (decodeQueue = new ImageDecodeQueue(byteLimit:ImageDecodeQueue.ByteLimit-UploadScratchLimit));
        readonly Dictionary<ulong, string> failures = new Dictionary<ulong, string>();
        public double applyMilliseconds = 1;
        public double LastApplyMilliseconds { get; private set; }
        public long DecodedStagingBytes => decodeQueue?.ReservedBytes??0;
        public long StagingBytes => DecodedStagingBytes+ScratchBytes;
        public int WaitingDecodes => decodeQueue?.WaitingCount ?? 0;
        public double LastDecodeMilliseconds => decodeQueue?.LastDecodeMilliseconds ?? 0;
        public string Failure(ulong id) => failures.TryGetValue(id, out var error) ? error : null;
        public ImageDecodeQueue.Phase State(ulong id) => Failure(id) != null ? ImageDecodeQueue.Phase.Failed :
            Get(id) != null ? ImageDecodeQueue.Phase.Ready : resources.ContainsKey(id) ? ImageDecodeQueue.Phase.Uploading :
            decodeQueue?.Get(id)?.State ?? ImageDecodeQueue.Phase.Queued;
        public bool Settled(ulong id) => Get(id) != null || Failure(id) != null;
        public string[] Diagnostics(IEnumerable<SceneEntity> entities) => entities
            .Where(e => e.blob_ids.Concat(e.resource_blob_ids).Any(id => Failure(id) != null))
            .Select(e => (string)e.Parameters["entity_path"] + ": " + string.Join("; ", e.blob_ids.Concat(e.resource_blob_ids).Select(Failure).Where(f => f != null))).ToArray();
        void ResetPanelPresentation(Panel panel){panel.PresentedId=0;panel.PresentedEntity=null;panel.PresentedComposition=null;panel.PendingEntity=null;panel.PendingComposition=null;panel.Layers?.ResetPresentation();SetPriorityReferences(panel,Array.Empty<ulong>());}
        bool Ready(ImageComposition composition)=>composition!=null&&composition.Rasters.All(layer=>Get(layer.BlobId)!=null);
        bool Failed(ImageComposition composition)=>composition!=null&&composition.Rasters.Any(layer=>Failure(layer.BlobId)!=null);
        void DisposePanel(Panel panel)
        {
            SetPriorityReferences(panel,Array.Empty<ulong>());ReleaseBorrowed(panel);
            panel.RasterPlanes.Dispose();
            Destroy(panel.Root);
            if (panel.Plane != null) Destroy(panel.Plane);
            if (panel.PlaneMesh != null) Destroy(panel.PlaneMesh);
        }
        void RemoveResource(ulong id)
        {
            var resource = resources[id];
            pixels -= resource.Tile.Pixels;
            resource.Decoded = null;
            resource.Texture.Release(); Destroy(resource.Texture);
            resources.Remove(id); lru.Remove(id); decoder.Release(id); decoder.Forget(id);
        }
        public long Revision { get; private set; } = -1;
        public int VisibleCount => panels.Count;
        public int LastUploadBytes { get; private set; }
        public long CompletedUploadCount { get; private set; }
        public long PendingUploadBytes => resources.Values.Where(resource=>!resource.Complete).Sum(resource=>(long)(resource.Tile.Height-resource.Rows)*resource.Tile.Width*4);
        public long ResidentPixels => pixels;
        public Resource Get(ulong id) => resources.TryGetValue(id, out var r) && r.Complete ? r : null;
        public bool PlaneVisible(SceneEntity entity) => panels.TryGetValue(entity.Key, out var panel) && panel.PlaneRenderer != null && panel.PlaneRenderer.enabled && panel.PlaneTexture != null && panel.Image.texture == panel.PlaneTexture;
        public void HidePanels() { foreach (var panel in panels.Values) panel.Canvas.enabled = false; }
        public void HidePresentation()
        {
            foreach (var panel in panels.Values)
            {
                panel.Canvas.enabled = false;
                if (panel.PlaneRenderer != null) panel.PlaneRenderer.enabled = false;
            }
        }
        public void ResetScene()
        {
            Release();
            foreach (var panel in panels.Values) DisposePanel(panel);
            foreach (var id in resources.Keys.ToArray()) RemoveResource(id);
            decodeQueue?.Reset(); failures.Clear();
            foreach(var texture in stagingPool.Values)RetireScratch(texture);stagingPool.Clear();staging=null;
            panels.Clear(); decodeAhead.Clear(); imageDemands.Clear(); imageDemandRevision=-1; borrowers.Clear();priorities.Clear(); viewRects.Clear();CompletedUploadCount=0;pendingBySource.Clear();pendingInputs.Clear();completedBySource.Clear();snapshots.Clear(); Revision = -1;
        }
        public System.Threading.Tasks.Task WaitForSourceIdleAsync() => decodeQueue?.WaitForIdleAsync() ?? System.Threading.Tasks.Task.CompletedTask;
        public void SetScene(IEnumerable<SceneEntity> entities, long revision)
        {
            var visible = entities.ToArray(); UpdateImageDemands(visible,revision); var keep = new HashSet<PresentationKey>(visible.Select(e => e.Key));
            foreach (var key in panels.Keys.Where(k => !keep.Contains(k)).ToArray()) { DisposePanel(panels[key]); panels.Remove(key); }
            foreach (var entity in visible)
            {
                if(entity.blob_ids.Length!=1&&!(entity.blob_ids.Length==0&&(bool?)entity.Parameters["overlay_only"]==true))throw new InvalidOperationException("Image panel resource mismatch");
                if (!panels.TryGetValue(entity.Key, out var panel))
                {
                    var root = new GameObject("Image panel", typeof(Canvas), typeof(CanvasGroup)); root.transform.SetParent(transform, false);
                    root.transform.localScale = Vector3.one * .000625f * theme.xrScale;
                    root.GetComponent<RectTransform>().sizeDelta = new Vector2(640, 480);
                    var canvas = root.GetComponent<Canvas>(); canvas.renderMode = RenderMode.WorldSpace;
                    var chrome=root.AddComponent<RerunPanelChrome>();chrome.Initialize(theme,PanelIcon.Image,(string)entity.Parameters["entity_path"],new Vector2(640,480));
                    var image = new GameObject("Pixels", typeof(RectTransform), typeof(FilteredImageGraphic)); image.transform.SetParent(root.transform, false);
                    if(filteredMaterial==null){var shader=Shader.Find("RerunXR/ImagePanel");if(shader==null)throw new InvalidOperationException("ImagePanel shader missing from build");ownedFilteredMaterial=filteredMaterial=new Material(shader){name="Immutable image UI sampling"};}
                    var raw=image.GetComponent<FilteredImageGraphic>();raw.Initialize(filteredMaterial);
                    var layerPresenter=root.AddComponent<ImageLayerPresenter>();layerPresenter.Initialize(raw,theme,filteredMaterial);
                    var caption=chrome.Metadata;
                    panel = new Panel {Root=root, Canvas=canvas, Group=root.GetComponent<CanvasGroup>(), Image=raw, Caption=caption,Chrome=chrome,Layers=layerPresenter}; panels.Add(entity.Key,panel);
                    panel.Chrome.GetComponent<PanelWindowController>().SetPrimaryAction("Camera",()=>{SelectionRequested?.Invoke(panel.Entity.Key);CameraRequested?.Invoke(panel.Entity.Key);},()=>panel.Entity!=null&&CameraAvailable?.Invoke(panel.Entity.Key)==true);
                }
                panel.Entity = entity;panel.Composition=ImageComposition.Read(entity.Parameters,entity.blob_ids,entity.resource_blob_ids);
                if(!Playing){panel.PendingEntity=entity;panel.PendingComposition=panel.Composition;}
                else if((panel.PendingEntity==null||Failed(panel.PendingComposition))&&!Ready(panel.Composition)){panel.PendingEntity=entity;panel.PendingComposition=panel.Composition;}
                SetPriorityReferences(panel,(panel.PendingComposition??panel.Composition).RequiredIds);
                if(Playing && pendingBySource.TryGetValue(entity.entity_idx,out var previousPending) && Settled(previousPending))pendingBySource.Remove(entity.entity_idx);
                // Pin a requested frame before its bytes arrive. Otherwise rapid snapshots
                // can replace every current ID before transport/decode ever starts it.
                if(Playing && entity.blob_ids.Length>0 && Get(entity.blob_ids[0])==null && !pendingBySource.ContainsKey(entity.entity_idx))
                    pendingBySource[entity.entity_idx]=entity.blob_ids[0];
                if(entity.blob_ids.Length>0&&!snapshots.ContainsKey((entity.Key,entity.blob_ids[0])))snapshots[(entity.Key,entity.blob_ids[0])]=entity;
                // Retain complete pixels while a new paused target stages; source clears remove the panel.

                panel.Caption.text=((bool?)entity.Parameters["transcoded"]==true?"transcoded · ":"")+$"{entity.rate.delivered_hz:0.#}/{entity.rate.source_hz:0.#} Hz";
                panel.Chrome.Title.text=(string)entity.Parameters["entity_path"];
            }
            Revision = revision;RefreshChrome();
        }
        public void UpdateImageDemands(IEnumerable<SceneEntity> entities,long revision)
        {
            if(imageDemandRevision==revision&&imageDemandPlaying==Playing)return;
            var current=entities.ToArray();
            imageDemands.Replace(current);
            imageDemandRevision=revision;imageDemandPlaying=Playing;
            if(!Playing)return;
            foreach(var entity in current.Where(entity=>entity.kind=="image"||entity.kind=="image_overlay_panel")) {
                if(pendingBySource.TryGetValue(entity.entity_idx,out var prior)&&Settled(prior))pendingBySource.Remove(entity.entity_idx);
                if(entity.blob_ids.Length>0&&Get(entity.blob_ids[0])==null&&!pendingBySource.ContainsKey(entity.entity_idx))pendingBySource[entity.entity_idx]=entity.blob_ids[0];
            }
        }
        void ClaimPendingImage(ulong id)
        {
            foreach(var source in imageDemands.SourcesFor(id))
                if(!pendingBySource.TryGetValue(source,out var pending)||Settled(pending))pendingBySource[source]=id;
        }
        void CompleteImageSources(ulong id,bool priority)
        {
            var consumers=imageDemands.SourcesFor(id).Concat(pendingBySource.Where(pair=>pair.Value==id).Select(pair=>pair.Key)).Distinct().ToArray();
            foreach(var source in consumers) {
                var primary=pendingBySource.TryGetValue(source,out var pending)&&pending==id;
                if(!priority||primary||panels.Values.Any(panel=>panel.Entity.entity_idx==source&&panel.Entity.blob_ids.Contains(id)))completedBySource[source]=id;
                if(primary)pendingBySource.Remove(source);
            }
        }
        public bool Apply(IEnumerable<ulong> references, BlobCache cache, int uploadBytes)
        {
            if(uploadBytes<0)throw new ArgumentOutOfRangeException(nameof(uploadBytes));
            var timer = Stopwatch.StartNew(); LastUploadBytes = 0;
            var required = new HashSet<ulong>(references);
            var sources=new HashSet<uint>(imageDemands.Sources);var priorityIds=new HashSet<ulong>(priorities.Values.SelectMany(ids=>ids));var work=new HashSet<ulong>(priorityIds);
            if(Playing)foreach(var entry in pendingBySource)if(sources.Contains(entry.Key))work.Add(entry.Value);
            foreach(var id in required) {
                var bytes=cache.Get(id);var existing=resources.TryGetValue(id,out var found)?found:null;
                if(bytes==null&&existing==null)continue;
                var consumers=imageDemands.SourcesFor(id);
                var mayRead=consumers.Length==0||!Playing||Get(id)!=null;
                foreach(var source in consumers) {
                    if(Playing&&Get(id)==null&&pendingBySource.TryGetValue(source,out var pending)&&!Settled(pending))work.Add(pending);
                    else mayRead=true;
                }
                if(mayRead)work.Add(id);
            }
            foreach(var source in pendingBySource.Keys.Where(source=>!sources.Contains(source)).ToArray())pendingBySource.Remove(source);
            foreach(var source in completedBySource.Keys.Where(source=>!sources.Contains(source)).ToArray())completedBySource.Remove(source);
            var protectedIds=new HashSet<ulong>(required.Concat(work));
            foreach(var borrowed in borrowers.Values)protectedIds.UnionWith(borrowed);
            if(Playing)protectedIds.UnionWith(completedBySource.Values);
            foreach(var panel in panels.Values)if(panel.PresentedComposition!=null)protectedIds.UnionWith(panel.PresentedComposition.RequiredIds);
            decoder.SetRequired(new HashSet<ulong>(work.Concat(decodeAhead)));
            foreach(var id in pendingInputs.Keys.Where(id=>!work.Contains(id)).ToArray())pendingInputs.Remove(id);
            foreach (var id in resources.Keys.Where(id => !protectedIds.Contains(id) && !resources[id].Complete).ToArray()) RemoveResource(id);
            foreach(var key in snapshots.Keys.Where(key=>!protectedIds.Contains(key.Item2)).ToArray())snapshots.Remove(key);
            var orderedWork=work.OrderBy(id=>priorityIds.Contains(id)?0:resources.TryGetValue(id,out var resource)&&!resource.Complete?1:2).ToArray();
            var uploadTimer=Stopwatch.StartNew();
            try
            {
                foreach (var id in orderedWork)
                {
                    if (Failure(id) != null) continue;
                    Resource r = null;
                    try
                    {
                        if (!resources.TryGetValue(id, out r))
                        {
                            var bytes = cache.Get(id);
                            if(!pendingInputs.TryGetValue(id,out var tile)){if(bytes==null)continue;tile=new ImageTile(bytes);}
                            var job = decoder.Get(id);
                            if (tile.Format != ImageTile.Rgba8)
                            {
                                if (job == null) { if((long)tile.Pixels*4>decoder.MaximumOutputBytes){failures[id]="Image exceeds bounded decoder staging capacity";continue;}if(decoder.Enqueue(id, tile)&&Playing){if(!priorityIds.Contains(id))ClaimPendingImage(id);pendingInputs[id]=tile;} continue; }
                                if (job.State == ImageDecodeQueue.Phase.Failed) { failures[id] = job.Error; continue; }
                                if (job.State != ImageDecodeQueue.Phase.Uploading) continue;
                            }
                            if (uploadBytes < tile.Width * 4 || LastUploadBytes>0&&uploadTimer.Elapsed.TotalMilliseconds >= applyMilliseconds) {ReplayTrace.Record(ReplayStage.UploadDeferred,resource:id,value:uploadBytes<tile.Width*4?1:2);continue;}
                            while (pixels + tile.Pixels > 16777216)
                            {
                                var victim = lru.First;
                                while (victim != null && protectedIds.Contains(victim.Value)) victim = victim.Next;
                                if (victim == null) throw new InvalidOperationException("Visible images exceed GPU texture budget");
                                RemoveResource(victim.Value);
                            }
                            var descriptor = new RenderTextureDescriptor(tile.Width,tile.Height) {graphicsFormat=GraphicsFormat.R8G8B8A8_SRGB,depthBufferBits=0,msaaSamples=1,useMipMap=false};
                            var texture = new RenderTexture(descriptor) {name="Rerun IMG",filterMode=FilterMode.Point,wrapMode=TextureWrapMode.Clamp};
                            try
                            {
                                if (!texture.Create()) throw new InvalidOperationException("Could not allocate image texture");
                                r = new Resource {Tile=tile,Texture=texture,Decoded=job?.Output};
                                resources.Add(id,r); lru.AddLast(id); pixels += tile.Pixels;
                                if(Playing&&!priorityIds.Contains(id))ClaimPendingImage(id);
                            }
                            catch { texture.Release(); Destroy(texture); throw; }
                        }
                        lru.Remove(id); lru.AddLast(id);
                        var wasComplete=r.Complete;
                        var rowBytes = r.Tile.Width*4;
                        while (!r.Complete && uploadBytes >= rowBytes && (LastUploadBytes==0||uploadTimer.Elapsed.TotalMilliseconds < applyMilliseconds))
                        {
                            // A pooled chunk is at most 1 MiB; check the shared time/byte allowance between chunks.
                            var chunkBytes=LastUploadBytes==0&&uploadTimer.Elapsed.TotalMilliseconds>=applyMilliseconds?Math.Max(rowBytes,64*1024):1048576;
                            var rows = Math.Min(r.Tile.Height-r.Rows, Math.Min(uploadBytes/rowBytes, Math.Max(1,chunkBytes/rowBytes)));
                            staging=Staging(r.Tile.Width,rows);
                            if(staging==null){ReplayTrace.Record(ReplayStage.UploadDeferred,resource:id,value:3);break;}
                            var count = rows*rowBytes;
                            if (r.Decoded != null) NativeArray<byte>.Copy(r.Decoded,r.Rows*rowBytes,staging.GetRawTextureData<byte>(),0,count);
                            else NativeArray<byte>.Copy(r.Tile.Frame,ImageTile.PixelsOffset+r.Rows*rowBytes,staging.GetRawTextureData<byte>(),0,count);
                            staging.Apply(false,false);
                            Graphics.CopyTexture(staging,0,0,0,0,r.Tile.Width,rows,r.Texture,0,0,0,r.Rows);
                            r.Rows += rows; uploadBytes -= count; LastUploadBytes += count;ReplayTrace.Record(ReplayStage.Upload,resource:id,value:count);
                        }
                        if(!r.Complete)ReplayTrace.Record(ReplayStage.UploadDeferred,resource:id,value:uploadBytes<rowBytes?1:2);
                        if (r.Complete) { if(!wasComplete)CompletedUploadCount++;r.Decoded=null; r.Tile.ReleaseEncodedInput(); decoder.Release(id);pendingInputs.Remove(id);
                            if(Playing)CompleteImageSources(id,priorityIds.Contains(id));
                        }
                    }
                    catch (Exception error)
                    {
                        if (resources.ContainsKey(id)) RemoveResource(id);
                        decoder.Release(id); failures[id]=error.Message;
                    }
                }
                return required.All(Settled);
            }
            finally { LastApplyMilliseconds=timer.Elapsed.TotalMilliseconds; }
        }
        readonly Dictionary<float,int> planeOrders=new Dictionary<float,int>();
        void UpdatePlaneOrders()
        {
            var values=panels.Values.SelectMany(panel=>new[]{panel.Composition,panel.PendingComposition,panel.PresentedComposition}).Where(value=>value!=null).SelectMany(value=>value.Rasters).Select(layer=>layer.DrawOrder).Distinct().OrderBy(value=>value).ToArray();
            if(values.Length>65536)throw new InvalidOperationException("Image draw-order residency exceeds65536distinctorders");planeOrders.Clear();for(int i=0;i<values.Length;i++)planeOrders[values[i]]=i-32768;
        }
        void LateUpdate()
        {
            UpdatePlaneOrders();
            var ordered = panels.OrderBy(p => p.Key.ViewId).ThenBy(p => p.Key.EntityIndex).Select(p => p.Value).ToArray();
            for (var i=0; i<ordered.Length; i++)
            {
                var panel=ordered[i];
                if(Ready(panel.Composition)){panel.PresentedEntity=panel.Entity;panel.PresentedComposition=panel.Composition;panel.PendingEntity=null;panel.PendingComposition=null;}
                else if(Ready(panel.PendingComposition)){panel.PresentedEntity=panel.PendingEntity;panel.PresentedComposition=panel.PendingComposition;panel.PendingEntity=null;panel.PendingComposition=null;}
                // A pending target does not invalidate an already complete front composition.
                if(Failed(panel.PendingComposition)){panel.PendingEntity=null;panel.PendingComposition=null;}
                if(panel.PendingEntity==null&&!Ready(panel.Composition)&&!Failed(panel.Composition)){panel.PendingEntity=panel.Entity;panel.PendingComposition=panel.Composition;}
                SetPriorityReferences(panel,(panel.PendingComposition??panel.Composition).RequiredIds);
                var id=panel.PresentedEntity?.blob_ids.FirstOrDefault()??0;var r=panel.PresentedEntity==null||panel.PresentedComposition.OverlayOnly?null:Get(id);
                if(panel.PresentedId!=(r==null?0:id))ReplayTrace.Record(ReplayStage.Presented,cursor:(long?)panel.Entity.Parameters["sample_time"]??0,resource:r==null?0:id,value:panel.Entity.view_id);
                panel.PresentedId=r==null?0:id;
                panel.Canvas.enabled = false;
                if (r == null&&panel.PresentedComposition?.OverlayOnly!=true)
                {
                    panel.RasterPlanes.Hide();panel.PlaneRenderer=null;panel.PlaneTexture=null;
                    continue;
                }
                // Two columns above the geometry; panels retain their own readable world size.
                var columns=Math.Min(2,ordered.Length);
                var position = new Vector3((i%2-(columns-1)*.5f)*.66f*theme.xrScale/1.6f,.62f+(i/2)*.50f*theme.xrScale/1.6f,0);
                var panelScale=.000625f*theme.xrScale;var layoutVisible=true;
                if (viewRects.TryGetValue(panel.Entity.view_id, out var rectangle))
                {
                    position = new Vector3((rectangle.center.x-.5f)*1.6f,.35f+(.5f-rectangle.center.y)*.9f,0);
                    panelScale=Mathf.Max(0,Mathf.Min(rectangle.width*1.6f/640,rectangle.height*.9f/480)*.94f);
                    layoutVisible=rectangle.width>0&&rectangle.height>0;
                }
                PanelMotion.SetViewPersistenceKey(panel.Root.transform,panel.Entity.view_id,"image",(string)panel.Entity.Parameters["entity_path"],"image:"+(string)panel.Entity.Parameters["entity_path"]+":"+panel.Entity.view_id);
                PanelMotion.ResolveSlot(motion,position,out var worldPosition,out var worldRotation);
                var animated=PanelMotion.Apply(panel.Root.transform,motion,worldPosition,worldRotation,panelScale,layoutVisible&&motion.requested&&panel.Entity.Parameters["panel_visible"]?.Value<bool>()!=false,i);
                panel.Chrome.Metadata.text=CameraAvailable?.Invoke(panel.Entity.Key)==true?"Look through camera":"";
                panel.Canvas.enabled=animated.Visibility!=WorkspaceVisibility.Hidden&&!ComposedViews.Contains(panel.Entity.view_id);panel.Group.alpha=animated.Opacity;
                if(!ComposedViews.Contains(panel.Entity.view_id))panel.Layers.Present(panel.PresentedEntity,panel.PresentedComposition,this,panel.Chrome.ContentRect);else panel.Layers.ResetPresentation();
                if(Playing)panel.Caption.text=((bool?)panel.Entity.Parameters["transcoded"]==true?"transcoded · ":"")+(panel.PresentedComposition.OverlayOnly?"2D overlays":ReferenceEquals(panel.PresentedEntity,panel.Entity)?$"{panel.Entity.rate.delivered_hz:0.#} Hz":"buffering · last frame");
                if(r!=null)DrawPlane(panel,r);else{panel.RasterPlanes.Hide();panel.PlaneRenderer=null;panel.PlaneTexture=null;}
            }
        }
        public void RenderSpatialPass(){foreach(var panel in panels.Values){var id=panel.PresentedId;var resource=id==0?null:Get(id);if(resource!=null)DrawPlane(panel,resource);}}
        void DrawPlane(Panel panel, Resource resource)
        {
            if (points == null) points = FindFirstObjectByType<PointRenderer>();
            if (material == null)
            {
                var shader = Shader.Find("RerunXR/ImagePlane");
                if (shader == null) throw new InvalidOperationException("RerunXR/ImagePlane shader is missing");
                ownedMaterial = material = new Material(shader) { name = "RerunXR image plane" };
            }
            var shown=panel.PresentedEntity??panel.Entity;
            var visible=points!=null&&points.Allows(panel.Entity.view_id)&&motion.ContentReady&&motion.Visibility!=WorkspaceVisibility.Hidden&&panel.Entity.Parameters["plane_visible"]?.Value<bool>()!=false;
            panel.RasterPlanes.Apply(shown,panel.PresentedComposition,this,points,material,visible,motion.Opacity,drawOrder=>planeOrders.TryGetValue(drawOrder,out var order)?order:0);
            panel.PlaneRenderer=panel.RasterPlanes.PrimaryRenderer;panel.PlaneTexture=panel.RasterPlanes.PrimaryTexture;
        }

        void OnDestroy()
        {
            ResetScene(); foreach(var texture in stagingPool.Values)RetireScratch(texture);stagingPool.Clear();staging=null;if (ownedMaterial != null) Destroy(ownedMaterial);
            if(ownedFilteredMaterial!=null)Destroy(ownedFilteredMaterial);decodeQueue?.Dispose();
        }
    }
}
