#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
namespace RerunXR.Client.Connectivity
{
    public sealed class DiscoveredHost
    {
        public string Id{get;}public string Name{get;}public Uri Origin{get;}
        internal DiscoveredHost(string id,string name,Uri origin){Id=id;Name=name;Origin=origin;}
    }
    /// <summary>mDNS advertisements are locators, never a source of certificate trust.</summary>
    public sealed class DiscoveryCatalog
    {
        public const string Service="_rerun-xr._tcp.local.";
        sealed class Record{internal string Owner="",Target="";internal int Type,Port;internal DateTime Until;internal byte[] Data=Array.Empty<byte>();}
        readonly Dictionary<string,Record> records=new Dictionary<string,Record>(StringComparer.OrdinalIgnoreCase);
        static int U16(byte[] data,int p){if(p<0||p+2>data.Length)throw new InvalidDataException("Truncated DNS value");return(data[p]<<8)|data[p+1];}
        static uint U32(byte[] data,int p)=>((uint)U16(data,p)<<16)|(uint)U16(data,p+2);
        static string Name(byte[] data,ref int position)
        {
            var cursor=position;var consumed=false;var count=0;var visited=new HashSet<int>();var result=new StringBuilder();
            while(true)
            {
                if(cursor>=data.Length||!visited.Add(cursor)||++count>128)throw new InvalidDataException("Invalid DNS name");
                var length=data[cursor++];
                if((length&192)==192){if(cursor>=data.Length)throw new InvalidDataException("Truncated DNS pointer");var pointer=((length&63)<<8)|data[cursor++];if(!consumed)position=cursor;consumed=true;cursor=pointer;continue;}
                if((length&192)!=0||length>63||cursor+length>data.Length)throw new InvalidDataException("Invalid DNS label");
                if(length==0){if(!consumed)position=cursor;return result.ToString();}
                for(var i=0;i<length;i++){var c=data[cursor++];if(c<32||c>126||c=='.')throw new InvalidDataException("Unsupported DNS label");result.Append((char)c);}
                result.Append('.');if(result.Length>253)throw new InvalidDataException("DNS name exceeds bounds");
            }
        }
        public void Observe(byte[] packet,DateTime now)
        {
            if(packet==null||packet.Length<12||packet.Length>65535)throw new InvalidDataException("DNS packet exceeds bounds");
            if((packet[2]&128)==0)return;var questions=U16(packet,4);var answers=U16(packet,6)+U16(packet,8)+U16(packet,10);if(questions>32||answers>256)throw new InvalidDataException("Too many DNS records");
            var parsed=new List<Record>();var p=12;
            for(var q=0;q<questions;q++){Name(packet,ref p);if(p+4>packet.Length)throw new InvalidDataException("Truncated DNS question");p+=4;}
            for(var i=0;i<answers;i++)
            {
                var owner=Name(packet,ref p);if(p+10>packet.Length)throw new InvalidDataException("Truncated DNS record");var type=U16(packet,p);var cls=U16(packet,p+2)&32767;var ttl=U32(packet,p+4);var size=U16(packet,p+8);p+=10;var end=p+size;if(end>packet.Length)throw new InvalidDataException("Truncated DNS payload");
                if(cls==1&&(type==1||type==28||type==12||type==33||type==16))
                {
                    var row=new Record{Owner=owner,Type=type,Until=now.AddSeconds(Math.Min(ttl,120))};
                    if(type==12){row.Target=Name(packet,ref p);if(p!=end)throw new InvalidDataException("Invalid PTR length");}
                    else if(type==33){if(size<7)throw new InvalidDataException("Truncated SRV");row.Port=U16(packet,p+4);p+=6;row.Target=Name(packet,ref p);if(p!=end)throw new InvalidDataException("Invalid SRV length");}
                    else{if(type==1&&size!=4||type==28&&size!=16||type==16&&size>2048)throw new InvalidDataException("Invalid DNS data length");row.Data=new byte[size];Array.Copy(packet,p,row.Data,0,size);}
                    parsed.Add(row);
                }
                p=end;
            }
            // A malformed packet publishes no partial metadata; all state is bounded by 256 records.
            foreach(var key in records.Where(entry=>entry.Value.Until<=now).Select(entry=>entry.Key).ToArray())records.Remove(key);
            foreach(var row in parsed)
            {
                var key=row.Owner+"|"+row.Type+"|"+(row.Type==1||row.Type==28?Convert.ToBase64String(row.Data):row.Type==12?row.Target:"");
                if(row.Until<=now)records.Remove(key);else if(records.ContainsKey(key)||records.Count<256)records[key]=row;
            }
        }
        static Dictionary<string,string> Txt(byte[] bytes)
        {
            var result=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);var p=0;
            while(p<bytes.Length){var length=bytes[p++];if(p+length>bytes.Length)throw new InvalidDataException("Invalid TXT length");var text=new UTF8Encoding(false,true).GetString(bytes,p,length);p+=length;var equals=text.IndexOf('=');if(equals<=0||result.Count>=16||result.ContainsKey(text.Substring(0,equals)))throw new InvalidDataException("Invalid TXT keys");result.Add(text.Substring(0,equals),text.Substring(equals+1));}
            return result;
        }
        public IReadOnlyList<DiscoveredHost> Snapshot(DateTime now)
        {
            var current=records.Values.Where(row=>row.Until>now).ToArray();var result=new List<DiscoveredHost>();
            foreach(var pointer in current.Where(row=>row.Type==12&&string.Equals(row.Owner,Service,StringComparison.OrdinalIgnoreCase)))
            {
                var srv=current.FirstOrDefault(row=>row.Type==33&&string.Equals(row.Owner,pointer.Target,StringComparison.OrdinalIgnoreCase));
                var txt=current.FirstOrDefault(row=>row.Type==16&&string.Equals(row.Owner,pointer.Target,StringComparison.OrdinalIgnoreCase));
                if(srv==null||srv.Port<1||txt==null)continue;Dictionary<string,string> properties;try{properties=Txt(txt.Data);}catch(Exception e)when(e is InvalidDataException||e is DecoderFallbackException){continue;}
                if(!properties.TryGetValue("protocol",out var protocol)||protocol!="rerun-xr/1"||!properties.TryGetValue("tls",out var tls)||tls!="1"||!properties.TryGetValue("path",out var path)||path!="/rerun-xr"||!properties.TryGetValue("server",out var id)||id.Length!=32||id.Any(c=>!(c>='0'&&c<='9'||c>='a'&&c<='f')))continue;
                var name=properties.TryGetValue("name",out var title)?title:"RerunXR host";if(name.Length>96||name.Any(char.IsControl))continue;
                foreach(var address in current.Where(row=>(row.Type==1||row.Type==28)&&string.Equals(row.Owner,srv.Target,StringComparison.OrdinalIgnoreCase)))
                {
                    var ip=new IPAddress(address.Data);if(IPAddress.IsLoopback(ip)||ip.Equals(IPAddress.Any)||ip.Equals(IPAddress.IPv6Any)||ip.IsIPv6Multicast||ip.AddressFamily==AddressFamily.InterNetwork&&ip.GetAddressBytes()[0]>=224||ip.IsIPv6LinkLocal)continue;
                    result.Add(new DiscoveredHost(id,name,new UriBuilder("https",ip.ToString(),srv.Port,"/").Uri));break;
                }
                if(result.Count==32)break;
            }
            return result;
        }
        public static byte[] Query()
        {
            using var stream=new MemoryStream();stream.Write(new byte[]{0,0,0,0,0,1,0,0,0,0,0,0},0,12);
            foreach(var label in Service.TrimEnd('.').Split('.')){var bytes=Encoding.ASCII.GetBytes(label);stream.WriteByte((byte)bytes.Length);stream.Write(bytes,0,bytes.Length);}stream.Write(new byte[]{0,0,12,0,1},0,5);return stream.ToArray();
        }
    }
    public sealed class LanDiscovery:IDisposable
    {
        readonly int port;
        public LanDiscovery(int port=5353){if(port<1||port>65535)throw new ArgumentOutOfRangeException(nameof(port));this.port=port;}
        readonly object gate=new object();readonly DiscoveryCatalog catalog=new DiscoveryCatalog();readonly CancellationTokenSource stopped=new CancellationTokenSource();UdpClient? socket;Task? worker;
        public string? UnavailableReason{get;private set;}
        public IReadOnlyList<DiscoveredHost> Snapshot(){lock(gate)return catalog.Snapshot(DateTime.UtcNow);}
        public void Start()
        {
            if(worker!=null)throw new InvalidOperationException("Discovery already started");
            try
            {
                socket=new UdpClient(AddressFamily.InterNetwork);socket.ExclusiveAddressUse=false;socket.Client.ReceiveBufferSize=65536;socket.Client.SendBufferSize=65536;socket.Client.SetSocketOption(SocketOptionLevel.Socket,SocketOptionName.ReuseAddress,true);socket.Client.Bind(new IPEndPoint(IPAddress.Any,port));socket.JoinMulticastGroup(IPAddress.Parse("224.0.0.251"));socket.MulticastLoopback=true;socket.Client.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastTimeToLive,255);
                worker=Run(socket,stopped.Token);
            }
            catch(SocketException){UnavailableReason="LAN discovery is unavailable. Enter the host IP and PIN or scan its QR code.";socket?.Dispose();}
        }
        async Task Run(UdpClient client,CancellationToken cancellation)
        {
            try
            {
                var query=DiscoveryCatalog.Query();var destination=new IPEndPoint(IPAddress.Parse("224.0.0.251"),port);var next=DateTime.MinValue;var packetWindow=DateTime.UtcNow;var packets=0;Task<UdpReceiveResult>? receive=null;
                while(!cancellation.IsCancellationRequested)
                {
                    if(DateTime.UtcNow>=next){await client.SendAsync(query,query.Length,destination).ConfigureAwait(false);next=DateTime.UtcNow.AddSeconds(15);}
                    receive??=client.ReceiveAsync();var ready=await Task.WhenAny(receive,Task.Delay(500,cancellation)).ConfigureAwait(false);if(ready!=receive)continue;
                    var response=await receive.ConfigureAwait(false);receive=null;var now=DateTime.UtcNow;if((now-packetWindow).TotalSeconds>=1){packetWindow=now;packets=0;}if(++packets>64)continue;
                    try{lock(gate)catalog.Observe(response.Buffer,DateTime.UtcNow);}catch(Exception e)when(e is InvalidDataException||e is DecoderFallbackException){}
                }
            }
            catch(Exception e)when(e is SocketException||e is ObjectDisposedException||e is OperationCanceledException){if(!cancellation.IsCancellationRequested)UnavailableReason="LAN discovery stopped. Use the host IP and PIN or QR code.";}
        }
        public void Dispose(){stopped.Cancel();socket?.Dispose();stopped.Dispose();}
    }
}
