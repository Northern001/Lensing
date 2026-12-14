using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Lensing.App;

public partial class ResolveWindow : Window
{
    public sealed class Item : INotifyPropertyChanged
    {
        private bool _selected = true;

        public Item(ResolvedFile file)
        {
            File = file;
            string name = DownloadEngine.CleanFileName(file.FileName);
            if (name.Length == 0) name = DownloadEngine.CleanFileName(Fmt.GuessName(file.Url));
            DisplayName = name.Length == 0 ? Loc.T("（未命名文件）") : name;
            SizeText = file.Size > 0 ? Fmt.Bytes(file.Size) : Loc.T("大小未知");
        }

        public ResolvedFile File { get; }
        public string DisplayName { get; }
        public string SizeText { get; }

        public bool Selected
        {
            get => _selected;
            set
            {
                if (_selected == value) return;
                _selected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private readonly ObservableCollection<Item> _items = new();
    private bool _sync;
    private ScrollSmoother? _listSmoother;
    private ScrollBarFeel? _listFeel;

    public List<ResolvedFile> SelectedFiles { get; private set; } = new();

    public ResolveWindow(IReadOnlyList<ResolvedFile> files, string note)
    {
        InitializeComponent();
        foreach (var file in files) _items.Add(new Item(file));
        List.ItemsSource = _items;
        NoteText.Text = Loc.NeedsTranslation || string.IsNullOrWhiteSpace(note)
            ? Loc.F("共 {0} 个文件，来自本机解析器。", files.Count)
            : note + Loc.F(" · 共 {0} 个文件", files.Count);
        foreach (var item in _items) item.PropertyChanged += (_, _) => Item_Changed();
        UpdateSummary();
    }

    private void List_Loaded(object sender, RoutedEventArgs e)
    {
        if (_listSmoother != null) return;
        var viewer = FindChild<ScrollViewer>(List);
        if (viewer != null)
        {
            _listSmoother = new ScrollSmoother(viewer, 48);
            _listFeel = new ScrollBarFeel(viewer, _listSmoother);
        }
    }

    private static T? FindChild<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            var deeper = FindChild<T>(child);
            if (deeper != null) return deeper;
        }
        return null;
    }

    private void Item_Changed()
    {
        if (_sync) return;
        UpdateSummary();
    }

    private void CheckAll_Changed(object sender, RoutedEventArgs e)
    {
        if (_sync) return;
        bool select = CheckAll.IsChecked == true;
        _sync = true;
        foreach (var item in _items) item.Selected = select;
        _sync = false;
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        int selected = 0;
        long total = 0;
        foreach (var item in _items)
        {
            if (!item.Selected) continue;
            selected++;
            total += Math.Max(0, item.File.Size);
        }
        Summary.Text = Loc.F("已选 {0} / {1} 个", selected, _items.Count) +
                       (total > 0 ? "  ·  " + Fmt.Bytes(total) : "");
        AddButton.Content = selected > 0 ? Loc.F("添加 {0} 个任务", selected) : Loc.T("添加任务");
        AddButton.IsEnabled = selected > 0;
        _sync = true;
        CheckAll.IsChecked = _items.Count > 0 && selected == _items.Count;
        _sync = false;
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        SelectedFiles = _items.Where(i => i.Selected).Select(i => i.File).ToList();
        DialogResult = true;
    }
}
