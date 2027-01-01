using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.Graphics.Imaging;
using System.Text.Json;

// Render only the requested page. Never load the PDF or the entire set as managed byte arrays.
try
{
    var pdf = await PdfDocument.LoadFromFileAsync(await StorageFile.GetFileFromPathAsync(args[0]));
    using var page = pdf.GetPage(uint.Parse(args[1])-1);
    using var stream = new InMemoryRandomAccessStream();
    var scale = 1800d / Math.Max(page.Size.Width,page.Size.Height);
    uint w = (uint)Math.Clamp(Math.Round(page.Size.Width*scale),1,1800);
    uint h = (uint)Math.Clamp(Math.Round(page.Size.Height*scale),1,1800);
    await page.RenderToStreamAsync(stream,new PdfPageRenderOptions{
        DestinationWidth=w,DestinationHeight=h,BitmapEncoderId=BitmapEncoder.PngEncoderId });
    stream.Seek(0);
    var decoder=await BitmapDecoder.CreateAsync(stream);
    var pixels=(await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Ignore,new BitmapTransform(),
        ExifOrientationMode.IgnoreExifOrientation,ColorManagementMode.DoNotColorManage)).DetachPixelData();
    int dark=0,edge=0,mask=0;
    int[] margins=[(int)w,(int)h,(int)w,(int)h];
    int[] tiles=new int[12*12];
    for(int i=0;i<pixels.Length;i+=4)
    {
        if(Math.Min(pixels[i],Math.Min(pixels[i+1],pixels[i+2]))>=225) continue;
        dark++;
        int x=(i/4)%(int)w,y=(i/4)/(int)w;
        margins[0]=Math.Min(margins[0],x);
        margins[1]=Math.Min(margins[1],y);
        margins[2]=Math.Min(margins[2],(int)w-1-x);
        margins[3]=Math.Min(margins[3],(int)h-1-y);
        tiles[12*(y*12/(int)h)+x*12/(int)w]++;
        int sides=(x<2?1:0)|(y<2?2:0)|(x>=w-2?4:0)|(y>=h-2?8:0);
        if(sides!=0){edge++;mask|=sides;}
    }
    stream.Seek(0);
    using(var file=new FileStream(args[2],FileMode.CreateNew,FileAccess.Write))
        await stream.AsStreamForRead().CopyToAsync(file);
    Console.WriteLine(JsonSerializer.Serialize(new {pages=pdf.PageCount,width=w,height=h,ink_fraction=(double)dark/(w*h),
        ink_margins_mm_ltrb=dark==0?null:margins.Select((n,i)=>Math.Round(n*(i%2==0?page.Size.Width/w:page.Size.Height/h)*25.4/96,2)).ToArray(),edge_pixels=edge,edge_mask=mask,ink_tiles_12x12=tiles,possible_blank=dark<30,possible_clipping=edge>10}));
    return 0;
}
catch(Exception e){ Console.Error.WriteLine(e.Message); return 1; }
