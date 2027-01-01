using System;
using System.Threading.Tasks;
using System.Windows.Forms;

internal partial class Workbench
{
    bool checkingComponents;

    async void CheckComponents()
    {
        if (checkingComponents) return;
        checkingComponents = true;
        const string title = "检查与修复组件";
        try
        {
            var damaged = await Task.Run(() => ComponentRepair.Inspect());
            if (IsDisposed || Disposing) return;
            if (damaged.Count == 0)
            {
                JadeDialog.Show("录屏和文字识别组件校验通过。", title);
                return;
            }
            if (JadeDialog.Show(this, "以下组件缺失或损坏\n" + String.Join("\n", damaged.Keys) +
                "\n\n从原版便携 ZIP 修复这些文件？设置和历史记录将保留。", title,
                MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            using (var picker = new OpenFileDialog { Title = "选择安装时对应的 FlyPin 便携包", Filter = "FlyPin 便携包|*.zip" })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                string zip = picker.FileName;
                await Task.Run(() => ComponentRepair.Restore(zip));
            }
            if (!IsDisposed) JadeDialog.Show("组件已修复并通过校验。", title);
        }
        catch (Exception ex)
        {
            if (!IsDisposed) JadeDialog.Show(ex.Message, title);
        }
        finally { checkingComponents = false; }
    }
}
