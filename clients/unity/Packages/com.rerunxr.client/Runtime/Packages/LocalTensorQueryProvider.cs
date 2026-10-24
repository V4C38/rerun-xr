#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Replay;

namespace RerunXR.Client.Packages
{
    /// <summary>Original full-resolution f16 volume values feed bounded view-local scalar slices.
    /// Source bytes remain borrowed from the prepared candidate's charged resource lease.</summary>
    public sealed class LocalTensorQueryProvider
    {
        sealed class Source
        {
            internal PresentationKey Key;
            internal string Path="",Timeline="",RowId="";
            internal long? SampleTime;
            internal bool Static;
            internal ulong Blob;
            internal JArray Dimensions=null!,Range=null!;
            internal JObject Controls=null!;
        }
        readonly Dictionary<PresentationKey,Source> sources;
        LocalTensorQueryProvider(Dictionary<PresentationKey,Source> sources){this.sources=sources;}
        public static async Task<LocalTensorQueryProvider> OpenAsync(IPackageStore store,CancellationToken cancellation)
        {
            if(!store.Manifest.RequiredFeatures.Contains("tensor_rows_v1"))throw new InvalidDataException("Tensor query feature was not declared");
            var file=store.Manifest.Files.Values.SingleOrDefault(f=>f.Path=="queries/tensors.json")??throw new InvalidDataException("Missing original tensor catalogue");
            if(file.Length>PackageManifest.MaximumJsonBytes)throw new InvalidDataException("Tensor catalogue exceeds admission");
            var root=PackageManifest.ParseObject(await store.ReadAsync(file.Id,0,(int)file.Length,cancellation).ConfigureAwait(false));
            if(PackageManifest.UInt(root["schema"])!=1)throw new InvalidDataException("Unsupported tensor query schema");
            if(root["store_id"]!=null&&(string?)root["store_id"]!=store.Manifest.StoreId||root["source_sha256"]!=null&&(string?)root["source_sha256"]!=(string?)store.Manifest.Metadata["source_sha256"])throw new InvalidDataException("Tensor catalogue/source mismatch");
            var recordingFile=store.Manifest.Files.Values.SingleOrDefault(f=>f.Path=="metadata/recording.json")??throw new InvalidDataException("Missing original tensor recording catalogue");
            if(recordingFile.Length>PackageManifest.MaximumJsonBytes)throw new InvalidDataException("Original recording catalogue exceeds admission");
            var recording=PackageManifest.ParseObject(await store.ReadAsync(recordingFile.Id,0,(int)recordingFile.Length,cancellation).ConfigureAwait(false));
            if((string?)recording["store_id"]!=store.Manifest.StoreId)throw new InvalidDataException("Original tensor recording identity mismatch");
            var entries=PackageManifest.Array(root["sources"]);if(entries.Count>4)throw new InvalidDataException("Too many original tensor views");
            var result=new Dictionary<PresentationKey,Source>();
            foreach(var entry in entries)
            {
                var source=new Source{Key=new PresentationKey(PackageManifest.UInt(entry["view_id"]),PackageManifest.UInt(entry["entity_idx"])),Path=PackageManifest.Text(entry["entity_path"],4096),Timeline=PackageManifest.Text(entry["timeline"],4096),RowId=PackageManifest.Text(entry["row_id"],32),Blob=BlobId(entry["blob_id"])};
                if(!store.Manifest.Timelines.Contains(source.Timeline)||!source.Path.StartsWith("/",StringComparison.Ordinal)||source.RowId.Length!=32||source.RowId.Any(c=>!(c>='0'&&c<='9'||c>='a'&&c<='f'))||PackageManifest.Text(entry["encoding"],32)!="volume_f16"||PackageManifest.Text(entry["component"],128)!="Volume3D:values")throw new InvalidDataException("Invalid original tensor binding");
                if(entry["static_data"]?.Type!=JTokenType.Boolean)throw new InvalidDataException("Missing original tensor lifetime");source.Static=(bool)entry["static_data"]!;
                if(entry["sample_time"]?.Type!=JTokenType.Null){var time=PackageManifest.Text(entry["sample_time"],21);if(!long.TryParse(time,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var parsed))throw new InvalidDataException("Invalid original tensor sample time");source.SampleTime=parsed;}
                var originalEntity=PackageManifest.Array(recording["entities"]).SingleOrDefault(e=>PackageManifest.UInt(e["entity_idx"])==source.Key.EntityIndex);
                if(originalEntity==null||(string?)originalEntity["path"]!=source.Path)throw new InvalidDataException("Tensor catalogue relabelled an original entity");
                if(source.SampleTime.HasValue)
                {
                    var originalTimeline=PackageManifest.Array(recording["timelines"]).SingleOrDefault(t=>(string?)t["name"]==source.Timeline)??throw new InvalidDataException("Tensor source clock is not recorded");
                    var range=PackageManifest.Array(originalTimeline["range"]);
                    if(range.Count!=2||source.SampleTime<PackageManifest.Integer(range[0])||source.SampleTime>PackageManifest.Integer(range[1]))throw new InvalidDataException("Tensor sample time is outside original recording bounds");
                }
                if(source.Static==source.SampleTime.HasValue)throw new InvalidDataException("Tensor lifetime differs from original sample");
                source.Dimensions=(JArray)PackageManifest.Array(entry["dimensions"]).DeepClone();source.Range=(JArray)PackageManifest.Array(entry["value_range"]).DeepClone();
                if(source.Dimensions.Count!=3||source.Range.Count!=2||entry["default_controls"] is not JObject controls)throw new InvalidDataException("Invalid original volume tensor shape/defaults");
                source.Controls=(JObject)controls.DeepClone();_=Parameters(source,source.Controls);
                if(!result.TryAdd(source.Key,source))throw new InvalidDataException("Duplicate original tensor view binding");
            }
            return new LocalTensorQueryProvider(result);
        }
        static ulong BlobId(JToken? value)
        {
            var text=PackageManifest.Text(value,20);
            if(!ulong.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out var id)||id.ToString(CultureInfo.InvariantCulture)!=text)throw new InvalidDataException("Invalid tensor resource id");
            return id;
        }
        public bool Contains(PresentationKey key)=>sources.ContainsKey(key);
        public void ValidateControls(PresentationKey key,JObject controls)
        {
            if(!sources.TryGetValue(key,out var source))throw new ArgumentException("Original tensor view is unavailable");
            _=Parameters(source,controls);
        }
        static JObject Parameters(Source source,JObject controls)
        {
            if(controls==null||System.Text.Encoding.UTF8.GetByteCount(controls.ToString(Formatting.None))>65536||controls.Properties().Any(p=>p.Name!="selection"&&p.Name!="colormap"&&p.Name!="gamma"&&p.Name!="filter"&&p.Name!="value_range")||controls["selection"] is not JObject requested)throw new InvalidDataException("Invalid tensor controls");
            var selection=(JObject)requested.DeepClone();
            int Axis(string name)
            {
                var axis=selection[name];if(axis==null||axis.Type==JTokenType.Null)return -1;
                uint index=PackageManifest.UInt(axis["dimension"]);if(index>=source.Dimensions.Count)throw new InvalidDataException("Tensor axis outside original dimensions");return (int)index;
            }
            int w=Axis("width"),h=Axis("height");
            int sw=w<0?1:checked((int)PackageManifest.Integer(source.Dimensions[w]["size"])),sh=h<0?1:checked((int)PackageManifest.Integer(source.Dimensions[h]["size"]));
            if(sw>4096||sh>4096||(long)sw*sh>921600)throw new InvalidDataException("Original tensor slice exceeds prepared scalar-image admission");
            selection["source_width"]=sw;selection["source_height"]=sh;
            var range=controls["value_range"];
            var result=new JObject{["entity_path"]=source.Path,["width"]=sw,["height"]=sh,["dimensions"]=source.Dimensions.DeepClone(),["selection"]=selection,["colormap"]=controls["colormap"]?.DeepClone(),["gamma"]=controls["gamma"]?.DeepClone(),["filter"]=controls["filter"]?.DeepClone(),["value_range"]=range==null||range.Type==JTokenType.Null?source.Range.DeepClone():range.DeepClone(),["value_range_override"]=range?.DeepClone()??JValue.CreateNull(),["static_data"]=source.Static,["source_dtype"]="f16",["source_row_id"]=source.RowId,["source_component"]="Volume3D:values",["source_sample_time"]=source.SampleTime.HasValue?new JValue(source.SampleTime.Value):JValue.CreateNull(),["sample_time"]=source.SampleTime.HasValue?new JValue(source.SampleTime.Value):JValue.CreateNull(),["rate_class"]="images"};
            _=new TensorParameters(result);return result;
        }
        public async Task ApplyAsync(PreparedLocalFrame frame,IReadOnlyCollection<uint>? views,IReadOnlyDictionary<PresentationKey,JObject> overrides,CancellationToken cancellation)
        {
            var original=frame.Snapshot.entities.ToList();
            foreach(var source in sources.Values)
            {
                cancellation.ThrowIfCancellationRequested();
                if(frame.Timeline!=source.Timeline||!source.Static&&frame.Cursor<source.SampleTime!.Value||views!=null&&!views.Contains(source.Key.ViewId))continue;
                var view=PackageManifest.Array(frame.Blueprint["views"]).OfType<JObject>().SingleOrDefault(v=>PackageManifest.UInt(v["view_id"])==source.Key.ViewId)??throw new InvalidDataException("Original tensor view is missing");
                if((string?)view["class"]!="Tensor")throw new InvalidDataException("Tensor catalogue refers to another view class");
                var owner=frame.OriginalEntities.FirstOrDefault(e=>e.kind=="volume"&&e.entity_idx==source.Key.EntityIndex&&e.blob_ids.Contains(source.Blob))??throw new InvalidDataException("Tensor catalogue did not bind an original volume representation");
                var originalVolume=VolumeParameters.Read(owner.Parameters);
                if((string?)owner.Parameters["entity_path"]!=source.Path||originalVolume.static_data!=source.Static||originalVolume.source_sample_time!=source.SampleTime||originalVolume.source_dimensions[0]!=PackageManifest.Integer(source.Dimensions[2]["size"])||originalVolume.source_dimensions[1]!=PackageManifest.Integer(source.Dimensions[1]["size"])||originalVolume.source_dimensions[2]!=PackageManifest.Integer(source.Dimensions[0]["size"]))throw new InvalidDataException("Original tensor catalogue relabelled volume shape, lifetime or source");
                var bytes=await frame.AcquireResourceAsync(source.Blob,cancellation).ConfigureAwait(false);
                var volume=new VolumeTile(bytes);
                if(volume.Format!=VolumeTile.F16||volume.Header.EntityIndex!=0||volume.Width!=PackageManifest.Integer(source.Dimensions[2]["size"])||volume.Height!=PackageManifest.Integer(source.Dimensions[1]["size"])||volume.Depth!=PackageManifest.Integer(source.Dimensions[0]["size"]))throw new InvalidDataException("Original full-volume scalar values differ from tensor dimensions/source");
                var parameters=Parameters(source,overrides.TryGetValue(source.Key,out var custom)?custom:source.Controls);
                var tensor=new TensorParameters(parameters);
                var image=await Task.Run(()=>Slice(source,volume,tensor,cancellation),cancellation).ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();frame.AttachDerivedResource(image);
                parameters["view_name"]=view["name"]?.DeepClone()??new JValue("MRI slices");parameters["view_origin"]=view["space_origin"]?.DeepClone()??new JValue("/");
                if(view["view_coordinates"]!=null)parameters["view_coordinates"]=view["view_coordinates"]!.DeepClone();
                if(view["view_from_root"]!=null)parameters["view_from_root"]=view["view_from_root"]!.DeepClone();
                var previous=original.SingleOrDefault(e=>e.Key.Equals(source.Key));
                if(previous!=null&&previous.kind!="tensor_panel"&&previous.kind!="unsupported"&&previous.kind!="panel_diagnostic")throw new InvalidDataException("Original tensor representation identity collision");
                original.RemoveAll(e=>e.Key.Equals(source.Key));
                original.Add(new SceneEntity{view_id=source.Key.ViewId,entity_idx=source.Key.EntityIndex,kind="tensor_panel",blob_ids=new[]{BinaryHeader.Read(image).BlobId},Parameters=parameters,density=new Density{delivered=tensor.Width*(long)tensor.Height,source=tensor.Width*(long)tensor.Height,unit="scalar values"}});
            }
            frame.Snapshot.entities=original.ToArray();frame.Scene.Apply(frame.Snapshot,frame.Blobs);
        }
        static byte[] Slice(Source source,VolumeTile volume,TensorParameters tensor,CancellationToken cancellation)
        {
            var selection=tensor.Selection;int Axis(string name)=>selection[name] is JObject a?checked((int)PackageManifest.UInt(a["dimension"])):-1;
            int w=Axis("width"),h=Axis("height");bool wx=(bool?)selection["width"]?["invert"]??false,hy=(bool?)selection["height"]?["invert"]??false;
            var shape=source.Dimensions.Select(d=>checked((int)PackageManifest.Integer(d["size"]))).ToArray();var strides=new[]{checked(shape[1]*shape[2]),shape[2],1};
            int first=0;foreach(var pair in (JObject)selection["indices"]!)first=checked(first+checked((int)PackageManifest.Integer(pair.Value))*strides[int.Parse(pair.Key,CultureInfo.InvariantCulture)]);
            var data=new byte[ScalarImageTile.ValuesOffset+checked(tensor.Width*tensor.Height*4)];
            data[0]=(byte)'I';data[1]=(byte)'M';data[2]=(byte)'G';data[3]=(byte)' ';BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4),1);BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(20),(uint)(data.Length-BinaryHeader.Size));
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(24),(ushort)tensor.Width);BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(26),(ushort)tensor.Height);data[28]=ScalarImageTile.Format;
            for(int y=0;y<tensor.Height;y++)
            {
                cancellation.ThrowIfCancellationRequested();int row=first+(h<0?0:(hy?tensor.Height-1-y:y)*strides[h]);
                for(int x=0;x<tensor.Width;x++){int at=row+(w<0?0:(wx?tensor.Width-1-x:x)*strides[w]);BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(ScalarImageTile.ValuesOffset+(y*tensor.Width+x)*4),BitConverter.SingleToInt32Bits(VolumeTile.Half(volume.Bits(at))));}
            }
            ulong id=ResourceContentId.Compute(data,cancellation);BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(8),id);return data;
        }
    }
}
