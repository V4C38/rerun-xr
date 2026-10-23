#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client
{
    public sealed partial class RerunXRSession
    {
        public bool SupportsDynamicQuality=>!IsLocal&&connectionStarted;
        public static bool TryClassRateMaximum(string name,out int maximum)
        {
            switch(name){
                case "points":case "images":maximum=10;return true;
                case "meshes":case "volumes":maximum=2;return true;
                case "transforms":maximum=30;return true;
                case "depth":case "splats":case "geo":case "graphs":case "video_transcoded":maximum=5;return true;
                default:maximum=0;return false;
            }
        }
        public Task SetClassRatesAsync(IReadOnlyDictionary<string,int> rates,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if(IsLocal)throw new NotSupportedException("This recording uses fixed prepared quality");
            if(rates==null||rates.Count==0||rates.Count>10)throw new ArgumentException("At least one known class rate is required",nameof(rates));
            var owned=new Dictionary<string,int>(StringComparer.Ordinal);
            foreach(var rate in rates){
                if(!TryClassRateMaximum(rate.Key,out int max)||rate.Value<Math.Max(1,Scene.MinimumRate)||rate.Value>max)throw new ArgumentOutOfRangeException(nameof(rates),"Class rate is outside its supported range");
                owned.Add(rate.Key,rate.Value);
            }
            return SendAsync(new{type="budget_request",rates=owned},cancellation);
        }
        public Task SetSplatQualityAsync(int? maximumCount,int? maximumDegree,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if(IsLocal)throw new NotSupportedException("This recording uses fixed prepared quality");
            if(!maximumCount.HasValue&&!maximumDegree.HasValue||maximumCount<1||maximumCount>1000000||maximumDegree<0||maximumDegree>3)throw new ArgumentOutOfRangeException(nameof(maximumCount));
            if(!SupportsDataFeature("splats"))throw new NotSupportedException("Splat quality was not negotiated");
            var budgets=new JObject();if(maximumCount.HasValue)budgets["max_splats"]=maximumCount.Value;if(maximumDegree.HasValue)budgets["max_splat_sh_degree"]=maximumDegree.Value;
            return SendAsync(new{type="budget_request",budgets},cancellation);
        }
        public Task SelectRecordingAsync(string store,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if(string.IsNullOrWhiteSpace(store)||store.Length>2048||store.Any(char.IsControl))throw new ArgumentException("Recording identity required",nameof(store));
            if(IsLocal){
                if(store!=localStore!.Manifest.StoreId)throw new ArgumentException("Only the opened package recording is available",nameof(store));
                return Task.CompletedTask;
            }
            if(!RecordingBrowser.Choices.Any(r=>r.StoreId==store&&r.Available))throw new ArgumentException("Recording is not offered by this host",nameof(store));
            return SendAsync(new{type="recording_request",store_id=store},cancellation);
        }
    }
}
