using System.IO;
using System.Windows;
using System.Windows.Controls;
using MingCleanUp.Core;
using static MingCleanUp.Visuals;

namespace MingCleanUp;

public partial class MainWindow
{
    const string ProjectPrefix = "project:";
    enum ProjectTab { All, Iterations, Directories, LargeFiles }
    ProjectTab projectTab;
    Button? projectSize;
    Dictionary<string, Finding[]> projects = new(StringComparer.OrdinalIgnoreCase);

    static bool MatchesTab(Finding file, ProjectTab tab) => tab switch
    {
        ProjectTab.Iterations => file.Category == Category.Iteration,
        ProjectTab.Directories => file.IsDirectory,
        ProjectTab.LargeFiles => file.Category == Category.Large && !file.IsDirectory,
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

    void OpenProject(string path, ProjectTab tab)
    {
        query = "";
        selectedGroup = ProjectPrefix + path;
        projectTab = tab;
        sizeFilter = 0;
        sortMode = 0;
        focusPath = null;
        Navigate(ViewId.Projects, false);
    }

    Grid ProjectTabs()
    {
        var line = Cols(-1, 0);
        var items = results.Where(InScope).ToArray();
        var tabs = line.Put(H());
        void Add(ProjectTab tab, string title)
        {
            bool active = projectTab == tab;
            int count = items.Count(f => MatchesTab(f, tab));
            var button = Button(title, () =>
            {
                if (projectTab == tab) return;
                projectTab = tab;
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
        Add(ProjectTab.All, "全部");
        Add(ProjectTab.Iterations, "迭代文件");
        Add(ProjectTab.Directories, "工程目录");
        Add(ProjectTab.LargeFiles, "大文件");
        projectSize = line.Put(Button(SizeLabel(sizeFilter), SizePicker, "Quiet", "\uE71C"), 1);
        projectSize.Foreground = Brush(Sub);
        return line.Space(0, 0, 0, 12);
    }
}
