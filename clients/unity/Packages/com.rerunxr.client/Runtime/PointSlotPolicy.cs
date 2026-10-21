#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
namespace RerunXR.Client
{
    /// <summary>GPU-independent slot ownership. Live/static regions are disjoint
    /// sets of physical slots in one fixed arena. Region migration changes only
    /// ownership metadata; immutable bytes and their physical slot do not move.</summary>
    public sealed class PointSlotPolicy
    {
        public readonly struct Reservation
        {
            public readonly int Slot; public readonly ulong Id; public readonly ulong? EvictedId; internal readonly long Serial;
            internal Reservation(int slot,ulong id,ulong? evicted,long serial){Slot=slot;Id=id;EvictedId=evicted;Serial=serial;}
        }
        readonly int capacity;
        readonly ulong?[] owners;
        readonly long[] use;
        readonly Dictionary<ulong,int> resident=new Dictionary<ulong,int>();
        readonly Dictionary<int,Reservation> uploads=new Dictionary<int,Reservation>();
        HashSet<ulong> required=new HashSet<ulong>(), liveRequired=new HashSet<ulong>();
        HashSet<int> ring=new HashSet<int>();
        long clock,serial;int cursor;
        public int Capacity=>capacity;
        public int ResidentCount=>resident.Count;
        public int LiveSlots=>ring.Count;
        public int UploadingCount=>uploads.Count;
        public long Evictions{get;private set;}
        public IEnumerable<ulong> ResidentIds=>resident.Keys;
        public PointSlotPolicy(int capacity){if(capacity<1||capacity>65536)throw new ArgumentOutOfRangeException(nameof(capacity));this.capacity=capacity;owners=new ulong?[capacity];use=new long[capacity];}
        public bool TrySlot(ulong id,out int slot)=>resident.TryGetValue(id,out slot);
        public bool IsLiveSlot(int slot)=>ring.Contains(slot);
        public void Begin(IEnumerable<ulong> visible,IEnumerable<ulong> live,int configuredLiveSlots=32)
        {
            if(configuredLiveSlots<1||configuredLiveSlots>capacity)throw new ArgumentOutOfRangeException(nameof(configuredLiveSlots));
            var nextRequired=new HashSet<ulong>(visible);var nextLive=new HashSet<ulong>(live);
            if(nextRequired.Count>capacity||!nextLive.IsSubsetOf(nextRequired))throw new InvalidOperationException("Visible points exceed arena capacity or live references are undeclared");
            if(uploads.Count!=0)throw new InvalidOperationException("Cannot repartition point slots during an upload");
            int staticCount=nextRequired.Count-nextLive.Count;
            int desired=nextLive.Count==0?0:Math.Min(Math.Max(configuredLiveSlots,nextLive.Count),capacity-staticCount);
            // Prepare complete replacement before publishing. Required immutable
            // blobs retain their physical slots even if their source rate changes.
            var nextRing=new HashSet<int>();var staticSlots=new HashSet<int>();
            foreach(var id in nextRequired)if(resident.TryGetValue(id,out var slot)){if(nextLive.Contains(id))nextRing.Add(slot);else staticSlots.Add(slot);}
            foreach(var slot in ring.OrderBy(v=>v))if(nextRing.Count<desired&&!staticSlots.Contains(slot))nextRing.Add(slot);
            for(int slot=0;slot<capacity&&nextRing.Count<desired;slot++)if(!staticSlots.Contains(slot))nextRing.Add(slot);
            if(nextRing.Count!=desired)throw new InvalidOperationException("Cannot admit complete visible point partition");
            required=nextRequired;liveRequired=nextLive;ring=nextRing;cursor%=Math.Max(1,capacity);
            foreach(var id in required)if(resident.TryGetValue(id,out var slot))use[slot]=++clock;
        }
        /// <summary>Only call after the complete wire blob and upload credit are
        /// available. protectedSlots are GPU submissions whose fences have not
        /// passed. Reservations are never exposed as drawable residents.</summary>
        public bool TryReserve(ulong id,ISet<int> protectedSlots,out Reservation reservation)
        {
            reservation=default;
            if(!required.Contains(id))throw new InvalidOperationException("Point upload was not declared visible");
            if(uploads.Values.Any(upload=>upload.Id==id))throw new InvalidOperationException("Point blob upload is already reserved");
            if(resident.ContainsKey(id))throw new InvalidOperationException("Point blob is already resident");
            bool live=liveRequired.Contains(id);int selected=-1;
            if(live){
                for(int n=0;n<capacity;n++){int slot=(cursor+n)%capacity;if(ring.Contains(slot)&&Available(slot,protectedSlots)){selected=slot;break;}}
            }else{
                long oldest=long.MaxValue;
                for(int slot=0;slot<capacity;slot++)if(!ring.Contains(slot)&&Available(slot,protectedSlots)){
                    if(!owners[slot].HasValue){selected=slot;break;}if(use[slot]<oldest){oldest=use[slot];selected=slot;}
                }
            }
            if(selected<0)return false;
            var evicted=owners[selected];if(evicted.HasValue){resident.Remove(evicted.Value);owners[selected]=null;Evictions++;}
            reservation=new Reservation(selected,id,evicted,++serial);uploads.Add(selected,reservation);if(live)cursor=(selected+1)%capacity;return true;
        }
        bool Available(int slot,ISet<int> protectedSlots)=>!protectedSlots.Contains(slot)&&!uploads.ContainsKey(slot)&&(!owners[slot].HasValue||!required.Contains(owners[slot]!.Value));
        public void Complete(Reservation reservation)
        {
            Validate(reservation);uploads.Remove(reservation.Slot);owners[reservation.Slot]=reservation.Id;resident.Add(reservation.Id,reservation.Slot);use[reservation.Slot]=++clock;
        }
        public void Abort(Reservation reservation){Validate(reservation);uploads.Remove(reservation.Slot);}
        void Validate(Reservation value){if(!uploads.TryGetValue(value.Slot,out var pending)||pending.Serial!=value.Serial||pending.Id!=value.Id)throw new InvalidDataException("Stale point upload reservation");}
        public void Clear(){if(uploads.Count!=0)throw new InvalidOperationException("Cannot clear point slots during an upload");Array.Clear(owners,0,owners.Length);Array.Clear(use,0,use.Length);resident.Clear();required.Clear();liveRequired.Clear();ring.Clear();cursor=0;}
    }
    public static class LivePointClassification
    {
        /// <summary>Only authoritative follow-live and the source's point-class
        /// frequency opt into the ring. A static source (source_hz=0) stays LRU
        /// even if client delivery metadata is malformed or a class cap is high.</summary>
        public static HashSet<ulong> Collect(IEnumerable<SceneEntity> entities,bool followLive)
        {
            var live=new HashSet<ulong>();if(!followLive)return live;
            foreach(var part in entities){if(part.kind!="points")continue;string rateClass=(string?)part.Parameters["rate_class"]??"points";
                var source=part.rate?.source_hz??0;var delivered=part.rate?.delivered_hz??0;
                if(rateClass!="points"||double.IsNaN(source)||double.IsInfinity(source)||double.IsNaN(delivered)||double.IsInfinity(delivered)||source<2||delivered<2)continue;
                foreach(var id in part.blob_ids)live.Add(id);
            }return live;
        }
    }
}
