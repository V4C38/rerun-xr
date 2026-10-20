using System;
using UnityEditor;
using UnityEngine;

namespace RerunXR.Presentation.Editor
{
    /// <summary>Preserve pinned 56px SVG raster dimensions and alpha on Editor and Android.</summary>
    public sealed class PresentationAssetImporter : AssetPostprocessor
    {
        const string Icons="Assets/RerunXRUnityClient/Resources/RerunXR/Icons/";
        void OnPreprocessTexture(){if(assetPath.StartsWith(Icons,StringComparison.Ordinal))Configure((TextureImporter)assetImporter);}
        static void Configure(TextureImporter importer)
        {
            importer.textureType=TextureImporterType.Default;
            importer.npotScale=TextureImporterNPOTScale.None;importer.mipmapEnabled=false;importer.sRGBTexture=true;
            importer.alphaSource=TextureImporterAlphaSource.FromInput;importer.alphaIsTransparency=true;importer.isReadable=false;
            importer.maxTextureSize=64;importer.textureCompression=TextureImporterCompression.Uncompressed;
            importer.filterMode=FilterMode.Bilinear;importer.wrapMode=TextureWrapMode.Clamp;
            importer.SetPlatformTextureSettings(new TextureImporterPlatformSettings {name="Android",overridden=true,maxTextureSize=64,format=TextureImporterFormat.RGBA32,textureCompression=TextureImporterCompression.Uncompressed});
        }
        public static void Prepare()
        {
            foreach(var guid in AssetDatabase.FindAssets("t:Texture2D",new[]{Icons.TrimEnd('/')})){
                var path=AssetDatabase.GUIDToAssetPath(guid);var importer=AssetImporter.GetAtPath(path) as TextureImporter;if(importer==null)continue;
                Configure(importer);importer.SaveAndReimport();
            }
        }
    }
}
