"""Runtime font qualification follows the requested UI locale."""
from pathlib import Path
import unittest

ROOT=Path(__file__).resolve().parents[1]
SOURCE=ROOT/'clients/unity/Assets/RerunXRUnityClient/Editor/UiLocalizationVerification.cs'

class SelectedLocaleGlyphTests(unittest.TestCase):
    def test_actual_corpus_requires_only_selected_language_glyphs(self):
        from csharp_harness import execute
        text=SOURCE.read_text();start=text.index('static string GlyphCorpus(')
        opening=text.index('{',start);depth=1;end=opening+1
        while depth:
            depth+=(text[end]=='{')-(text[end]=='}');end+=1
        method=text[start:end]
        execute('''using System;using System.Linq;using System.Collections.Generic;
namespace RerunXR.Presentation.Editor {static class RecordedPanelFontAssets{public static string CjkPrewarmCorpus()=>"English外";}}
class Line{public string Language,Text;}
class AuthoredNarrationCatalogue{public static AuthoredNarrationCatalogue Current=new();public Line[] Lines={new(){Language="en",Text="English narration"},new(){Language="zh",Text="中文"}};}
class Program{'''+method+'''
static void Main(){
string english=GlyphCorpus(false,new[]{"English UI ± ✓"});
if(english.Contains("外")||english.Contains("中文"))throw new Exception("English requires Chinese glyphs");
if(!english.Contains("English narration")||!english.Contains("±")||!english.Contains("✓")||!english.Contains("~"))throw new Exception("English corpus dropped app/narration/symbol coverage");
if(!GlyphCorpus(true,new[]{"English UI"}).Contains("外"))throw new Exception("Opt-in Chinese lost its corpus");
Console.WriteLine("PASS selected-language glyph corpus preserves English symbols and opt-in Chinese");}}
''')

    def test_glyph_validation_compiles_against_installed_tmp_unicode_api(self):
        import re
        from csharp_harness import execute
        packages=list((ROOT/'clients/unity/Library/PackageCache').glob('com.unity.ugui@*/Runtime/TMP/TMP_FontAsset.cs'))
        if not packages:self.skipTest('Installed Unity TMP package is required for API contract check')
        vendor=packages[0].read_text()
        signature=re.search(r'public bool HasCharacters\(string text, out uint\[\] missingCharacters, bool searchFallbacks = false, bool tryAddCharacter = false\)',vendor)
        self.assertIsNotNone(signature,'Installed TMP Unicode fallback API changed')
        validation=next(line.strip() for line in SOURCE.read_text().splitlines() if 'foreach(int scalar in scalars)if(' in line)
        execute('''using System;using System.Collections.Generic;
class Font {public int Seen;'''+signature.group()+'''{
 if(!searchFallbacks||tryAddCharacter)throw new Exception("Read-only fallback flags changed");
 if(char.ConvertToUtf32(text,0)!=0x1F680||text.Length!=2)throw new Exception("Supplementary Unicode scalar was truncated");
 Seen++;missingCharacters=Array.Empty<uint>();return true;}}
class Program {static void Main(){var font=new Font();var scalars=new[]{0x1F680};
'''+validation+'''
if(font.Seen!=1)throw new Exception("Glyph API was not checked");
Console.WriteLine("PASS installed TMP signature and supplementary scalar fallback admission");}}
''')

if __name__=='__main__':unittest.main()
