#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
namespace RerunXR.Client
{
    public readonly struct DocumentSource
    {
        public readonly uint EntityIndex; public readonly string EntityPath; public readonly RecordedDocument? Document;
        public DocumentSource(uint entityIndex,string entityPath,RecordedDocument? document){EntityIndex=entityIndex;EntityPath=entityPath;Document=document;if(document!=null&&(document.EntityIndex!=entityIndex||document.EntityPath!=entityPath))throw new InvalidDataException("Document source identity differs");}
    }
    /// <summary>One recorded text view may contain several source documents. Their original
    /// identities remain attached to every recycled row, including explicit cleared members.</summary>
    public sealed class DocumentCollection
    {
        public string[] Rows{get;} public uint[] SourceIds{get;} public int SourceCount{get;} public int TruncatedSources{get;} public string Text{get;}
        public const int MaximumSources=64,MaximumCharacters=131072,MaximumRows=16384;
        public DocumentCollection(IEnumerable<DocumentSource> source)
        {
            var items=source.Take(MaximumSources+1).OrderBy(item=>item.EntityPath,StringComparer.Ordinal).ThenBy(item=>item.EntityIndex).ToArray();
            if(items.Length>MaximumSources||items.Select(item=>item.EntityIndex).Distinct().Count()!=items.Length)throw new InvalidDataException("Document view exceeds source bound or repeats identity");
            SourceCount=items.Length;var rows=new List<string>();var ids=new List<uint>();var text=new StringBuilder();int cut=0;int budget=items.Length==0?0:Math.Min(65536,MaximumCharacters/items.Length);
            foreach(var item in items)
            {
                if(item.EntityPath.Length>4096)throw new InvalidDataException("Document path exceeds bound");
                string path=Prefix(item.EntityPath,120);rows.Add("<b>"+DocumentLines.Escape(path)+"</b>");ids.Add(item.EntityIndex);text.AppendLine(path);
                var value=item.Document;string body=value?.Text??"No document at cursor";bool truncated=body.Length>budget||value?.Truncated==true;
                if(truncated){body=Prefix(body,budget);cut++;}
                foreach(var row in DocumentLines.Build(body,value?.MediaType=="text/markdown")){rows.Add(row);ids.Add(item.EntityIndex);}
                text.AppendLine(body);if(truncated){rows.Add("[source text truncated for this view]");ids.Add(item.EntityIndex);text.AppendLine("[source text truncated for this view]");}
                rows.Add("");ids.Add(item.EntityIndex);
            }
            if(rows.Count>MaximumRows||rows.Sum(row=>(long)Encoding.UTF8.GetByteCount(row))>8L*1024*1024)throw new InvalidDataException("Document view exceeds rendered row admission");
            Rows=rows.ToArray();SourceIds=ids.ToArray();Text=text.ToString();TruncatedSources=cut;
        }
        static string Prefix(string text,int count){if(text.Length<=count)return text;int end=count;if(end>0&&char.IsHighSurrogate(text[end-1]))end--;return text.Substring(0,end)+"…";}
    }
}
