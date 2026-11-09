package io.rerun.xr.assistant;
import java.io.*;
import java.nio.file.*;
import org.json.*;

/** Executes the production pack guard with real JSON; does not initialize native speech. */
public final class SpeechPackCheck {
    interface Check { void run() throws Exception; }
    static int checks;
    static void need(boolean value,String text) { if(!value)throw new AssertionError(text);checks++; }
    static void reject(Check check,String text)throws Exception {try{check.run();throw new AssertionError(text);}catch(IllegalArgumentException expected){checks++;}}
    public static void main(String[] args)throws Exception {
        File root=new File(args[0]);File manifest=new File(root,"manifest.json");String hash=SpeechPack.hash(manifest);
        SpeechPack pack=new SpeechPack(root,hash);need(pack.englishG2pEnabled,"verified English G2P enabled");
        pack.requirePronunciations("Explore recorded entities and hyperlocalization.");checks++;
        reject(()->pack.requirePronunciations("陌生"),"unknown Chinese must remain explicit");
        JSONObject original=new JSONObject(new String(Files.readAllBytes(manifest.toPath()),"UTF-8"));String directory=original.getJSONObject("tts").getString("data_dir");
        File foreign=new File(root,directory+"/unverified.dat");Files.write(foreign.toPath(),new byte[]{1});
        try{reject(()->new SpeechPack(root,hash),"extra unverified G2P data accepted");}finally{Files.delete(foreign.toPath());}
        JSONObject missing=new JSONObject(original.toString());JSONArray inventory=missing.getJSONArray("files");
        for(int i=inventory.length()-1;i>=0;i--)if(inventory.getJSONObject(i).getString("path").equals(directory+"/en_dict"))inventory.remove(i);
        Files.write(manifest.toPath(),missing.toString().getBytes("UTF-8"));
        reject(()->new SpeechPack(root,SpeechPack.hash(manifest)),"incomplete G2P inventory accepted");
        JSONObject disabled=new JSONObject(original.toString());disabled.getJSONObject("tts").remove("english_g2p");
        Files.write(manifest.toPath(),disabled.toString().getBytes("UTF-8"));SpeechPack noFallback=new SpeechPack(root,SpeechPack.hash(manifest));
        reject(()->noFallback.requirePronunciations("entities"),"English OOV allowed without enabled verified frontend");
        System.out.println("PASS\t"+checks+"\tProduction data-directory authorization and language guards; no native inference");
    }
}
