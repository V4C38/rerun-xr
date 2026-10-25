#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client
{
    public readonly struct PresentationKey : IEquatable<PresentationKey>
    {
        public uint ViewId { get; }
        public uint EntityIndex { get; }
        public PresentationKey(uint viewId, uint entityIndex) { ViewId = viewId; EntityIndex = entityIndex; }
        public bool Equals(PresentationKey other) => ViewId == other.ViewId && EntityIndex == other.EntityIndex;
        public override bool Equals(object? other) => other is PresentationKey key && Equals(key);
        public override int GetHashCode() => unchecked((int)(ViewId * 397) ^ (int)EntityIndex);
        public override string ToString() => $"{ViewId}:{EntityIndex}";
    }
    public sealed class Rate { public double delivered_hz; public double source_hz; }
    public sealed class Density { public long delivered; public long source; public string unit = "points"; }
    public class ScenePart
    {
        public string kind = "points";
        public WorldLabel[] labels = Array.Empty<WorldLabel>();
        public ulong[] resource_blob_ids = Array.Empty<ulong>();
        public ulong[] blob_ids = Array.Empty<ulong>(); public float[] pos = new float[3];
        public float[] quat = new float[] { 0, 0, 0, 1 }; public float[] scale = new float[] { 1, 1, 1 };
        public Rate rate = new Rate(); public Density density = new Density();
        [JsonProperty("params")] public JObject Parameters = new JObject();
        public bool Reduced => rate.delivered_hz < rate.source_hz || density.delivered < density.source;
        internal void CopyDetachedTo(ScenePart result)
        {
            result.kind=kind;result.blob_ids=(ulong[])blob_ids.Clone();result.resource_blob_ids=(ulong[])resource_blob_ids.Clone();
            result.pos=(float[])pos.Clone();result.quat=(float[])quat.Clone();result.scale=(float[])scale.Clone();
            result.rate=new Rate{delivered_hz=rate.delivered_hz,source_hz=rate.source_hz};
            result.density=new Density{delivered=density.delivered,source=density.source,unit=density.unit};
            result.Parameters=(JObject)Parameters.DeepClone();
            result.labels=labels.Select(value=>new WorldLabel{anchor=(float[])value.anchor.Clone(),rgba=(byte[])value.rgba.Clone(),text=value.text,height_world=value.height_world,source_instance=value.source_instance,pose_index=value.pose_index}).ToArray();
        }
        internal ScenePart DetachedPart(){var result=new ScenePart();CopyDetachedTo(result);return result;}
    }
    public sealed class SceneEntity : ScenePart
    {
        [JsonIgnore] public PresentationKey Key => new PresentationKey(view_id, entity_idx);
        public uint entity_idx; public uint view_id;
        [JsonIgnore] public ulong? SelectionOffer; [JsonIgnore] public long? SelectionTime;
        public ScenePart[] attachments = Array.Empty<ScenePart>();
        internal SceneEntity DetachedEntity()
        {
            // Selection fields are derived by SceneState.Apply, not serialized source fields.
            var result=new SceneEntity{entity_idx=entity_idx,view_id=view_id,
                attachments=attachments.Select(part=>part.DetachedPart()).ToArray()};
            CopyDetachedTo(result);return result;
        }
        internal SceneEntity WithPart(ScenePart part) => new SceneEntity {
            entity_idx = entity_idx, view_id = view_id, kind = part.kind, SelectionOffer=SelectionOffer, SelectionTime=SelectionTime,
            blob_ids = part.blob_ids, resource_blob_ids = part.resource_blob_ids, pos = part.pos, quat = part.quat, scale = part.scale,
            rate = part.rate, density = part.density, labels = part.labels, Parameters = part.Parameters };
    }
    public sealed class SceneSnapshot
    {
        public string? timeline; public long? t;
        public JToken? selection_offer;
        public string type = "scene"; public SceneEntity[] entities = Array.Empty<SceneEntity>();
        public ulong[] prefetch = Array.Empty<ulong>(); public uint[] decimated = Array.Empty<uint>();
        public JArray pinholes = new JArray();
        public JObject class_rates = new JObject();
        public double min_rate = 1;
        public int max_labels = 200;
        public int splat_gpu_bytes=256*1024*1024;public int max_splats=1000000,max_splat_sh_degree;
        public int volume_gpu_bytes=128*1024*1024;
        internal SceneSnapshot DetachedMetadata()=>new SceneSnapshot{timeline=timeline,t=t,type=type,
            selection_offer=selection_offer?.DeepClone(),prefetch=(ulong[])prefetch.Clone(),decimated=(uint[])decimated.Clone(),
            pinholes=(JArray)pinholes.DeepClone(),class_rates=(JObject)class_rates.DeepClone(),min_rate=min_rate,max_labels=max_labels,
            splat_gpu_bytes=splat_gpu_bytes,max_splats=max_splats,max_splat_sh_degree=max_splat_sh_degree,volume_gpu_bytes=volume_gpu_bytes};
    }
    public sealed class SceneState
    {
        readonly bool allowLargeF16Volumes;
        public SceneState(bool allowLargeF16Volumes=false){this.allowLargeF16Volumes=allowLargeF16Volumes;}
        public IReadOnlyDictionary<PresentationKey, SceneEntity> Entities => entities;
        public string? Timeline { get; private set; }
        public long? Cursor { get; private set; }
        public ulong? SelectionOffer {get;private set;}
        public bool MatchesCursor(string timeline, long cursor) => Timeline == null || (Timeline == timeline && Cursor == cursor);
        public JArray Pinholes { get; private set; } = new JArray();
        public IReadOnlyDictionary<string,int> ClassRates { get; private set; } = new Dictionary<string,int>();
        public double MinimumRate { get; private set; } = 1;
        public int MaximumLabels { get; private set; } = 200;
        public int SplatGpuBytes{get;private set;}=256*1024*1024;public int MaximumSplats{get;private set;}=1000000;public int MaximumSplatDegree{get;private set;}
        public int VolumeGpuBytes {get;private set;}=128*1024*1024;
        public IReadOnlyList<SceneEntity> Representations { get; private set; } = Array.Empty<SceneEntity>();
        Dictionary<PresentationKey, SceneEntity> entities = new Dictionary<PresentationKey, SceneEntity>();
        public void Reset(){entities=new Dictionary<PresentationKey,SceneEntity>();Representations=Array.Empty<SceneEntity>();Pinholes=new JArray();Timeline=null;Cursor=null;SelectionOffer=null;ClassRates=new Dictionary<string,int>();}
        public void Apply(SceneSnapshot snapshot, BlobCache? blobs = null)
        {
            if ((snapshot.timeline == null) != !snapshot.t.HasValue || snapshot.timeline != null && string.IsNullOrWhiteSpace(snapshot.timeline)) throw new InvalidDataException("Invalid scene cursor identity");
            if(snapshot.entities==null || snapshot.pinholes==null)throw new InvalidDataException("Invalid scene collections");
            if(snapshot.max_labels<1 || snapshot.max_labels>200)throw new InvalidDataException("Invalid visible label budget");
            if(snapshot.volume_gpu_bytes<8*1024*1024||snapshot.volume_gpu_bytes>(allowLargeF16Volumes?256:128)*1024*1024)throw new InvalidDataException("Invalid volume GPU budget");
            if(snapshot.splat_gpu_bytes<8*1024*1024||snapshot.splat_gpu_bytes>256*1024*1024||snapshot.max_splats<1||snapshot.max_splats>1000000||snapshot.max_splat_sh_degree<0||snapshot.max_splat_sh_degree>3)throw new InvalidDataException("Invalid splat budget acknowledgement");
            long renderedSplats=0;
            var audioCount=0;long audioBytes=0;
            var labelCount=0; var labelBytes=0;var documentBytes=0;var graphBytes=0;var graphViews=new HashSet<uint>();var tableViews=new HashSet<uint>();var geoViews=new HashSet<uint>();var categoryViews=new HashSet<uint>();int categoryBytes=0,barVertices=0;
            var caps = new Dictionary<string,int>();
            if (snapshot.class_rates == null || double.IsNaN(snapshot.min_rate) || double.IsInfinity(snapshot.min_rate) || snapshot.min_rate < 1 || snapshot.min_rate > 2) throw new InvalidDataException("Invalid scene rate floor");
            foreach (var name in new[] { "points", "images", "depth", "meshes", "splats", "volumes", "transforms", "video_transcoded", "graphs", "geo" })
            {
                var value = snapshot.class_rates[name]; if (value == null) continue;
                var maximum = name == "transforms" ? 30 : (name == "meshes" || name=="volumes") ? 2 : (name == "depth" || name == "splats" || name == "graphs" || name=="geo" || name == "video_transcoded") ? 5 : 10;
                if (value.Type != JTokenType.Integer || !int.TryParse(value.ToString(Formatting.None), NumberStyles.Integer, CultureInfo.InvariantCulture, out var cap) || cap < snapshot.min_rate || cap > maximum) throw new InvalidDataException("Invalid scene class rate");
                caps[name] = cap;
            }
            var replacement = new Dictionary<PresentationKey, SceneEntity>();
            var representations = new List<SceneEntity>();
            long axisFrames=0;
            foreach (var source in snapshot.entities)
            {
                if (source == null || source.attachments == null || source.attachments.Length > 16 || replacement.ContainsKey(source.Key))
                    throw new InvalidDataException("Invalid scene identity or attachments");
                var kinds = new HashSet<string>();
                var parts = new[] { source }.Concat(source.attachments.Select(part => part == null ? throw new InvalidDataException("Null attachment") : source.WithPart(part)));
                foreach (var entity in parts)
                {
                    if (string.IsNullOrEmpty(entity.kind) || !kinds.Add(entity.kind) || entity.blob_ids == null || entity.resource_blob_ids == null || entity.Parameters == null ||
                        entity.pos == null || entity.quat == null || entity.scale == null || entity.rate == null || entity.density == null ||
                        entity.pos.Length != 3 || entity.quat.Length != 4 || entity.scale.Length != 3 ||
                        entity.pos.Concat(entity.quat).Concat(entity.scale).Any(value => float.IsNaN(value) || float.IsInfinity(value)))
                        throw new InvalidDataException("Invalid scene representation");
                _ = ViewContext.Read(entity.Parameters);
                if(entity.labels==null)throw new InvalidDataException("Invalid label collection");
                foreach(var label in entity.labels){if(label==null)throw new InvalidDataException("Null label");labelBytes+=label.Validate();labelCount++;}
                if(labelCount>4096||labelBytes>1024*1024)throw new InvalidDataException("Label candidates exceed scene residency limit");
                if(entity.kind=="panel_diagnostic")PanelJson.Text(entity.Parameters["reason"],4096);
                if(entity.kind=="text_document" && entity.Parameters["document"]?.Type!=JTokenType.Null && entity.Parameters["document"]!=null) {var doc=RecordedDocument.Read(entity.Parameters["document"]!);if(doc.EntityIndex!=entity.entity_idx)throw new InvalidDataException("Document source identity differs");documentBytes+=System.Text.Encoding.UTF8.GetByteCount(doc.Text);if(documentBytes>1024*1024)throw new InvalidDataException("Visible documents exceed1MiB");}
                if(entity.kind=="series" && entity.Parameters["channels"]?.Type!=JTokenType.Null && entity.Parameters["channels"]!=null){var channels=PlotChannelStyle.Read(entity.Parameters["channels"]!);foreach(var id in entity.blob_ids){var bytes=blobs?.Get(id);if(bytes!=null){var tile=new SeriesTile(bytes);if(tile.ViewId!=entity.view_id||!tile.Series.Select(series=>series.SeriesIndex).OrderBy(id=>id).SequenceEqual(channels.Select(channel=>channel.SeriesIndex).OrderBy(id=>id)))throw new InvalidDataException("Plot source metadata does not match SERS resource");}}}
                if(entity.kind=="splats"){var p=SplatParameters.Read(entity.Parameters);renderedSplats+=p.rendered_splats;if(renderedSplats>snapshot.max_splats||p.delivered_degree>snapshot.max_splat_sh_degree||entity.blob_ids.Length<1||entity.blob_ids.Length>16)throw new InvalidDataException("Splat scene exceeds acknowledged admission");if(blobs!=null&&entity.blob_ids.All(id=>blobs.Get(id)!=null))p.Validate(entity.blob_ids.Select(id=>new SplatTile(blobs.Get(id)!)).ToArray());}
                if(entity.kind=="audio"){if(++audioCount>8||entity.resource_blob_ids.Length!=0)throw new InvalidDataException("Audio voice admission exceeded");var audio=new RecordedAudio(entity.view_id,entity.entity_idx,entity.Parameters["audio"]as JObject??throw new InvalidDataException("Missing audio metadata"));if(!entity.blob_ids.OrderBy(id=>id).SequenceEqual(audio.Chunks.Select(c=>c.BlobId).Concat(new[]{audio.WaveformBlobId}).OrderBy(id=>id)))throw new InvalidDataException("Audio resource directory differs from metadata");foreach(var chunk in audio.Chunks){audioBytes+=40L+chunk.Frames*4;if(audioBytes>8*1024*1024)throw new InvalidDataException("Audio PCM8MiB admission exceeded");var raw=blobs?.Get(chunk.BlobId);if(raw!=null){var pcm=new PcmTile(raw);if(pcm.FrameCount!=chunk.Frames)throw new InvalidDataException("Audio frame count differs from resource");_=new PcmChunk(chunk.Index,audio.StartNs,pcm);}}var waveBytes=blobs?.Get(audio.WaveformBlobId);if(waveBytes!=null){if(waveBytes.Length>24+20+640*16)throw new InvalidDataException("Audio waveform exceeds640buckets");audio.ValidateWaveform(blobs!.GetAudioWave(audio)!);}}
                if(entity.kind=="table"){if(!tableViews.Add(entity.view_id)||tableViews.Count>8||entity.blob_ids.Length!=0||entity.resource_blob_ids.Length!=0)throw new InvalidDataException("Table panel resource/admission invalid");_=TablePanel.Read(entity.view_id,entity.entity_idx,entity.Parameters["table"]as JObject);}
                if(entity.kind=="geo"){if(!geoViews.Add(entity.view_id)||geoViews.Count>8||entity.blob_ids.Length!=0||entity.resource_blob_ids.Length!=0)throw new InvalidDataException("Invalid map presentation admission");_=StrictJson.Unsigned64(entity.Parameters["geo_revision"]);if(!(entity.Parameters["member_ids"]is JArray ids)||ids.Count==0||ids.Count>8192||ids.Select(v=>GeoPanel.UInt(v,"member")).Distinct().Count()!=ids.Count||!ids.Any(v=>GeoPanel.UInt(v,"member")==entity.entity_idx))throw new InvalidDataException("Invalid map source membership");}
                if(entity.kind=="states"||entity.kind=="bars"){
                    if(!categoryViews.Add(entity.view_id)||categoryViews.Count>8||entity.blob_ids.Length!=0||entity.resource_blob_ids.Length!=0)throw new InvalidDataException("Categorical resource/admission invalid");
                    var data=entity.Parameters["categorical"]as JObject;categoryBytes+=PanelJson.Utf8Size(data?.ToString(Formatting.None)??"");if(categoryBytes>4*1024*1024)throw new InvalidDataException("Categorical metadata exceeds4MiB");
                    if(entity.kind=="states")_=StateTimelinePanel.Parse(entity.view_id,entity.entity_idx,data);else{var bars=BarChartPanel.Parse(entity.view_id,entity.entity_idx,data);barVertices+=bars.Charts.Sum(c=>c.Bars.Length*4);if(barVertices>32768)throw new InvalidDataException("Categorical bar vertices exceed bound");}
                }
                if(entity.kind=="graph"){if(!graphViews.Add(entity.view_id)||graphViews.Count>16||entity.blob_ids.Length!=0||entity.resource_blob_ids.Length!=0)throw new InvalidDataException("Graph panel resource/admission invalid");var graph=entity.Parameters["graph"] as JObject;graphBytes+=System.Text.Encoding.UTF8.GetByteCount(graph?.ToString(Formatting.None)??"");if(graphBytes>2*1024*1024)throw new InvalidDataException("Graph metadata exceeds2MiB");_=GraphPanel.Parse(entity.view_id,entity.entity_idx,graph);}
                if(entity.kind=="tensor_panel"){if(entity.blob_ids.Length!=1)throw new InvalidDataException("Tensor needs one scalar IMG resource");var tensor=new TensorParameters(entity.Parameters);var scalarBytes=blobs?.Get(entity.blob_ids[0]);if(scalarBytes!=null)tensor.Validate(new ScalarImageTile(scalarBytes));}
                if(entity.kind=="volume"){if(entity.blob_ids.Length!=1)throw new InvalidDataException("Volume presentation needs one VOLM blob");var volume=VolumeParameters.Read(entity.Parameters);var bytes=blobs?.Get(entity.blob_ids[0]);if(bytes!=null)volume.Validate(new VolumeTile(bytes));}
                if (entity.kind == "voxel_grid") VoxelParameters.Read(entity.Parameters).ValidateReferences(entity.blob_ids);
                if (entity.kind == "grid_map") GridParameters.Read(entity.Parameters, entity.blob_ids);
                if(entity.kind=="mesh") {var draws=MeshDrawParameters.Read(entity.Parameters,entity.blob_ids,entity.resource_blob_ids);foreach(var id in entity.blob_ids){var bytes=blobs?.Get(id);if(bytes!=null)draws.ValidateTile(id,MeshTile.ReadImmutable(bytes), poseId => { var poseBytes=blobs?.Get(poseId);return poseBytes==null?null:new PoseWire(poseBytes); });}}
                if(entity.kind=="points"||entity.kind=="lines"||entity.kind=="skeleton"||entity.kind=="instances") PoseDrawParameters.Read(entity.Parameters,entity.resource_blob_ids);
                if(entity.kind=="lines"){var axes=AxisPresentation.ReadDraws(entity.Parameters,entity.blob_ids);if(axes.Length>0){axisFrames+=axes.Sum(draw=>(long)draw.Value.RootFromAxes.Length);if(axisFrames>AxisPresentation.MaximumFrames)throw new InvalidDataException("Aggregate transform axes frame admission exceeded");}}
                if((entity.kind=="image"||entity.kind=="image_overlay_panel")&&(entity.Parameters["image_layers"]!=null||entity.Parameters["overlay_layers"]!=null)) ImageComposition.Read(entity.Parameters,entity.blob_ids,entity.resource_blob_ids);
                if (entity.kind == "depth" || entity.kind == "depth_panel")
                {
                    if(entity.kind=="depth"&&entity.Parameters["depth_samples"]!=null){foreach(var sample in DepthSamples.Read(entity)){var projection=DepthProjection.Read(sample.Parameters);var data=blobs?.Get(sample.Blob);if(data!=null)projection.Validate(new DepthTile(data));}}
                    else {
                    if(entity.blob_ids.Length!=1)throw new InvalidDataException("Depth presentation needs one DPTH blob");
                    var depth=entity.kind=="depth"?DepthProjection.Read(entity.Parameters):null;
                    if(entity.Parameters["color_blob_id"] is JToken reference && reference.Type!=JTokenType.Null)
                    {
                        var colorId=StrictJson.Unsigned64(reference);
                        if(!entity.resource_blob_ids.Contains(colorId))throw new InvalidDataException("Registered color blob is not a declared resource");
                    }
                    var panel=entity.kind=="depth_panel"?DepthPanelParameters.Read(entity.Parameters):null;
                    var bytes=blobs?.Get(entity.blob_ids[0]);
                    if(bytes!=null) {var tile=new DepthTile(bytes);depth?.Validate(tile);panel?.Validate(tile);}
                    }
                }
                if (entity.kind == "image")
                {
                    var resolution = entity.Parameters["resolution"] as JArray;
                    var opacity = entity.Parameters["opacity"];
                    if (entity.blob_ids.Length != 1 || resolution == null || resolution.Count != 2 ||
                        resolution[0].Type != JTokenType.Integer || resolution[1].Type != JTokenType.Integer ||
                        resolution[0].Value<long>() < 1 || resolution[0].Value<long>() > 4096 || resolution[1].Value<long>() < 1 || resolution[1].Value<long>() > 4096 ||
                        resolution[0].Value<long>() * resolution[1].Value<long>() > 921600 || opacity == null || (opacity.Type != JTokenType.Float && opacity.Type != JTokenType.Integer) ||
                        double.IsNaN(opacity.Value<double>()) || opacity.Value<double>() < 0 || opacity.Value<double>() > 1 || (int?)entity.Parameters["filter"] < 1 || (int?)entity.Parameters["filter"] > 3 || entity.Parameters["filter"]?.Type != JTokenType.Integer)
                        throw new InvalidDataException("Invalid image panel parameters");
                    var plane = entity.Parameters["image_plane"];
                    if (plane != null && plane.Type != JTokenType.Null)
                    {
                        if (plane is not JArray corners || corners.Count != 4 || entity.Parameters["camera_path"]?.Type != JTokenType.String)
                            throw new InvalidDataException("Invalid camera image plane");
                        foreach (var corner in corners)
                        {
                            if (corner is not JArray xyz || xyz.Count != 3 || xyz.Any(value => (value.Type != JTokenType.Float && value.Type != JTokenType.Integer) || double.IsNaN(value.Value<double>()) || double.IsInfinity(value.Value<double>())))
                                throw new InvalidDataException("Invalid camera image plane");
                        }
                    }
                }
                    if(entity.Parameters["radius_scale"] is JToken radiusScale){if(entity.kind!="lines"&&entity.kind!="skeleton"&&!(entity.kind=="instances"&&entity.Parameters["arrow_radii"]?.Type==JTokenType.Boolean&&entity.Parameters["arrow_radii"]!.Value<bool>())||radiusScale.Type!=JTokenType.Float&&radiusScale.Type!=JTokenType.Integer||double.IsNaN(radiusScale.Value<double>())||double.IsInfinity(radiusScale.Value<double>())||radiusScale.Value<double>()<0||radiusScale.Value<double>()>float.MaxValue)throw new InvalidDataException("Invalid LINE source radius scale");}
                    if(entity.Parameters["entity_rate"]is JObject entityRate){var declared=new EntityRate(entityRate);if(!caps.TryGetValue(declared.Class,out var classCap)||classCap!=declared.ClassCap)throw new InvalidDataException("Entity override class cap differs from scene acknowledgement");}
                    representations.Add(entity);
                }
                replacement.Add(source.Key, source);
            }
            ulong? offered=snapshot.selection_offer==null||snapshot.selection_offer.Type==JTokenType.Null?null:StrictJson.Unsigned64(snapshot.selection_offer);if(offered==0)throw new InvalidDataException("Invalid selection offer identity");
            foreach(var representation in representations){representation.SelectionOffer=offered;representation.SelectionTime=snapshot.t;}
            entities = replacement;
            SelectionOffer=offered;
            Timeline = snapshot.timeline; Cursor = snapshot.t;
            Representations = representations;
            Pinholes = snapshot.pinholes;
            ClassRates = caps; MinimumRate = snapshot.min_rate; MaximumLabels = snapshot.max_labels;SplatGpuBytes=snapshot.splat_gpu_bytes;MaximumSplats=snapshot.max_splats;MaximumSplatDegree=snapshot.max_splat_sh_degree; VolumeGpuBytes=snapshot.volume_gpu_bytes;
        }
    }
    public sealed class BlobCache
    {
        sealed class Entry { public SeriesTile? AudioWave; public byte[] Bytes=Array.Empty<byte>();public LinkedListNode<ulong> Node=null!; }
        readonly long limit;readonly Dictionary<ulong,Entry> entries=new Dictionary<ulong,Entry>();
        readonly LinkedList<ulong> lru=new LinkedList<ulong>();readonly HashSet<ulong> required=new HashSet<ulong>(),speculative=new HashSet<ulong>();
        readonly HashSet<ulong> audioWaves=new HashSet<ulong>();
        public int AudioWaveResourceCount=>audioWaves.Count;
        public SeriesTile? GetAudioWave(RecordedAudio audio){var bytes=Get(audio.WaveformBlobId);if(bytes==null)return null;var entry=entries[audio.WaveformBlobId];if(entry.AudioWave==null){if(bytes.Length>24+20+640*16||audioWaves.Count>=16)throw new InvalidDataException("Audio waveform staging bound exceeded");var tile=new SeriesTile(bytes);audio.ValidateWaveform(tile);entry.AudioWave=tile;audioWaves.Add(audio.WaveformBlobId);}else audio.ValidateWaveform(entry.AudioWave);return entry.AudioWave;}
        public long Bytes{get;private set;}public long SpeculativeBytes{get;private set;}
        public BlobCache(long maxBytes){if(maxBytes<=0)throw new ArgumentOutOfRangeException(nameof(maxBytes));limit=maxBytes;}
        public void SetRequired(IEnumerable<ulong> ids){required.Clear();required.UnionWith(ids);foreach(var id in audioWaves.Where(id=>!required.Contains(id)).ToArray()){if(entries.TryGetValue(id,out var entry))entry.AudioWave=null;audioWaves.Remove(id);}foreach(var id in speculative.Where(required.Contains).ToArray()){SpeculativeBytes-=entries[id].Bytes.LongLength;speculative.Remove(id);}}
        public byte[]? Get(ulong id){if(!entries.TryGetValue(id,out var entry))return null;lru.Remove(entry.Node);lru.AddLast(entry.Node);return entry.Bytes;}
        void Remove(ulong id){audioWaves.Remove(id);var entry=entries[id];Bytes-=entry.Bytes.LongLength;if(speculative.Remove(id))SpeculativeBytes-=entry.Bytes.LongLength;lru.Remove(entry.Node);entries.Remove(id);}
        void Insert(ulong id,byte[] bytes){entries.Add(id,new Entry{Bytes=bytes,Node=lru.AddLast(id)});Bytes+=bytes.LongLength;}
        public bool TryAddPrefetch(ulong id,byte[] bytes,long allowance=BoundedPrefetch.MaximumBytes)
        {
            if(allowance<0||allowance>BoundedPrefetch.MaximumBytes)throw new ArgumentOutOfRangeException(nameof(allowance));
            if(required.Contains(id)){Add(id,bytes);return true;}if(entries.ContainsKey(id))return true;if(bytes.LongLength>allowance||bytes.LongLength>limit)return false;
            // Speculation can recycle speculation; it cannot evict a retained
            // source/static/current blob simply to fill a future query window.
            if(Bytes+bytes.LongLength-SpeculativeBytes>limit)return false;
            for(var node=lru.First;(SpeculativeBytes+bytes.LongLength>allowance||Bytes+bytes.LongLength>limit)&&node!=null;){var next=node.Next;if(speculative.Contains(node.Value))Remove(node.Value);node=next;}
            Insert(id,bytes);speculative.Add(id);SpeculativeBytes+=bytes.LongLength;return true;
        }
        public void Add(ulong id,byte[] bytes)
        {
            if(entries.TryGetValue(id,out var existing)){if(speculative.Remove(id))SpeculativeBytes-=existing.Bytes.LongLength;return;}
            if(bytes.LongLength>limit)throw new InvalidDataException("Blob exceeds cache budget");long reclaimable=0;foreach(var item in entries)if(!required.Contains(item.Key))reclaimable+=item.Value.Bytes.LongLength;
            if(Bytes+bytes.LongLength-reclaimable>limit)throw new InvalidDataException("Visible blobs exceed cache budget; request a lower server budget");
            for(var node=lru.First;Bytes+bytes.LongLength>limit&&node!=null;){var next=node.Next;if(!required.Contains(node.Value))Remove(node.Value);node=next;}Insert(id,bytes);
        }
    }
    public sealed class TimeSnapshot
    {
        public string timeline = ""; public long t; public string mode = "paused"; public double speed = 1; public double ts_server;
    }
    public sealed class TimelineView
    {
        public TimeSnapshot Current { get; private set; } = new TimeSnapshot();
        public double ServerOffset { get; private set; }
        public void Synchronize(double echoedClient, double server, double receivedClient) => ServerOffset = server - (echoedClient + receivedClient) * 0.5;
        public void Apply(TimeSnapshot snapshot) { if (snapshot==null || (snapshot.mode!="paused" && snapshot.mode!="playing" && snapshot.mode!="follow_live") || !PlaybackRates.IsSupported(snapshot.speed) || double.IsNaN(snapshot.ts_server) || double.IsInfinity(snapshot.ts_server)) throw new InvalidDataException("Invalid authoritative time"); Current = snapshot; }
        public long Cursor(double nowClient, bool temporal, double playbackRate = 30)
        {
            if (Current.mode != "playing") return Current.t;
            var delta = (nowClient + ServerOffset - Current.ts_server) * Current.speed * (temporal ? 1e9 : playbackRate);
            return checked(Current.t + (long)delta);
        }
    }
    public sealed class BudgetGovernor
    {
        public double MinRate { get; }
        public BudgetGovernor(double minRate = 1) { if (minRate <= 0 || double.IsNaN(minRate)) throw new ArgumentOutOfRangeException(nameof(minRate)); MinRate = minRate; }
        public double SuggestedRate(double current, double cpuMs, double gpuMs, double targetMs) =>
            Math.Max(MinRate, Math.Max(cpuMs, gpuMs) > targetMs ? Math.Floor(current * 0.8) : current);
        public string RequestPointsRate(double rate) => JsonConvert.SerializeObject(new { type = "budget_request", rates = new { points = Math.Max(MinRate, Math.Floor(rate)) } }) + "\n";
    }
}
