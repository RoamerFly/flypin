using FlyPin.Core;
using FlyPin.Updates;

internal static class PackageChecks
{
    internal static void Run()
    {
        var temp = Directory.CreateTempSubdirectory("FlyPin-core-");
        try
        {
            // The test executable itself references FlyPin.Core just like the editor.
            var editor = Path.Combine(temp.FullName, "FlyPin.Save.dll");
            var core = Path.Combine(temp.FullName, "FlyPin.Core.dll");
            File.Copy(typeof(PackageChecks).Assembly.Location, editor);
            void Reject()
            {
                try { PortableRuntime.CheckCore(editor); }
                catch (InvalidDataException) { return; }
                throw new IOException("A missing or mismatched core was accepted");
            }
            Reject();
            File.Copy(editor, core);
            Reject();
            File.Copy(typeof(PixelBox).Assembly.Location, core, true);
            PortableRuntime.CheckCore(editor);
            // A standalone assembly without a core reference does not require a sibling.
            PortableRuntime.CheckCore(core);
        }
        finally { temp.Delete(true); }
    }
}
