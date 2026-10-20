use wgpu::util::DeviceExt;
fn main() { pollster::block_on(run()); }
async fn run() {
 let instance=wgpu::Instance::new(&wgpu::InstanceDescriptor{backends:wgpu::Backends::METAL,..Default::default()});
 let adapter=instance.request_adapter(&wgpu::RequestAdapterOptions::default()).await.expect("Metal adapter");
 let info=adapter.get_info();
 let (device,queue)=adapter.request_device(&wgpu::DeviceDescriptor{label:Some("Original pinned WGSL oracle"),..Default::default()},None).await.unwrap();
 let mut samples:Vec<[f32;4]>=Vec::new();
 for map in 1..=12 {for case in [[0.,0.,0.],[1.,0.,0.],[-1.,0.,0.],[0.,1.,0.],[0.5,1.,0.],[1.,1.,0.],[f32::NAN,0.,1.],[f32::INFINITY,0.,1.],[f32::NEG_INFINITY,0.,1.],[-0.5,0.,1.],[-1.,0.,1.],[-2.,0.,1.]] {samples.push([case[0],case[1],case[2],map as f32]);}}
 let count=samples.len();
 let input=device.create_buffer_init(&wgpu::util::BufferInitDescriptor{label:Some("samples"),contents:bytemuck::cast_slice(&samples),usage:wgpu::BufferUsages::STORAGE});
 let size=(count*2*16) as u64;
 let output=device.create_buffer(&wgpu::BufferDescriptor{label:Some("float RGBA outputs"),size,usage:wgpu::BufferUsages::STORAGE|wgpu::BufferUsages::COPY_SRC,mapped_at_creation:false});
 let readback=device.create_buffer(&wgpu::BufferDescriptor{label:Some("oracle readback"),size,usage:wgpu::BufferUsages::COPY_DST|wgpu::BufferUsages::MAP_READ,mapped_at_creation:false});
 let shader=device.create_shader_module(wgpu::ShaderModuleDescriptor{label:Some("Pinned colormap.wgsl"),source:wgpu::ShaderSource::Wgsl(include_str!("../../source-normalization.wgsl").into())});
 let pipeline=device.create_compute_pipeline(&wgpu::ComputePipelineDescriptor{label:Some("colormap oracle"),layout:None,module:&shader,entry_point:Some("main"),compilation_options:Default::default(),cache:None});
 let bindings=device.create_bind_group(&wgpu::BindGroupDescriptor{label:None,layout:&pipeline.get_bind_group_layout(0),entries:&[wgpu::BindGroupEntry{binding:0,resource:input.as_entire_binding()},wgpu::BindGroupEntry{binding:1,resource:output.as_entire_binding()}]});
 let mut encoder=device.create_command_encoder(&Default::default());
 {let mut pass=encoder.begin_compute_pass(&Default::default());pass.set_pipeline(&pipeline);pass.set_bind_group(0,&bindings,&[]);pass.dispatch_workgroups(((count+63)/64) as u32,1,1);}
 encoder.copy_buffer_to_buffer(&output,0,&readback,0,size);queue.submit([encoder.finish()]);
 let (tx,rx)=std::sync::mpsc::channel();readback.slice(..).map_async(wgpu::MapMode::Read,move|r|tx.send(r).unwrap());device.poll(wgpu::Maintain::Wait);rx.recv().unwrap().unwrap();
 let data=readback.slice(..).get_mapped_range();let floats:&[f32]=bytemuck::cast_slice(&data);
 let cases:Vec<_>=samples.iter().enumerate().map(|(i,input)|serde_json::json!({"input_bits":input.map(f32::to_bits),"output_bits":floats[i*8..i*8+8].iter().map(|v|v.to_bits()).collect::<Vec<_>>(),"output":floats[i*8..i*8+8].iter().map(|v|format!("{v:?}")).collect::<Vec<_>>()})).collect();
 std::fs::write("normalization-golden.json",serde_json::to_vec_pretty(&serde_json::json!({"adapter":format!("{:?}",info),"cases":cases})).unwrap()).unwrap();
 println!("PINNED_NORMALIZATION_ORACLE_PASS cases={} adapter={:?}",count,info);
}
