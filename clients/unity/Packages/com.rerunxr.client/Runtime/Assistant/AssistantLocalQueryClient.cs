#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client.Assistant
{
    public sealed class AssistantLocalRecording
    {
        public string RecordingId {get;}
        public string Resource {get;}
        public string SourceSha256 {get;}
        public string PlaybackSha256 {get;}
        public string StoreId {get;}
        public string SemanticSha256 {get;}
        internal string AssetSha256 {get;}
        internal int Bytes {get;}
        internal AssistantLocalRecording(JObject row)
        {
            RecordingId=Text(row,"recording_id",64);
            Resource=Text(row,"resource",256);
            if(!Regex.IsMatch(RecordingId,"^[a-zA-Z0-9_-]+$")||!Regex.IsMatch(Resource,"^RerunXR/AssistantKnowledge/[a-z0-9_-]+$"))throw new InvalidDataException("Invalid local knowledge resource");
            var binding=row["binding"] as JObject??throw new InvalidDataException("Missing local recording binding");
            SourceSha256=Hash(binding["source_sha256"]);PlaybackSha256=Hash(binding["replay_manifest_sha256"]);
            StoreId=Text(binding,"store_id",2048);SemanticSha256=Hash(row["semantic_revision"]);AssetSha256=Hash(row["sha256"]);
            if(row["bytes"]?.Type!=JTokenType.Integer||(long)row["bytes"]!<1||(long)row["bytes"]!>16*1024*1024)throw new InvalidDataException("Local knowledge asset exceeds bound");
            Bytes=(int)row["bytes"]!;
        }
        static string Text(JObject row,string key,int maximum)=>row[key]?.Type==JTokenType.String?AssistantValidation.Text(row[key]!.Value<string>()!,maximum,key):throw new InvalidDataException("Missing local knowledge text");
        static string Hash(JToken? value)=>value?.Type==JTokenType.String?AssistantValidation.OptionalHash(value.Value<string>()!)??throw new InvalidDataException("Missing local knowledge hash"):throw new InvalidDataException("Invalid local knowledge hash");
        public bool Matches(AssistantRecordingFacts facts)=>facts.SourceSha256==SourceSha256&&facts.PlaybackSha256==PlaybackSha256&&facts.StoreId==StoreId;
        internal JObject Binding()=>new JObject{["source_sha256"]=SourceSha256,["replay_manifest_sha256"]=PlaybackSha256,["store_id"]=StoreId};
    }

    /// <summary>Source-bound local queries. Reads immutable prepared observations, never invokes Python or SQLite.</summary>
    public sealed class AssistantLocalQueryClient:IAssistantQueryClient
    {
        readonly IReadOnlyList<AssistantLocalRecording> recordings;
        readonly Func<string,CancellationToken,Task<byte[]>> readResource;
        readonly SemaphoreSlim loading=new SemaphoreSlim(1,1);
        AssistantLocalRecordingData? cached;string? cachedId;
        public IReadOnlyList<AssistantLocalRecording> Recordings=>recordings;
        public AssistantLocalQueryClient(JObject registry,Func<string,CancellationToken,Task<byte[]>> readResource)
        {
            if(registry==null||(string?)registry["format"]!="rerun-xr-local-knowledge/1"||registry["recordings"] is not JArray rows||rows.Count<1||rows.Count>128)throw new InvalidDataException("Invalid local knowledge registry");
            this.readResource=readResource??throw new ArgumentNullException(nameof(readResource));
            var entries=rows.Select(row=>new AssistantLocalRecording(row as JObject??throw new InvalidDataException("Invalid local recording"))).ToArray();
            if(entries.Select(row=>row.RecordingId).Distinct(StringComparer.Ordinal).Count()!=entries.Length||entries.Select(row=>row.Resource).Distinct(StringComparer.Ordinal).Count()!=entries.Length)throw new InvalidDataException("Duplicate local recording registration");
            recordings=Array.AsReadOnly(entries);
        }
        public bool TryResolve(AssistantRecordingFacts? facts,out AssistantLocalRecording? recording)
        {
            recording=facts==null?null:recordings.FirstOrDefault(item=>item.Matches(facts));return recording!=null;
        }
        public async Task<JToken> QueryAsync(AssistantStamp context,string? recordingId,string operation,JObject arguments,AssistantRecordingFacts? expectedRecording,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();if(arguments==null)throw new ArgumentNullException(nameof(arguments));
            if(operation=="recordings")
            {if(arguments.Count!=0)throw new ArgumentException("Unexpected recording inventory arguments");return new JObject{["recordings"]=new JArray(recordings.Select(item=>item.RecordingId))};}
            var registration=recordings.FirstOrDefault(item=>item.RecordingId==recordingId)??throw new NotSupportedException("Recording knowledge is not installed");
            if(expectedRecording==null||!registration.Matches(expectedRecording))throw new InvalidDataException("Local query recording binding mismatch");
            if(expectedRecording.SemanticSha256!=null&&expectedRecording.SemanticSha256!=registration.SemanticSha256)throw new InvalidDataException("Local query semantic revision mismatch");
            AssistantLocalRecordingData data;
            await loading.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                if(cached==null||cachedId!=registration.RecordingId)
                {
                    var bytes=await readResource(registration.Resource,cancellation).ConfigureAwait(false);cancellation.ThrowIfCancellationRequested();
                    if(bytes==null||bytes.Length!=registration.Bytes)throw new InvalidDataException("Local knowledge asset length mismatch");
                    using var hash=SHA256.Create();var actual=string.Concat(hash.ComputeHash(bytes).Select(value=>value.ToString("x2",CultureInfo.InvariantCulture)));
                    if(actual!=registration.AssetSha256)throw new InvalidDataException("Local knowledge checksum mismatch");
                    var json=AssistantServiceClient.ParseObject(new UTF8Encoding(false,true).GetString(bytes),16*1024*1024);
                    cached=new AssistantLocalRecordingData(json,registration);cachedId=registration.RecordingId;
                }
                data=cached;
            }finally{loading.Release();}
            cancellation.ThrowIfCancellationRequested();var result=data.Query(operation,arguments,cancellation);expectedRecording.ValidateResultBinding(result);return result;
        }
    }
}
