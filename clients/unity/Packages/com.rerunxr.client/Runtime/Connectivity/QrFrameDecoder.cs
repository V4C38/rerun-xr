#nullable enable
using System;
using System.Collections.Generic;
using ZXing;
using ZXing.Common;
using ZXing.QrCode;
namespace RerunXR.Client.Connectivity
{
    /// <summary>Local QR-only decode, at most640x640/307200 luma pixels. Caller owns cadence.</summary>
    public sealed class QrFrameDecoder
    {
        public const int MaximumPixels=1024*1024;
        readonly BarcodeReaderGeneric reader=new BarcodeReaderGeneric {AutoRotate=false,Options=new DecodingOptions{PossibleFormats=new List<BarcodeFormat>{BarcodeFormat.QR_CODE},TryInverted=true,TryHarder=true}};
        public ConnectionCredentials? Decode(byte[] luma,int width,int height)
        {
            if(width<16||height<16||width>1024||height>1024||(long)width*height>MaximumPixels||luma==null||luma.Length!=(long)width*height)throw new ArgumentException("Camera decode frame exceeds bounds");
            var result=reader.Decode(luma,width,height,RGBLuminanceSource.BitmapFormat.Gray8);
            if(result?.Text==null)return null;
            try{return ConnectionCredentials.Parse(result.Text);}catch(ArgumentException){return null;}
        }
    }
}
