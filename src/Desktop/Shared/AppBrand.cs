using System.Drawing;
using System.IO;
using System.Windows.Media.Imaging;

internal static class AppBrand {
    internal static readonly Icon Icon;
    internal static readonly BitmapFrame Mark;
    static AppBrand(){
        using(var source=typeof(AppBrand).Assembly.GetManifestResourceStream("IoTDBViewer.ico")){
            var images=BitmapDecoder.Create(source,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
            Mark=images.Frames[images.Frames.Count-1];
            Mark.Freeze();
            source.Position=0;
            using(var original=new Icon(source))Icon=(Icon)original.Clone();
        }
    }
}
