using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

internal partial class Workbench
{
    Selector activeSelector;
    bool capturing;

    sealed class CaptureSelection
    {
        internal Review Review;
        internal Rectangle Bounds;
        internal CaptureAction Action;
        internal bool FromHistory, EditedHistory;

        internal static CaptureSelection Read(Selector selector)
        {
            var review=selector.CaptureReview();
            review.PendingArchive=true;
            if(!selector.Browsing)
            {
                review.Info.Anchor=selector.NestedLayer || selector.Masked ? null :
                    global::Anchor.Create(selector.Result,selector.Target);
                review.Info.Captured=DateTime.Now;
            }
            return new CaptureSelection {
                Review=review, Bounds=selector.Result, Action=selector.ActionTaken,
                FromHistory=selector.Browsing, EditedHistory=selector.Browsing && selector.HistoryEdited
            };
        }
    }

    Selector CreateSelector(Rectangle desktop, Anchor preset, bool immediate, CaptureAction primary, Selector parent)
    {
        var cursor=CursorStamp.Current();
        var frame=parent==null ? Desktop.Grab(desktop) : parent.SnapshotLayer();
        Selector selector=null;
        try
        {
            selector=new Selector(frame,desktop,preset,immediate,primary,cursor) { NestedLayer=parent!=null };
            selector.OwnCaptureFrame();
            selector.TextButtons=prefs.CaptureTextButtons;
            selector.LayoutSetting=prefs.CaptureToolbarLayout;
            selector.InkPreferences=prefs;
            selector.RegionLimit=prefs.RegionHistoryLimit;
            if(preset==null && (parent==null ? prefs.CaptureCursor : prefs.NestedCaptureCursor)) selector.ShowCapturedCursor(true);
            selector.PreviewText=source=>{
                if(WantsArchive(ArchiveEvent.Ocr))
                    using(var snapshot=new Review { Before=(Bitmap)source.Clone(),PendingArchive=true })
                        Archive(snapshot,ArchiveEvent.Ocr,source);
                ShowRecognition(source,false,false,selector,()=>{
                    var updated=prefs.Copy();
                    updated.OcrDirectCopy=true;
                    updated.Write(Preferences.FilePath);
                    prefs=updated;
                    selector.InkPreferences=updated;
                });
            };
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
            return selector;
        }
        catch
        {
            if(selector!=null) selector.Dispose();
            else frame.Dispose();
            throw;
        }
    }

    CaptureSelection SelectCapture(Rectangle desktop, Anchor preset, bool immediate, CaptureAction primary)
    {
        using(var root=CreateSelector(desktop,preset,immediate,primary,null))
        {
            var layers=new Stack<Selector>();
            layers.Push(root);
            CaptureSelection result=null;
            FormClosedEventHandler leaveLayer=(s,e)=>{
                var child=(Selector)s;
                if(child!=activeSelector) return;
                layers.Pop();
                activeSelector=layers.Peek();
                activeSelector.Enabled=true;
                activeSelector.Activate();
                if(child.DialogResult!=DialogResult.OK) return;
                try
                {
                    result=CaptureSelection.Read(child);
                    root.DialogResult=DialogResult.OK;
                }
                catch(Exception ex) { JadeDialog.Show(activeSelector,ex.Message,"再次截图"); }
            };
            Action push=null;
            push=()=>{
                var parent=activeSelector;
                Selector child=null;
                try
                {
                    child=CreateSelector(desktop,null,false,primary,parent);
                    BindCaptureLayer(child,push);
                    child.FormClosed+=leaveLayer;
                    layers.Push(child);
                    activeSelector=child;
                    parent.FinishLayerDrag();
                    parent.Enabled=false;
                    child.Show(parent);
                    child.Activate();
                }
                catch(Exception ex)
                {
                    if(child!=null)
                    {
                        child.FormClosed-=leaveLayer;
                        if(layers.Peek()==child) layers.Pop();
                        child.Dispose();
                    }
                    activeSelector=parent;
                    parent.Enabled=true;
                    parent.Activate();
                    JadeDialog.Show(parent,ex.Message,"再次截图");
                }
            };
            if(!immediate && preset==null) BindCaptureLayer(root,push);
            activeSelector=root;
            try
            {
                if(root.ShowDialog()!=DialogResult.OK) return null;
                return result ?? CaptureSelection.Read(root);
            }
            finally
            {
                activeSelector=null;
                while(layers.Count>1)
                {
                    var child=layers.Pop();
                    child.FormClosed-=leaveLayer;
                    child.Dispose();
                }
            }
        }
    }

    void BindCaptureLayer(Selector selector,Action push)
    {
        selector.CaptureKeyLabel=prefs.CaptureKey;
        if(!commands.ContainsKey(1)) selector.LocalCaptureKey=Preferences.KeyValue(prefs.CaptureKey);
        selector.CaptureAgain=push;
    }
}

internal partial class Selector
{
    internal Keys LocalCaptureKey;
    internal string CaptureKeyLabel;
    internal Action CaptureAgain;
    internal Action<Bitmap> PreviewText;
    internal bool NestedLayer;

    internal void RequestCaptureLayer()
    {
        if(CaptureAgain!=null && !IsDisposed && Visible && !liveView) CaptureAgain();
    }

    void FinishSelection(DialogResult result)
    {
        DialogResult=result;
        if(NestedLayer) Close();
    }

    internal void OwnCaptureFrame() { ownsCleanFrame=true; }

    internal void FinishLayerDrag()
    {
        if(dragging || grip!=Grip.None)
            OnMouseUp(new MouseEventArgs(MouseButtons.Left,1,current.X,current.Y,0));
    }

    internal Bitmap SnapshotLayer()
    {
        DwmFlush();
        return Desktop.Grab(desktop);
    }
}
