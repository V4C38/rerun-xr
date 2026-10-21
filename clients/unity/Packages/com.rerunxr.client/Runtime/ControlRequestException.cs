#nullable enable
using System.IO;
namespace RerunXR.Client
{
    /// <summary>A rejected control transaction leaves the connection and previous scene valid.</summary>
    public sealed class ControlRequestException : IOException
    {
        public string Code {get;}
        public ControlRequestException(string code,string message):base(code+": "+message){Code=code;}
    }
}
