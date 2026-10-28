#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client.Connectivity
{
    public sealed class PairPrompt
    {
        public string Comparison{get;}public string CertificateSha256{get;}public Uri Endpoint{get;}
        internal PairPrompt(string comparison,string fingerprint,Uri endpoint){Comparison=comparison;CertificateSha256=fingerprint;Endpoint=endpoint;}
    }
    /// <summary>Tentative TLS carries commitments only. Host approval precedes any bearer credential.</summary>
    public sealed class PairClient:IDisposable
    {
        readonly Uri origin;readonly HttpClient client;readonly object leafLock=new object();string? observedLeaf;bool used;
        public PairClient(Uri httpsOrigin)
        {
            if(httpsOrigin==null||httpsOrigin.Scheme!="https"||httpsOrigin.UserInfo.Length!=0||httpsOrigin.Query.Length!=0||httpsOrigin.Fragment.Length!=0||httpsOrigin.AbsolutePath!="/")throw new ArgumentException("Expected a secure host origin");origin=httpsOrigin;
            // Pairing sends requests sequentially. Unity's Mono handler throws
            // for MaxConnectionsPerServer, so keep the portable handler defaults.
            var handler=new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false,UseProxy=false};
            handler.ServerCertificateCustomValidationCallback=(request,certificate,chain,errors)=>
            {
                if(certificate==null||request.RequestUri==null||request.RequestUri.GetLeftPart(UriPartial.Authority)!=origin.GetLeftPart(UriPartial.Authority))return false;
                var now=DateTime.UtcNow;if(now<certificate.NotBefore.ToUniversalTime()||now>certificate.NotAfter.ToUniversalTime())return false;
                var actual=ConnectionCredentials.Digest(certificate.RawData);lock(leafLock){if(observedLeaf==null)observedLeaf=actual;return ConnectionCredentials.ConstantEqual(observedLeaf,actual);}
            };
            client=new HttpClient(handler){Timeout=TimeSpan.FromSeconds(5)};client.DefaultRequestHeaders.UserAgent.ParseAdd("RerunXR/0.1");
        }
        static PairIdentity Identity(JObject message,string actualFingerprint)
        {
            var identity=message["identity"] as JObject??throw new InvalidDataException("Missing host identity");
            var claimed=ConnectionCredentials.Hex(BoundedJson.Text(identity,"certificate_sha256",64),32);
            if(!ConnectionCredentials.ConstantEqual(claimed,actualFingerprint))throw new InvalidDataException("Host certificate differs from its pairing identity");
            return new PairIdentity(BoundedJson.Text(identity,"server_id",32),BoundedJson.Text(identity,"source_id",64),actualFingerprint);
        }
        static void SameIdentity(PairIdentity expected,PairIdentity actual)
        {
            if(!ConnectionCredentials.ConstantEqual(expected.ServerId,actual.ServerId)||!ConnectionCredentials.ConstantEqual(expected.SourceId,actual.SourceId)||!ConnectionCredentials.ConstantEqual(expected.Fingerprint,actual.Fingerprint))throw new InvalidDataException("Host or source changed during pairing");
        }
        public async Task<ConnectionCredentials> PairAsync(string pin,string clientName,Action<PairPrompt> compare,CancellationToken cancellation)
        {
            if(used)throw new InvalidOperationException("Start a fresh pairing attempt");used=true;
            if(pin==null||pin.Length!=0&&(pin.Length!=6||pin.Any(c=>c<'0'||c>'9')))throw new ArgumentException("Enter the six-digit host PIN");
            if(clientName==null||clientName.Length==0||Encoding.UTF8.GetByteCount(clientName)>64||clientName.Any(char.IsControl))throw new ArgumentException("Invalid client name");
            var info=await BoundedJson.SendAsync(client,HttpMethod.Get,new Uri(origin,"connect/info"),null,cancellation);
            if(BoundedJson.Text(info,"protocol",32)!="rerun-xr/1")throw new InvalidDataException("This host uses a different protocol");
            string actual;lock(leafLock){actual=observedLeaf??throw new InvalidDataException("Host certificate was not available");}
            if(pin.Length==0&&(bool?)info["direct_pairing"]!=true)throw new InvalidDataException("This host needs a PIN. Update the server or use manual pairing.");
            var identity=Identity(info,actual);var nonce=PairTranscript.Nonce();
            var challenge=await BoundedJson.SendAsync(client,HttpMethod.Post,new Uri(origin,pin.Length==0?"pair/requests":"pair/challenges"),new JObject{{"pin",pin},{"client_name",clientName},{"client_commit",PairTranscript.ClientCommit(identity,nonce)}},cancellation);
            SameIdentity(identity,Identity(challenge,actual));var id=ConnectionCredentials.Hex(BoundedJson.Text(challenge,"id",32),16);var commit=ConnectionCredentials.Hex(BoundedJson.Text(challenge,"server_commit",64),32);
            if(challenge["expires_in_seconds"]?.Type!=JTokenType.Integer||!int.TryParse(challenge["expires_in_seconds"]!.ToString(),out var life)||life<1||life>60)throw new InvalidDataException("Invalid pairing deadline");
            var clock=Stopwatch.StartNew();
            var reveal=await BoundedJson.SendAsync(client,HttpMethod.Post,new Uri(origin,"pair/challenges/"+id+"/reveal"),new JObject{{"client_nonce",nonce}},cancellation);
            if(BoundedJson.Text(reveal,"id",32)!=id)throw new InvalidDataException("Pairing challenge changed");
            var serverNonce=ConnectionCredentials.Hex(BoundedJson.Text(reveal,"server_nonce",64),32);
            if(!ConnectionCredentials.ConstantEqual(commit,PairTranscript.ServerCommit(identity,id,serverNonce)))throw new InvalidDataException("Pairing commitment changed; do not approve this host");
            compare(new PairPrompt(PairTranscript.Comparison(identity,id,nonce,serverNonce),identity.Fingerprint,origin));
            while(clock.Elapsed<TimeSpan.FromSeconds(life))
            {
                cancellation.ThrowIfCancellationRequested();
                var grant=await BoundedJson.SendAsync(client,HttpMethod.Post,new Uri(origin,"pair/challenges/"+id+"/poll"),new JObject{{"client_nonce",nonce}},cancellation);
                var state=BoundedJson.Text(grant,"state",16);
                if(state=="approved")
                {
                    SameIdentity(identity,Identity(grant,actual));var endpoint=new UriBuilder("wss",origin.IdnHost,origin.Port,"/rerun-xr").Uri;
                    return new ConnectionCredentials(endpoint,BoundedJson.Text(grant,"token",256),identity.ServerId,identity.SourceId,actual);
                }
                if(state!="pending")throw new InvalidDataException("Unknown pairing state");
                await Task.Delay(750,cancellation);
            }
            throw new TimeoutException("Pairing timed out. Read the current PIN and compare the codes on both devices.");
        }
        public void Dispose()=>client.Dispose();
    }
}
