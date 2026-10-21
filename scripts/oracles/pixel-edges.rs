use wgpu::util::DeviceExt;
fn main(){pollster::block_on(run());}
async fn run(){
 let instance=wgpu::Instance::new(&wgpu::InstanceDescriptor{backends:wgpu::Backends::METAL,..Default::default()});let adapter=instance.request_adapter(&Default::default()).await.unwrap();let info=adapter.get_info();let(device,queue)=adapter.request_device(&wgpu::DeviceDescriptor::default(),None).await.unwrap();
 let mut cases=Vec::new();
 for(name,layout,range,tw,th,bayer)in[
 ("Y_U_V12_FullRange",2,1,2,3,false),("Y_U_V12_LimitedRange",2,0,2,3,false),
 ("Y_U_V12_FullRange",2,1,4,9,false),("Y_U_V12_LimitedRange",2,0,4,9,false)
]{
 let height=th*2/3;let bytes:Vec<u8>=(0..tw*th).map(|i|((i*73+19)%256)as u8).collect();
 let texture=device.create_texture(&wgpu::TextureDescriptor{label:Some(name),size:wgpu::Extent3d{width:tw,height:th,depth_or_array_layers:1},mip_level_count:1,sample_count:1,dimension:wgpu::TextureDimension::D2,format:wgpu::TextureFormat::R8Uint,usage:wgpu::TextureUsages::TEXTURE_BINDING|wgpu::TextureUsages::COPY_DST,view_formats:&[]});
 queue.write_texture(wgpu::TexelCopyTextureInfo{texture:&texture,mip_level:0,origin:wgpu::Origin3d::ZERO,aspect:wgpu::TextureAspect::All},&bytes,wgpu::TexelCopyBufferLayout{offset:0,bytes_per_row:Some(tw),rows_per_image:Some(th)},wgpu::Extent3d{width:tw,height:th,depth_or_array_layers:1});
 let mut values=[0u32;12];values[0]=layout;if !bayer{values[1]=if layout==100||layout==200{1}else{2};values[2]=tw;values[3]=height;values[4]=range;}
 let uniform=device.create_buffer_init(&wgpu::util::BufferInitDescriptor{label:None,contents:bytemuck::cast_slice(&values),usage:wgpu::BufferUsages::UNIFORM});
 let output=device.create_buffer(&wgpu::BufferDescriptor{label:None,size:(tw*height*16) as u64,usage:wgpu::BufferUsages::STORAGE|wgpu::BufferUsages::COPY_SRC,mapped_at_creation:false});let readback=device.create_buffer(&wgpu::BufferDescriptor{label:None,size:(tw*height*16) as u64,usage:wgpu::BufferUsages::COPY_DST|wgpu::BufferUsages::MAP_READ,mapped_at_creation:false});
 let shader=device.create_shader_module(wgpu::ShaderModuleDescriptor{label:Some(name),source:wgpu::ShaderSource::Wgsl(if bayer{include_str!("../../original-bayer.wgsl")}else{include_str!("../../original-yuv.wgsl")}.into())});
 let pipeline=device.create_compute_pipeline(&wgpu::ComputePipelineDescriptor{label:Some(name),layout:None,module:&shader,entry_point:Some("main"),compilation_options:Default::default(),cache:None});let view=texture.create_view(&Default::default());
 let bind=device.create_bind_group(&wgpu::BindGroupDescriptor{label:None,layout:&pipeline.get_bind_group_layout(0),entries:&[wgpu::BindGroupEntry{binding:0,resource:uniform.as_entire_binding()},wgpu::BindGroupEntry{binding:1,resource:wgpu::BindingResource::TextureView(&view)},wgpu::BindGroupEntry{binding:2,resource:output.as_entire_binding()}]});
 let mut encoder=device.create_command_encoder(&Default::default());{let mut pass=encoder.begin_compute_pass(&Default::default());pass.set_pipeline(&pipeline);pass.set_bind_group(0,&bind,&[]);pass.dispatch_workgroups(tw.div_ceil(4),height.div_ceil(4),1);}encoder.copy_buffer_to_buffer(&output,0,&readback,0,(tw*height*16) as u64);queue.submit([encoder.finish()]);let(tx,rx)=std::sync::mpsc::channel();readback.slice(..).map_async(wgpu::MapMode::Read,move|r|tx.send(r).unwrap());device.poll(wgpu::Maintain::Wait);rx.recv().unwrap().unwrap();let data=readback.slice(..).get_mapped_range();let rgba:&[f32]=bytemuck::cast_slice(&data);
 assert!(rgba.iter().all(|v|v.is_finite()));cases.push(serde_json::json!({"format":name,"width":tw,"height":height,"raw_bytes":bytes,"rgba":rgba,"value_space":if bayer{"linear"}else{"sRGB"}}));
 }
 std::fs::write("pixel-edge-golden.json",serde_json::to_vec_pretty(&serde_json::json!({"revision":"da3164fcb09437b5b32375460a8626cd3f960ddd","adapter":format!("{:?}",info),"cases":cases})).unwrap()).unwrap();println!("PINNED_PIXEL_EDGE_ORACLE_PASS formats=2 cases=4 pixels=56 adapter={:?}",info);
}
