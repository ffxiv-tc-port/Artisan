using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Artisan.CraftingLogic.Solvers;

/// <summary>SirenCraft 做完一件要多久的快取。一件約要想 20 毫秒，清單每次重算都會問遍所有配方。</summary>
/// <remarks>
/// 契約：<see cref="Get"/> 可從任何執行緒呼叫。遊戲執行緒上沒算過就當場算；其他執行緒不能思考（見 SirenSolver 檔頭），
/// 沒算過回 0 並累加 <see cref="Unknowns"/>，由 <see cref="Tick"/> 在遊戲執行緒分次補算。
/// 只存動畫秒數與動作數：動作延遲是使用者設定，讀的時候才加，改設定不必重算。
/// </remarks>
public static class SirenEstimates
{
    private const int Cap = 4096;
    // 補算一件約 20 毫秒：隔開做，不連續拖慢每一幀。
    private const long TickIntervalMs = 100;

    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, (double AnimationSeconds, int Actions)> Known = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, (Solver Solver, CraftState Craft, int StartingQuality)> Waiting = new(StringComparer.Ordinal);
    private static long _nextTick;
    private static int _unknowns;

    /// <summary>到目前為止有幾次答不出來。背景算總時間的前後各讀一次，不同＝這次的總和偏低。</summary>
    public static int Unknowns => Volatile.Read(ref _unknowns);

    public static (double AnimationSeconds, int Actions) Get(Solver solver, CraftState craft, int startingQuality)
    {
        // 收尾改精密製作會換掉最後一個動作，所以它看的設定也要進鍵。
        var key = $"{SirenRuntime.KeyFor(craft)}|{startingQuality}|{P.Config.DelicateSynthesisFinisher}{P.Config.MaxPercentage > 0}";
        lock (Gate)
        {
            if (Known.TryGetValue(key, out var known))
                return known;
            if (!SirenRuntime.OnGameThread)
            {
                if (Waiting.Count < Cap)
                    Waiting[key] = (solver, craft, startingQuality);
                Interlocked.Increment(ref _unknowns);
                return default;
            }
        }
        return Measure(key, solver, craft, startingQuality);
    }

    /// <summary>每幀呼叫一次（遊戲執行緒）：背景問過而沒有答案的，每次補算一件。</summary>
    internal static void Tick()
    {
        var now = Environment.TickCount64;
        if (now < _nextTick)
            return;
        _nextTick = now + TickIntervalMs;

        string key;
        (Solver Solver, CraftState Craft, int StartingQuality) job;
        lock (Gate)
        {
            if (Waiting.Count == 0)
                return;
            (key, job) = Waiting.First();
            Waiting.Remove(key);
            if (Known.ContainsKey(key))
                return;
        }
        Measure(key, job.Solver, job.Craft, job.StartingQuality);
    }

    // 思考放在鎖外：背景執行緒不必等它。
    private static (double AnimationSeconds, int Actions) Measure(string key, Solver solver, CraftState craft, int startingQuality)
    {
        var result = SolverUtils.MeasureCraft(solver, craft, startingQuality);
        lock (Gate)
        {
            if (Known.Count >= Cap)
                Known.Clear();
            Known[key] = result;
        }
        return result;
    }
}
