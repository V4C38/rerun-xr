using System;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RerunXR.Client.Assistant;

namespace RerunXR.Presentation
{
    /// <summary>Bundled evidence is authoritative for matching local sources; remote sources keep paired TLS access.</summary>
    internal sealed class AssistantQueryRouting:IAssistantQueryClient
    {
        readonly AssistantLocalQueryClient local;readonly Func<AssistantServiceClient> remote;
        public AssistantQueryRouting(AssistantLocalQueryClient local,Func<AssistantServiceClient> remote){this.local=local;this.remote=remote;}
        public Task<JToken> QueryAsync(AssistantStamp stamp,string recordingId,string operation,JObject arguments,AssistantRecordingFacts facts,CancellationToken cancellation){
            if(local!=null&&(operation=="recordings"||facts!=null&&local.TryResolve(facts,out _)))return local.QueryAsync(stamp,recordingId,operation,arguments,facts,cancellation);
            var host=remote();if(host!=null)return host.QueryAsync(stamp,recordingId,operation,arguments,facts,cancellation);
            throw new NotSupportedException("This recording has no available local knowledge layer or paired host");
        }
    }
}
