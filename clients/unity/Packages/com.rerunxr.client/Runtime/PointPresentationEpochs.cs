#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
namespace RerunXR.Client
{
    /// A complete presentation is replaced atomically, independently for each
    /// view/source pair. Pending tiles never become a partial accumulated cloud.
    public sealed class PointPresentationEpochs<T> where T:class
    {
        public const int MaximumPresentations=131072;
        public sealed class Candidate
        {
            public readonly PresentationKey Key;public readonly T Value;public readonly ulong[] Points,Poses;
            public Candidate(PresentationKey key,T value,IEnumerable<ulong> points,IEnumerable<ulong> poses){Key=key;Value=value;Points=points.Distinct().ToArray();Poses=poses.Distinct().ToArray();}
        }
        readonly Dictionary<PresentationKey,Candidate> current=new Dictionary<PresentationKey,Candidate>(),pending=new Dictionary<PresentationKey,Candidate>();
        public IEnumerable<Candidate> Visible=>current.Values;
        public IEnumerable<ulong> RequiredPoints=>pending.Values.Concat(current.Values).SelectMany(group=>group.Points).Distinct();
        public IEnumerable<ulong> RequiredPoses=>pending.Values.Concat(current.Values).SelectMany(group=>group.Poses).Distinct();
        public int PendingCount=>pending.Count;
        public void Set(IEnumerable<Candidate> candidates,bool retainComplete,int slotLimit)
        {
            if(slotLimit<=0)throw new ArgumentOutOfRangeException(nameof(slotLimit));
            var next=new Dictionary<PresentationKey,Candidate>();foreach(var candidate in candidates){if(candidate.Points.Length==0)continue;if(!next.TryAdd(candidate.Key,candidate))throw new InvalidDataException("Duplicate point presentation");}
            if(next.Count>MaximumPresentations)throw new InvalidDataException("Too many point presentations");
            var retained=retainComplete?current.Values.Where(group=>next.ContainsKey(group.Key)):Enumerable.Empty<Candidate>();
            // Protect complete old/new dependency unions before any active group
            // changes. A maximum-size cloud needs source admission headroom; it
            // cannot silently overwrite all old slots while waiting for new data.
            if(next.Values.Concat(retained).SelectMany(group=>group.Points).Distinct().Take(slotLimit+1).Count()>slotLimit)throw new InvalidDataException("Point epoch overlap exceeds GPU tile slots; reduce source density or pause for an exact seek");
            foreach(var key in current.Keys.Where(key=>!retainComplete||!next.ContainsKey(key)).ToArray())current.Remove(key);
            pending.Clear();foreach(var pair in next)pending.Add(pair.Key,pair.Value);
        }
        public bool Commit(Func<ulong,bool> pointComplete,Func<ulong,bool> poseComplete)
        {
            foreach(var pair in pending.ToArray())if(pair.Value.Points.All(pointComplete)&&pair.Value.Poses.All(poseComplete)){current[pair.Key]=pair.Value;pending.Remove(pair.Key);}
            return pending.Count==0;
        }
        public void Clear(){current.Clear();pending.Clear();}
    }
}
