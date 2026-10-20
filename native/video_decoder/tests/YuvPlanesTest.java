import java.nio.ByteBuffer;
import com.rerunxr.video.YuvPlanes;
public final class YuvPlanesTest {
    static void require(boolean value){if(!value)throw new AssertionError("YUV stride/crop result");}
    public static void main(String[] arguments){
        ByteBuffer source=ByteBuffer.allocate(40);for(int i=0;i<40;i++)source.put(i,(byte)i);source.position(2);
        ByteBuffer packed=ByteBuffer.allocate(4);YuvPlanes.copy(source,8,2,1,1,2,2,packed);
        require(packed.get(0)==12&&packed.get(1)==14&&packed.get(2)==20&&packed.get(3)==22);
        ByteBuffer u=ByteBuffer.allocate(40),v=ByteBuffer.allocate(40);for(int i=0;i<40;i++){u.put(i,(byte)i);v.put(i,(byte)(100+i));}u.position(1);v.position(2);
        ByteBuffer uv=ByteBuffer.allocate(8);YuvPlanes.interleave(u,8,2,v,9,2,1,1,2,2,uv);
        int[] expected={11,113,13,115,19,122,21,124};for(int i=0;i<8;i++)require((uv.get(i)&255)==expected[i]);
        boolean failed=false;try{YuvPlanes.copy(source,8,2,8,8,2,2,packed);}catch(IllegalArgumentException exception){failed=true;}require(failed);
        require(source.position()==2&&u.position()==1&&v.position()==2);
        System.out.println("VIDEO_YUV_PLANES_PASS padded_rows=3 pixel_stride=2 crop_origin=nonzero source_position=preserved invalid_bounds=rejected");
    }
}
