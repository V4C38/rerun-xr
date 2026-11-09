using System.Text;

namespace RerunXR.Presentation
{
    /// <summary>Synthesis-only boundary punctuation; displayed copy is unchanged.</summary>
    public static class SpeechSynthesisText
    {
        public const string Policy="rerun-xr-english-terminal-period/1";
        static readonly char[] EndingWhitespace={' ','\t','\r','\n'};
        static readonly string[] Digits={"zero","one","two","three","four","five","six","seven","eight","nine"};
        public static string Terminal(string text,string language)
        {
            if(text==null||language!="en")return text;
            string core=text.TrimEnd(EndingWhitespace);
            while(core.EndsWith(".")||core.EndsWith("\u2026"))core=core.Substring(0,core.Length-1).TrimEnd(EndingWhitespace);
            return core.Length==0||core.EndsWith("?")||core.EndsWith("!")?core:core+".";
        }
        public static string AuthoredSpokenSource(string text)
        {
            var result=new StringBuilder();
            foreach(char c in text){if(c>='0'&&c<='9')result.Append(' ').Append(Digits[c-'0']).Append(' ');else result.Append(c=='\u2018'||c=='\u2019'?'\'':c);}
            return result.ToString().Trim();
        }
    }
}
