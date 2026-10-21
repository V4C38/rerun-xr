#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Text;
namespace RerunXR.Client
{
    /// <summary>Safe bounded Markdown subset for TMP. Source tags are always literal;
    /// generated headings/emphasis/list/code markup is the only active markup.</summary>
    public static class DocumentLines
    {
        static readonly string[] Markup={"<b>","</b>","<i>","</i>","<mspace=0.6em>","</mspace>"};
        const string EscapedLess="<noparse><</noparse>";
        public static string Escape(string value)=>value.Replace("<","<noparse><</noparse>");
        public static string[] Build(string text,bool markdown)
        {
            if(PanelJson.Utf8Size(text)>256*1024)throw new InvalidDataException("Document exceeds256KiB");
            var lines=new List<string>();bool fenced=false;
            using var source=new System.IO.StringReader(text);
            string? line;while((line=source.ReadLine())!=null)
            {
                if(lines.Count>=262145)throw new InvalidDataException("Document exceeds262145lines");
                if(markdown&&line.TrimStart().StartsWith("```",StringComparison.Ordinal)){fenced=!fenced;lines.Add("");continue;}
                if(!markdown||fenced){lines.Add(Escape(line));continue;}
                int heading=0;while(heading<line.Length&&heading<6&&line[heading]=='#')heading++;
                if(heading>0&&heading<line.Length&&line[heading]==' '){lines.Add("<b>"+Inline(line.Substring(heading+1))+"</b>");continue;}
                var trim=line.TrimStart();if(trim.StartsWith("- ",StringComparison.Ordinal)||trim.StartsWith("* ",StringComparison.Ordinal))line="• "+trim.Substring(2);
                lines.Add(Inline(line));
            }
            var wrapped=new List<string>();foreach(var value in lines)foreach(var row in Wrap(value,80)){if(wrapped.Count>=262145)throw new InvalidDataException("Document exceeds262145displayrows");wrapped.Add(row);}return wrapped.ToArray();
        }
        static IEnumerable<string> Wrap(string text,int columns)
        {
            var open=new List<string>();var line=new StringBuilder();int width=0;int at=0;
            string Close(string tag)=>tag=="<b>"?"</b>":tag=="<i>"?"</i>":"</mspace>";
            while(at<text.Length) {
                if(text.AsSpan(at).StartsWith("<noparse><</noparse>".AsSpan(),StringComparison.Ordinal)){line.Append(EscapedLess);at+=EscapedLess.Length;width++;}
                else {
                    string? markup=null;foreach(var tag in Markup)if(text.AsSpan(at).StartsWith(tag.AsSpan(),StringComparison.Ordinal)){markup=tag;break;}
                    if(markup!=null){line.Append(markup);at+=markup.Length;if(markup[1]!='/')open.Add(markup);else if(open.Count>0)open.RemoveAt(open.Count-1);continue;}
                    string grapheme=StringInfo.GetNextTextElement(text,at);line.Append(grapheme);at+=grapheme.Length;int scalar=char.ConvertToUtf32(grapheme,0);width+=scalar>=0x2e80?2:1;
                }
                if(width>=columns&&at<text.Length){for(int i=open.Count-1;i>=0;i--)line.Append(Close(open[i]));yield return line.ToString();line.Clear();foreach(var tag in open)line.Append(tag);width=0;}
            }
            yield return line.ToString();
        }
        static string Inline(string text)
        {
            var output=new StringBuilder();int at=0;
            while(at<text.Length)
            {
                char ch=text[at];string? token=null,open=null,close=null;
                if(ch=='`'){token="`";open="<mspace=0.6em>";close="</mspace>";}
                else if(ch=='*'&&at+1<text.Length&&text[at+1]=='*'){token="**";open="<b>";close="</b>";}
                else if(ch=='*'||ch=='_'){token=ch.ToString();open="<i>";close="</i>";}
                if(token!=null){int end=text.IndexOf(token,at+token.Length,StringComparison.Ordinal);if(end>at+token.Length){output.Append(open).Append(Escape(text.Substring(at+token.Length,end-at-token.Length))).Append(close);at=end+token.Length;continue;}}
                output.Append(ch=='<'?"<noparse><</noparse>":ch.ToString());at++;
            }
            return output.ToString();
        }
    }
    /// <summary>Fixed row pool indexes for large documents and log pages.</summary>
    public sealed class RecycledRows
    {
        public int First {get;private set;} public int Count {get;private set;} public int Capacity {get;}
        public RecycledRows(int capacity){if(capacity<1||capacity>64)throw new ArgumentOutOfRangeException(nameof(capacity));Capacity=capacity;}
        public void SetCount(int value){if(value<0||value>1000000)throw new ArgumentOutOfRangeException(nameof(value));Count=value;First=Math.Min(First,Math.Max(0,Count-Capacity));}
        public void Scroll(int rows){First=(int)Math.Max(0,Math.Min((long)First+rows,Math.Max(0,Count-Capacity)));}
        public int SourceIndex(int slot){if(slot<0||slot>=Capacity)throw new ArgumentOutOfRangeException(nameof(slot));return First+slot<Count?First+slot:-1;}
    }
}
