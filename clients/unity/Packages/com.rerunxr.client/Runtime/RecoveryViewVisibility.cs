#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
namespace RerunXR.Client
{
    /// <summary>Capture semantic availability, including acknowledged/pruned overrides; inactive tab rectangles are not visibility choices.</summary>
    public static class RecoveryViewVisibility
    {
        public static IReadOnlyDictionary<uint,bool> Capture(BlueprintLayout layout,IReadOnlyDictionary<uint,bool> overrides,IEnumerable<uint> locallyHidden)
        {
            if(layout==null)throw new ArgumentNullException(nameof(layout));
            if(overrides.Count>65536)throw new InvalidDataException("Recovery visibility exceeds source inventory bound");
            var hidden=new HashSet<uint>();foreach(var id in locallyHidden){hidden.Add(id);if(hidden.Count>65536)throw new InvalidDataException("Recovery hidden views exceed source inventory bound");}
            var result=new Dictionary<uint,bool>();
            foreach(var pair in layout.Views)result.Add(pair.Key,overrides.TryGetValue(pair.Key,out var choice)?choice:!hidden.Contains(pair.Key)&&pair.Value.Visible);
            return result;
        }
    }
}
