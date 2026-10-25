#nullable enable
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client
{
    /// <summary>Common typed resource and scene-dependency validation for host, disk cache and packages.</summary>
    public static class BlobValidator
    {
        public static void Validate(BinaryHeader header, byte[] bytes, int minor, Func<string, bool> supports, SceneState scene, BlobCache blobs)
            => Validate(header,bytes,minor,supports,scene,blobs,false);
        internal static void Validate(BinaryHeader header, byte[] bytes, int minor, Func<string, bool> supports, SceneState Scene, BlobCache Blobs, bool immutablePayloadValidated)
        {
                if (header.Minor > minor) throw new InvalidDataException("Unnegotiated binary minor");
                foreach(var owner in Scene.Representations.Where(e=>e.blob_ids.Contains(header.BlobId)))
                {
                    bool matches = owner.kind switch {
                        "points" => header.FourCC=="PNTS",
                        "lines" or "skeleton" => header.FourCC=="LINE" || header.FourCC=="PNTS" || header.FourCC=="MESH",
                        "mesh" or "voxel_grid" => header.FourCC=="MESH",
                        "instances" => header.FourCC=="INST",
                        "image" or "image_overlay_panel" or "tensor_panel" or "grid_map" => header.FourCC=="IMG ",
                        "depth" or "depth_panel" => header.FourCC=="DPTH",
                        "series" => header.FourCC=="SERS",
                        "volume" => header.FourCC=="VOLM",
                        "splats" => header.FourCC=="SPLT",
                        "audio" => header.FourCC=="PCM " || header.FourCC=="SERS",
                        _ => true,
                    };
                    if(!matches)throw new InvalidDataException("Resource type differs from its scene representation");
                    if((owner.kind=="image"||owner.kind=="image_overlay_panel")&&bytes.Length>BinaryHeader.Size+4&&bytes[BinaryHeader.Size+4]==ScalarImageTile.Format)
                        throw new InvalidDataException("Scalar tensor resource cannot back a color image presentation");
                }
                switch (header.FourCC)
                {
                    case "PCM ":
                        if(!supports("audio_pcm"))throw new InvalidDataException("PCM was not negotiated");
                        var pcm=new PcmTile(bytes);
                        foreach(var representation in Scene.Representations.Where(v=>v.kind=="audio"&&v.blob_ids.Contains(header.BlobId))){var source=new RecordedAudio(representation.view_id,representation.entity_idx,representation.Parameters["audio"]as JObject??throw new InvalidDataException("Missing audio metadata"));var part=source.Chunks.Single(c=>c.BlobId==header.BlobId);if(pcm.FrameCount!=part.Frames)throw new InvalidDataException("PCM frame count differs from source");_=new PcmChunk(part.Index,source.StartNs,pcm);}
                        break;
                    case "PNTS": if (!immutablePayloadValidated) _ = PointTile.ReadImmutable(bytes); break;
                    case "LINE": var lineTile = new LineTile(bytes); if(lineTile.VariableRadii&&!supports("line_radii"))throw new InvalidDataException("Varying LINE radii were not negotiated"); break;
                    case "MESH": if (!immutablePayloadValidated) _ = MeshTile.ReadImmutable(bytes); break;
                    case "SPLT":
                        if(!supports("splats"))throw new InvalidDataException("SPLT was not negotiated");
                        var splatTile=new SplatTile(bytes);
                        foreach(var presentation in Scene.Representations.Where(e=>e.kind=="splats"&&e.blob_ids.Contains(header.BlobId))){var p=SplatParameters.Read(presentation.Parameters);if(splatTile.Degree!=p.delivered_degree||splatTile.Count>p.delivered_splats)throw new InvalidDataException("SPLT resource disagrees with scene admission");if(presentation.blob_ids.All(id=>id==header.BlobId||Blobs.Get(id)!=null)){long count=0;foreach(var id in presentation.blob_ids){var partBytes=id==header.BlobId?bytes:Blobs.Get(id)!;if(partBytes.Length<80||partBytes[0]!='S'||partBytes[1]!='P'||partBytes[2]!='L'||partBytes[3]!='T'||BitConverter.ToUInt32(partBytes,72)!=p.delivered_degree)throw new InvalidDataException("SPLT directory contains an incompatible resource");count+=BitConverter.ToUInt32(partBytes,60);}if(count!=p.delivered_splats)throw new InvalidDataException("Complete SPLT directory exceeds admitted source count");}}
                        break;
                    case "VOLM":
                        var volumeTile=new VolumeTile(bytes);
                        if(!supports("volumes") || (volumeTile.Format==VolumeTile.F16 && !supports("volume_f16")))throw new InvalidDataException("Volume layout was not negotiated");
                        foreach(var presentation in Scene.Representations.Where(e=>e.kind=="volume"&&e.blob_ids.Contains(header.BlobId)))VolumeParameters.Read(presentation.Parameters).Validate(volumeTile);
                        break;
                    case "DPTH":
                        var depthTile = new DepthTile(bytes);
                        if(depthTile.Format==2 && !supports("typed_depth"))throw new InvalidDataException("Typed depth was not negotiated");
                        foreach(var presentation in Scene.Representations.Where(e=>e.blob_ids.Contains(header.BlobId)))
                        {
                            if(presentation.kind=="depth")DepthProjection.Read(presentation.Parameters).Validate(depthTile);
                            else if(presentation.kind=="depth_panel")DepthPanelParameters.Read(presentation.Parameters).Validate(depthTile);
                        }
                        break;
                    case "INST":
                        var instWire = new InstanceWire(bytes);if(instWire.WorldArrow&&!supports("arrow_radii"))throw new InvalidDataException("World arrow radii were not negotiated");
                        if ((bytes[BinaryHeader.Size+1]&2)!=0 && !supports("capsule_dimensions"))throw new InvalidDataException("Capsule dimensions were not negotiated");
                        break;
                    case "POSE":
                        if(!supports("instance_poses"))throw new InvalidDataException("Instance poses were not negotiated");
                        if (!immutablePayloadValidated) _ = new PoseTile(bytes); break;
                    case "SERS":
                        foreach(var audioPart in Scene.Representations.Where(v=>v.kind=="audio")){var a=new RecordedAudio(audioPart.view_id,audioPart.entity_idx,audioPart.Parameters["audio"]as JObject??throw new InvalidDataException("Missing audio source"));if(a.WaveformBlobId==header.BlobId&&bytes.Length>24+20+640*16)throw new InvalidDataException("Audio waveform exceeds640buckets");}
                        var seriesTile=new SeriesTile(bytes);
                        foreach(var audioPart in Scene.Representations.Where(v=>v.kind=="audio")){var a=new RecordedAudio(audioPart.view_id,audioPart.entity_idx,audioPart.Parameters["audio"]as JObject??throw new InvalidDataException("Missing audio source"));if(a.WaveformBlobId==header.BlobId)a.ValidateWaveform(seriesTile);}
                        if(seriesTile.Series.Any(series=>series.Values!=null)&&!supports("rich_series"))throw new InvalidDataException("Rich series layout was not negotiated");
                        foreach(var plot in Scene.Representations.Where(entity=>entity.kind=="series"&&entity.blob_ids.Contains(header.BlobId)))
                            if(plot.Parameters["channels"] is JArray channelMetadata) {
                                var channels=PlotChannelStyle.Read(channelMetadata);
                                if(seriesTile.ViewId!=plot.view_id||!seriesTile.Series.Select(series=>series.SeriesIndex).OrderBy(id=>id).SequenceEqual(channels.Select(channel=>channel.SeriesIndex).OrderBy(id=>id)))throw new InvalidDataException("SERS source metadata differs");
                            }
                        break;
                    case "IMG ":
                        if(bytes.Length>BinaryHeader.Size+4 && bytes[BinaryHeader.Size+4]==ScalarImageTile.Format) {
                            if(!supports("tensor_slices"))throw new InvalidDataException("Scalar tensors were not negotiated");
                            var scalar=new ScalarImageTile(bytes);
                            foreach(var entity in Scene.Representations.Where(e=>e.kind=="tensor_panel"&&e.blob_ids.Contains(header.BlobId)))new TensorParameters(entity.Parameters).Validate(scalar);
                        } else if (!immutablePayloadValidated) _ = new ImageTile(bytes);
                        break;
                    default: throw new InvalidDataException("Unsupported blob type " + header.FourCC);
                }
        }
    }
}
