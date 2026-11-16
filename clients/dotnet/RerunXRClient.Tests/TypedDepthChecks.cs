using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using Newtonsoft.Json.Linq;
using RerunXR.Client;

static class TypedDepthChecks
{
    static void Check(bool value,string reason) {if(!value)throw new Exception(reason);}
    static void Reject(Action action,string reason) {try{action();}catch(InvalidDataException){return;}throw new Exception(reason);}
    static byte[] Frame(JToken value)=>Convert.FromHexString(value["frame_hex"]!.Value<string>()!);
    static JObject Panel(double meter=5000)=>JObject.Parse("{source_range:[-2,65535],source_meter:"+meter.ToString("R",CultureInfo.InvariantCulture)+",colormap:5,image_from_pixel:[1,0,0,1,0,0],source_resolution:[8,2],sample_origin:[2,1],sample_stride:2,filter:1}");
    public static void Run()
    {
        DenseRasterBoundaryChecks();
        var fixture=JObject.Parse(File.ReadAllText("tests/fixtures/typed-depth/typed-depth.json"));
        foreach(var valid in (JArray)fixture["valid"]!)
        {
            var bytes=Frame(valid);var tile=new DepthTile(bytes);
            PositiveIndexGolden(valid,tile);
            Check(tile.Format==2&&tile.Header.Minor==1&&tile.DataType==valid["datatype_code"]!.Value<int>()&&tile.Width==valid["width"]!.Value<int>()&&tile.Height==valid["height"]!.Value<int>(),"Typed scalar golden header mismatch");
            var values=(JArray?)valid["expected_values"];
            if(values!=null)for(var i=0;i<values.Count;i++)
            {
                var expected=values[i].Value<string>()!;
                if(tile.DataType is 6 or 8 or 10 or 12)Check(tile.UnsignedValue(i)==ulong.Parse(expected,CultureInfo.InvariantCulture),"Unsigned scalar precision lost");
                else if(tile.DataType is 7 or 9 or 11 or 13)Check(tile.SignedValue(i)==long.Parse(expected,CultureInfo.InvariantCulture),"Signed scalar precision lost");
                else if(expected=="nan")Check(double.IsNaN(tile.Scalar(i)),"NaN was sanitized before panel rendering");
                else {
                    var number=expected=="inf"?double.PositiveInfinity:expected=="-inf"?double.NegativeInfinity:double.Parse(expected,CultureInfo.InvariantCulture);
                    Check(tile.Scalar(i)==number,"Floating scalar original bits changed");
                    if(expected=="-0.0")Check(BitConverter.DoubleToInt64Bits(tile.Scalar(i))<0,"Negative zero sign lost");
                }
            }
            if(valid["source_indices"] is JArray indices)for(var i=0;i<indices.Count;i++)Check(tile.SourceIndex(i)==indices[i].Value<uint>(),"Source index tail offset wrong");
            Check(tile.Frame.SequenceEqual(bytes),"Reader changed original source bytes");
        }
        foreach(var bad in (JArray)fixture["invalid_wire"]!)Reject(()=>new DepthTile(Frame(bad)),"Malformed typed scalar accepted: "+bad["name"]);
        var legacy=new DepthTile(Frame(fixture["legacy"]!));Check(legacy.Format==1&&legacy.ValuesOffset==12&&legacy.DataType==8&&!legacy.HasSourceIndices&&legacy.Value(2)==2500,"Legacy DPTH changed");
        Check(legacy.PositivePixelIndices().SequenceEqual(new uint[]{1,2}),"Legacy positive-depth pixel selection changed");
        PositiveIndexOverflowChecks(Frame(((JArray)fixture["valid"]!).Single(value=>value["name"]!.Value<string>()=="all_types_f64")));
        var first=(JArray)fixture["valid"]!;var tile0=new DepthTile(Frame(first[0]));
        foreach(var malformed in (JArray)fixture["invalid_projection"]!)
        {
            var tile=new DepthTile(Frame(malformed));var json=Panel();foreach(var field in new[]{"source_resolution","sample_origin","sample_stride"})json[field]=malformed[field]!.DeepClone();
            Reject(()=>DepthPanelParameters.Read(json).Validate(tile),"Bad source mapping accepted: "+malformed["name"]);
        }
        var legacyProjection=JObject.Parse("{intrinsics:[2,4,1,0],root_from_rdf:[1,0,0,0,1,0,0,0,1,10,20,30],bounds_min:[0,0,0],bounds_max:[20,30,40],depth_range:[0,3],point_fill_ratio:1,colormap:5,source_resolution:[3,1],sample_stride:1}");
        DepthProjection.Read(legacyProjection).Validate(legacy); // Rust omits zero sample_origin in format1.
        var validPanel=Panel();DepthPanelParameters.Read(validPanel).Validate(tile0);
        var cubic=(JObject)validPanel.DeepClone();cubic["filter"]=3;DepthPanelParameters.Read(cubic).Validate(tile0);
        foreach(var range in new[]{new JArray(0,0),new JArray(10,-10)}) {var explicitRange=(JObject)validPanel.DeepClone();explicitRange["source_range"]=range;DepthPanelParameters.Read(explicitRange).Validate(tile0);}
        foreach(var mutate in new Action<JObject>[] {
            v=>v.Remove("source_meter"),v=>v["source_meter"]=0,v=>v["source_meter"]="5000",v=>v["source_range"]=new JArray("0",1),
            v=>v["source_range"]=new JArray(0,double.PositiveInfinity),v=>v["colormap"]=13,v=>v["colormap"]=1.0,v=>v["filter"]=4,
            v=>v["image_from_pixel"]=new JArray(1,0,0,1,double.NaN,0),v=>v["source_resolution"]=JArray.Parse("[9223372036854775808,2]"),v=>v["sample_stride"]=0.5 })
        {var bad=(JObject)validPanel.DeepClone();mutate(bad);Reject(()=>DepthPanelParameters.Read(bad),"Malformed panel metadata accepted");}
        var wrongMeter=Panel(1000);Reject(()=>DepthPanelParameters.Read(wrongMeter).Validate(tile0),"Panel/wire meter disagreement accepted");
        var mapping=first.Single(value=>value["name"]!.Value<string>()=="selected_source_pixel_nonzero_origin_stride");var mapped=new DepthTile(Frame(mapping));
        var projection=JObject.Parse("{intrinsics:[4,8,1,0.5],root_from_rdf:[1,0,0,0,1,0,0,0,1,0,0,0],bounds_min:[-1,-1,0],bounds_max:[1,1,3],depth_range:[0,3],point_fill_ratio:1,colormap:12,source_resolution:[8,6],sample_origin:[2,1],sample_stride:2}");
        var calibrated=DepthProjection.Read(projection);calibrated.Validate(mapped);
        var tiny=first.Single(value=>value["name"]!.Value<string>()=="smallest_positive_meter_is_wire_valid");var tinyTile=new DepthTile(Frame(tiny));
        var tinyPanel=Panel(tinyTile.Meter);tinyPanel["source_resolution"]=new JArray(1,1);tinyPanel["sample_origin"]=new JArray(0,0);tinyPanel["sample_stride"]=1;DepthPanelParameters.Read(tinyPanel).Validate(tinyTile);
        Reject(()=>calibrated.Validate(tinyTile),"Unrepresentable GPU meter reached cloud projection");
        var zeroFill=(JObject)projection.DeepClone();zeroFill["point_fill_ratio"]=0;zeroFill["point_radius_scale"]=0;DepthProjection.Read(zeroFill).Validate(mapped);
        var largeFill=(JObject)projection.DeepClone();largeFill["point_fill_ratio"]=float.MaxValue;DepthProjection.Read(largeFill).Validate(mapped);
        foreach(var badScale in new[]{-1.0,double.NaN,double.PositiveInfinity}) {var invalidScale=(JObject)projection.DeepClone();invalidScale["point_radius_scale"]=badScale;Reject(()=>DepthProjection.Read(invalidScale),"Invalid depth radius scale accepted");}
        for(var i=0;i<mapped.Pixels;i++)
        {
            var expected=((JArray)mapping["expected_root_points"]![i]!).Values<double>().ToArray();var point=calibrated.Backproject(mapped,i);
            Check(point.Select((v,a)=>Math.Abs(v-expected[a])<1e-7).All(v=>v),"Selected source median ray used output ordinal instead of original physical pixel");
            Check(calibrated.SourcePixel(mapped,i).SequenceEqual(((JArray)mapping["expected_source_xy"]![i]!).Values<double>()),"Original source coordinate mapping lost");
        }
        var cache=new BlobCache(4096);cache.Add(tile0.Header.BlobId,tile0.Frame);var scene=new SceneState();
        SceneSnapshot Snapshot(JObject parameters,int cap)=>new SceneSnapshot {class_rates=new JObject{["points"]=cap},entities=new[]{new SceneEntity{entity_idx=12,kind="depth_panel",blob_ids=new[]{tile0.Header.BlobId},Parameters=parameters}}};
        scene.Apply(Snapshot(validPanel,9),cache);var old=scene.Entities;var oldCaps=scene.ClassRates;
        var invalid=(JObject)validPanel.DeepClone();invalid["source_resolution"]=new JArray(1,1);invalid["sample_origin"]=new JArray(0,0);
        Reject(()=>scene.Apply(Snapshot(invalid,8),cache),"Cached scalar source-index bounds not validated atomically");
        Check(ReferenceEquals(old,scene.Entities)&&ReferenceEquals(oldCaps,scene.ClassRates),"Invalid depth metadata replaced live entities/caps");
        // Parse literal JSON so values above long.MaxValue really use Newtonsoft BigInteger storage.
        foreach(var literal in new[]{"0","9223372036854775808","18446744073709551615"})Check(StrictJson.Unsigned64(JToken.Parse(literal))==ulong.Parse(literal,CultureInfo.InvariantCulture),"Full u64 JSON precision lost");
        foreach(var literal in new[]{"-1","1.0","1.5","18446744073709551616","9999999999999999999999999999999999999999","true","null","\"12\"","[]","{}"})Reject(()=>StrictJson.Unsigned64(JToken.Parse(literal)),"Malformed u64 reference accepted");
        var colorScene=JObject.Parse("{entities:[{entity_idx:17,kind:'depth',blob_ids:[1],resource_blob_ids:[18446744073709551615],params:{color_blob_id:18446744073709551615}}]}");
        colorScene["entities"]![0]!["params"]=(JObject)projection.DeepClone();colorScene["entities"]![0]!["params"]!["color_blob_id"]=JToken.Parse("18446744073709551615");
        scene.Apply(colorScene.ToObject<SceneSnapshot>()!);var colorEntities=scene.Entities;var colorCaps=scene.ClassRates;
        foreach(var literal in new[]{"-1","1.0","18446744073709551616","\"18446744073709551615\"","18446744073709551614"})
        {
            var bad=(JObject)colorScene.DeepClone();bad["entities"]![0]!["params"]!["color_blob_id"]=JToken.Parse(literal);
            Reject(()=>scene.Apply(bad.ToObject<SceneSnapshot>()!),"Invalid or undeclared color resource reached scene");
            Check(ReferenceEquals(colorEntities,scene.Entities)&&ReferenceEquals(colorCaps,scene.ClassRates),"Malformed full u64 color reference changed scene state");
        }
        SessionChecks(tile0,validPanel,Frame(((JArray)fixture["invalid_projection"]!)[0])).GetAwaiter().GetResult();
        Console.WriteLine("PASS: original11-type DPTH goldens, exact64-bit CPU values, NaN/sign preservation, median pixel rays, legacy layout and atomic projection validation");
    }
    static void PositiveIndexGolden(JToken golden,DepthTile tile)
    {
        var original=(byte[])tile.Frame.Clone();var name=golden["name"]!.Value<string>()!;
        uint[] expected=name switch {
            "all_types_f64" or "smallest_positive_meter_is_wire_valid"=>Array.Empty<uint>(),
            "nonfinite_f16" or "nonfinite_f32" or "nonfinite_f64"=>new uint[]{4},
            "selected_source_pixel_nonzero_origin_stride"=>new uint[]{0,1,2,3},
            "all_types_i8" or "all_types_i16" or "all_types_i32" or "all_types_i64" or "all_types_f16"=>new uint[]{2},
            _=>new uint[]{1,2}
        };
        var sourceBefore=tile.HasSourceIndices?Enumerable.Range(0,tile.Pixels).Select(tile.SourceIndex).ToArray():null;
        DepthProjection? projection=null;double[][]? raysBefore=null;
        if(golden["source_resolution"] is JArray resolution)
        {
            projection=new DepthProjection{source_resolution=resolution.Values<int>().ToArray(),sample_origin=((JArray)golden["sample_origin"]!).Values<int>().ToArray(),sample_stride=golden["sample_stride"]!.Value<int>()};
            raysBefore=Enumerable.Range(0,tile.Pixels).Select(i=>projection.SourcePixel(tile,i)).ToArray();
        }
        var actual=tile.PositivePixelIndices();
        Check(actual.SequenceEqual(expected)&&tile.PositivePixelIndices().SequenceEqual(expected),"Positive finite float-depth selection or ordering changed: "+name);
        Check(tile.Frame.SequenceEqual(original),"Draw compaction changed original scalar/source-index bytes: "+name);
        if(sourceBefore!=null)Check(sourceBefore.SequenceEqual(Enumerable.Range(0,tile.Pixels).Select(tile.SourceIndex)),"Draw compaction changed source indices: "+name);
        if(projection!=null&&raysBefore!=null)foreach(var pixel in actual)Check(projection.SourcePixel(tile,(int)pixel).SequenceEqual(raysBefore[pixel]),"Draw pixel no longer addresses its original calibrated ray: "+name);
    }
    static void PositiveIndexOverflowChecks(byte[] original)
    {
        byte[] Values(double meter,params double[] samples)
        {
            var bytes=(byte[])original.Clone();BitConverter.GetBytes(meter).CopyTo(bytes,BinaryHeader.Size+8);
            for(var i=0;i<samples.Length;i++)BitConverter.GetBytes(samples[i]).CopyTo(bytes,BinaryHeader.Size+16+i*8);
            return bytes;
        }
        Check(new DepthTile(Values(1,1,1e300,-1)).PositivePixelIndices().SequenceEqual(new uint[]{0}),"Finite F64 raw overflow reached float rendering");
        Check(new DepthTile(Values(1e-20,1e30,1e-20,1)).PositivePixelIndices().SequenceEqual(new uint[]{1,2}),"Float quotient overflow reached rendering");
        Check(new DepthTile(Values(1e300,1,2,3)).PositivePixelIndices().Length==0,"Unrenderable float meter produced draw addresses");
        Check(new DepthTile(Values(1,double.NaN,double.PositiveInfinity,double.NegativeInfinity)).PositivePixelIndices().Length==0,"Nonfinite scalar produced draw addresses");
        Console.WriteLine("PASS: positive finite float-depth compaction across all17 goldens, F64/quotient overflow and unchanged original source rays");
    }
    static void DenseRasterBoundaryChecks()
    {
        byte[] Raster(int width,int height,bool typed,bool indices=false,bool wide=false)
        {
            using var memory=new MemoryStream();using var writer=new BinaryWriter(memory,Encoding.UTF8,true);
            writer.Write(Encoding.ASCII.GetBytes("DPTH"));writer.Write((ushort)(typed?1:0));writer.Write((ushort)0);
            writer.Write((ulong)1);writer.Write((uint)12);writer.Write((uint)0);
            writer.Write((ushort)width);writer.Write((ushort)height);writer.Write((byte)(typed?2:1));
            if(typed){writer.Write((byte)(wide?35:8));writer.Write((ushort)(indices?1:0));writer.Write(1000.0);}
            else{writer.Write((byte)0);writer.Write((ushort)0);writer.Write(1000f);}
            var pixels=width*height;
            for(var index=0;index<pixels;index++)if(wide)writer.Write(index+.25);else writer.Write((ushort)(index%5000));
            while(memory.Position%4!=0)writer.Write((byte)0);
            if(indices)for(var index=0;index<pixels;index++)writer.Write((uint)index);
            writer.Flush();var result=memory.ToArray();BitConverter.GetBytes((uint)(result.Length-BinaryHeader.Size)).CopyTo(result,20);return result;
        }
        Check(DepthTile.MaximumLegacyPixels==76_800&&DepthTile.MaximumTypedPixels==230_400,"Depth wire ceilings changed unexpectedly");
        var legacy=new DepthTile(Raster(320,240,false));Check(legacy.Pixels==76_800&&legacy.Value(76_799)==1799,"Legacy maximum raster changed");
        Reject(()=>new DepthTile(Raster(321,240,false)),"Oversized legacy raster accepted");
        var denseFrame=Raster(640,360,true);var dense=new DepthTile(denseFrame);
        Check(dense.Pixels==230_400&&dense.Value(230_399)==399&&dense.Meter==1000,"Full640x360 original typed raster lost samples");
        var indexed=new DepthTile(Raster(640,360,true,true,true));
        Check(indexed.Pixels==230_400&&indexed.Scalar(230_399)==230399.25&&indexed.SourceIndex(230_399)==230399,"Maximum indexedF64 typed raster lost values or source indices");
        var parameters=JObject.Parse("{intrinsics:[500,500,320,180],root_from_rdf:[1,0,0,0,1,0,0,0,1,0,0,0],bounds_min:[-500,-500,0],bounds_max:[500,500,500],depth_range:[0,300],point_fill_ratio:1,colormap:5,source_resolution:[640,360],sample_origin:[0,0],sample_stride:1}");
        var projection=DepthProjection.Read(parameters);projection.Validate(dense);projection.Validate(indexed);
        Check(projection.SourcePixel(indexed,230_399).SequenceEqual(new[]{639.0,359.0}),"Full raster endpoint source ray changed");
        var cache=new BlobCache(indexed.Frame.Length);cache.Add(indexed.Header.BlobId,indexed.Frame);
        var scene=new SceneState();scene.Apply(new SceneSnapshot{entities=new[]{new SceneEntity{entity_idx=12,kind="depth",blob_ids=new[]{indexed.Header.BlobId},Parameters=parameters}}},cache);
        Check(scene.Entities.Count==1,"Full typed raster failed atomic3D scene admission");
        Reject(()=>new DepthTile(Raster(640,361,true)),"Typed raster above230400 pixels accepted");
        // 230401 is prime, so valid dimensions<=4096 cannot declare exactly that
        // count. Send one extra U16 sample plus its alignment padding instead.
        var extra=new byte[denseFrame.Length+4];denseFrame.CopyTo(extra,0);BitConverter.GetBytes((uint)(extra.Length-BinaryHeader.Size)).CopyTo(extra,20);
        Reject(()=>new DepthTile(extra),"230401-sample payload accepted for230400-pixel raster");
        var unnegotiated=(byte[])denseFrame.Clone();unnegotiated[4]=0;
        Reject(()=>new DepthTile(unnegotiated),"Dense scalar raster accepted without minor1");
        Console.WriteLine("PASS: full 230400-pixel U16/F64-indexed typed rasters and 3D admission, oversized/trailing-sample rejection, unchanged 76800 legacy ceiling");
    }
    static async Task SessionChecks(DepthTile tile,JObject panel,byte[] invalidIndices)
    {
        async Task Flow(bool negotiated,bool enabled=true)
        {
            using var reservation=new TcpListener(IPAddress.Loopback,0);reservation.Start();var port=((IPEndPoint)reservation.LocalEndpoint).Port;reservation.Stop();
            using var listener=new HttpListener();listener.Prefixes.Add($"http://127.0.0.1:{port}/");listener.Start();using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var snapshot=new JObject{["type"]="scene",["class_rates"]=new JObject{["points"]=9},["entities"]=new JArray(new JObject{["entity_idx"]=12,["kind"]="depth_panel",["blob_ids"]=new JArray(tile.Header.BlobId),["params"]=panel})};
            var server=Task.Run(async()=>{
                var context=await listener.GetContextAsync();using var socket=(await context.AcceptWebSocketAsync(null)).WebSocket;var buffer=new byte[4096];var received=await socket.ReceiveAsync(buffer,deadline.Token);var helloRequest=JObject.Parse(Encoding.UTF8.GetString(buffer,0,received.Count));Check(helloRequest["extensions"]!.Values<string>().Contains("typed_depth")==enabled,"Explicit legacy negotiation option was ignored");
                async Task Text(JObject value){var bytes=Encoding.UTF8.GetBytes(value.ToString(Newtonsoft.Json.Formatting.None)+"\n");await socket.SendAsync(bytes,WebSocketMessageType.Text,true,deadline.Token);}
                await Text(JObject.Parse("{type:'hello',minor:1,extensions:"+(negotiated?"['typed_depth']":"[]")+",time_sync:{ts_client:0,ts_server:0}}"));
                await Text(snapshot);
                await socket.SendAsync(tile.Frame,WebSocketMessageType.Binary,true,deadline.Token);
                if(negotiated) {
                    var bad=(JObject)snapshot.DeepClone();bad["class_rates"]!["points"]=8;bad["entities"]![0]!["params"]!["source_resolution"]=new JArray(1,1);bad["entities"]![0]!["params"]!["sample_origin"]=new JArray(0,0);await Text(bad);
                    await socket.SendAsync(invalidIndices,WebSocketMessageType.Binary,true,deadline.Token);
                }
                // Keep socket alive until client validates every queued message.
                try{await socket.ReceiveAsync(buffer,deadline.Token);}catch(WebSocketException){}
            });
            using var session=new RerunXRSession{EnableTypedDepth=enabled};await session.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/rerun-xr"),"typed-depth-regression",deadline.Token);await session.ReceiveAsync(deadline.Token);
            if(!negotiated) {for(var i=0;i<2;i++){var rejected=false;try{await session.ReceiveAsync(deadline.Token);}catch(InvalidDataException){rejected=true;}Check(rejected&&session.Blobs.Bytes==0&&session.SceneRevision==0,"Unnegotiated typed depth scene/blob reached state");}}
            else {
                await session.ReceiveAsync(deadline.Token);await session.ReceiveAsync(deadline.Token);var old=session.Scene.Entities;var revision=session.SceneRevision;var cached=session.Blobs.Get(tile.Header.BlobId);
                var rejected=false;try{await session.ReceiveAsync(deadline.Token);}catch(InvalidDataException){rejected=true;}Check(rejected&&ReferenceEquals(old,session.Scene.Entities)&&revision==session.SceneRevision,"Malformed scalar replacement changed live session");
                rejected=false;try{await session.ReceiveAsync(deadline.Token);}catch(InvalidDataException){rejected=true;}Check(rejected&&ReferenceEquals(cached,session.Blobs.Get(tile.Header.BlobId)),"Out-of-bounds source-index blob reached shared cache");
            }
            session.Dispose();await server;
        }
        await Flow(true);await Flow(false);await Flow(false,false);
        Console.WriteLine("PASS: actual WebSocket typed-depth negotiation, pending/cached scalar validation and malformed replacement rollback");
    }
}
