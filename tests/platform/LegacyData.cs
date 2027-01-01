using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Linq;

// Compile beside each tested EXE so Portable.Data resolves as it would at launch.
internal static class LegacyData
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException(message);
    }

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            var assembly = typeof(Preferences).Assembly;
            var data = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "env", "data");
            string settings = Path.Combine(data, "settings.xml");
            var prefs = Preferences.Read(settings);
            Check(prefs.Delay == 5 && prefs.PinOpacity == 80 && prefs.QuickFolder == "env/data/输出 测试", "settings");
            bool write = args.Length == 1 && args[0] == "write";
            if (write) prefs.Write(settings);
            var file = Directory.GetFiles(Path.Combine(data, "history"), "*.flypin").Single();
            using (var review = Review.Load(file))
            {
                Check(review.Info.Note == "截图测试 2048" && review.Changes.Count > 0, "note/diff");
                Check(review.Before.Size == new Size(640, 320) && review.After.Size == review.Before.Size, "size");
                int changed = 0;
                for (int y = 0; y < 320; y++)
                    for (int x = 0; x < 640; x++)
                    {
                        bool different = review.Before.GetPixel(x,y) != review.After.GetPixel(x,y);
                        Check(different == (x >= 320 && x < 352 && y >= 160 && y < 192), "difference bounds");
                        if (different) changed++;
                    }
                Check(changed == 1024, "difference count");
                if (write) review.Save(file);
            }
            var flags = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;
            var regions = (Rectangle[])assembly.GetType("RegionHistory",true).GetMethod("Read",flags)
                .Invoke(null, new object[] {10});
            Check(regions.Length == 2 && regions[0] == new Rectangle(-640,0,640,320) &&
                  regions[1] == new Rectangle(0,0,320,160), "region order");
            var recent = (ImageSaveHistory)typeof(ImageSaveHistory).GetMethod("Load",flags).Invoke(null,null);
            Check(recent.LastFormat == ".jpg" && recent.LastFolder == "env/data/输出 测试" &&
                  recent.Favorites.Single() == "env/data/收藏", "saved path");
            Console.WriteLine("PASS {0} {1} settings, save paths, regions and history (1024 changed pixels)",
                              assembly.GetName().Version, write ? "write" : "read");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }
}
