using UnityEngine;
using UnityEngine.UI;
using TMPro;
namespace RerunXR.Presentation
{
    public static class MenuOverlay
    {
        static Material material;
        static readonly System.Collections.Generic.List<Graphic> graphics=new System.Collections.Generic.List<Graphic>();
        public static void Apply(Transform root)
        {
            if(material==null){material=new Material(Resources.Load<Shader>("WristOverlay"));material.renderQueue=4000;}
            root.GetComponentsInChildren(true,graphics);
            foreach(var graphic in graphics){
                if(graphic.gameObject.layer!=NarrativeBackdropFeature.Layer)VolumePanelDepth.RegisterOverlay(graphic);
                if(graphic is TMP_Text text){
                    var owned=graphic.GetComponent<OwnedUiMaterial>();
                    if(owned==null){owned=graphic.gameObject.AddComponent<OwnedUiMaterial>();owned.Value=new Material(text.fontSharedMaterial);}
                    owned.Value.renderQueue=4000;owned.Value.SetFloat("_ZTestMode",8);owned.Value.SetFloat("unity_GUIZTestMode",8);text.fontSharedMaterial=owned.Value;continue;
                }
                // TMP derives these cached materials from the parent's owned font
                // material. Keep their SDF/sprite shader and atlas intact.
                if(graphic is TMP_SubMeshUI glyphs){
                    var fontMaterial=glyphs.sharedMaterial;
                    if(fontMaterial!=null&&glyphs.fallbackMaterial!=null&&fontMaterial.renderQueue!=4000){fontMaterial.renderQueue=4000;fontMaterial.SetFloat("_ZTestMode",8);fontMaterial.SetFloat("unity_GUIZTestMode",8);}
                    continue;
                }
                var radial=graphic.GetComponent<RadialHoverFeedback>();
                if(radial!=null)radial.UseOverlay();
                else if(graphic.GetComponent(typeof(OwnedUiMaterial)) is OwnedUiMaterial custom&&custom.Value!=null){custom.Value.renderQueue=4000;custom.Value.SetInt("unity_GUIZTestMode",8);graphic.material=custom.Value;}
                else if(graphic.material!=material)graphic.material=material;
            }
        }
    }
}
