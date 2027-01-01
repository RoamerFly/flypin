using FlyPin.Core;

internal static class TransferChecks
{
    internal static void Run()
    {
        var temp = Directory.CreateTempSubdirectory("FlyPin 迁移 ");
        try
        {
            var data = Directory.CreateDirectory(Path.Combine(temp.FullName, "current")).FullName;
            var old = Directory.CreateDirectory(Path.Combine(temp.FullName, "legacy")).FullName;
            var transfer = new ProfileTransfer(data);
            string theme = Path.Combine(data,"theme.txt");
            string source = Path.Combine(old, "capture-regions.txt");
            File.WriteAllText(source, "-25,50,12,30\n");
            File.WriteAllText(theme, "Light");
            string item = "history/sample.flypin";
            string pin = "pin-prototype/" + Guid.NewGuid().ToString("N");
            string Build()
            {
                using var draft = transfer.Begin();
                File.WriteAllText(Path.Combine(draft.Staging, "theme.txt"), "Dark");
                new RegionHistoryStore(data).MergeInto(old, draft.Staging);
                Directory.CreateDirectory(Path.Combine(draft.Staging,"history"));
                Directory.CreateDirectory(Path.Combine(draft.Staging,"pin-prototype"));
                foreach (var name in new[]{ item, pin+".json", pin+".png" })
                    File.WriteAllText(Path.Combine(draft.Staging, name), "synthetic");
                draft.Inspect(default);
                if (draft.Count > 0) draft.Queue();
                return draft.Staging;
            }
            void Check(bool ok, string message)
            {
                if (!ok) throw new IOException(message);
            }
            Check(transfer.Activate() == null, "Unexpected transaction on fresh install");
            var cancelled = Build();
            transfer.CancelPending();
            Check(!Directory.Exists(cancelled) && !transfer.Pending && File.ReadAllText(theme) == "Light", "Cancel");

            var stale = Build();
            File.WriteAllText(Path.Combine(stale,"theme.txt"), "Changed");
            bool rejected = false;
            try { transfer.Activate(); } catch (IOException) { rejected = true; }
            Check(rejected && File.ReadAllText(theme) == "Light", "Modified staging file accepted");
            transfer.CancelPending();

            string stage = Build();
            // Recreate a process stop between the old and new file moves.
            var prior = Directory.CreateDirectory(Path.Combine(stage, "..", "old"));
            File.Move(Path.Combine(transfer.BackupDirectory, "pending"), Path.Combine(transfer.BackupDirectory, "applying"));
            File.Move(theme, Path.Combine(prior.FullName,"theme.txt"));
            transfer.Activate();
            Check(File.ReadAllText(theme) == "Light" && !transfer.RecoveryRequired, "Interrupted move not restored");

            Build();
            Check(transfer.Pending && !File.Exists(Path.Combine(data,item)), "Early publication");
            transfer.Activate();
            Check(transfer.CanUndo && File.ReadAllText(theme) == "Dark" && File.Exists(Path.Combine(data,item)) &&
                new RegionHistoryStore(data).Read(100).Single().Rect.X == -25, "Profile activation");
            Build();
            Check(!transfer.Pending, "Identical profile duplicated");
            File.WriteAllText(Path.Combine(data,pin+".ink"), "edited");
            transfer.UndoOnRestart();
            transfer.Activate();
            Check(File.ReadAllText(theme) == "Light" && !File.Exists(Path.Combine(data,item)) &&
                File.Exists(Path.Combine(data,pin+".png")) && File.Exists(Path.Combine(data,pin+".json")) &&
                File.ReadAllText(source) == "-25,50,12,30\n", "Undo lost edited pin or changed source");

            using var unsafeDraft = transfer.Begin();
            File.WriteAllText(Path.Combine(unsafeDraft.Staging,"settings.xml"), "not transferable");
            try { unsafeDraft.Inspect(default); }
            catch (InvalidDataException) { return; }
            throw new IOException("Unexpected data could replace a live profile");
        }
        finally { temp.Delete(true); }
    }
}
