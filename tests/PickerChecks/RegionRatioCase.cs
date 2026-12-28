using Avalonia;
using Avalonia.Input;
using static FlyPin.Desktop.ClassicDesktopCheck;

namespace FlyPin.Desktop;

internal sealed partial class RegionPicker
{
    internal static Task CheckClassicRatios()
    {
        var frame = new PixelSize(320,240);
        void Grip(string name,PixelRect before,int dx,int dy,int horizontal,int vertical,PixelRect expected)
        {
            var actual = CapturePlan.Drag(before,frame,dx,dy,horizontal,vertical,before.Size);
            Check(actual==expected,$"F01-08 {name} {actual}, expected {expected}");
        }
        void KeyEdge(string name,PixelRect before,Key key,KeyModifiers modifiers,PixelRect expected)
        {
            var changed = Adjust(before,frame,key,modifiers);
            var actual = CapturePlan.Resize(before,changed,frame,key,before.Size);
            Check(actual==expected,$"F01-09 {name} {actual}, expected {expected}");
        }

        // 1.0.1 SelectionToolbar.WithAspectRatio, including its integer center and rounding order.
        Grip("11:4 left edge minimum width",new(40,50,55,20),99,0,-1,0,new(89,59,6,2));
        Grip("13:5 corner minimum preserves bottom left",new(70,50,26,10),-99,99,1,-1,new(70,58,6,2));
        Grip("1:4 tall corner rounds width before height",new(120,80,20,80),-1,-11,-1,-1,new(117,68,23,92));
        Grip("5:3 no room at top for centered resize",new(10,0,5,3),-1,0,1,0,new(10,0,5,3));
        KeyEdge("1:4 one vertical pixel rounds to same width",new(120,80,20,80),Key.Up,KeyModifiers.Control,
            new(120,80,20,80));
        KeyEdge("13:5 vertical extension clips against left boundary",new(1,70,130,50),Key.Down,KeyModifiers.Control,
            new(0,70,132,51));
        return Task.CompletedTask;
    }
}
