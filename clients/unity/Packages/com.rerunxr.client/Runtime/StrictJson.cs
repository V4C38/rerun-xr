#nullable enable
using System.Globalization;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client
{
    /// <summary>Exact numeric readers for JSON integers that may be backed by BigInteger.</summary>
    public static class StrictJson
    {
        public static JObject ControlObject(string text)
        {
            using var input = new StringReader(text);
            using var reader = new JsonTextReader(input) { DateParseHandling = DateParseHandling.None };
            var value = JObject.Load(reader);
            if (reader.Read()) throw new InvalidDataException("Trailing control JSON");
            return value;
        }

        public static ulong Unsigned64(JToken? token)
        {
            if(token?.Type!=JTokenType.Integer || !ulong.TryParse(token.ToString(Formatting.None),NumberStyles.None,CultureInfo.InvariantCulture,out var value))
                throw new InvalidDataException("Expected an unsigned 64-bit JSON integer");
            return value;
        }
    }
}
