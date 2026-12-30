// 並べ方（FileSorter）やブックマークなど、アプリ全体で1つの状態を触るテストがあるので、並列に動かさない。
[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]
