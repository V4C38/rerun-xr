using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using RerunXR.Client;
using UnityEngine;
namespace RerunXR.Spikes.Editor
{
    /// <summary>Independent original SQLite/CDR expectations; never derives expected positions from delivered transforms.</summary>
    internal static class RosTransformClockOracle
    {
        const string OracleSha="1894210ef2a610782b5de49017246540104e7f3700b54cdf07e06460be5f5ffb";
        static JObject reference;
        static JArray rows;
        static void Require(bool condition,string message){if(!condition)throw new InvalidOperationException("Original ROS TF oracle: "+message);}
        static string Sha(string path){using(var digest=SHA256.Create())using(var input=File.OpenRead(path))return BitConverter.ToString(digest.ComputeHash(input)).Replace("-","").ToLowerInvariant();}
        static void Load()
        {
            if(reference!=null)return;
            var builds=Environment.GetEnvironmentVariable("RERUN_XR_BUILDS");
            var path=Environment.GetEnvironmentVariable("RERUN_XR_ROS_TF_ORACLE")??Path.Combine(builds,"ros-transform-oracle/tf-reference.json");
            Require(new FileInfo(path).Length<=4*1024*1024,"bounded reference file");Require(Sha(path)==OracleSha,"reference checksum");
            reference=JObject.Parse(File.ReadAllText(path));Require((string)reference["schema"]=="original-ros-tf-clock-oracle/1","schema");
            Require(Sha((string)reference["source"])==(string)reference["source_sha256"],"original SQLite checksum");
            rows=(JArray)reference["rows"];Require(rows.Count>0&&rows.Count<=100000,"bounded row count");
            for(var i=1;i<rows.Count;i++)Require((long)rows[i-1]["log_time"]<=(long)rows[i]["log_time"],"row order");
        }
        static double[] Transform(JToken matrix,double[] point)
        {
            var result=new double[3];for(var axis=0;axis<3;axis++)result[axis]=(double)matrix[axis][0]*point[0]+(double)matrix[axis][1]*point[1]+(double)matrix[axis][2]*point[2]+(double)matrix[axis][3];return result;
        }
        public static IEnumerable<Vector3> RegisteredRays(JObject sample,SceneEntity scan)
        {
            Load();var clocks=(JArray)scan.Parameters["transform_sources"];
            Require(clocks!=null,"delivered independent transform clocks missing");
            var owner=clocks.Single(value=>(string)value["path"]=="/tf");Require(!(bool)owner["static_data"],"recorded /tf unexpectedly static");
            var query=(long)owner["sample_time"];Require(query<=(long)sample["log_time"],"future transform query");
            var low=0;var high=rows.Count;while(low<high){var mid=low+(high-low)/2;if((long)rows[mid]["log_time"]<=query)low=mid+1;else high=mid;}
            Require(low>0,"original source has no TF row at delivered query time");var row=rows[low-1];
            Debug.Log("RERUN_XR_ROS_RAW_TF query="+query+" original_row="+(long)row["log_time"]+" recorder_cursor="+(long)sample["log_time"]);
            foreach(var ray in sample["rays"])
            {
                var point=ray["point"].Select(value=>(double)value).ToArray();
                point=Transform(reference["laser_from_source"],point);point=Transform(row["matrix"],point);
                yield return new Vector3((float)point[0],(float)point[1],(float)point[2]);
            }
        }
    }
}
