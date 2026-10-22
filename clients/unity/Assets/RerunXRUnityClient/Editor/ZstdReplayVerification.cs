using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using RerunXR.Presentation;
using UnityEditor;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Extra transport predicates around the unchanged authentic Go2 GPU/replay oracle.</summary>
    [InitializeOnLoad] public static class ZstdReplayVerification
    {
        const string Active="rerunxr.zstd.verify";
        static string Output=>Path.Combine(Environment.GetEnvironmentVariable("RERUN_XR_BUILDS"),"zstd","unity");
        static ZstdReplayVerification(){EditorApplication.update+=Update;}
        public static void Run(){var isolated=Environment.GetEnvironmentVariable("RERUN_XR_ZSTD_OUTPUT");if(!string.IsNullOrWhiteSpace(isolated))Environment.SetEnvironmentVariable("RERUN_XR_BUILDS",Path.GetFullPath(isolated));Directory.CreateDirectory(Output);Environment.SetEnvironmentVariable("RERUN_XR_RESOURCE_CACHE_DIR",Path.Combine(Output,"cold-cache-"+Guid.NewGuid().ToString("N")));File.WriteAllText(Path.Combine(Output,"transport.json"),"{\"result\":\"running\"}");SessionState.SetBool(Active,true);Go2ReplayVerification.Run();}
        static void Update(){if(!SessionState.GetBool(Active,false)||!EditorApplication.isPlaying)return;
            try{var p=UnityEngine.Object.FindFirstObjectByType<WorkspacePresenter>();if(p?.Session?.Hello==null)return;
                if(!p.Session.ZstdNegotiated)throw new InvalidOperationException("Normal product session did not negotiate optional zstd");
                if(!p.Ready||BinaryFrameCompression.TotalDecodedFrames==0)return;
                var available=p.Session.Scene.Representations.SelectMany(e=>e.blob_ids.Concat(e.resource_blob_ids??Array.Empty<ulong>())).Distinct().Select(p.Session.Blobs.Get).Where(b=>b!=null).ToArray();
                if(available.Length==0)return;foreach(var bytes in available)if(BinaryHeader.Read(bytes).Flags!=0)throw new InvalidOperationException("Compressed transport bytes leaked into a renderer/cache");
                if(BinaryFrameCompression.StagingBytes!=0)return;
                File.WriteAllText(Path.Combine(Output,"transport.json"),new JObject{{"result","transport_predicates_passed"},{"authentic_go2",true},{"requires_go2_replay_verification_pass",true},{"negotiated",true},{"decoded_frames",BinaryFrameCompression.TotalDecodedFrames},{"wire_bytes",BinaryFrameCompression.WireBytesDecoded},{"canonical_bytes",BinaryFrameCompression.CanonicalBytesDecoded},{"legacy_layouts_preserved",BinaryFrameCompression.LegacyLayoutsDecoded},{"canonical_cached_resources",available.Length},{"temporary_staging_bytes",BinaryFrameCompression.StagingBytes},{"peak_staging_bytes",BinaryFrameCompression.PeakStagingBytes},{"hardware_verified",false}}.ToString());SessionState.SetBool(Active,false);Debug.Log("RERUN_XR_ZSTD_TRANSPORT_PREDICATES_PASS");
            }catch(Exception error){SessionState.SetBool(Active,false);File.WriteAllText(Path.Combine(Output,"transport.json"),new JObject{{"result","failed"},{"error",error.ToString()}}.ToString());Debug.LogException(error);EditorApplication.Exit(1);}}
    }
}
