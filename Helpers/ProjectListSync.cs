using System.Collections.ObjectModel;
using Curia.Models;

namespace Curia.Helpers;

public static class ProjectListSync
{
    /// <summary>
    /// 一覧を作り直さず、増減した分だけを反映する。
    /// 残るプロジェクトは同じインスタンスのままなので、ComboBox の選択が外れない。
    /// </summary>
    public static void SyncByKey(this ObservableCollection<ProjectInfo> target, IReadOnlyList<ProjectInfo> source)
    {
        var keys = source.Select(p => p.HiddenKey).ToHashSet();
        for (var i = target.Count - 1; i >= 0; i--)
        {
            if (!keys.Contains(target[i].HiddenKey))
                target.RemoveAt(i);
        }

        for (var i = 0; i < source.Count; i++)
        {
            var at = i;
            while (at < target.Count && target[at].HiddenKey != source[i].HiddenKey)
                at++;

            if (at == target.Count)
                target.Insert(i, source[i]);
            else if (at != i)
                target.Move(at, i);
        }
    }
}
