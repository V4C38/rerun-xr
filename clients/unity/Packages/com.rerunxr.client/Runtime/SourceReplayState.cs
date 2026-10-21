#nullable enable
using System;
using System.Globalization;
using System.IO;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client
{
    /// Preparation is separate from playback: no seek is published until the
    /// checksum-bound source index and its selected dependency pages are ready.
    public sealed class SourceReplayState
    {
        public string State { get; }
        public string Mode { get; }
        public string Phase { get; }
        public ulong IndexedChunks { get; }
        public ulong TotalChunks { get; }
        public ulong ResidentBytes { get; }
        public ulong PeakBytes { get; }
        public bool CacheReused { get; }
        public string? Reason { get; }
        public bool Ready => State == "ready";
        public bool Failed => State == "failed";
        public double Fraction => TotalChunks == 0 ? 0 : (double)IndexedChunks / TotalChunks;
        SourceReplayState(string state, string mode, string phase, ulong indexed, ulong total,
            ulong resident, ulong peak, bool reused, string? reason)
        { State=state; Mode=mode; Phase=phase; IndexedChunks=indexed; TotalChunks=total;
          ResidentBytes=resident; PeakBytes=peak; CacheReused=reused; Reason=reason; }
        static string Text(JObject value, string key, int bound)
        {
            var token=value[key];
            if(token?.Type!=JTokenType.String)throw new InvalidDataException("Missing replay state "+key);
            var text=token.Value<string>()!;
            if(text.Length==0||text.Length>bound)throw new InvalidDataException("Invalid replay state "+key);
            return text;
        }
        static ulong Unsigned(JObject value,string key)
        {
            var token=value[key];
            if(token?.Type!=JTokenType.Integer||!ulong.TryParse(token.ToString(),NumberStyles.None,CultureInfo.InvariantCulture,out var result))
                throw new InvalidDataException("Invalid replay state "+key);
            return result;
        }
        public static SourceReplayState Read(JObject value)
        {
            if(value["type"]?.Value<string>()!="replay_state")throw new InvalidDataException("Invalid replay state message");
            var state=Text(value,"state",16);var mode=Text(value,"mode",16);
            if(state!="loading"&&state!="ready"&&state!="failed")throw new InvalidDataException("Unknown replay state");
            if(mode!="paged"&&mode!="eager"&&mode!="discovering")throw new InvalidDataException("Unknown replay mode");
            var progress=value["progress"] as JObject??throw new InvalidDataException("Missing replay progress");
            var phase=Text(progress,"phase",128);var indexed=Unsigned(progress,"indexed_chunks");var total=Unsigned(progress,"total_chunks");
            var resident=Unsigned(progress,"resident_bytes");var peak=Unsigned(progress,"peak_bytes");
            if(indexed>total||resident>peak)throw new InvalidDataException("Inconsistent replay progress");
            if(progress["cache_reused"]?.Type!=JTokenType.Boolean)throw new InvalidDataException("Invalid replay cache state");
            string? reason=null;
            if(progress["reason"] is JToken reasonToken&&reasonToken.Type!=JTokenType.Null)
            { if(reasonToken.Type!=JTokenType.String)throw new InvalidDataException("Invalid replay reason");reason=reasonToken.Value<string>();if(reason!.Length>8192)throw new InvalidDataException("Replay reason exceeds bound"); }
            if(state=="failed"&&string.IsNullOrEmpty(reason))throw new InvalidDataException("Failed replay has no reason");
            return new SourceReplayState(state,mode,phase,indexed,total,resident,peak,progress["cache_reused"]!.Value<bool>(),reason);
        }
    }
}
