fn main(){
 let lengths=[0,1,2,3,4,59,60,61,63,64,65,1019,1020,1021,1023,1024,1025,2044,2045,4096,65536];
 println!("{{\"oracle\":\"official Rust blake3 1.8.7\",\"formula\":\"LE_u64(BLAKE3(FourCC || payload)[0..8])\",\"pattern\":\"payload[i] = i % 251\",\"cases\":[");let mut first=true;
 for fourcc in [*b"MESH",*b"IMG ",*b"VOLM",*b"POSE"]{for len in lengths{let payload:Vec<u8>=(0..len).map(|i|(i%251)as u8).collect();let mut hasher=blake3::Hasher::new();hasher.update(&fourcc);hasher.update(&payload);let hash=hasher.finalize();let id=u64::from_le_bytes(hash.as_bytes()[..8].try_into().unwrap());if !first{println!(",");}first=false;print!("{{\"fourcc\":\"{}\",\"payload_length\":{},\"blob_id\":\"{}\",\"digest\":\"{}\"}}",std::str::from_utf8(&fourcc).unwrap(),len,id,hash.to_hex());}}
 println!("]}}");
}
