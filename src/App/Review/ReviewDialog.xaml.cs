using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MingCleanUp.Review;

public sealed partial class ReviewDialog : Window
{
    private static readonly string[] SizeUnits = ["B", "KiB", "MiB", "GiB", "TiB", "PiB", "EiB"];

    private readonly ReviewEntry[] _entries;
    private readonly ReviewPreferenceStore? _preferences;
    private readonly bool _purgeOnly;

    public IReadOnlyList<string> ConfirmedIds { get; private set; } = Array.Empty<string>();

    public bool UseIsolation => !_purgeOnly && IsolateOption.IsChecked == true;

    public bool RememberChoice => !_purgeOnly && RememberOption.IsChecked == true;

    public ReviewDialog(IReadOnlyList<ReviewRow> rows, string preferencesDirectory, bool purgeOnly = false, string? isolationFolder = null)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row is null || string.IsNullOrWhiteSpace(row.Id) || !ids.Add(row.Id))
                throw new ArgumentException("复核清单中的每个条目都需要唯一标识。", nameof(rows));
        }

        _purgeOnly = purgeOnly;
        _preferences = purgeOnly ? null : new ReviewPreferenceStore(preferencesDirectory);
        _entries = rows.Select(row => new ReviewEntry(row)).ToArray();

        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        IsolationDetail.Text = "同卷隔离可恢复，暂不释放空间。取消勾选将直接永久删除。";
        if (!string.IsNullOrEmpty(isolationFolder))
        {
            IsolationDetail.Text += "\n隔离位置    " + isolationFolder;
            IsolationDetail.ToolTip = isolationFolder;
        }
        ReviewList.ItemsSource = _entries.OrderByDescending(entry => entry.Row.Hidden).ToArray();
        if (_entries.Length > 0)
            ReviewList.SelectedIndex = 0;
        else
        {
            EmptyList.Visibility = Visibility.Visible;
            EntryDetails.Visibility = Visibility.Collapsed;
        }

        foreach (var entry in _entries)
            entry.PropertyChanged += OnEntryChanged;

        bool? rememberedChoice = _preferences?.Read();
        ChoiceControls.Visibility = purgeOnly ? Visibility.Collapsed : Visibility.Visible;
        IsolateOption.IsChecked = !purgeOnly && (rememberedChoice ?? true);
        RememberOption.IsChecked = rememberedChoice.HasValue;
        IsolateOption.Checked += OnChoiceChanged;
        IsolateOption.Unchecked += OnChoiceChanged;
        RememberOption.Checked += OnChoiceChanged;
        RememberOption.Unchecked += OnChoiceChanged;

        if (purgeOnly)
            Title = Heading.Text = "复核隔离条目";

        Loaded += (_, _) =>
        {
            if (Icon is null && Owner?.Icon is { } ownerIcon)
                Icon = ownerIcon;
        };

        UpdateDisposition();
        UpdateSelection();
    }

    private void OnEntryChanged(object? sender, PropertyChangedEventArgs e)
    {
        UpdateSelection();
    }

    private void OnChoiceChanged(object sender, RoutedEventArgs e)
    {
        PreferenceError.Visibility = Visibility.Collapsed;
        UpdateDisposition();
    }

    private void OnListPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || e.OriginalSource is CheckBox || ReviewList.SelectedItem is not ReviewEntry entry)
            return;

        if (!e.IsRepeat)
            entry.Included = !entry.Included;
        e.Handled = true;
    }

    private void UpdateSelection()
    {
        int count = 0;
        int hidden = 0;
        bool unknownSize = false;
        decimal bytes = 0;
        foreach (var entry in _entries)
        {
            if (!entry.Included)
                continue;

            count++;
            if (entry.Row.Hidden)
                hidden++;
            if (entry.Row.Size >= 0)
                bytes += entry.Row.Size;
            else
                unknownSize = true;
        }

        HiddenNotice.Visibility = hidden > 0 ? Visibility.Visible : Visibility.Collapsed;
        HiddenCount.Text = $"本次仍有 {hidden} 项在筛选范围外，已置于清单顶部。";
        string amount = unknownSize ? $"已知 {FormatSize(bytes)}" : FormatSize(bytes);
        SelectionCount.Text = count > 0 ? $"已选 {count} 项    {amount}" : "已选 0 项";
        ConfirmButton.IsEnabled = count > 0;
    }

    private void UpdateDisposition()
    {
        bool isolate = UseIsolation;
        RiskNotice.Visibility = isolate ? Visibility.Collapsed : Visibility.Visible;
        IsolationDetail.Visibility = isolate ? Visibility.Visible : Visibility.Collapsed;
        RiskText.Text = _purgeOnly
            ? "选中的隔离条目将永久清除，无法恢复。继续后请再次确认。"
            : "选中条目将从原位置永久删除，无法恢复。继续后请再次确认。";
        ConfirmButton.Content = isolate ? "确认移入隔离区" : _purgeOnly ? "继续永久清除" : "继续永久删除";
        ConfirmButton.Style = (Style)FindResource(isolate ? "ReviewPrimaryButton" : "ReviewDangerButton");
    }

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        string[] chosenIds = _entries.Where(entry => entry.Included).Select(entry => entry.Row.Id).ToArray();
        if (chosenIds.Length == 0)
            return;

        bool useIsolation = UseIsolation;
        if (!useIsolation)
        {
            var confirmation = new DeleteConfirmationDialog(chosenIds.Length, _purgeOnly)
            {
                Owner = this,
                Icon = Icon,
                Opacity = Opacity,
                ShowActivated = ShowActivated
            };
            if (confirmation.ShowDialog() != true)
                return;
        }

        if (_preferences is not null && !_preferences.TryUpdate(RememberChoice ? useIsolation : null))
        {
            PreferenceError.Visibility = Visibility.Visible;
            return;
        }

        ConfirmedIds = Array.AsReadOnly(chosenIds);
        DialogResult = true;
    }

    private static string FormatSize(decimal bytes)
    {
        int unit = 0;
        while (bytes >= 1024 && unit < SizeUnits.Length - 1)
        {
            bytes /= 1024;
            unit++;
        }
        return $"{bytes:0.##} {SizeUnits[unit]}";
    }

    private sealed class ReviewEntry(ReviewRow row) : INotifyPropertyChanged
    {
        private bool _included = true;

        public event PropertyChangedEventHandler? PropertyChanged;

        public ReviewRow Row { get; } = row;

        public string DisplayName { get; } = Path.GetFileName(row.Path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) is { Length: > 0 } name
            ? name
            : row.Path;

        public string SizeText { get; } = row.Size >= 0 ? FormatSize(row.Size) : "大小未知";

        public string ReasonText { get; } = string.IsNullOrWhiteSpace(row.Reason) ? "未提供依据" : row.Reason;

        public string KeepPathText { get; } = string.IsNullOrWhiteSpace(row.KeepPath) ? "未指定" : row.KeepPath;

        public bool Included
        {
            get => _included;
            set
            {
                if (_included == value)
                    return;

                _included = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Included)));
            }
        }
    }
}
