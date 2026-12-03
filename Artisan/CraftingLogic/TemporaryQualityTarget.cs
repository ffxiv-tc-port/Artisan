using System;
using System.Collections.Generic;

namespace Artisan.CraftingLogic;

/// <summary>
/// 別的插件（ICE）經 IPC <c>Artisan.SetTemporaryQualityTarget</c> 指定「這道配方只要做到品質 ≥ N%」的臨時目標。
/// 契約：只活在記憶體，不寫設定檔；任何執行緒都可呼叫；鎖內只碰字典（不呼叫 ImGui、不做 I/O、不碰 TaskManager／EzThrottler）。
/// 只在 <see cref="RequiredQualityPlan.TryCreateForQualityTarget"/> 讀；套用條件（成品、沒有奇蹟之材、設定開）由那裡判。
/// </summary>
internal static class TemporaryQualityTarget
{
    private const int Limit = 64;
    private static readonly object Gate = new();
    private static readonly Dictionary<uint, int> Percent = new();

    /// <summary>1～99＝設定；0 或 100＝清除（100 就是照舊做滿）；配方 0 或超出 0～100 回 false。</summary>
    internal static bool Set(uint recipeId, int minQualityPercent)
    {
        if (recipeId == 0 || minQualityPercent is < 0 or > 100)
            return false;
        lock (Gate)
        {
            if (minQualityPercent is 0 or 100)
            {
                Percent.Remove(recipeId);
                return true;
            }
            if (Percent.Count >= Limit && !Percent.ContainsKey(recipeId))
                Percent.Clear();
            Percent[recipeId] = minQualityPercent;
        }
        return true;
    }

    internal static void Clear(uint recipeId)
    {
        lock (Gate)
            Percent.Remove(recipeId);
    }

    internal static void ClearAll()
    {
        lock (Gate)
            Percent.Clear();
    }

    /// <summary>目前的目標（%）；沒有回 0。</summary>
    internal static int Get(uint recipeId)
    {
        lock (Gate)
            return Percent.GetValueOrDefault(recipeId);
    }

    /// <summary>品質% 取整 ≥ <paramref name="percent"/> 的最低品質：⌈最高品質 × percent ÷ 100⌉。</summary>
    internal static int Points(int qualityMax, int percent) => (int)Math.Ceiling(qualityMax * (double)percent / 100.0);
}
