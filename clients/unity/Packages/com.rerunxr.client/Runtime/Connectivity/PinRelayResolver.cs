#nullable enable
using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client.Connectivity
{
    /// <summary>PIN lookup returns the same LAN endpoint as a QR code.</summary>
    public sealed class PinRelayResolver:IDisposable
    {
        public static readonly Uri PublicRelay=new Uri("https://spectacles-ip-relay.johannestscharn.workers.dev/");
        readonly Uri origin;readonly HttpClient client;
        public PinRelayResolver(Uri? relay=null,bool allowLoopbackTest=false)
        {
            origin=relay??PublicRelay;
            if(origin.UserInfo.Length!=0||origin.Query.Length!=0||origin.Fragment.Length!=0||origin.AbsolutePath!="/"||origin.Scheme!="https"&&!(allowLoopbackTest&&origin.Scheme=="http"&&IPAddress.TryParse(origin.Host,out var address)&&IPAddress.IsLoopback(address)))throw new ArgumentException("Expected a secure relay origin");
            client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){Timeout=TimeSpan.FromSeconds(5)};
            client.DefaultRequestHeaders.UserAgent.ParseAdd("RerunXR/0.1");
        }
        public async Task<ConnectionTarget> ResolveAsync(string pin,CancellationToken cancellation)
        {
            if(pin==null||pin.Length!=6)throw new ArgumentException("Enter the six-digit PIN");foreach(var c in pin)if(c<'0'||c>'9')throw new ArgumentException("Enter the six-digit PIN");
            using var lookup=CancellationTokenSource.CreateLinkedTokenSource(cancellation);lookup.CancelAfter(TimeSpan.FromSeconds(5));
            var value=await BoundedJson.SendAsync(client,HttpMethod.Get,new Uri(origin,"v1/pins/"+pin),null,lookup.Token);
            if(!IPAddress.TryParse(BoundedJson.Text(value,"ip",64),out var ip)||IPAddress.IsLoopback(ip)||ip.Equals(IPAddress.Any)||ip.Equals(IPAddress.IPv6Any)||ip.Equals(IPAddress.Broadcast)||ip.IsIPv6Multicast||ip.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork&&ip.GetAddressBytes()[0]>=224)throw new System.IO.InvalidDataException("Relay returned an invalid LAN address");
            if(value["port"]?.Type!=JTokenType.Integer||!int.TryParse(value["port"]!.ToString(),out var port)||port<1||port>65535)throw new System.IO.InvalidDataException("Relay returned an invalid port");
            return new ConnectionTarget(new UriBuilder("ws",ip.ToString(),port,"/rerun-xr").Uri);
        }
        public void Dispose()=>client.Dispose();
    }
}
