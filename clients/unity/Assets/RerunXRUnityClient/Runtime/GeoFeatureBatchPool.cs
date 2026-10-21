using System;
using System.Collections.Generic;
using UnityEngine;
namespace RerunXR.Presentation
{
    /// <summary>One 64-batch arena shared by all eight map views, not an arena per view.</summary>
    public sealed class GeoFeatureBatchPool:IDisposable
    {
        public const int MaximumBatches=64;
        readonly List<GeoFeatureGraphic> all=new List<GeoFeatureGraphic>(MaximumBatches);
        readonly Stack<GeoFeatureGraphic> free=new Stack<GeoFeatureGraphic>(MaximumBatches);
        readonly HashSet<GeoFeatureGraphic> leased=new HashSet<GeoFeatureGraphic>();
        readonly Transform parking;bool disposed;
        public Material Features{get;}public Material Tiles{get;}
        public int Allocated=>all.Count;public int Leased=>leased.Count;
        public GeoFeatureBatchPool(Transform owner,Shader shader)
        {
            if(shader==null)throw new ArgumentNullException(nameof(shader));
            var go=new GameObject("Shared map batch parking");go.transform.SetParent(owner,false);go.SetActive(false);parking=go.transform;
            Features=new Material(shader){name="Shared geographic feature material"};
            Tiles=new Material(shader){name="Shared geographic bilinear tile material"};Tiles.SetFloat("_Raster",1);
        }
        public GeoFeatureGraphic Rent(Transform parent)
        {
            if(disposed)throw new ObjectDisposedException(nameof(GeoFeatureBatchPool));
            GeoFeatureGraphic graphic;
            if(free.Count>0)graphic=free.Pop();else
            {
                if(all.Count==MaximumBatches)throw new InvalidOperationException("Shared Geo graphic arena exceeds 64 batches");
                var go=new GameObject("Recycled map features",typeof(RectTransform),typeof(CanvasRenderer),typeof(GeoFeatureGraphic));
                graphic=go.GetComponent<GeoFeatureGraphic>();graphic.material=Features;graphic.raycastTarget=false;all.Add(graphic);
            }
            leased.Add(graphic);graphic.transform.SetParent(parent,false);graphic.rectTransform.anchoredPosition=Vector2.zero;graphic.rectTransform.sizeDelta=new Vector2(640,320);graphic.gameObject.SetActive(true);return graphic;
        }
        public void Return(GeoFeatureGraphic graphic)
        {
            if(graphic==null||!leased.Remove(graphic))return;
            graphic.Set(Array.Empty<GeoFeatureGraphic.Quad>(),0,0);graphic.gameObject.SetActive(false);graphic.transform.SetParent(parking,false);free.Push(graphic);
        }
        public void Dispose()
        {
            if(disposed)return;disposed=true;
            foreach(var graphic in all)if(graphic!=null)UnityEngine.Object.Destroy(graphic.gameObject);
            all.Clear();free.Clear();leased.Clear();UnityEngine.Object.Destroy(Features);UnityEngine.Object.Destroy(Tiles);if(parking!=null)UnityEngine.Object.Destroy(parking.gameObject);
        }
    }
}
