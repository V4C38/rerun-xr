#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;

namespace RerunXR.Client.Packages
{
    /// <summary>Prepared Unicode casing data keeps log filters independent of the player's ICU version.</summary>
    public sealed class LocalTextCaseTable
    {
        readonly Dictionary<int,string> lowercase=new Dictionary<int,string>();
        readonly Dictionary<int,string> uppercase=new Dictionary<int,string>();
        readonly (int First,int Last,int Kind)[] context;
        static readonly UTF8Encoding utf8=new UTF8Encoding(false,true);
        static int Scalar(JToken? token)
        {
            uint value=PackageManifest.UInt(token);
            if(value>0x10ffff||(value>=0xd800&&value<=0xdfff))throw new InvalidDataException("Invalid Unicode scalar");
            return (int)value;
        }
        public LocalTextCaseTable(JObject table)
        {
            if(PackageManifest.UInt(table["schema"])!=1)throw new InvalidDataException("Unsupported text case table");
            var version=PackageManifest.Array(table["unicode_version"]);
            if(version.Count!=3)throw new InvalidDataException("Invalid Unicode version");
            foreach(var item in version)if(PackageManifest.UInt(item)>255)throw new InvalidDataException("Invalid Unicode version");
            ReadMappings(table["lowercase"],lowercase);ReadMappings(table["uppercase"],uppercase);
            var ranges=PackageManifest.Array(table["context"]);
            if(ranges.Count>8192)throw new InvalidDataException("Text case context exceeds admission");
            context=new (int,int,int)[ranges.Count];int previous=-1;
            for(int i=0;i<ranges.Count;i++)
            {
                var row=PackageManifest.Array(ranges[i]);if(row.Count!=3)throw new InvalidDataException("Invalid text case range");
                int first=Scalar(row[0]),last=Scalar(row[1]);uint kind=PackageManifest.UInt(row[2]);
                if(first<=previous||last<first||(first<=0xdfff&&last>=0xd800)||(kind!=1&&kind!=2))throw new InvalidDataException("Invalid text case context");
                context[i]=(first,last,(int)kind);previous=last;
            }
        }
        static void ReadMappings(JToken? data,Dictionary<int,string> output)
        {
            var mappings=PackageManifest.Array(data);
            if(mappings.Count>8192)throw new InvalidDataException("Text case mapping exceeds admission");
            int previous=-1;
            foreach(var item in mappings)
            {
                var row=PackageManifest.Array(item);if(row.Count!=2)throw new InvalidDataException("Invalid text case mapping");
                int scalar=Scalar(row[0]);string value=PackageManifest.Text(row[1],16);
                if(scalar<=previous||value.Length==0)throw new InvalidDataException("Unordered text case mapping");
                try{if(utf8.GetByteCount(value)>12)throw new InvalidDataException("Oversized text case mapping");}
                catch(EncoderFallbackException error){throw new InvalidDataException("Invalid text case output",error);}
                output.Add(scalar,value);previous=scalar;
            }
        }
        int Kind(int scalar)
        {
            int lo=0,hi=context.Length;
            while(lo<hi){int mid=lo+(hi-lo)/2;if(context[mid].Last<scalar)lo=mid+1;else hi=mid;}
            return lo<context.Length&&context[lo].First<=scalar?context[lo].Kind:0;
        }
        public string UppercaseSeverity(string text)
        {
            if(string.IsNullOrEmpty(text)||utf8.GetByteCount(text)>64)throw new ArgumentException("Invalid log severity",nameof(text));
            var output=new StringBuilder(text.Length);
            for(int i=0;i<text.Length;i++)
            {
                int scalar=char.ConvertToUtf32(text,i);if(scalar>0xffff)i++;
                output.Append(uppercase.TryGetValue(scalar,out var mapped)?mapped:char.ConvertFromUtf32(scalar));
            }
            string result=output.ToString();if(utf8.GetByteCount(result)>64)throw new ArgumentException("Uppercase log severity exceeds64bytes",nameof(text));
            return result;
        }
        public string LowercaseFilter(string text)
        {
            if(text==null)throw new ArgumentNullException(nameof(text));
            if(utf8.GetByteCount(text)>256)throw new ArgumentException("Log filter exceeds256UTF8bytes",nameof(text));
            var scalars=new List<int>(text.Length);
            for(int i=0;i<text.Length;i++){int scalar=char.ConvertToUtf32(text,i);scalars.Add(scalar);if(scalar>0xffff)i++;}
            var output=new StringBuilder(text.Length);bool before=false;
            for(int i=0;i<scalars.Count;i++)
            {
                int scalar=scalars[i];bool finalSigma=false;
                if(scalar==0x3a3&&before)
                {
                    int next=i+1;while(next<scalars.Count&&Kind(scalars[next])==2)next++;
                    finalSigma=next==scalars.Count||Kind(scalars[next])!=1;
                }
                if(finalSigma)output.Append('\u03c2');
                else if(lowercase.TryGetValue(scalar,out var mapped))output.Append(mapped);
                else output.Append(char.ConvertFromUtf32(scalar));
                int kind=Kind(scalar);if(kind!=2)before=kind==1;
            }
            return output.ToString();
        }
    }
}
