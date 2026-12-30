using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Tabridge;

/// <summary>フォルダツリーのノードに載せる内容。</summary>
/// <param name="special">クイックアクセスやドライブなど、固有のアイコンを持つ場合 true。</param>
public sealed class TreeItem(string name, string path, bool special = false) : INotifyPropertyChanged
{
    private ImageSource? _icon;

    private string _name = name;
    private string _path = path;
    private bool _editing;

    /// <summary>子を読んだときのフォルダーの更新日時（増減の確認用）。</summary>
    public DateTime? ChildStamp { get; set; }

    private bool _hidden;

    /// <summary>隠し属性のフォルダー（表示するときは、エクスプローラーと同じくアイコンを薄くする）。ドライブなどのルートには付けない。</summary>
    public bool IsHidden
    {
        get => _hidden;
        set
        {
            if (_hidden == value) return;
            _hidden = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IconOpacity)));
        }
    }
    public double IconOpacity => _hidden ? 0.45 : 1;

    public string Name => _name;
    public string Path => _path;

    /// <summary>名前の変更で、名前とパスを付け替える。</summary>
    public void Rename(string newName, string newPath)
    {
        _name = newName;
        _path = newPath;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
    }

    /// <summary>名前をその場で編集中か（TextBlock と TextBox の切り替え）。</summary>
    public bool IsEditing
    {
        get => _editing;
        set
        {
            _editing = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TextVisibility)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(EditVisibility)));
        }
    }
    public Visibility TextVisibility => _editing ? Visibility.Collapsed : Visibility.Visible;
    public Visibility EditVisibility => _editing ? Visibility.Visible : Visibility.Collapsed;

    public string Glyph => Path == MainWindow.BookmarksPath ? "" : ""; // Segoe Fluent Icons: Folder（ブックマークは栞を PathIcon で出すので空）
    public Visibility GlyphVisibility => _icon is null && Path != MainWindow.BookmarksPath ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>ブックマークのノードだけ、栞の形（<c>PathIcon</c>）を出す。</summary>
    public Visibility BookmarkVisibility => Path == MainWindow.BookmarksPath ? Visibility.Visible : Visibility.Collapsed;

    public ImageSource? Icon
    {
        get => _icon;
        private set
        {
            _icon = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GlyphVisibility)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>シェルのアイコンを取得して反映する（取得できなければグリフのまま）。</summary>
    public async Task LoadIconAsync()
    {
        var icon = await IconService.GetFolderAsync(Path, special);
        if (icon is not null) Icon = icon;
    }

    public override string ToString() => Name;
}
