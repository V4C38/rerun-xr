#nullable enable
using System;using System.Collections.Generic;using System.IO;using System.Linq;
namespace RerunXR.Client {
 /// <summary>Exact native-PTS metadata, independent of decoder ordering and scene JSON lifetimes.</summary>
 public sealed class VideoCanvasSnapshot {
  public PresentationKey Key{get;}public long Pts{get;}public ImageComposition Composition{get;}public long Bytes{get;}
  internal VideoCanvasSnapshot(PresentationKey key,long pts,ImageComposition composition,long bytes){Key=key;Pts=pts;Composition=composition;Bytes=bytes;}
 }
 public sealed class VideoCanvasSnapshots {
  public const int MaximumPerPresentation=8,MaximumPresentations=64;public const long MaximumBytes=8*1024*1024;
  readonly Dictionary<(PresentationKey,long),LinkedListNode<VideoCanvasSnapshot>> entries=new Dictionary<(PresentationKey,long),LinkedListNode<VideoCanvasSnapshot>>();
  readonly LinkedList<VideoCanvasSnapshot> age=new LinkedList<VideoCanvasSnapshot>();
  public long Bytes{get;private set;}public int Count=>entries.Count;
  static long Estimate(ImageComposition composition){long bytes=512;foreach(var layer in composition.Overlays){bytes=checked(bytes+128+layer.EntityPath.Length*2);foreach(var primitive in layer.Primitives)bytes=checked(bytes+128+primitive.Positions.Length*40L+(primitive.Label?.Length??0)*2);}return bytes;}
  void Remove(LinkedListNode<VideoCanvasSnapshot> node){entries.Remove((node.Value.Key,node.Value.Pts));Bytes-=node.Value.Bytes;age.Remove(node);}
  public void Add(PresentationKey key,long pts,ImageComposition composition){
   if(!composition.OverlayOnly||composition.Rasters.Length!=0)throw new InvalidDataException("Native canvas snapshots cannot contain synthetic raster resources");
   var bytes=Estimate(composition);if(bytes>MaximumBytes)throw new InvalidDataException("Native canvas snapshot exceeds bounded metadata budget");
   if(!entries.Keys.Any(item=>item.Item1.Equals(key))&&entries.Keys.Select(item=>item.Item1).Distinct().Count()>=MaximumPresentations)throw new InvalidDataException("Native canvas presentation count exceeds bound");
   if(entries.TryGetValue((key,pts),out var old))Remove(old);
   while(entries.Keys.Count(item=>item.Item1.Equals(key))>=MaximumPerPresentation){var oldest=age.First;while(oldest!=null&&!oldest.Value.Key.Equals(key))oldest=oldest.Next;Remove(oldest!);}
   while(Bytes+bytes>MaximumBytes)Remove(age.First!);
   var snapshot=new VideoCanvasSnapshot(key,pts,composition,bytes);entries.Add((key,pts),age.AddLast(snapshot));Bytes+=bytes;
  }
  public bool TryGet(PresentationKey key,long presentedPts,out VideoCanvasSnapshot? snapshot){if(entries.TryGetValue((key,presentedPts),out var node)){snapshot=node.Value;return true;}snapshot=null;return false;}
  public void Remove(PresentationKey key){var node=age.First;while(node!=null){var next=node.Next;if(node.Value.Key.Equals(key))Remove(node);node=next;}}
  public void Clear(){entries.Clear();age.Clear();Bytes=0;}
 }
}
