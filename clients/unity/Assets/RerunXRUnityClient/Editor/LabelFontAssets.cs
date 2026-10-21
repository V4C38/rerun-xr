using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using TMPro;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;

namespace RerunXR.Presentation.Editor
{
    /// <summary>Existing licensed Inter source, one bounded atlas, original package TMP resources.</summary>
    public static class LabelFontAssets
    {
        public const string FontPath = "Assets/RerunXRUnityClient/Resources/RerunXR/Fonts/Inter-Medium-SDF.asset";
        const string SourcePath = "Assets/RerunXRUnityClient/Resources/RerunXR/Fonts/Inter-Medium.otf";
        const string SettingsPath = "Assets/TextMesh Pro/Resources/TMP Settings.asset";
        const string MobileShaderPath = "Assets/TextMesh Pro/Shaders/TMP_SDF-Mobile.shader";
        const string ShaderName = "TextMeshPro/Mobile/Distance Field";
        sealed class Entry { public string Path; public byte[] Asset, Meta; }

        public static string Ensure()
        {
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath("Packages/com.unity.ugui/package.json");
            if (package == null) throw new InvalidOperationException("Installed com.unity.ugui package is required for TMP resources");
            ImportOriginalResources(Path.Combine(package.resolvedPath, "Package Resources/TMP Essential Resources.unitypackage"));
            CopyOriginal(Path.Combine(package.resolvedPath, "LICENSE.md"), "Assets/RerunXRUnityClient/Resources/RerunXR/Licenses/TextMeshPro-Unity-LICENSE.md");
            CopyOriginal(Path.Combine(package.resolvedPath, "LICENSE.md"), "Assets/StreamingAssets/rerun-ui-notices/TextMeshPro-Unity-LICENSE.txt");
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            var source = AssetDatabase.LoadAssetAtPath<Font>(SourcePath);
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(MobileShaderPath);
            var settings = AssetDatabase.LoadAssetAtPath<TMP_Settings>(SettingsPath);
            if (source == null || shader == null || settings == null || shader.name != ShaderName)
                throw new InvalidOperationException("Pinned Inter/TMP source resources did not import");
            // Configure essentials before CreateFontAsset reads TMP_Settings. No second source font or sprite atlas is imported.
            var serializedSettings = new SerializedObject(settings);
            serializedSettings.FindProperty("m_ClearDynamicDataOnBuild").boolValue = false;
            serializedSettings.FindProperty("m_defaultSpriteAsset").objectReferenceValue = null;
            serializedSettings.FindProperty("m_defaultFontAssetPath").stringValue = "RerunXR/Fonts/";
            serializedSettings.ApplyModifiedPropertiesWithoutUndo();
            TMP_Settings.fallbackFontAssets = new List<TMP_FontAsset>();
            TMP_Settings.enableEmojiSupport = false;
            var font = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(FontPath);
            if (font == null)
            {
                font = TMP_FontAsset.CreateFontAsset(source, 64, 8, GlyphRenderMode.SDFAA, 2048, 2048, AtlasPopulationMode.Dynamic, false);
                if (font == null) throw new InvalidOperationException("Inter SDF font creation failed");
                font.name = "Inter Medium SDF";
                font.fallbackFontAssetTable = new List<TMP_FontAsset>();
                font.material.name = "Inter Medium SDF Mobile Material";
                font.material.shader = shader;
                font.atlasTextures[0].name = "Inter Medium SDF Atlas";
                AssetDatabase.CreateAsset(font, FontPath);
                AssetDatabase.AddObjectToAsset(font.material, font);
                AssetDatabase.AddObjectToAsset(font.atlasTextures[0], font);
                // Allocate the single atlas and retain common labels before Android builds. Further glyphs remain bounded by this atlas.
                var ascii = new string(Enumerable.Range(32, 95).Select(value => (char)value).ToArray());
                if (!font.TryAddCharacters(ascii, out var missing) || !string.IsNullOrEmpty(missing))
                    throw new InvalidOperationException("Inter ASCII prewarm failed: " + missing);
            }
            if (font.sourceFontFile != source || font.atlasWidth != 2048 || font.atlasHeight != 2048 || font.atlasTextures.Length != 1 || font.atlasPopulationMode != AtlasPopulationMode.Dynamic || font.isMultiAtlasTexturesEnabled)
                throw new InvalidOperationException("Inter label font must use the packaged source and one dynamic 2048-square atlas");
            if (font.atlasTextures[0].width != 2048 || font.atlasTextures[0].height != 2048)
                throw new InvalidOperationException("Inter label atlas was not allocated at its bounded size");
            font.material.shader = shader;
            TMP_Settings.defaultFontAsset = font;
            EditorUtility.SetDirty(font); EditorUtility.SetDirty(font.material); EditorUtility.SetDirty(font.atlasTextures[0]); EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();
            if (!AssetDatabase.GetDependencies(FontPath, true).Contains(MobileShaderPath))
                throw new InvalidOperationException("Inter font material must serialize its mobile TMP shader dependency for the player");
            return FontPath;
        }
        static void CopyOriginal(string source, string destination)
        {
            var bytes = File.ReadAllBytes(source);
            if (File.Exists(destination) && File.ReadAllBytes(destination).SequenceEqual(bytes)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(destination)); File.WriteAllBytes(destination, bytes);
        }
        static bool Required(string path)
        {
            if (path == MobileShaderPath || path == "Assets/TextMesh Pro/Shaders/TMP_Sprite.shader") return true;
            if (path.StartsWith("Assets/TextMesh Pro/Shaders/", StringComparison.Ordinal) && (path.EndsWith(".cginc", StringComparison.Ordinal) || path.EndsWith(".hlsl", StringComparison.Ordinal))) return true;
            return path == SettingsPath || path == "Assets/TextMesh Pro/Resources/Style Sheets/Default Style Sheet.asset" || path == "Assets/TextMesh Pro/Resources/LineBreaking Following Characters.txt" || path == "Assets/TextMesh Pro/Resources/LineBreaking Leading Characters.txt";
        }
        // Read Unity's own GUID/pathname/asset/meta tar format. Selective extraction avoids importing LiberationSans or EmojiOne.
        static void ImportOriginalResources(string packagePath)
        {
            var entries = new Dictionary<string, Entry>(); long total = 0;
            using (var source = File.OpenRead(packagePath))
            using (var gzip = new GZipStream(source, CompressionMode.Decompress))
            {
                var header = new byte[512];
                while (ReadBlock(gzip, header))
                {
                    if (header.All(value => value == 0)) break;
                    var name = Encoding.UTF8.GetString(header, 0, 100).TrimEnd('\0');
                    while(name.StartsWith("./",StringComparison.Ordinal))name=name.Substring(2);
                    var sizeText = Encoding.ASCII.GetString(header, 124, 12).Trim('\0', ' ');
                    var size = string.IsNullOrEmpty(sizeText) ? 0L : Convert.ToInt64(sizeText, 8);
                    if (size < 0 || size > 32 * 1024 * 1024 || (total += size) > 64 * 1024 * 1024 || entries.Count > 10000)
                        throw new InvalidDataException("TMP essential resources archive exceeds bounded import limits");
                    var data = new byte[(int)size]; ReadExact(gzip, data);
                    var padding = new byte[(int)((512 - size % 512) % 512)]; ReadExact(gzip, padding);
                    var slash = name.IndexOf('/'); if (slash <= 0 || name.EndsWith("/", StringComparison.Ordinal)) continue;
                    var id = name.Substring(0, slash); var part = name.Substring(slash + 1);
                    if (!entries.TryGetValue(id, out var entry)) { entry = new Entry(); entries.Add(id, entry); }
                    if (part == "pathname") entry.Path = new UTF8Encoding(false, true).GetString(data);
                    else if (part == "asset") entry.Asset = data;
                    else if (part == "asset.meta") entry.Meta = data;
                }
            }
            foreach (var entry in entries.Values)
            {
                if (entry.Path == null || !Required(entry.Path)) continue;
                if (entry.Path.Split('/').Any(part => part == "..") || entry.Asset == null || entry.Meta == null)
                    throw new InvalidDataException("Invalid TMP essential resource entry");
                Directory.CreateDirectory(Path.GetDirectoryName(entry.Path));
                // Settings are configured to existing Inter after first extraction; never restore the absent bundled font reference on repeat calls.
                if (entry.Path == SettingsPath && File.Exists(entry.Path)) continue;
                WriteOriginal(entry.Path, entry.Asset); WriteOriginal(entry.Path + ".meta", entry.Meta);
            }
        }
        static void WriteOriginal(string path, byte[] bytes)
        {
            if (!File.Exists(path) || !File.ReadAllBytes(path).SequenceEqual(bytes)) File.WriteAllBytes(path, bytes);
        }
        static bool ReadBlock(Stream stream, byte[] bytes)
        {
            var first = stream.ReadByte(); if (first < 0) return false;
            bytes[0] = (byte)first; var offset = 1;
            while (offset < bytes.Length) { var read = stream.Read(bytes, offset, bytes.Length - offset); if (read == 0) throw new EndOfStreamException("Truncated TMP archive block"); offset += read; }
            return true;
        }
        static void ReadExact(Stream stream, byte[] bytes)
        {
            var offset = 0;
            while (offset < bytes.Length) { var read = stream.Read(bytes, offset, bytes.Length - offset); if (read == 0) throw new EndOfStreamException("Truncated TMP archive entry"); offset += read; }
        }
    }
}
