using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

// Manual acceptance harness. Start on the Explorer list, scroll using a real
// wheel, then invoke the actual copy action once the expected span is covered.
static class DirectoryScroll
{
    [STAThread] static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        var area = new Rectangle(int.Parse(args[0]), int.Parse(args[1]), 798, 800);
        var anchor = Anchor.Create(area, new IntPtr(long.Parse(args[2])));
        if (anchor.Handle == 0 || anchor.ClassName != "CabinetWClass") throw new Exception("Expected Explorer");
        using (var app = (Form)Activator.CreateInstance(typeof(Review).Assembly.GetType("Workbench"), true))
        {
            var handle = app.Handle;
            var run = app.GetType().GetMethod("ScrollWindow", BindingFlags.NonPublic | BindingFlags.Instance);
            app.BeginInvoke((Action)(async () => {
                try
                {
                    for (int pass = 0; pass < 2; pass++)
                    {
                        var job = (Task<Bitmap>)run.Invoke(app, new object[]{anchor,area,false,null});
                        var bar = Application.OpenForms.Cast<Form>().Single(f=>f.Controls.Find("copyLong",true).Length>0);
                        var dim = bar.Controls.Find("dimensions",true).Single();
                        var status = bar.Controls.Find("progress",true).Single();
                        string last = "";
                        int stable = 0;
                        for (int i=0;i<300 && !job.IsCompleted;i++)
                        {
                            await Task.Delay(150);
                            if (job.IsCompleted) break;
                            string line = dim.Text + " " + status.Text;
                            if (line != last) { Console.WriteLine(line); last=line; stable=0; }
                            else stable++;
                            bool ready = int.Parse(dim.Text.Split('×')[1]) >= 1270 && stable>=10;
                            if (pass==1 && stable>=6 || ready || i==299)
                            {
                                ((Button)bar.Controls.Find(pass==0 ? "copyLong" : "closeLong",true).Single()).PerformClick();
                                break;
                            }
                        }
                        if (await Task.WhenAny(job,Task.Delay(5000)) != job) throw new TimeoutException();
                        using (await job) {}
                        if(pass==0)
                        {
                            using(var image=Clipboard.GetImage()) image.Save("clipboard.png",ImageFormat.Png);
                            Console.WriteLine("Copied. Reopening.");
                        }
                        else Console.WriteLine("Closed.");
                    }
                }
                catch(Exception ex){Console.WriteLine(ex);Environment.ExitCode=1;}
                finally { Application.ExitThread(); }
            }));
            Application.Run();
        }
    }
}
