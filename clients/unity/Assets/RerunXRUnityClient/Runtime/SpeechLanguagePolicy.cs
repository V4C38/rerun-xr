namespace RerunXR.Presentation
{
    /// <summary>Choose the qualified voice from actual speech content, retaining Mandarin in mixed replies.</summary>
    public static class SpeechLanguagePolicy
    {
        public static string Resolve(string text,string preference="en")
        {
            int han=0,latin=0;
            foreach(char c in text??""){if(c>=0x3400&&c<=0x9fff||c>=0xf900&&c<=0xfaff)han++;else if(c>='a'&&c<='z'||c>='A'&&c<='Z')latin++;}
            if(han>0&&(preference=="zh"||han>=4||han*2>=latin))return "zh";
            if(latin>=8)return "en";
            return preference=="zh"?"zh":"en";
        }
    }
}
