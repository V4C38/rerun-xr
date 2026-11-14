using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json;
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
            var cjk=Create("NotoSansCJKsc-Regular.otf",CjkPath,"Noto Sans CJK SDF",GlyphRenderMode.SDFAA,48,6,"TextMeshPro/Mobile/Distance Field",CjkPrewarmCorpus());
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
        /// <summary>Prepare authored app text before qualification hashes, including inline labels and bundled AI text.</summary>
        public static string CjkPrewarmCorpus()
        {
            var scalars=new SortedSet<int>(Enumerable.Range(32,95));
            void Add(string text,bool cjkOnly=false){
                if(string.IsNullOrEmpty(text))return;
                for(int index=0;index<text.Length;index++){
                    int scalar=char.ConvertToUtf32(text,index);if(scalar>0xffff)index++;
                    if(scalar<32||scalar==127||cjkOnly&&(scalar<0x3400||scalar>0x9fff))continue;
                    scalars.Add(scalar);
                }
            }
            Add("中文日本語한글");
            // Stream values rather than materializing the multi-megabyte portable knowledge documents.
            // This includes localisation, all six introductions/narration, credits, catalogue and AI labels.
            foreach(var path in Directory.GetFiles(Root,"*.json",SearchOption.AllDirectories).OrderBy(value=>value,StringComparer.Ordinal)){
                using var input=File.OpenText(path);using var reader=new JsonTextReader(input);
                while(reader.Read())if(reader.TokenType==JsonToken.String)Add(reader.Value as string);
            }
            // Intro profiles and source-backed subject names also contain literal Chinese outside JSON.
            // No runtime locale change or scene/source instantiation is required to collect them.
            foreach(var path in Directory.GetFiles("Assets/RerunXRUnityClient/Runtime","*.cs",SearchOption.AllDirectories).OrderBy(value=>value,StringComparer.Ordinal))Add(File.ReadAllText(path),true);
            return string.Concat(scalars.Select(char.ConvertFromUtf32));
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
            if(codepoints.Count>0)font.TryAddCharacters(codepoints.ToArray(),out uint[] missing);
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
