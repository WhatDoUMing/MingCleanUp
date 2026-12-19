using System.IO;
using System.Windows;
using System.Windows.Controls;
using MingCleanUp.Core;
using static MingCleanUp.Visuals;

namespace MingCleanUp;

public partial class MainWindow
{
    const string ProjectPrefix = "project:";
    enum ResultTab { All, Iterations, Directories, LargeFiles, Apps, Games, Primary, Optional, Retained }
    ResultTab resultTab;
    Button? tabSize;
    Dictionary<string, Finding[]> projects = new(StringComparer.OrdinalIgnoreCase);

    bool MatchesTab(Finding file, ResultTab tab) => tab switch
    {
        ResultTab.Primary or ResultTab.Optional or ResultTab.Retained => suggestions.GetValueOrDefault(file) == tab,
        ResultTab.Apps => !file.IsGame,
        ResultTab.Games => file.IsGame,
        ResultTab.Iterations => file.Category == Category.Iteration,
        ResultTab.Directories => file.IsDirectory,
        ResultTab.LargeFiles => file.Category == Category.Large && !file.IsDirectory,
        _ => true
    };

    void IndexProjects()
    {
        projects = results.GroupBy(f => f.Project, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);
    }

    bool HasProjectFilter() => page == ViewId.Projects && selectedGroup.StartsWith(ProjectPrefix, StringComparison.Ordinal)
        && projects.ContainsKey(selectedGroup[ProjectPrefix.Length..]);

    bool InScope(Finding file)
    {
        if (selectedGroup.Length == 0) return true;
        if (page == ViewId.Projects && selectedGroup.StartsWith(ProjectPrefix, StringComparison.Ordinal))
            return selectedGroup.AsSpan(ProjectPrefix.Length).Equals(file.Project, StringComparison.OrdinalIgnoreCase);
        return file.Group == selectedGroup;
    }

    string AllProjectsLabel()
    {
        int count = projects.Keys.Count(path => path.Length != 0);
        return count == 0 ? "未归属工程的大文件" : $"全部工程    {count:N0}";
    }

    static string ProjectTitle(string path)
    {
        if (path.Length == 0) return "未归属工程的大文件";
        var leaf = Path.GetFileName(path);
        return leaf.Length > 0 ? leaf : path;
    }

    internal static long ProjectBytes(IReadOnlyCollection<Finding> files)
    {
        var dirs = files.Where(f => f.IsDirectory).Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        long bytes = 0;
        foreach (var file in files)
        {
            if (!file.IsDirectory && file.FileId.Length > 0 && !ids.Add(file.FileId)) continue;
            var parent = dirs.Count == 0 ? null : Path.GetDirectoryName(file.Path);
            while (parent != null && !dirs.Contains(parent)) parent = Path.GetDirectoryName(parent);
            if (parent == null) bytes += file.Size;
        }
        return bytes;
    }

    void ProjectOptions(Action<string, string, string?> add)
    {
        foreach (var (path, members) in projects.OrderByDescending(p => ProjectBytes(p.Value)))
        {
            add(ProjectPrefix + path, $"{ProjectTitle(path)}    {members.Length:N0} 项", path);
            var series = members.Where(f => f.Group.Length > 0).Select(f => f.Group).Distinct().ToArray();
            if (series.Length > 1)
                foreach (var key in series.Order(ByVersion)) add(key, "      " + GroupName(key), groups[key][0].Path);
        }
    }

    void OpenProject(string path, ResultTab tab)
    {
        query = "";
        selectedGroup = ProjectPrefix + path;
        resultTab = tab;
        sizeFilter = 0;
        sortMode = 0;
        focusPath = null;
        Navigate(ViewId.Projects, false);
    }

    Grid ResultTabs()
    {
        var line = Cols(-1, 0);
        var items = results.Where(InScope).ToArray();
        var tabs = line.Put(H());
        void Add(ResultTab tab, string title)
        {
            bool active = resultTab == tab;
            int count = items.Count(f => MatchesTab(f, tab));
            var button = Button(title, () =>
            {
                if (resultTab == tab) return;
                resultTab = tab;
                sourceFilter = "";
                focusPath = null;
                Navigate(page, false);
            }, "Quiet");
            button.Padding = new Thickness(7, 6, 7, 8);
            button.IsEnabled = count != 0;
            button.Content = H(T(title, 13.5, active ? Blue : Sub, active), Num($"{count:N0}", 12, active ? Blue : Muted, false).Space(7));
            tabs.Children.Add(new Border
            {
                Child = button, BorderBrush = Brush(active ? Blue : "#00000000"),
                BorderThickness = new Thickness(0, 0, 0, 2), Margin = new Thickness(0, 0, 10, 0)
            });
        }
        if (page == ViewId.Suggestions)
        {
            Add(ResultTab.Primary, "推荐清理");
            Add(ResultTab.Optional, "需要你决定");
            Add(ResultTab.Retained, "建议保留");
        }
        else if (page == ViewId.Software)
        {
            Add(ResultTab.All, "全部");
            Add(ResultTab.Apps, "应用");
            Add(ResultTab.Games, "游戏");
        }
        else
        {
            Add(ResultTab.All, "全部");
            Add(ResultTab.Iterations, "迭代文件");
            Add(ResultTab.Directories, "工程目录");
            Add(ResultTab.LargeFiles, "大文件");
        }
        tabSize = line.Put(Button(SizeLabel(sizeFilter), SizePicker, "Quiet", "\uE71C"), 1);
        tabSize.Foreground = Brush(Sub);
        return line.Space(0, 0, 0, 12);
    }
}
