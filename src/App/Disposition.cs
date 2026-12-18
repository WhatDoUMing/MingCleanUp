using static MingCleanUp.Visuals;
using MingCleanUp.Services;

namespace MingCleanUp;

public partial class MainWindow
{
    async Task ReviewSelected()
    {
        if (op != null || report == null || selected.Count == 0) return;
        var picks = selected.Values.ToArray();
        var source = Begin("正在复核", "核验文件内容与保留件");
        try
        {
            var plan = await Task.Run(() => ReviewPlan.Build(report, picks,
                settings.Exclusions(store).Concat(settings.Published), source.Token));
            OpenPanel("只读清单预览", Scroll(T(string.Join("\n", plan.Items.Select(x => x.Source.Path)), wrap: true)));
        }
        catch (OperationCanceledException) { Notice("复核已取消"); }
        catch (Exception ex) { Error(ex); }
        finally { Finish(page); }
    }

    void VaultPage() => Body.Children.Add(T("隔离区为空"));
}
