package io.rerun.xr.assistant;

/** Audio-frame endpoint gate. Recognition itself is performed by the cloud client. */
final class CaptureVoiceGate {
    static final int RATE=16000,TRAILING_FRAMES=40000,MINIMUM_VOICE_FRAMES=1600;
    private long captured,lastVoice,voiceFrames;
    private double noise=.0008;
    void accept(short[] values,int count) {
        if(count<0||count>values.length)throw new IllegalArgumentException("Invalid capture block");
        double square=0;int crossings=0;
        for(int i=0;i<count;i++){double value=values[i]/32768.0;square+=value*value;if(i>0&&(values[i]<0)!=(values[i-1]<0))crossings++;}
        double rms=count==0?0:Math.sqrt(square/count),zcr=count==0?0:crossings/(double)count;
        captured+=count;
        boolean candidate=rms>=Math.max(.0016,noise*3)&&zcr>=.003&&zcr<=.35;
        if(candidate){voiceFrames+=count;lastVoice=captured;}
        else noise=Math.max(.00015,Math.min(.02,noise*.98+rms*.02));
    }
    boolean hasSpeech(){return voiceFrames>=MINIMUM_VOICE_FRAMES;}
    boolean ended(){return hasSpeech()&&captured-lastVoice>=TRAILING_FRAMES;}
    long speechFrames(){return voiceFrames;}
}
