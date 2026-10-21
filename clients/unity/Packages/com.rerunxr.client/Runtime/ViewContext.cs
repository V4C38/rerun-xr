#nullable enable
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client {
 /// <summary>Current view-space placement, separate from shared source-local geometry/POSE resources.</summary>
 public sealed class ViewContext {
  public double[] ViewFromRoot{get;}public string Origin{get;}public string Coordinates{get;}public bool Recorded{get;}
  static readonly ViewContext Default=new ViewContext(PoseDrawParameters.Identity,"/","RDF",false);
  ViewContext(double[] matrix,string origin,string coordinates,bool recorded){ViewFromRoot=matrix;Origin=origin;Coordinates=coordinates;Recorded=recorded;}
  public static ViewContext Read(JObject parameters){if(parameters["view_from_root"]==null)return Default;var matrix=BlueprintView.Affine(parameters["view_from_root"]);var origin=BlueprintLayout.Text(parameters["view_origin"],4096);var coordinates=BlueprintLayout.Text(parameters["view_coordinates"],3);if(!origin.StartsWith("/",StringComparison.Ordinal)||coordinates.Length!=3||coordinates.Any(c=>"RLUDFB".IndexOf(c)<0))throw new InvalidDataException("Invalid recorded view context");var axes=coordinates.Select(c=>c=='R'||c=='L'?0:c=='U'||c=='D'?1:2).ToArray();if(axes.Distinct().Count()!=3)throw new InvalidDataException("View axes are not independent");return new ViewContext(matrix,origin,coordinates,true);}
 }
}
