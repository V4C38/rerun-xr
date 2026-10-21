#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client.Connectivity
{
    /// <summary>One explicit trust decision, bound to the source run and TLS leaf.</summary>
    public sealed class ConnectionCredentials
    {
        public Uri Endpoint { get; }
        public string ServerId { get; }
        public string SourceId { get; }
        public string CertificateSha256 { get; }
        [JsonIgnore] public string Token { get; }
        public ConnectionCredentials(Uri endpoint,string token,string serverId,string sourceId,string fingerprint)
        {
            if(endpoint==null||!endpoint.IsAbsoluteUri||endpoint.Scheme!="wss"||endpoint.UserInfo.Length!=0||endpoint.Query.Length!=0||endpoint.Fragment.Length!=0||endpoint.AbsolutePath!="/rerun-xr"||endpoint.Port<1||endpoint.Port>65535)
                throw new ArgumentException("Expected a pinned secure RerunXR endpoint");
            if(token==null||token.Length<24||token.Length>256||token.Any(c=>c<'!'||c>'~'))throw new ArgumentException("Pairing token must contain24..256 printable ASCII bytes");
            Endpoint=endpoint;Token=token;ServerId=Hex(serverId,16);SourceId=Hex(sourceId,32);CertificateSha256=Hex(fingerprint,32);
        }
        public override string ToString()=>"RerunXR connection "+Endpoint+" (credentials redacted)";
        public static string Hex(string value,int bytes)
        {
            if(value==null||value.Length!=bytes*2||value.Any(c=>!(c>='0'&&c<='9'||c>='a'&&c<='f'||c>='A'&&c<='F')))throw new ArgumentException("Invalid host identity");
            return value.ToLowerInvariant();
        }
        public static string Digest(byte[] bytes){using var sha=SHA256.Create();return string.Concat(sha.ComputeHash(bytes).Select(v=>v.ToString("x2",CultureInfo.InvariantCulture)));}
        public static bool ConstantEqual(string? a,string? b)
        {
            if(a==null||b==null)return false;
            using var sha=SHA256.Create();var left=sha.ComputeHash(Encoding.UTF8.GetBytes(a));var right=sha.ComputeHash(Encoding.UTF8.GetBytes(b));
            var difference=0;for(var i=0;i<left.Length;i++)difference|=left[i]^right[i];return difference==0;
        }
        public bool ValidateLeaf(X509Certificate certificate,DateTime utcNow)
        {
            if(certificate==null)return false;
            using var leaf=new X509Certificate2(certificate);
            return utcNow>=leaf.NotBefore.ToUniversalTime()&&utcNow<=leaf.NotAfter.ToUniversalTime()&&ConstantEqual(CertificateSha256,Digest(leaf.RawData));
        }
        static string? Text(JToken? token)=>token?.Type==JTokenType.String?token.Value<string>():null;
        public void ValidateHello(JObject hello)
        {
            var identity=hello?["host_identity"] as JObject;
            if(identity==null||!ConstantEqual(ServerId,Text(identity["server_id"]))||!ConstantEqual(SourceId,Text(identity["source_id"]))||!ConstantEqual(CertificateSha256,Text(identity["certificate_sha256"])))
                throw new System.IO.InvalidDataException("Host or source changed; reconnect with its current pairing code");
        }
        public static ConnectionCredentials Parse(string value)
        {
            if(value==null||value.Length>2048||value.Any(char.IsControl)||!Uri.TryCreate(value,UriKind.Absolute,out var uri)||uri.Scheme!="rerun-xr"||uri.UserInfo.Length!=0||uri.Fragment.Length!=0||(uri.AbsolutePath!=""&&uri.AbsolutePath!="/")||uri.Port<1||uri.Port>65535)
                throw new ArgumentException("Expected a complete RerunXR pairing QR");
            var values=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(var field in uri.Query.TrimStart('?').Split('&'))
            {
                var index=field.IndexOf('=');if(index<0)throw new ArgumentException("Missing connect field");
                var name=Uri.UnescapeDataString(field.Substring(0,index).Replace('+',' '));var content=Uri.UnescapeDataString(field.Substring(index+1).Replace('+',' '));
                if(name!="token"&&name!="fp"&&name!="server"&&name!="source"||values.ContainsKey(name))throw new ArgumentException("Unknown or duplicate connect field");values.Add(name,content);
            }
            if(values.Count!=4)throw new ArgumentException("Incomplete pairing QR");
            var address=new UriBuilder("wss",uri.IdnHost,uri.Port,"/rerun-xr").Uri;
            return new ConnectionCredentials(address,values["token"],values["server"],values["source"],values["fp"]);
        }
    }
}
