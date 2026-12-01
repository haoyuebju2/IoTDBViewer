using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

internal static class PaneWidth {
    public static void Enable(Grid layout,double minLeft,double minRight,string hint){
        layout.ColumnDefinitions[0].MinWidth=minLeft;
        layout.ColumnDefinitions[1].MinWidth=minRight;
        var divider=new GridSplitter {
            Width=6, HorizontalAlignment=HorizontalAlignment.Right,
            VerticalAlignment=VerticalAlignment.Stretch, ResizeDirection=GridResizeDirection.Columns,
            ResizeBehavior=GridResizeBehavior.CurrentAndNext, ShowsPreview=false,
            Cursor=Cursors.SizeWE, Background=new SolidColorBrush(Color.FromRgb(224,230,233)),
            KeyboardIncrement=10, ToolTip=hint
        };
        Panel.SetZIndex(divider,1);
        layout.Children.Add(divider);
    }
}
