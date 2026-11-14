#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace RerunXR.Client.Packages
{
    /// <summary>Local stores pin their directories until disposal and completion of borrowed read jobs.</summary>
    internal static class PackageRootLeases
    {
        internal static readonly object Gate=new object();
        static readonly Dictionary<string,int> roots=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        internal static IDisposable Acquire(string root)
        {
            lock(Gate){roots.TryGetValue(root,out var n);roots[root]=n+1;return new Lease(root);}
        }
        internal static bool InUse(string candidate)=>roots.Keys.Any(root=>string.Equals(root,candidate,StringComparison.OrdinalIgnoreCase)||root.StartsWith(candidate+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||candidate.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase));
        sealed class Lease:IDisposable
        {
            string? root;internal Lease(string value){root=value;}
            public void Dispose(){lock(Gate){if(root==null)return;if(roots[root]==1)roots.Remove(root);else roots[root]--;root=null;}}
        }
    }

    /// <summary>Retires only known inactive bundled caches; custom/imported libraries are outside this lifecycle.</summary>
    public static class BundledCacheRetirement
    {
        static readonly HashSet<string> knownIds=new HashSet<string>(new[]{"go2-moving","arkit-scenes","urdf","dicom-mri","aist","pandaset","ur5-hanoi","nuscenes","hocap","openneuro-mri","mast3r-slam"},StringComparer.Ordinal);
        static bool Hash(string name)=>name.Length==64&&name.All(c=>c>='0'&&c<='9'||c>='a'&&c<='f');
        static bool TreeIsRegular(string path)
        {
            foreach(var entry in Directory.EnumerateFileSystemEntries(path)){
                var attributes=File.GetAttributes(entry);
                if((attributes&FileAttributes.ReparsePoint)!=0)return false;
                if((attributes&FileAttributes.Directory)!=0&&!TreeIsRegular(entry))return false;
            }
            return true;
        }
        public static IReadOnlyList<string> Retire(string bundledRoot,IReadOnlyDictionary<string,string> currentCatalogue,string activeIdentity,Func<bool> stillCurrent,CancellationToken cancellation)
        {
            var root=Path.GetFullPath(bundledRoot).TrimEnd(Path.DirectorySeparatorChar);
            if(Path.GetFileName(root)!="BundledRecordings"||!Hash(activeIdentity)||currentCatalogue.Count==0||currentCatalogue.Any(p=>!knownIds.Contains(p.Key)||!Hash(p.Value)))throw new InvalidDataException("Invalid bundled cache retirement scope");
            var removed=new List<string>();if(!Directory.Exists(root))return removed;
            // Never traverse linked roots or children; no data outside this exact app-owned tree is eligible.
            for(string? parent=root;parent!=null;parent=Path.GetDirectoryName(parent))if((File.GetAttributes(parent)&FileAttributes.ReparsePoint)!=0)return removed;
            lock(PackageRootLeases.Gate){
                foreach(var id in Directory.EnumerateDirectories(root)){
                    cancellation.ThrowIfCancellationRequested();if(!stillCurrent())return removed;
                    var name=Path.GetFileName(id);if(!knownIds.Contains(name)||(File.GetAttributes(id)&FileAttributes.ReparsePoint)!=0)continue;
                    foreach(var directory in Directory.EnumerateDirectories(id)){
                        cancellation.ThrowIfCancellationRequested();if(!stillCurrent())return removed;
                        var identity=Path.GetFileName(directory);
                        if(!Hash(identity)||identity==activeIdentity||currentCatalogue.TryGetValue(name,out var keep)&&identity==keep)continue;
                        if((File.GetAttributes(directory)&FileAttributes.ReparsePoint)!=0||PackageRootLeases.InUse(directory)||!TreeIsRegular(directory))continue;
                        Directory.Delete(directory,true);removed.Add(directory);
                    }
                }
            }
            return removed;
        }
    }
}
