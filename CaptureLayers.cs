using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal partial class Workbench
{
    const int MaxCaptureLayers=4;
    Selector activeSelector;

    sealed class CaptureSelection
    {
        internal Review Review;
        internal Rectangle Bounds;
        internal CaptureAction Action;
        internal bool FromHistory, EditedHistory;
    }

    CaptureSelection SelectCapture(Rectangle desktop, Anchor preset, bool immediate, CaptureAction primary,
                                   Selector owner, int layer)
    {
        using(var frame=owner==null ? Desktop.Grab(desktop) : owner.SnapshotLayer())
        using(var selector=new Selector(frame,desktop,preset,immediate,primary))
        {
            selector.NestedLayer=owner!=null;
            selector.TextButtons=prefs.CaptureTextButtons;
            selector.LayoutSetting=prefs.CaptureToolbarLayout;
            selector.InkPreferences=prefs;
            selector.RegionLimit=prefs.RegionHistoryLimit;
            if(prefs.CaptureCursor && preset==null) selector.ShowCapturedCursor(true);
            selector.ToolbarLayoutChanged+=layout=>{
                var updated=prefs.Copy();
                updated.CaptureToolbarLayout=layout;
                updated.Write(Preferences.FilePath);
                prefs=updated;
            };
            selector.ToolbarModeChanged+=labels=>{
                var updated=prefs.Copy();
                updated.CaptureTextButtons=labels;
                updated.Write(Preferences.FilePath);
                prefs=updated;
            };

            CaptureSelection nested=null;
            if(!immediate && preset==null && layer<MaxCaptureLayers)
            {
                selector.CaptureKeyLabel=prefs.CaptureKey;
                if(!commands.ContainsKey(1)) selector.LocalCaptureKey=Preferences.KeyValue(prefs.CaptureKey);
                selector.CaptureAgain=()=>{
                    try
                    {
                        nested=SelectCapture(desktop,null,false,primary,selector,layer+1);
                        if(nested!=null) selector.DialogResult=DialogResult.OK;
                    }
                    catch(Exception ex) { JadeDialog.Show(selector,ex.Message,"再次截图"); }
                };
            }

            activeSelector=selector;
            try
            {
                var answer=owner==null ? selector.ShowDialog() : selector.ShowDialog(owner);
                if(answer!=DialogResult.OK) return null;
                if(nested!=null) return nested;

                var review=selector.CaptureReview();
                review.PendingArchive=true;
                if(!selector.Browsing)
                {
                    review.Info.Anchor=selector.NestedLayer || selector.Masked ? null : global::Anchor.Create(selector.Result,selector.Target);
                    review.Info.Captured=DateTime.Now;
                }
                return new CaptureSelection {
                    Review=review, Bounds=selector.Result, Action=selector.ActionTaken,
                    FromHistory=selector.Browsing, EditedHistory=selector.Browsing && selector.HistoryEdited
                };
            }
            finally { activeSelector=owner; }
        }
    }
}

internal partial class Selector
{
    internal Keys LocalCaptureKey;
    internal string CaptureKeyLabel;
    internal Action CaptureAgain;
    internal bool NestedLayer;

    internal void RequestCaptureLayer()
    {
        if(CaptureAgain!=null && !IsDisposed && Visible && !liveView) CaptureAgain();
    }

    internal Bitmap SnapshotLayer()
    {
        Refresh();
        DwmFlush();
        return Desktop.Grab(desktop);
    }
}
