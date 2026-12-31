using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SirenCraft.Core;

namespace SirenCraft.Solver;

/// <summary>网络对一个局面的判断：价值（打了折扣的成功率）和到做完大约还要几秒。</summary>
public readonly record struct Estimate(float Value, float Seconds)
{
    public static Estimate operator +(Estimate a, Estimate b) => new(a.Value + b.Value, a.Seconds + b.Seconds);
    public static Estimate operator *(float p, Estimate a) => new(p * a.Value, p * a.Seconds);
}

/// <summary>小型网络：稀疏输入 → 宽层 → 两个窄层 → 成功率和剩余用时。单次计算约一微秒。</summary>
public sealed class ValueNet
{
    public const int Wide = 256, Narrow = 32;
    private const uint Magic = 0x35564353; // "SCV5"

    /// <summary>依次是输入表、宽层偏置、第二层权重与偏置、第三层权重与偏置、成功率的权重与偏置、用时的权重与偏置</summary>
    public readonly float[] P;
    public static readonly int Bias1 = Encoder.Size * Wide, Weight2 = Bias1 + Wide, Bias2 = Weight2 + Narrow * Wide,
        Weight3 = Bias2 + Narrow, Bias3 = Weight3 + Narrow * Narrow, Weight4 = Bias3 + Narrow, Bias4 = Weight4 + Narrow, Weight5 = Bias4 + 1, Bias5 = Weight5 + Narrow, Count = Bias5 + 1;
    /// <summary>用时那一路输出 1 代表多少秒</summary>
    public const float TimeUnit = 75;
    /// <summary><see cref="TimeFactor"/> 按这么多秒计一次</summary>
    public const float TimeStep = 2.5f;

    /// <summary>每花 <see cref="TimeStep"/> 秒，价值乘上它：成功率相近时选更快的。训练和使用必须一致，所以存在文件里。</summary>
    public float TimeFactor = 0.9997f;
    /// <summary>赌概率的代价：用一次成功率为 p 的技能，价值乘上 1 − 代价 ×（1 − p）。越可能失败扣得越多。</summary>
    public float GambleCost;

    public ValueNet() => P = new float[Count];

    public ValueNet(ValueNet other) => (P, TimeFactor, GambleCost) = ((float[])other.P.Clone(), other.TimeFactor, other.GambleCost);

    public void Randomize(int seed)
    {
        var r = new Random(seed);
        void Fill(int from, int n, double scale) { for (var i = 0; i < n; i++) P[from + i] = (float)((r.NextDouble() * 2 - 1) * scale); }
        Fill(0, Encoder.Size * Wide, 0.3);
        Fill(Weight2, Narrow * Wide, Math.Sqrt(6.0 / Wide));
        Fill(Weight3, Narrow * Narrow, Math.Sqrt(6.0 / Narrow));
        Fill(Weight4, Narrow, 0.1);
        Fill(Weight5, Narrow, 0.1);
        P[Bias5] = 0.5f;
        P[Bias4] = -5; // 从悲观开始：若起点偏乐观，取最大值的更新会让它一直相信没做成过的局面
    }

    [ThreadStatic] private static float[]? _scratch;

    /// <summary>整局不变的那部分输入先算好，之后每个状态只加变化的部分。</summary>
    public float[] Prepare(CraftSpec s)
    {
        Span<int> index = stackalloc int[Encoder.MaxActive];
        Span<float> weight = stackalloc float[Encoder.MaxActive];
        var n = Encoder.EncodeCraft(s, index, weight);
        var start = P.AsSpan(Bias1, Wide).ToArray();
        for (var k = 0; k < n; k++) AddScaled(start, P.AsSpan(index[k] * Wide, Wide), weight[k]);
        return start;
    }

    public Estimate Evaluate(ReadOnlySpan<float> start, ReadOnlySpan<int> index, ReadOnlySpan<float> weight)
    {
        var x = (_scratch ??= new float[Wide + 2 * Narrow]).AsSpan();
        var h3 = x.Slice(Wide + Narrow, Narrow);
        var z = Logit(start, index, weight, x[..Wide], x.Slice(Wide, Narrow), h3);
        return new(Sigmoid(z), Math.Max(1, SecondsOf(h3) * TimeUnit));
    }

    /// <summary>剩余用时（以 <see cref="TimeUnit"/> 为单位），<paramref name="h3"/> 是 <see cref="Logit"/> 留下的最后一层。</summary>
    public float SecondsOf(ReadOnlySpan<float> h3) => P[Bias5] + Dot(h3, P.AsSpan(Weight5, Narrow));

    public static float Sigmoid(float z) => 1 / (1 + MathF.Exp(-z));

    /// <summary>前向计算；三层的输出（已过 ReLU）留在传入的缓冲里，训练时要用。</summary>
    public float Logit(ReadOnlySpan<float> start, ReadOnlySpan<int> index, ReadOnlySpan<float> weight, Span<float> h1, Span<float> h2, Span<float> h3)
    {
        ReadOnlySpan<float> p = P;
        start.CopyTo(h1);
        for (var k = 0; k < index.Length; k++)
            AddScaled(h1, p.Slice(index[k] * Wide, Wide), weight[k]);
        Relu(h1);
        for (var j = 0; j < Narrow; j++)
            h2[j] = MathF.Max(0, p[Bias2 + j] + Dot(h1, p.Slice(Weight2 + j * Wide, Wide)));
        for (var j = 0; j < Narrow; j++)
            h3[j] = MathF.Max(0, p[Bias3 + j] + Dot(h2, p.Slice(Weight3 + j * Narrow, Narrow)));
        return p[Bias4] + Dot(h3, p.Slice(Weight4, Narrow));
    }

    // 以下长度都是 8 的倍数。浏览器（WebAssembly）只有 128 位向量，256 位要靠模拟，慢好几倍，所以分两条路
    public static void AddScaled(Span<float> to, ReadOnlySpan<float> from, float by)
    {
        if (!Vector256.IsHardwareAccelerated)
        {
            ref var d = ref MemoryMarshal.GetReference(to);
            ref var g = ref MemoryMarshal.GetReference(from);
            var m = Vector128.Create(by);
            var n = (nuint)Math.Min(to.Length, from.Length);
            for (nuint i = 0; i + 8 <= n; i += 8)
            {
                (Vector128.LoadUnsafe(ref d, i) + Vector128.LoadUnsafe(ref g, i) * m).StoreUnsafe(ref d, i);
                (Vector128.LoadUnsafe(ref d, i + 4) + Vector128.LoadUnsafe(ref g, i + 4) * m).StoreUnsafe(ref d, i + 4);
            }
            return;
        }
        var t = MemoryMarshal.Cast<float, Vector256<float>>(to);
        var f = MemoryMarshal.Cast<float, Vector256<float>>(from);
        var b = Vector256.Create(by);
        for (var i = 0; i < t.Length && i < f.Length; i++)
            t[i] = Vector256.MultiplyAddEstimate(f[i], b, t[i]);
    }

    public static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        if (!Vector256.IsHardwareAccelerated)
        {
            ref var p = ref MemoryMarshal.GetReference(a);
            ref var q = ref MemoryMarshal.GetReference(b);
            var n = (nuint)Math.Min(a.Length, b.Length);
            Vector128<float> t0 = default, t1 = default, t2 = default, t3 = default;
            for (nuint i = 0; i + 16 <= n; i += 16)
            {
                t0 += Vector128.LoadUnsafe(ref p, i) * Vector128.LoadUnsafe(ref q, i);
                t1 += Vector128.LoadUnsafe(ref p, i + 4) * Vector128.LoadUnsafe(ref q, i + 4);
                t2 += Vector128.LoadUnsafe(ref p, i + 8) * Vector128.LoadUnsafe(ref q, i + 8);
                t3 += Vector128.LoadUnsafe(ref p, i + 12) * Vector128.LoadUnsafe(ref q, i + 12);
            }
            return Vector128.Sum(t0 + t1 + (t2 + t3));
        }
        var x = MemoryMarshal.Cast<float, Vector256<float>>(a);
        var y = MemoryMarshal.Cast<float, Vector256<float>>(b);
        Vector256<float> s0 = default, s1 = default, s2 = default, s3 = default;
        for (var i = 0; i + 3 < x.Length && i + 3 < y.Length; i += 4)
        {
            s0 = Vector256.MultiplyAddEstimate(x[i], y[i], s0);
            s1 = Vector256.MultiplyAddEstimate(x[i + 1], y[i + 1], s1);
            s2 = Vector256.MultiplyAddEstimate(x[i + 2], y[i + 2], s2);
            s3 = Vector256.MultiplyAddEstimate(x[i + 3], y[i + 3], s3);
        }
        return Vector256.Sum(s0 + s1 + (s2 + s3));
    }

    private static void Relu(Span<float> v)
    {
        if (!Vector256.IsHardwareAccelerated)
        {
            ref var d = ref MemoryMarshal.GetReference(v);
            for (nuint i = 0; i + 4 <= (nuint)v.Length; i += 4) Vector128.Max(Vector128.LoadUnsafe(ref d, i), Vector128<float>.Zero).StoreUnsafe(ref d, i);
            return;
        }
        var x = MemoryMarshal.Cast<float, Vector256<float>>(v);
        for (var i = 0; i < x.Length; i++)
            x[i] = Vector256.Max(x[i], Vector256<float>.Zero);
    }

    public void Save(string path)
    {
        using var w = new BinaryWriter(File.Create(path));
        w.Write(Magic); w.Write(Wide); w.Write(Narrow); w.Write(TimeFactor); w.Write(GambleCost); w.Write(Encoder.Layout.Length);
        foreach (var (name, _, size) in Encoder.Layout) { w.Write(name); w.Write(size); }
        w.Write(MemoryMarshal.AsBytes<float>(P));
    }

    /// <summary>输入按块名对号入座：文件里没有的块权重为零，等于不影响原来的判断；现在不认识的块丢弃。</summary>
    public static ValueNet Load(string path)
    {
        using var r = new BinaryReader(File.OpenRead(path));
        var magic = r.ReadUInt32();
        if (magic != Magic || r.ReadInt32() != Wide || r.ReadInt32() != Narrow) throw new InvalidDataException($"{path} 与当前版本的网络结构不符，需要重新训练");
        var net = new ValueNet { TimeFactor = r.ReadSingle(), GambleCost = r.ReadSingle() };
        var stored = Enumerable.Range(0, r.ReadInt32()).Select(_ => (Name: r.ReadString(), Size: r.ReadInt32())).ToArray();
        foreach (var (name, size) in stored)
        {
            var rows = new float[size * Wide];
            r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(rows.AsSpan()));
            var here = Encoder.Layout.FirstOrDefault(b => b.Name == name);
            rows.AsSpan(0, Math.Min(size, here.Size) * Wide).CopyTo(net.P.AsSpan(here.Offset * Wide));
        }
        // 后面各层照搬；旧文件没有用时那一路，留零
        var tail = MemoryMarshal.AsBytes(net.P.AsSpan(Bias1));
        if (r.BaseStream.ReadAtLeast(tail, tail.Length, false) < (Weight5 - Bias1) * sizeof(float)) throw new InvalidDataException($"{path} 不完整");
        return net;
    }
}
