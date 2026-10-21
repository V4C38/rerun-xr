#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
namespace RerunXR.Client.Connectivity
{
    /// <summary>Commit both random nonces before revelation; compare on the trusted host.</summary>
    public sealed class PairIdentity
    {
        public string ServerId{get;}public string SourceId{get;}public string Fingerprint{get;}
        public PairIdentity(string server,string source,string actualLeafFingerprint){ServerId=ConnectionCredentials.Hex(server,16);SourceId=ConnectionCredentials.Hex(source,32);Fingerprint=ConnectionCredentials.Hex(actualLeafFingerprint,32);}
    }
    public static class PairTranscript
    {
        public static string Nonce(){var bytes=new byte[32];using var random=RandomNumberGenerator.Create();random.GetBytes(bytes);return string.Concat(bytes.Select(v=>v.ToString("x2",CultureInfo.InvariantCulture)));}
        static string Hash(string label,PairIdentity identity,params string[] fields)
        {
            using var stream=new MemoryStream();
            foreach(var field in new[]{"rerun-xr-pair-v1",label,identity.ServerId,identity.SourceId,identity.Fingerprint}.Concat(fields))
            {
                var bytes=Encoding.UTF8.GetBytes(field);var n=bytes.Length;
                stream.WriteByte((byte)n);stream.WriteByte((byte)(n>>8));stream.WriteByte((byte)(n>>16));stream.WriteByte((byte)(n>>24));stream.Write(bytes,0,bytes.Length);
            }
            return ConnectionCredentials.Digest(stream.ToArray());
        }
        public static string ClientCommit(PairIdentity identity,string clientNonce)=>Hash("client-commit",identity,ConnectionCredentials.Hex(clientNonce,32));
        public static string ServerCommit(PairIdentity identity,string id,string serverNonce)=>Hash("server-commit",identity,ConnectionCredentials.Hex(id,16),ConnectionCredentials.Hex(serverNonce,32));
        public static string Comparison(PairIdentity identity,string id,string clientNonce,string serverNonce)
        {
            var digest=Hash("comparison",identity,ConnectionCredentials.Hex(id,16),ConnectionCredentials.Hex(clientNonce,32),ConnectionCredentials.Hex(serverNonce,32));
            var value=uint.Parse(digest.Substring(0,8),NumberStyles.HexNumber,CultureInfo.InvariantCulture)%1000000;
            return value.ToString("D6",CultureInfo.InvariantCulture);
        }
    }
}
