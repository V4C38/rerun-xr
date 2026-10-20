use wgpu::util::DeviceExt;
fn main() { pollster::block_on(run()); }
async fn run() {
 let instance=wgpu::Instance::new(&wgpu::InstanceDescriptor{backends:wgpu::Backends::METAL,..Default::default()});
 let adapter=instance.request_adapter(&wgpu::RequestAdapterOptions::default()).await.expect("Metal adapter");
 let info=adapter.get_info();
 let (device,queue)=adapter.request_device(&wgpu::DeviceDescriptor{label:Some("Original pinned WGSL oracle"),..Default::default()},None).await.unwrap();
 let samples:Vec<[f32;4]>=vec![[16.,128.,128.,0.],[235.,128.,128.,0.],[81.,90.,240.,0.],[145.,54.,34.,0.],[0.,0.,0.,0.],[255.,255.,255.,0.],[128.,128.,128.,0.],[32.,240.,16.,0.]];
 let count=samples.len();
 let input=device.create_buffer_init(&wgpu::util::BufferInitDescriptor{label:Some("samples"),contents:bytemuck::cast_slice(&samples),usage:wgpu::BufferUsages::STORAGE});
 let size=(count*4*16) as u64;
 let output=device.create_buffer(&wgpu::BufferDescriptor{label:Some("float RGBA outputs"),size,usage:wgpu::BufferUsages::STORAGE|wgpu::BufferUsages::COPY_SRC,mapped_at_creation:false});
 let readback=device.create_buffer(&wgpu::BufferDescriptor{label:Some("oracle readback"),size,usage:wgpu::BufferUsages::COPY_DST|wgpu::BufferUsages::MAP_READ,mapped_at_creation:false});
 let shader=device.create_shader_module(wgpu::ShaderModuleDescriptor{label:Some("Pinned colormap.wgsl"),source:wgpu::ShaderSource::Wgsl(include_str!("../source.wgsl").into())});
 let pipeline=device.create_compute_pipeline(&wgpu::ComputePipelineDescriptor{label:Some("colormap oracle"),layout:None,module:&shader,entry_point:Some("main"),compilation_options:Default::default(),cache:None});
 let bindings=device.create_bind_group(&wgpu::BindGroupDescriptor{label:None,layout:&pipeline.get_bind_group_layout(0),entries:&[wgpu::BindGroupEntry{binding:0,resource:input.as_entire_binding()},wgpu::BindGroupEntry{binding:1,resource:output.as_entire_binding()}]});
 let mut encoder=device.create_command_encoder(&Default::default());
 {let mut pass=encoder.begin_compute_pass(&Default::default());pass.set_pipeline(&pipeline);pass.set_bind_group(0,&bindings,&[]);pass.dispatch_workgroups(((count*4+63)/64) as u32,1,1);}
 encoder.copy_buffer_to_buffer(&output,0,&readback,0,size);queue.submit([encoder.finish()]);
 let (tx,rx)=std::sync::mpsc::channel();readback.slice(..).map_async(wgpu::MapMode::Read,move|r|tx.send(r).unwrap());device.poll(wgpu::Maintain::Wait);rx.recv().unwrap().unwrap();
 let data=readback.slice(..).get_mapped_range();let floats:&[f32]=bytemuck::cast_slice(&data);
 assert!(floats.iter().all(|v|v.is_finite()),"Oracle nonfinite result");
 let result=serde_json::json!({"schema":1,"adapter":format!("{:?}",info),"samples":samples,"linear_rgba":floats,"layout":"matrix1limited,matrix1full,matrix2limited,matrix2full; input order"});
 std::fs::write("golden.json",serde_json::to_vec_pretty(&result).unwrap()).unwrap();
 println!("PINNED_YUV_WGSL_PASS standards=4 samples={} floats={}",count,floats.len());
}
