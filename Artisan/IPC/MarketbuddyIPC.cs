using Artisan.RawInformation;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Ipc.Exceptions;
using ECommons.DalamudServices;
using System;
using System.Linq;

namespace Artisan.IPC;

/// <summary>請 Marketbuddy 打開「行情查詢」並選好某件道具；只在繪製執行緒呼叫。</summary>
/// <remarks>
/// 端點 <c>Marketbuddy.MarketLookup.Open</c> 是 <c>Func&lt;uint, bool&gt;</c>，型別要和提供端逐字一致（對不上＝IpcTypeMismatchError，攔不到語意錯誤）。
/// 舊版 Marketbuddy 沒有這個端點 ⇒ 只在插件已載入且 <c>HasFunction</c> 時才算可用。
/// </remarks>
internal static class MarketbuddyIPC
{
    private const string InternalName = "Marketbuddy";
    private const string OpenEndpoint = "Marketbuddy.MarketLookup.Open";

    private static ICallGateSubscriber<uint, bool>? open;

    /// <summary>Marketbuddy 已載入、端點已註冊，而且這件道具能上市場（與提供端同一套判斷，免得選了沒反應）。</summary>
    internal static bool CanOpen(uint itemId)
    {
        if (itemId == 0 || !IsMarketable(itemId))
            return false;
        try
        {
            if (!Svc.PluginInterface.InstalledPlugins.Any(p => p.InternalName == InternalName && p.IsLoaded))
                return false;
            open ??= Svc.PluginInterface.GetIpcSubscriber<uint, bool>(OpenEndpoint);
            return open.HasFunction;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>回 true＝Marketbuddy 接手；false＝端點不在、拒絕或出錯（呼叫端自己決定退路）。</summary>
    internal static bool TryOpen(uint itemId)
    {
        try
        {
            open ??= Svc.PluginInterface.GetIpcSubscriber<uint, bool>(OpenEndpoint);
            if (open.InvokeFunc(itemId))
                return true;
            Svc.Log.Information($"[Artisan] Marketbuddy 沒有打開道具 {itemId} 的行情查詢（回 false）。");
        }
        catch (IpcNotReadyError)
        {
            Svc.Log.Information($"[Artisan] Marketbuddy 的行情查詢端點不在（道具 {itemId}）。");
        }
        catch (Exception ex)
        {
            Svc.Log.Information($"[Artisan] {OpenEndpoint}（{itemId}）失敗（{ex.GetType().Name}）：{ex.Message}");
        }
        return false;
    }

    private static bool IsMarketable(uint itemId)
    {
        var sheet = LuminaSheets.ItemSheet;
        if (sheet == null || !sheet.TryGetValue(itemId, out var item))
            return false;
        return item.ItemSearchCategory.RowId != 0 && !item.IsUntradable;
    }
}
