namespace Tabridge;

/// <summary>
/// 一覧・ツリー・検索などに出さない項目の判定。既定は隠し・システムを出さない。
/// 「隠しファイルを表示する」がオンでも、隠しとシステムの両方が付くもの（OS が保護しているファイル）は出さない（エクスプローラーの既定と同じ）。
/// </summary>
internal static class HiddenItems
{
    public static bool Show { get; set; }

    public static bool IsSkipped(FileAttributes attributes, bool show)
    {
        const FileAttributes both = FileAttributes.Hidden | FileAttributes.System;
        return show ? (attributes & both) == both : (attributes & both) != 0;
    }

    public static bool IsSkipped(FileAttributes attributes) => IsSkipped(attributes, Show);
}
