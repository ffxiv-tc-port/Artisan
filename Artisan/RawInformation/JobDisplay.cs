using ECommons.DalamudServices;
using ECommons.ExcelServices;
using Lumina.Excel.Sheets;
using System.Collections.Concurrent;

namespace Artisan.RawInformation;

/// <summary>
/// 職業的顯示名（台服＝遊戲 ClassJob 表的中文）。只給繪製與給使用者看的訊息用，契約見 <see cref="JobDisplayText"/>。
/// 依列號快取：表內容在執行期不變；任何執行緒都可呼叫。
/// </summary>
internal static class JobDisplay
{
    private static readonly ConcurrentDictionary<uint, JobDisplayText> Cache = new();

    public static JobDisplayText Get(uint classJobId) => Cache.GetOrAdd(classJobId, Lookup);

    /// <summary>全名，例「木工師」。</summary>
    public static string Name(uint classJobId) => Get(classJobId).Full;

    public static string Name(Job job) => Name((uint)job);

    /// <summary>單字簡稱，例「木」；欄寬放不下全名時用，搭配 <see cref="Tooltip"/>。</summary>
    public static string Short(uint classJobId) => Get(classJobId).Short;

    public static string Tooltip(uint classJobId) => Get(classJobId).Tooltip;

    private static JobDisplayText Lookup(uint id)
        => Svc.Data.GetExcelSheet<ClassJob>().GetRowOrDefault(id) is { } r
            ? JobDisplayText.Compose(id, r.Name.ExtractText(), r.NameFemale.ExtractText(), r.Abbreviation.ExtractText())
            : JobDisplayText.Compose(id, string.Empty, string.Empty, string.Empty);
}
