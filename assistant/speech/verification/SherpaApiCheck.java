import java.lang.reflect.*;
import java.util.*;
public final class SherpaApiCheck {
 static final String P="com.k2fsa.sherpa.onnx."; static int checked;
 static Class<?> t(String n)throws Exception{return Class.forName(P+n,false,SherpaApiCheck.class.getClassLoader());}
 static void zero(String n)throws Exception{Object c=t(n).getConstructor().newInstance();if(c==null)throw new AssertionError(n);System.out.println("CONFIG\t"+n+"\tconstructed without native initialization");checked++;}
 static void ctor(String n,Class<?>...p)throws Exception{t(n).getConstructor(p);System.out.println("CTOR\t"+n+"\t"+Arrays.toString(p));checked++;}
 static void method(String n,String name,Class<?> result,Class<?>...p)throws Exception{Method m=t(n).getMethod(name,p);if(m.getReturnType()!=result)throw new AssertionError(n+"."+name+" return "+m.getReturnType());System.out.println("METHOD\t"+n+"."+name+"\t"+m.toGenericString());checked++;}
 static void set(String n,String field,Class<?> p)throws Exception{method(n,"set"+field,void.class,p);}
 public static void main(String[]args)throws Exception{
  for(String n:new String[]{"OnlineRecognizerConfig","FeatureConfig","OnlineModelConfig","OnlineTransducerModelConfig","OfflineTtsConfig","OfflineTtsModelConfig","OfflineTtsKokoroModelConfig"})zero(n);
  set("FeatureConfig","SampleRate",int.class);set("OnlineRecognizerConfig","FeatConfig",t("FeatureConfig"));
  for(String n:new String[]{"Encoder","Decoder","Joiner"})set("OnlineTransducerModelConfig",n,String.class);
  set("OnlineModelConfig","Transducer",t("OnlineTransducerModelConfig"));set("OnlineModelConfig","Tokens",String.class);set("OnlineModelConfig","NumThreads",int.class);set("OnlineModelConfig","Provider",String.class);
  set("OnlineRecognizerConfig","ModelConfig",t("OnlineModelConfig"));set("OnlineRecognizerConfig","EnableEndpoint",boolean.class);set("OnlineModelConfig","ModelType",String.class);set("OnlineRecognizerConfig","DecodingMethod",String.class);set("OnlineRecognizerConfig","MaxActivePaths",int.class);
  for(String n:new String[]{"Model","Voices","Tokens","Lexicon","Lang","DataDir"})set("OfflineTtsKokoroModelConfig",n,String.class);
  set("OfflineTtsModelConfig","Kokoro",t("OfflineTtsKokoroModelConfig"));set("OfflineTtsModelConfig","NumThreads",int.class);set("OfflineTtsModelConfig","Provider",String.class);set("OfflineTtsConfig","Model",t("OfflineTtsModelConfig"));set("OfflineTtsConfig","RuleFsts",String.class);
  Class<?> asset=Class.forName("android.content.res.AssetManager",false,SherpaApiCheck.class.getClassLoader());ctor("OnlineRecognizer",asset,t("OnlineRecognizerConfig"));ctor("OfflineTts",asset,t("OfflineTtsConfig"));
  method("OnlineRecognizer","createStream",t("OnlineStream"),String.class);method("OnlineStream","acceptWaveform",void.class,float[].class,int.class);method("OnlineStream","inputFinished",void.class);
  method("OnlineRecognizer","isReady",boolean.class,t("OnlineStream"));method("OnlineRecognizer","decode",void.class,t("OnlineStream"));method("OnlineRecognizer","isEndpoint",boolean.class,t("OnlineStream"));method("OnlineRecognizer","getResult",t("OnlineRecognizerResult"),t("OnlineStream"));
  method("OnlineRecognizerResult","getText",String.class);method("OnlineRecognizerResult","getTokens",String[].class);method("OnlineRecognizerResult","getTimestamps",float[].class);
  Class<?> callback=Class.forName("kotlin.jvm.functions.Function1",false,SherpaApiCheck.class.getClassLoader());method("OfflineTts","generateWithCallback",t("GeneratedAudio"),String.class,int.class,float.class,callback);
  method("GeneratedAudio","getSamples",float[].class);method("GeneratedAudio","getSampleRate",int.class);method("GeneratedAudio","save",boolean.class,String.class);
  for(String n:new String[]{"OnlineRecognizer","OnlineStream","OfflineTts"})method(n,"release",void.class);
  System.out.println("PASS\t"+checked+"\tNo recognizer/TTS native constructors or JNI inference invoked");
 }
}
