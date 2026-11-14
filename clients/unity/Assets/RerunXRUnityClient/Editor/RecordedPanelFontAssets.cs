using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;
namespace RerunXR.Presentation.Editor
{
    /// <summary>Original OFL Noto sources; bounded shared CJK SDF and color emoji
    /// atlases. Offline/reproducible: build does not download any assets.</summary>
    public static class RecordedPanelFontAssets
    {
        const string Root="Assets/RerunXRUnityClient/Resources/RerunXR/";
        public const string CjkPath=Root+"Fonts/NotoSansCJKsc-SDF.asset",EmojiPath=Root+"Fonts/NotoColorEmoji-Color.asset";
        public static void Ensure()
        {
            LabelFontAssets.Ensure();ValidateSources();
            var primary=AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(LabelFontAssets.FontPath);
            var cjk=Create("NotoSansCJKsc-Regular.otf",CjkPath,"Noto Sans CJK SDF",GlyphRenderMode.SDFAA,48,6,"TextMeshPro/Mobile/Distance Field","中文日本語한글"+string.Concat(JObject.Parse(File.ReadAllText(Root+"Localization/zh-Hans.json")).Properties().Select(entry=>((string)entry.Value).Replace("\n","").Replace("\r","").Replace("\t",""))));
            var emoji=Create("NotoColorEmoji.ttf",EmojiPath,"Noto Color Emoji",GlyphRenderMode.COLOR,109,0,"TextMeshPro/Sprite","😀🚀⚠");
            var mono=Create("JetBrainsMono-Regular.ttf",Root+"Fonts/JetBrainsMono-SDF.asset","JetBrains Mono SDF",GlyphRenderMode.SDFAA,48,6,"TextMeshPro/Mobile/Distance Field","0123456789.-+ Pa m/s s tick");mono.fallbackFontAssetTable=new List<TMP_FontAsset>{cjk,emoji};EditorUtility.SetDirty(mono);
            primary.fallbackFontAssetTable=new List<TMP_FontAsset>{cjk,emoji};
            TMP_Settings.fallbackFontAssets=new List<TMP_FontAsset>{cjk,emoji};TMP_Settings.emojiFallbackTextAssets=new List<TMP_Asset>{emoji};TMP_Settings.enableEmojiSupport=true;
            var settings=AssetDatabase.LoadAssetAtPath<TMP_Settings>("Assets/TextMesh Pro/Resources/TMP Settings.asset");
            EditorUtility.SetDirty(primary);EditorUtility.SetDirty(settings);AssetDatabase.SaveAssets();
            foreach(var name in new[]{"NotoSansCJK-OFL.txt","NotoColorEmoji-OFL.txt"}){var target="Assets/StreamingAssets/rerun-ui-notices/"+name;Directory.CreateDirectory(Path.GetDirectoryName(target));File.Copy(Root+"Licenses/"+name,target,true);}
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            if(!AssetDatabase.GetDependencies(LabelFontAssets.FontPath,true).Contains(CjkPath)||!AssetDatabase.GetDependencies(LabelFontAssets.FontPath,true).Contains(EmojiPath))throw new InvalidOperationException("Recorded panel fallback fonts are not serialized player dependencies");
        }
        static TMP_FontAsset Create(string sourceName,string assetPath,string name,GlyphRenderMode mode,int size,int padding,string shaderName,string prewarm)
        {
            var source=AssetDatabase.LoadAssetAtPath<Font>(Root+"Fonts/"+sourceName);if(source==null)throw new InvalidOperationException("Packaged fallback source did not import: "+sourceName);
            var font=AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(assetPath);
            if(font!=null && (font.material==null || font.atlasTextures==null || font.atlasTextures.Length!=1 || font.atlasTextures[0]==null)) {AssetDatabase.DeleteAsset(assetPath);font=null;}
            if(font==null){font=TMP_FontAsset.CreateFontAsset(source,size,padding,mode,2048,2048,AtlasPopulationMode.Dynamic,false);if(font==null)throw new InvalidOperationException("Fallback font creation failed: "+name);font.name=name;font.fallbackFontAssetTable=new List<TMP_FontAsset>();AssetDatabase.CreateAsset(font,assetPath);AssetDatabase.AddObjectToAsset(font.material,font);AssetDatabase.AddObjectToAsset(font.atlasTextures[0],font);EditorUtility.SetDirty(font);AssetDatabase.SaveAssets();}
            var shader=Shader.Find(shaderName);if(shader==null)throw new InvalidOperationException("Original TMP fallback shader missing: "+shaderName);font.material.shader=shader;
            // Pinned TMP's string overload queries each UTF-16 half independently.
            // Its uint[] overload combines UTF-16 surrogate pairs through GetCodePoint.
            var codepoints=new List<uint>();var required=new List<int>();
            for(int i=0;i<prewarm.Length;i++) {
                int scalar=char.ConvertToUtf32(prewarm,i);required.Add(scalar);
                bool present=font.HasCharacter(scalar);
                if(!present)codepoints.Add(prewarm[i]);
                if(scalar>0xffff){i++;if(!present)codepoints.Add(prewarm[i]);}
            }
            if(codepoints.Count>0)
            {
                // Append-only preparation must not repack glyphs already referenced by existing labels.
                var oldGlyphs=font.glyphTable.ToDictionary(g=>g.index,g=>(Metrics:g.metrics,Rect:g.glyphRect,Scale:g.scale,Atlas:g.atlasIndex));
                var oldCharacters=font.characterTable.ToDictionary(c=>c.unicode,c=>(Glyph:c.glyphIndex,Scale:c.scale));
                font.TryAddCharacters(codepoints.ToArray(),out uint[] missing);
                var currentGlyphs=font.glyphTable.ToDictionary(g=>g.index);var currentCharacters=font.characterTable.ToDictionary(c=>c.unicode);
                foreach(var entry in oldGlyphs)
                    if(!currentGlyphs.TryGetValue(entry.Key,out var glyph)||!glyph.metrics.Equals(entry.Value.Metrics)||!glyph.glyphRect.Equals(entry.Value.Rect)||glyph.scale!=entry.Value.Scale||glyph.atlasIndex!=entry.Value.Atlas)
                        throw new InvalidOperationException("Appending fallback glyphs changed existing metrics or atlas placement: "+name+" glyph "+entry.Key);
                foreach(var entry in oldCharacters)
                    if(!currentCharacters.TryGetValue(entry.Key,out var character)||character.glyphIndex!=entry.Value.Glyph||character.scale!=entry.Value.Scale)
                        throw new InvalidOperationException("Appending fallback glyphs changed an existing character mapping: "+name+" U+"+entry.Key.ToString("X"));
                Debug.Log("RERUN_XR_FONT_APPEND_PRESERVED "+name+" previous_glyphs="+oldGlyphs.Count+" appended="+(font.glyphTable.Count-oldGlyphs.Count));
            }
            var absent=required.Where(value=>!font.HasCharacter(value)).ToArray();
            if(absent.Length!=0)throw new InvalidOperationException("Fallback source misses required glyphs: "+string.Join(" ",absent.Select(value=>"U+"+value.ToString("X"))));
            if(font.sourceFontFile!=source||font.atlasPopulationMode!=AtlasPopulationMode.Dynamic||font.isMultiAtlasTexturesEnabled||font.atlasTextures.Length!=1||font.atlasWidth!=2048||font.atlasHeight!=2048||font.atlasTextures[0].width!=2048||font.atlasTextures[0].height!=2048)throw new InvalidOperationException("Fallback font must remain one bounded2048atlas");
            if(mode==GlyphRenderMode.COLOR&&font.atlasTextures[0].format!=TextureFormat.RGBA32)throw new InvalidOperationException("Emoji fallback lost original color pixels");
            EditorUtility.SetDirty(font);EditorUtility.SetDirty(font.material);EditorUtility.SetDirty(font.atlasTextures[0]);return font;
        }
        static void ValidateSources()
        {
            var manifest=JObject.Parse(File.ReadAllText(Root+"Fonts/recorded-panels-font-provenance.json"));
            foreach(var file in manifest["files"]!){var path=Root+(string)file["file"];using var sha=SHA256.Create();var actual=BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(path))).Replace("-","").ToLowerInvariant();if(actual!=(string)file["sha256"])throw new InvalidOperationException("Fallback font source differs from pinned provenance: "+path);}
        }
    }
}
