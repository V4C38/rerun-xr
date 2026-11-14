using System;
using System.Collections.Generic;
using System.Globalization;

namespace RerunXR.Presentation.Connectivity
{
    [Serializable] public sealed class DataCreditsCatalogue
    {
        public int schema;
        public DataRecordingCredit[] recordings;
    }
    [Serializable] public sealed class DataRecordingCredit
    {
        public string id, title, creator, source_url, license, license_url, changes, original_notice_text, source_sha256;
        public DataRecordingRights rights;
        public DataRecordingCredit[] asset_credits;
    }
    [Serializable] public sealed class DataRecordingRights { public bool distribution_cleared; }

    /// <summary>Pages exact notice text using the rendered font's measured capacity.</summary>
    public static class DataCreditsText
    {
        public static IReadOnlyList<string> Split(string text, Func<string,bool> fits)
        {
            if(fits==null)throw new ArgumentNullException(nameof(fits));
            text=text??"";
            var pages=new List<string>();
            var starts=StringInfo.ParseCombiningCharacters(text);
            int cursor=0;
            while(cursor<starts.Length)
            {
                int low=cursor+1,high=starts.Length,best=cursor;
                while(low<=high)
                {
                    int end=(low+high)/2;
                    int position=end==starts.Length?text.Length:starts[end];
                    if(fits(text.Substring(starts[cursor],position-starts[cursor]))){best=end;low=end+1;}
                    else high=end-1;
                }
                if(best==cursor)throw new InvalidOperationException("Notice page cannot fit one text element.");
                // Prefer a word boundary without dropping any whitespace or splitting Unicode text elements.
                if(best<starts.Length)
                    for(int end=best;end>cursor+(best-cursor)/2;end--)
                        if(char.IsWhiteSpace(text[starts[end-1]])){best=end;break;}
                int limit=best==starts.Length?text.Length:starts[best];
                pages.Add(text.Substring(starts[cursor],limit-starts[cursor]));
                cursor=best;
            }
            if(pages.Count==0)pages.Add("");
            return pages;
        }
        public static bool WebLink(string value)=>Uri.TryCreate(value,UriKind.Absolute,out var uri)&&(uri.Scheme==Uri.UriSchemeHttps||uri.Scheme==Uri.UriSchemeHttp);
    }
}
