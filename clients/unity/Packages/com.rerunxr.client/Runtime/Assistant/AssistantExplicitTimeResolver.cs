#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace RerunXR.Client.Assistant
{
    /// <summary>Parses only the original app-owned user instruction. Model arguments cannot authorize an arbitrary time.</summary>
    public static class AssistantExplicitTimeResolver
    {
        public static bool TryResolve(string original,TimelineDefinition definition,long cursor,out long time)
        {
            time=0;if(string.IsNullOrWhiteSpace(original)||original.Length>8192||definition==null||definition.IsNavigation)return false;
            string text=original.Trim().TrimEnd('.','?','!','。','？','！').ToLowerInvariant();
            text=Regex.Replace(text,@"^(?:please\s+|can you\s+|could you\s+|would you\s+|请|请你)+","");text=Regex.Replace(text,@"\s+please$","");var bounds=definition.Bounds;
            text=Regex.Replace(text,@"^(go to|jump to|seek(?: to)?|move to)\s+(?:the\s+)?(frame|tick)\s+(.+)$","$1 $3 $2s");
            var ends=Regex.Match(text,@"^(?:go|jump|seek|move|return)(?:\s+to)?\s+(?:the\s+)?(beginning|start|end)$|^(?:跳到|跳转到|定位到|回到)(开头|开始|结尾|最后)$",RegexOptions.CultureInvariant);
            if(ends.Success){string end=ends.Groups[1].Value+ends.Groups[2].Value;time=end=="end"||end=="结尾"||end=="最后"?bounds.End:bounds.Start;return true;}
            var match=Regex.Match(text,@"^(?<verb>go to|jump to|seek(?: to)?|move to|go back|rewind|go forward|forward|跳到|跳转到|定位到|回到|后退|往后|快进|往前)\s*(?<number>.+?)\s*(?<unit>nanoseconds?|ns|milliseconds?|ms|seconds?|secs?|s|minutes?|mins?|hours?|frames?|ticks?|纳秒|毫秒|秒|分钟|分|小时|帧|刻度)$",RegexOptions.CultureInvariant);
            if(!match.Success||!Number(match.Groups["number"].Value.TrimStart('第'),out decimal number))return false;string unit=match.Groups["unit"].Value,verb=match.Groups["verb"].Value;
            if(match.Groups["number"].Value.Contains(":")&&unit!="s"&&!unit.StartsWith("sec",StringComparison.Ordinal)&&unit!="秒")return false;
            decimal factor=1;bool ticks=unit.StartsWith("tick",StringComparison.Ordinal)||unit=="刻度",frames=unit.StartsWith("frame",StringComparison.Ordinal)||unit=="帧";
            if(frames&&definition.time_type!="sequence"||!frames&&!ticks&&definition.time_type!="temporal")return false;
            if(!ticks&&!frames){if(unit=="ns"||unit=="纳秒"||unit.StartsWith("nanosecond",StringComparison.Ordinal))factor=1;else if(unit=="ms"||unit=="毫秒"||unit.StartsWith("millisecond",StringComparison.Ordinal))factor=1000000;else if(unit=="小时"||unit.StartsWith("hour",StringComparison.Ordinal))factor=3600000000000;else if(unit=="分"||unit=="分钟"||unit.StartsWith("min",StringComparison.Ordinal))factor=60000000000;else factor=1000000000;}
            try
            {
                bool back=verb=="go back"||verb=="rewind"||verb=="后退"||verb=="往后",forward=verb=="go forward"||verb=="forward"||verb=="快进"||verb=="往前";
                decimal value=number*factor+(back||forward?cursor:ticks||frames?0:bounds.Start);if(back)value=cursor-number*factor;
                if(value!=decimal.Truncate(value)||value<long.MinValue||value>long.MaxValue)return false;time=(long)value;return time>=bounds.Start&&time<=bounds.End;
            }
            catch(OverflowException){return false;}
        }
        static bool Number(string source,out decimal value)
        {
            source=source.Trim();if(decimal.TryParse(source,NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out value))return true;
            var clock=source.Split(':');if(clock.Length==2&&decimal.TryParse(clock[0],NumberStyles.None,CultureInfo.InvariantCulture,out decimal minutes)&&decimal.TryParse(clock[1],NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out decimal seconds)&&seconds>=0&&seconds<60){value=minutes*60+seconds;return true;}
            var small=new Dictionary<string,int>{{"zero",0},{"one",1},{"two",2},{"three",3},{"four",4},{"five",5},{"six",6},{"seven",7},{"eight",8},{"nine",9},{"ten",10},{"eleven",11},{"twelve",12},{"thirteen",13},{"fourteen",14},{"fifteen",15},{"sixteen",16},{"seventeen",17},{"eighteen",18},{"nineteen",19},{"twenty",20},{"thirty",30},{"forty",40},{"fifty",50},{"sixty",60},{"seventy",70},{"eighty",80},{"ninety",90}};
            try
            {
                decimal total=0,group=0,fraction=0,place=.1m;bool point=false,any=false;
                foreach(string word in source.Replace('-',' ').Split(new[]{' '},StringSplitOptions.RemoveEmptyEntries))
                {
                    if(word=="and")continue;if(word=="point"){if(point)return false;point=true;continue;}
                    if(small.TryGetValue(word,out int digit)){if(point){if(digit>9)return false;fraction+=digit*place;place/=10;}else group+=digit;any=true;continue;}
                    if(point)return false;if(word=="hundred"){group=Math.Max(1,group)*100;any=true;continue;}
                    decimal scale=word=="thousand"?1000:word=="million"?1000000:word=="billion"?1000000000:word=="trillion"?1000000000000:0;
                    if(scale==0){value=0;return Chinese(source,out value);}total+=Math.Max(1,group)*scale;group=0;any=true;
                }
                value=total+group+fraction;return any;
            }
            catch(OverflowException){value=0;return false;}
        }
        static bool Chinese(string source,out decimal value)
        {
            value=0;decimal total=0,group=0,digit=0;bool any=false;const string chars="零一二三四五六七八九";
            foreach(char character in source)
            {
                int n=chars.IndexOf(character);if(character=='两')n=2;if(n>=0){digit=n;any=true;continue;}
                int scale=character=='十'?10:character=='百'?100:character=='千'?1000:character=='万'?10000:character=='亿'?100000000:0;if(scale==0)return false;
                if(scale>=10000){group+=digit;total+=(group==0?1:group)*scale;group=0;}else group+=(digit==0?1:digit)*scale;digit=0;any=true;
            }
            value=total+group+digit;return any;
        }
    }
}
