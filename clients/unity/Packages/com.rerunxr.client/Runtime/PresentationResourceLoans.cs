#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
namespace RerunXR.Client
{
    /// Renderer owners independently retain old complete epochs; updating volume
    /// residency cannot accidentally release point/POSE (or the reverse).
    public sealed class PresentationResourceLoans
    {
        public const int MaximumOwners=16,MaximumIds=65536;
        readonly Dictionary<string,HashSet<ulong>> owners=new Dictionary<string,HashSet<ulong>>(StringComparer.Ordinal);
        HashSet<ulong> ids=new HashSet<ulong>();
        public IEnumerable<ulong> Ids=>ids;
        public void Set(string owner,IEnumerable<ulong> references)
        {
            if(string.IsNullOrEmpty(owner)||owner.Length>128)throw new ArgumentException("Invalid presentation resource owner",nameof(owner));
            var next=new HashSet<ulong>();var count=0;foreach(var id in references){if(++count>MaximumIds)throw new InvalidDataException("Presentation resource retention exceeds bound");next.Add(id);}
            if(next.Count!=0&&!owners.ContainsKey(owner)&&owners.Count>=MaximumOwners)throw new InvalidDataException("Too many presentation resource owners");
            var union=new HashSet<ulong>();foreach(var pair in owners)if(pair.Key!=owner){union.UnionWith(pair.Value);if(union.Count>MaximumIds)throw new InvalidDataException("Presentation resource retention exceeds bound");}
            union.UnionWith(next);if(union.Count>MaximumIds)throw new InvalidDataException("Presentation resource retention exceeds bound");
            if(next.Count==0)owners.Remove(owner);else owners[owner]=next;ids=union;
        }
        public void Clear(){owners.Clear();ids.Clear();}
    }
}
