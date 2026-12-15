namespace Artisan.RawInformation;

// 本檔假設與契約：
// - 純邏輯，不碰任何 Dalamud 服務（離線探針直接連結本檔測）。
// - 只供畫面與給使用者看的訊息；存檔、比對、匯出、送出、ImGui ID 一律照舊用列號或英文簡稱。

/// <summary>一個職業給畫面用的寫法。查不到的職業 <see cref="Full"/>／<see cref="Short"/> 都是「?列號」，讓「不知道」看得見。</summary>
internal readonly record struct JobDisplayText(uint Id, string Full, string Short, string Abbr, bool Known)
{
    /// <summary>tooltip 用：「木工師（CRP）」。</summary>
    public string Tooltip =>
        !Known ? $"職業表裡查不到列號 {Id}" : Abbr.Length > 0 && Abbr != Full ? $"{Full}（{Abbr}）" : Full;

    /// <param name="shortName">台服 ClassJob 第 3 欄（Lumina 屬性名 <c>NameFemale</c>，台服內容是單字簡稱，例「木」）。</param>
    public static JobDisplayText Compose(uint id, string name, string shortName, string abbr)
    {
        if (name.Length == 0 && abbr.Length == 0)
        {
            var unknown = $"?{id}";
            return new JobDisplayText(id, unknown, unknown, string.Empty, false);
        }

        var full = name.Length > 0 ? name : abbr;
        return new JobDisplayText(id, full, shortName.Length > 0 ? shortName : full, abbr, true);
    }
}
