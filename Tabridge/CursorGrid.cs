using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;

namespace Tabridge;

/// <summary>中身の上のマウスカーソルの形を変えられる Grid（ProtectedCursor は継承しないと設定できないため）。</summary>
public sealed partial class CursorGrid : Grid
{
    public void SetCursor(InputCursor? cursor) => ProtectedCursor = cursor;
}
