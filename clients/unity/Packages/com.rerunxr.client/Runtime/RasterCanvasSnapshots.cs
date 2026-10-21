#nullable enable
using System;using System.Collections.Generic;using System.Globalization;using System.IO;using System.Linq;using System.Runtime.CompilerServices;using System.Text;
namespace RerunXR.Client {
 /// <summary>Bounded complete raster+overlay epochs. Metadata is selected by the actual
 /// presented raster, never by the newest scene while its JPEG is still decoding.</summary>
 public sealed class RasterCanvasSnapshots {
  public const int MaximumPerPresentation=8,MaximumPresentations=2048;public const long MaximumBytes=8*1024*1024;
  sealed class Stamp {public string Value="";}
  sealed class Entry {public PresentationKey Key;public string Stamp="";public ImageComposition Composition=null!;public long Bytes;}
  readonly ConditionalWeakTable<ImageComposition,Stamp> stamps=new ConditionalWeakTable<ImageComposition,Stamp>();
  readonly Dictionary<(PresentationKey,string),LinkedListNode<Entry>> entries=new Dictionary<(PresentationKey,string),LinkedListNode<Entry>>();
  readonly Dictionary<PresentationKey,int> sourceCounts=new Dictionary<PresentationKey,int>();
  readonly LinkedList<Entry> age=new LinkedList<Entry>();readonly HashSet<(PresentationKey,string)> protectedKeys=new HashSet<(PresentationKey,string)>();
  public long Bytes{get;private set;}public int Count=>entries.Count;
  string Identity(ImageComposition raster)=>stamps.GetValue(raster,value=>{
   if(value.Rasters.Length==0)throw new InvalidDataException("Raster epoch requires actual IMG resources");
   var text=new StringBuilder();void Number(double n)=>text.Append(n.ToString("R",CultureInfo.InvariantCulture)).Append(';');
   foreach(var layer in value.Rasters.OrderBy(layer=>layer.SourceKind,StringComparer.Ordinal)){
    text.Append(layer.SourceKind).Append(':').Append(layer.BlobId.ToString(CultureInfo.InvariantCulture)).Append(':').Append(layer.SampleTime?.ToString(CultureInfo.InvariantCulture)??"static").Append(':').Append(layer.SourcePts?.ToString(CultureInfo.InvariantCulture)??"none").Append(';');
    foreach(var n in layer.ImageFromPixel)Number(n);Number(layer.Opacity);Number(layer.DrawOrder);Number(layer.Filter);Number(layer.MinFilter);
    foreach(var n in layer.SourceResolution)Number(n);
   }return new Stamp{Value=text.ToString()};
  }).Value;
  static long Estimate(ImageComposition value,string stamp){long n=512+stamp.Length*2L+value.Rasters.Length*256L;foreach(var layer in value.Overlays){n=checked(n+128+layer.EntityPath.Length*2L);foreach(var primitive in layer.Primitives)n=checked(n+128+primitive.Positions.Length*40L+(primitive.Label?.Length??0)*2L);}return n;}
  void Remove(LinkedListNode<Entry> node){entries.Remove((node.Value.Key,node.Value.Stamp));Bytes-=node.Value.Bytes;age.Remove(node);var count=sourceCounts[node.Value.Key]-1;if(count==0)sourceCounts.Remove(node.Value.Key);else sourceCounts[node.Value.Key]=count;}
  public void Protect(IEnumerable<(PresentationKey Key,ImageComposition Raster)> values){var next=values.Select(value=>(value.Key,Identity(value.Raster))).ToArray();protectedKeys.Clear();protectedKeys.UnionWith(next);}
  public void Add(PresentationKey key,ImageComposition raster,ImageComposition complete){
   var stamp=Identity(raster);if(!complete.RequiredIds.OrderBy(id=>id).SequenceEqual(raster.RequiredIds.OrderBy(id=>id)))throw new InvalidDataException("Complete canvas epoch changed source raster ownership");
   var bytes=Estimate(complete,stamp);if(bytes>MaximumBytes)throw new InvalidDataException("Raster canvas epoch exceeds8MiB metadata admission");
   sourceCounts.TryGetValue(key,out var existingCount);if(existingCount==0&&sourceCounts.Count>=MaximumPresentations)throw new InvalidDataException("Raster canvas presentation count exceeds2048");
   entries.TryGetValue((key,stamp),out var old);
   var victims=new List<LinkedListNode<Entry>>();
   bool Available(LinkedListNode<Entry> candidate)=>!ReferenceEquals(candidate,old)&&!victims.Contains(candidate)&&!protectedKeys.Contains((candidate.Value.Key,candidate.Value.Stamp));
   var sourceCount=existingCount-(old==null?0:1);
   for(var item=age.First;sourceCount>=MaximumPerPresentation&&item!=null;item=item.Next)if(item.Value.Key.Equals(key)&&Available(item)){victims.Add(item);sourceCount--;}
   if(sourceCount>=MaximumPerPresentation)throw new InvalidDataException("All raster epochs protected");
   var total=checked(Bytes-(old?.Value.Bytes??0)-victims.Sum(item=>item.Value.Bytes)+bytes);
   for(var item=age.First;total>MaximumBytes&&item!=null;item=item.Next)if(Available(item)){victims.Add(item);total-=item.Value.Bytes;}
   if(total>MaximumBytes)throw new InvalidDataException("Presented canvas epochs exhaust8MiB metadata budget");
   if(old!=null)Remove(old);foreach(var victim in victims)Remove(victim);
   var entry=new Entry{Key=key,Stamp=stamp,Composition=complete,Bytes=bytes};entries.Add((key,stamp),age.AddLast(entry));sourceCounts.TryGetValue(key,out var remaining);sourceCounts[key]=remaining+1;Bytes+=bytes;
  }
  public bool TryGet(PresentationKey key,ImageComposition presented,out ImageComposition? complete){if(entries.TryGetValue((key,Identity(presented)),out var value)){complete=value.Value.Composition;return true;}complete=null;return false;}
  public void Remove(PresentationKey key){var current=age.First;while(current!=null){var next=current.Next;if(current.Value.Key.Equals(key))Remove(current);current=next;}protectedKeys.RemoveWhere(value=>value.Item1.Equals(key));}
  public void Clear(){entries.Clear();age.Clear();sourceCounts.Clear();protectedKeys.Clear();stamps.Clear();Bytes=0;}
 }
}
