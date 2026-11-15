#nullable enable
using System;
using System.Linq;
namespace RerunXR.Client.Connectivity
{
    /// <summary>A LAN address, shared by QR, PIN lookup, discovery and manual entry.</summary>
    public sealed class ConnectionTarget
    {
        public Uri Endpoint {get;}
        public Uri HttpOrigin=>new UriBuilder("http",Endpoint.IdnHost,Endpoint.Port,"/").Uri;
        public ConnectionTarget(Uri endpoint)
        {
            if(endpoint==null||!endpoint.IsAbsoluteUri||endpoint.Scheme!="ws"||endpoint.Port<1||endpoint.Port>65535||endpoint.IdnHost.Length==0||endpoint.UserInfo.Length!=0||endpoint.Query.Length!=0||endpoint.Fragment.Length!=0||endpoint.AbsolutePath!="/rerun-xr")throw new ArgumentException("Expected a LAN WebSocket endpoint");
            Endpoint=endpoint;
        }
        public static ConnectionTarget Parse(string text)
        {
            if(string.IsNullOrWhiteSpace(text)||text.Length>512||text.Any(char.IsControl)||!Uri.TryCreate(text,UriKind.Absolute,out var uri)||uri.UserInfo.Length!=0||uri.Query.Length!=0||uri.Fragment.Length!=0||uri.Port<1||uri.Port>65535)throw new ArgumentException("Expected a server QR code");
            if(uri.Scheme=="rerun-xr"&&(uri.AbsolutePath==""||uri.AbsolutePath=="/"))return new ConnectionTarget(new UriBuilder("ws",uri.IdnHost,uri.Port,"/rerun-xr").Uri);
            return new ConnectionTarget(uri);
        }
        public static ConnectionTarget FromAddress(string text)
        {
            if(string.IsNullOrWhiteSpace(text)||text.Length>512||text.Any(char.IsControl))throw new ArgumentException("Enter the computer address");
            text=text.Trim();
            if(text.StartsWith("ws://",StringComparison.OrdinalIgnoreCase))return Parse(text.EndsWith("/rerun-xr",StringComparison.Ordinal)?text:text.TrimEnd('/')+"/rerun-xr");
            if(!Uri.TryCreate("rerun-xr://"+text,UriKind.Absolute,out var uri)||uri.UserInfo.Length!=0||uri.Query.Length!=0||uri.Fragment.Length!=0||(uri.AbsolutePath!=""&&uri.AbsolutePath!="/")||uri.Port==0||uri.Port>65535||uri.IdnHost.Length==0)throw new ArgumentException("Enter a host name or IP, with optional port");
            return new ConnectionTarget(new UriBuilder("ws",uri.IdnHost,uri.Port<0?9880:uri.Port,"/rerun-xr").Uri);
        }
        public override string ToString()=>Endpoint.ToString();
    }
}
