namespace RerunXR.Presentation {
 public sealed class ExampleIntroduction {
  public readonly string Title,Description,Transition,HeroResource;
  ExampleIntroduction(string title,string description,string transition,string illustration=null){Title=title;Description=description;Transition=transition;HeroResource=illustration==null?null:"RerunXR/Brand/"+illustration+"Illustration";}
  public static ExampleIntroduction For(string title){
   string key=(title??"").ToLowerInvariant();
   if(key.Contains("go2"))return new ExampleIntroduction("This is a Unitree Go2 quadruped robot.","It navigates an apartment using camera images, laser distance measurements and maps.","This is what it sees …");
   if(key.Contains("arkit"))return new ExampleIntroduction("An indoor space captured with ARKit.","Colour images and depth measurements reconstruct surfaces and locate furniture in three dimensions.","This is what the camera captured …","arkit-scenes");
   if(key.Contains("mri")||key.Contains("dicom"))return new ExampleIntroduction("Explore a magnetic resonance scan.","MRI uses magnetic fields and radio waves to image the inside of the body. Explore this volume one layer at a time.","Let’s explore it layer by layer …","dicom-mri");
   if(key.Contains("urdf"))return new ExampleIntroduction("Meet the SO-ARM100 robot arm.","URDF describes its connected links and joints. Recorded joint angles bring the robot model to life.","This is how it moves …","urdf");
   return new ExampleIntroduction(title??"Your recording","Explore the recorded data in three dimensions.","Let’s explore the recording …");
  }
 }
}
