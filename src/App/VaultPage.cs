using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MingCleanUp.Services;
using static MingCleanUp.Visuals;

namespace MingCleanUp;

public partial class MainWindow
{
    sealed class VaultLine(Receipt record, Action changed)
    {
        public Receipt Entry { get; } = record;
        public string Name => Path.GetFileName(Entry.Source.Path);
        public string Space => Bytes(Entry.Source.Stamp.Size);
        public string Label => Entry.State switch
        {
            Step.Stored => "已隔离",
            Step.Stopped => "未执行",
            Step.Restored => "已恢复",
            Step.Deleted => "已直接删除",
            Step.Purged => "已永久清除",
            _ => "需要核对"
        };
        public Brush Color => Brush(Entry.NeedsAttention ? Warning : Entry.InVault ? Teal : Sub);
        public bool Marked
        {
            get;
            set
            {
                if (field == value) return;
                field = value;
                changed();
            }
        }
    }

    void VaultPage()
    {
        var service = Vault();
        IReadOnlyList<Receipt> records;
        try { records = service.Records(); }
        catch (Exception ex)
        {
            Synopsis.Text = "无法读取本机操作记录";
            Body.Children.Add(Box(T(ex.Message, 14, Warning, wrap: true), Paper, 14, 24, true));
            return;
        }
        int active = records.Count(r => r.InVault);
        int unresolved = records.Count(r => r.NeedsAttention);
        long total = records.Where(r => r.InVault).Sum(r => r.Source.Stamp.Size);
        Synopsis.Text = $"已隔离 {active:N0} 项    {Bytes(total)}    隔离不释放空间，不会自动清除。";
        if (unresolved > 0) Tools.Children.Add(Button($"核对 {unresolved} 条异常记录", () => _ = Reconcile(true)).Space(right: 10));

        if (records.Count == 0)
        {
            var blank = Stack(Symbol("\uE7B8", 34, Blue), T("隔离区为空", 18, Ink, true).Space(top: 18),
                T("移入这里的文件可以恢复到原位置，也可以另存到同一磁盘。", 13, Sub, wrap: true).Space(top: 8),
                Button("返回空间概览", () => Navigate(ViewId.Home)).Space(top: 24));
            foreach (var element in blank.Children.OfType<FrameworkElement>()) element.HorizontalAlignment = HorizontalAlignment.Center;
            blank.VerticalAlignment = VerticalAlignment.Center;
            Body.Children.Add(Box(blank, Paper, 14, 18, true));
            return;
        }
        bool history = active == 0 && unresolved == 0;
        var layout = Cols(-1.45, 15, -1);
        layout.ColumnDefinitions[2].MinWidth = 305;
        var left = Rows(56, 1, -1, 1, 60);
        var header = Cols(-1, 0);
        var title = header.Put(T("", 15, Ink, true));
        var switcher = header.Put(Button("全部记录", () => { }, "Quiet"), 1);
        left.Put(header.Space(17, 0, 9));
        left.Put(Divider(), 0, 1);
        var list = left.Put(new ListBox
        {
            ItemTemplate = (DataTemplate)FindResource("VaultRow"), ItemContainerStyle = (Style)FindResource("FlatItem"),
            BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        }, 0, 2);
        VirtualizingPanel.SetIsVirtualizing(list, true);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        var detail = Scroll(Stack());
        layout.Put(Box(detail.Space(0, 4, 0, 5), Paper, 14, line: true), 2);
        left.Put(Divider(), 0, 3);
        var bottom = Cols(-1, 0);
        var amount = bottom.Put(T("", 13, Sub, true));
        VaultLine[] items = [];
        Receipt[] Marked() => items.Where(x => x.Marked && x.Entry.InVault).Select(x => x.Entry).ToArray();
        var purge = bottom.Put(Button("复核永久清除", () => _ = Purge(Marked()), "Danger"), 1);
        left.Put(bottom.Space(17, 0, 14), 0, 4);

        void Update()
        {
            var chosen = Marked();
            amount.Text = $"已勾选 {chosen.Length} 项    {Bytes(chosen.Sum(x => x.Source.Stamp.Size))}";
            purge.IsEnabled = chosen.Length > 0;
        }
        void Filter()
        {
            title.Text = history ? "操作记录" : "隔离文件";
            switcher.Content = history ? "仅查看隔离区" : "全部操作记录";
            switcher.IsEnabled = active > 0 || unresolved > 0;
            items = records.Where(r => history || r.NeedsAttention || r.InVault).OrderByDescending(x => x.NeedsAttention)
                .ThenByDescending(x => x.Time).Select(x => new VaultLine(x, Update)).ToArray();
            list.ItemsSource = items;
            list.SelectedIndex = 0;
            Update();
        }

        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is not VaultLine focused) return;
            var record = focused.Entry;
            var panel = Stack().Space(19, 15, 19, 18);
            void Add(UIElement item) => panel.Children.Add(item);
            void Section(string label, string value)
            {
                Add(T(label, 12, Muted).Space(top: 14));
                Add(T(value, 12.5, Sub, wrap: true).Space(top: 5));
            }
            Add(T(focused.Label, 13, record.NeedsAttention ? Warning : Teal, true));
            Add(T(focused.Name, 16, Ink, true, true).Space(top: 8));
            Add(T($"{focused.Space}    {record.Time.ToLocalTime():yyyy-MM-dd HH:mm}", 12, Sub).Space(top: 6));
            Section("原始位置", record.Source.Path);
            if (record.InVault)
            {
                Add(Button("恢复到原位置", () => _ = Restore(record, false), "Solid", "\uE7A7").Space(top: 17));
                Add(Button("另存恢复", () => _ = Restore(record, true)).Space(top: 9));
            }
            if (!string.IsNullOrWhiteSpace(record.Note))
                Add(T(record.Note, 12.5, Warning, wrap: true).Space(top: 12));
            Add(Divider().Space(top: 15));
            if (record.State == Step.Restored && record.Destination != null)
            {
                Section("恢复位置", record.Destination);
                Add(Button("打开位置", () => Locate(record.Destination), "Quiet"));
            }
            if (record.Keeper != null) Section("保留件", record.Keeper.Path);
            if (record.Inputs.Length > 0) Section("重建输入", string.Join("\n", record.Inputs.Select(x => x.Path)));
            if ((record.InVault || record.NeedsAttention) && record.VaultDirectoryId.Length != 0)
            {
                try { Section("隔离位置", service.ArchivePath(record)); }
                catch (IOException ex) { Section("隔离记录异常", ex.Message); }
            }
            Section("判定依据", record.Label);
            Section("批次", record.Batch);
            detail.Content = panel;
            detail.ScrollToTop();
        };
        switcher.Click += (_, _) => { history = !history; Filter(); };
        layout.Put(Box(left, Paper, 14, line: true));
        Filter();
        Body.Children.Add(layout);
    }
}
