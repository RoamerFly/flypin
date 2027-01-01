using FlyPin.Core;

internal static class LanguageChecks
{
    internal static void Run()
    {
        if (!LanguageTasks.Prompt(LanguageTask.Translate, "英语").Contains("英语") ||
            !LanguageTasks.Prompt(LanguageTask.Overlay, "日语").Contains("1000") ||
            !LanguageTasks.Prompt(LanguageTask.Formula, "").Contains("LaTeX") ||
            !LanguageTasks.Prompt(LanguageTask.Layout, "").Contains("Markdown"))
            throw new InvalidOperationException("Language task prompt mismatch");
        const string item = """{"x":999,"y":999,"width":1,"height":1,"text":" 译文 "}""";
        var boxes = LanguageTasks.ParseOverlay("```json\r\n[" + item + "]\r\n```", 37, 19);
        if (boxes.Length != 1 || boxes[0] != (new PixelBox(36, 18, 1, 1), "译文") ||
            LanguageTasks.ParseOverlay("[]", 1, 1).Length != 0)
            throw new InvalidOperationException("Overlay edge rounding or text mismatch");

        static void Reject(string json)
        {
            try { LanguageTasks.ParseOverlay(json, 640, 480); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Invalid overlay accepted");
        }
        Reject("说明 []");
        Reject("```json\n[]");
        Reject("[" + string.Join(",", Enumerable.Repeat(item, 129)) + "]");
        Reject("[" + item + ",{}]");
        foreach (var bad in new[] { item.Replace("999", "-1"), item.Replace("999", "1000"),
            item.Replace("999", "0.5"), item.Replace("\"width\":1", "\"width\":0"),
            item.Replace("\"y\"", "\"x\""), item.Replace("译文", ""), item.Replace("译文", "\\n"),
            item.Replace("译文", new string('a', 241)) })
            Reject("[" + bad + "]");
    }
}
