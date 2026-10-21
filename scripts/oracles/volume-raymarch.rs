use wgpu::util::DeviceExt;
#[repr(C)]#[derive(Clone,Copy,bytemuck::Pod,bytemuck::Zeroable)]
struct Case{origin:[f32;4],direction:[f32;4],style:[f32;4],meta:[u32;4]}
fn main(){pollster::block_on(run());}
async fn run(){
 let instance=wgpu::Instance::new(&wgpu::InstanceDescriptor{backends:wgpu::Backends::METAL,..Default::default()});
 let adapter=instance.request_adapter(&Default::default()).await.expect("Metal adapter");let info=adapter.get_info();
 let(device,queue)=adapter.request_device(&wgpu::DeviceDescriptor{label:Some("Original pinned volume WGSL"),..Default::default()},None).await.unwrap();
 let mut cases=Vec::new();let rays=[([0.5,0.5,-1.,10.],[0.,0.,1.,0.]),([0.5,0.5,0.25,10.],[0.,0.,1.,0.]),([0.5,0.5,2.,10.],[0.,0.,-1.,0.]),([0.5,0.5,-1.,1.5],[0.,0.,1.,0.]),([0.5,0.5,-1.,0.5],[0.,0.,1.,0.]),([-1.,-1.,-1.,10.],[1.,1.,1.,0.])];
 for map in 1..=12{for style in [[0.,1.,1.,1.],[0.,1.,3.,8.],[-1.,1.,1.,2.]]{for(origin,direction)in rays{cases.push(Case{origin,direction,style,meta:[map,32,48,0]});}}}
 let input=device.create_buffer_init(&wgpu::util::BufferInitDescriptor{label:Some("Independent rays/styles"),contents:bytemuck::cast_slice(&cases),usage:wgpu::BufferUsages::STORAGE});
 let size=(cases.len()*32) as u64;
 let output=device.create_buffer(&wgpu::BufferDescriptor{label:None,size,usage:wgpu::BufferUsages::STORAGE|wgpu::BufferUsages::COPY_SRC,mapped_at_creation:false});
 let readback=device.create_buffer(&wgpu::BufferDescriptor{label:None,size,usage:wgpu::BufferUsages::COPY_DST|wgpu::BufferUsages::MAP_READ,mapped_at_creation:false});
 let shader=device.create_shader_module(wgpu::ShaderModuleDescriptor{label:Some("Exact original volume.wgsl functions"),source:wgpu::ShaderSource::Wgsl(include_str!("../source.wgsl").into())});
 let pipeline=device.create_compute_pipeline(&wgpu::ComputePipelineDescriptor{label:None,layout:None,module:&shader,entry_point:Some("main"),compilation_options:Default::default(),cache:None});
 let sampler=device.create_sampler(&wgpu::SamplerDescriptor{mag_filter:wgpu::FilterMode::Linear,min_filter:wgpu::FilterMode::Linear,mipmap_filter:wgpu::FilterMode::Nearest,..Default::default()});
 let mut textures=Vec::new();
 for name in ["constant_0p5","signed_gradient_with_nan"] {
  let dimensions=wgpu::Extent3d{width:16,height:16,depth_or_array_layers:16};
  let raw:Vec<u16>=(0..4096).map(|i|if name=="constant_0p5"{half::f16::from_f32(0.5).to_bits()}else if i==2184{0x7e01}else{let x=i%16;let z=i/256;half::f16::from_f32((x+z) as f32/15.-1.).to_bits()}).collect();
  let texture=device.create_texture(&wgpu::TextureDescriptor{label:Some(name),size:dimensions,mip_level_count:1,sample_count:1,dimension:wgpu::TextureDimension::D3,format:wgpu::TextureFormat::R16Float,usage:wgpu::TextureUsages::TEXTURE_BINDING|wgpu::TextureUsages::COPY_DST,view_formats:&[]});
  queue.write_texture(wgpu::TexelCopyTextureInfo{texture:&texture,mip_level:0,origin:wgpu::Origin3d::ZERO,aspect:wgpu::TextureAspect::All},bytemuck::cast_slice(&raw),wgpu::TexelCopyBufferLayout{offset:0,bytes_per_row:Some(32),rows_per_image:Some(16)},dimensions);
  let view=texture.create_view(&Default::default());
  let bindings=device.create_bind_group(&wgpu::BindGroupDescriptor{label:None,layout:&pipeline.get_bind_group_layout(0),entries:&[wgpu::BindGroupEntry{binding:0,resource:input.as_entire_binding()},wgpu::BindGroupEntry{binding:1,resource:output.as_entire_binding()},wgpu::BindGroupEntry{binding:2,resource:wgpu::BindingResource::TextureView(&view)},wgpu::BindGroupEntry{binding:3,resource:wgpu::BindingResource::Sampler(&sampler)}]});
  let mut encoder=device.create_command_encoder(&Default::default());{let mut pass=encoder.begin_compute_pass(&Default::default());pass.set_pipeline(&pipeline);pass.set_bind_group(0,&bindings,&[]);pass.dispatch_workgroups(cases.len().div_ceil(64) as u32,1,1);}encoder.copy_buffer_to_buffer(&output,0,&readback,0,size);queue.submit([encoder.finish()]);
  let(tx,rx)=std::sync::mpsc::channel();readback.slice(..).map_async(wgpu::MapMode::Read,move|r|tx.send(r).unwrap());device.poll(wgpu::Maintain::Wait);rx.recv().unwrap().unwrap();
  let data=readback.slice(..).get_mapped_range();let values:&[f32]=bytemuck::cast_slice(&data);assert!(values.iter().all(|v|v.is_finite()));
  let expected:Vec<_>=cases.iter().enumerate().map(|(i,c)|serde_json::json!({"origin_max_distance":c.origin,"direction":c.direction,"range_gamma_density":c.style,"colormap":c.meta[0],"pixel":[32,48],"linear_premultiplied_rgba":&values[i*8..i*8+4],"hit_position":&values[i*8+4..i*8+7]})).collect();
  textures.push(serde_json::json!({"name":name,"dimensions":[16,16,16],"raw_f16_bits":raw,"cases":expected}));drop(data);readback.unmap();
 }
 let provenance:serde_json::Value=serde_json::from_str(include_str!("../PROVENANCE.json")).unwrap();
 let result=serde_json::json!({"schema":1,"provenance":provenance,"adapter":format!("{:?}",info),"textures":textures});
 std::fs::write(std::env::args().nth(1).expect("absolute external output path"),serde_json::to_vec(&result).unwrap()).unwrap();println!("PINNED_VOLUME_WGSL_PASS textures=2 cases={} original_maxsteps=512 all_cases_under128=true adapter={:?}",cases.len()*2,info);
}
