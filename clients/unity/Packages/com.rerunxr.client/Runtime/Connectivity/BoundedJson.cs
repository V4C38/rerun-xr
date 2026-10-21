#nullable enable
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace RerunXR.Client.Connectivity
{
    internal static class BoundedJson
    {
        internal const int Limit=8192;
        internal static async Task<JObject> SendAsync(HttpClient client,HttpMethod method,Uri uri,JObject? body,CancellationToken cancellation)
        {
            using var request=new HttpRequestMessage(method,uri);
            if(body!=null)
            {
                var bytes=Encoding.UTF8.GetBytes(body.ToString(Formatting.None));if(bytes.Length>Limit)throw new ArgumentException("Pairing request exceeds bounds");
                request.Content=new ByteArrayContent(bytes);request.Content.Headers.ContentType=new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            }
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancellation).ConfigureAwait(false);
            if(response.Content.Headers.ContentLength>Limit)throw new InvalidDataException("Pairing response exceeds bounds");
            using var stream=await response.Content.ReadAsStreamAsync().ConfigureAwait(false);using var buffer=new MemoryStream();var block=new byte[2048];
            while(true){var count=await stream.ReadAsync(block,0,block.Length,cancellation).ConfigureAwait(false);if(count==0)break;if(buffer.Length+count>Limit)throw new InvalidDataException("Pairing response exceeds bounds");buffer.Write(block,0,count);}
            var text=new UTF8Encoding(false,true).GetString(buffer.ToArray());
            if(!response.IsSuccessStatusCode)
            {
                if(response.StatusCode==HttpStatusCode.TooManyRequests)throw new InvalidOperationException("Pairing is busy. Wait one minute before trying again.");
                if(response.StatusCode==HttpStatusCode.Gone||response.StatusCode==HttpStatusCode.NotFound)throw new InvalidOperationException("The pairing code expired. Read the current code on the host.");
                if(response.StatusCode==HttpStatusCode.Unauthorized)throw new InvalidOperationException("The pairing PIN is unavailable or incorrect.");
                throw new InvalidOperationException("The host could not complete pairing.");
            }
            JObject? value=null;
            if(text.Length>0)
            {
                using var reader=new JsonTextReader(new StringReader(text)){DateParseHandling=DateParseHandling.None,FloatParseHandling=FloatParseHandling.Decimal,MaxDepth=16};
                value=JObject.Load(reader,new JsonLoadSettings{DuplicatePropertyNameHandling=DuplicatePropertyNameHandling.Error});if(reader.Read())throw new InvalidDataException("Unexpected pairing response suffix");
            }
            return value??new JObject();
        }
        internal static string Text(JObject value,string field,int maximum)
        {
            var token=value[field];if(token?.Type!=JTokenType.String)throw new InvalidDataException("Missing pairing "+field);var text=token.Value<string>()!;
            if(text.Length==0||text.Length>maximum||Array.Exists(text.ToCharArray(),char.IsControl))throw new InvalidDataException("Invalid pairing "+field);return text;
        }
    }
    public static class ManualEndpoint
    {
        public static Uri Parse(string text)
        {
            if(text==null||text.Length==0||text.Length>512||Array.Exists(text.ToCharArray(),char.IsControl))throw new ArgumentException("Enter the host IP or name");
            text=text.Trim();
            if(text.StartsWith("https://",StringComparison.OrdinalIgnoreCase))text=text.Substring(8);else if(text.StartsWith("wss://",StringComparison.OrdinalIgnoreCase))text=text.Substring(6);
            if(IPAddress.TryParse(text,out var address))text=address.AddressFamily==System.Net.Sockets.AddressFamily.InterNetworkV6?"["+address+"]":address.ToString();
            if(!Uri.TryCreate("rerun-locator://"+text,UriKind.Absolute,out var uri)||uri.UserInfo.Length!=0||uri.Query.Length!=0||uri.Fragment.Length!=0||uri.AbsolutePath!=""&&uri.AbsolutePath!="/"||uri.IdnHost.Length==0||uri.IdnHost.Length>253||uri.Port==0||uri.Port>65535)throw new ArgumentException("Enter a host IP or name, with an optional port");
            return new UriBuilder("https",uri.IdnHost,uri.Port<0?9880:uri.Port,"/").Uri;
        }
    }
}
