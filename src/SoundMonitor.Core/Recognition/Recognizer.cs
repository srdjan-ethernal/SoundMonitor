using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace SoundMonitor.Core.Recognition;

/// <summary>Scores of one clip, 0 to 1, by the kinds that matter here. They are not probabilities.</summary>
public sealed record Scores(IReadOnlyDictionary<SoundClass, float> ByClass, float Speech, string Top, float TopScore)
{
    /// <summary>How much the clip sounds like an animal, and how much like any bang.</summary>
    public float Animal { get; init; }
    public float Bang { get; init; }

    /// <summary>
    /// A lower score is too common on other sounds to mean anything. For a chainsaw a lower one is enough: none of 60 real clips
    /// of helicopters, rain and dogs reached it. The model also calls most chainsaws a vehicle, so the chainsaw goes first.
    /// </summary>
    public const float Enough = 0.3f, EnoughForChainsaw = 0.1f;

    /// <summary>
    /// The limit for a bang is low on purpose: a dog often barks after a shot, and such a shot must not be taken for a dog.
    /// </summary>
    public const float EnoughForAnimal = 0.6f, NoBang = 0.03f;
    public bool OnlyAnimal => Animal >= EnoughForAnimal && Bang < NoBang;

    /// <summary>The kind the model hears, or Unknown if none of them stands out.</summary>
    public SoundClass Class => ByClass[SoundClass.Chainsaw] >= EnoughForChainsaw ? SoundClass.Chainsaw
        : ByClass.MaxBy(c => c.Value) is { Value: >= Enough } b ? b.Key : SoundClass.Unknown;

    /// <summary>One sound heard by several recorders: the best score of each kind.</summary>
    public static Scores? Join(IReadOnlyList<Scores> all) => all.Count == 0 ? null
        : all.MaxBy(s => s.ByClass.Values.Max())! with
        {
            ByClass = all[0].ByClass.Keys.ToDictionary(k => k, k => all.Max(s => s.ByClass[k])),
            Speech = all.Max(s => s.Speech),
            Animal = all.Max(s => s.Animal),
            Bang = all.Max(s => s.Bang)
        };
}

/// <summary>
/// Google's ready-made YAMNet model for 521 kinds of sound. It runs on this computer, and no audio leaves it.
/// It gives a second opinion about the kind and finds speech. It never changes the location or hides an alarm.
/// </summary>
public sealed class Recognizer : IDisposable
{
    public const int Rate = 16000;
    /// <summary>One score covers 0.96 s, and a new one starts every 0.48 s.</summary>
    public const double Window = 0.96, Hop = 0.48;
    public const string ModelFile = "yamnet.onnx", NamesFile = "yamnet_class_map.csv";

    static readonly (SoundClass Class, string[] Names)[] Kinds =
    [
        (SoundClass.Chainsaw, ["Chainsaw"]),
        (SoundClass.Vehicle, ["Vehicle", "Motor vehicle (road)", "Car", "Car passing by", "Truck", "Motorcycle"]),
        (SoundClass.Gunshot, ["Gunshot, gunfire", "Machine gun"]),
        (SoundClass.Firecrackers, ["Fireworks", "Firecracker"]),
        (SoundClass.Thunder, ["Thunderstorm", "Thunder"])
    ];
    static readonly string[] Voices = ["Speech", "Child speech, kid speaking", "Conversation", "Narration, monologue", "Babbling",
        "Speech synthesizer", "Shout", "Yell", "Children shouting", "Whispering", "Chatter", "Hubbub, speech noise, speech babble"];

    static readonly string[] Animals = ["Animal", "Domestic animals, pets", "Dog", "Bark", "Yip", "Howl", "Bow-wow", "Growling",
        "Livestock, farm animals, working animals", "Wild animals", "Bird", "Canidae, dogs, wolves"];
    static readonly string[] Bangs = ["Explosion", "Gunshot, gunfire", "Machine gun", "Fusillade", "Artillery fire", "Cap gun",
        "Fireworks", "Firecracker", "Burst, pop", "Boom", "Bang"];

    readonly InferenceSession _net;
    readonly string[] _names;
    readonly (SoundClass Class, int[] At)[] _kinds;
    readonly int[] _voices, _animals, _bangs;

    public Recognizer(string folder)
    {
        _names = [.. File.ReadLines(Path.Combine(folder, NamesFile)).Skip(1).Select(l => l.Split(',', 3)[2].Trim('"', ' '))];
        int At(string n) => Array.IndexOf(_names, n) is >= 0 and var i ? i : throw new InvalidDataException($"The model does not know \"{n}\".");
        _kinds = [.. Kinds.Select(k => (k.Class, k.Names.Select(At).ToArray()))];
        _voices = [.. Voices.Select(At)];
        _animals = [.. Animals.Select(At)];
        _bangs = [.. Bangs.Select(At)];
        using var o = new SessionOptions { IntraOpNumThreads = 2, EnableCpuMemArena = false };
        _net = new(Path.Combine(folder, ModelFile), o);
    }

    public static bool Installed(string folder) => File.Exists(Path.Combine(folder, ModelFile)) && File.Exists(Path.Combine(folder, NamesFile));

    /// <summary>The best score of each kind in the clip (16 kHz).</summary>
    public Scores Listen(float[] x)
    {
        var (y, n) = Run(x);
        var best = new float[_names.Length];
        var sum = new float[_names.Length];
        for (var f = 0; f < n; f++)
            for (var c = 0; c < best.Length; c++) { var v = y[f * best.Length + c]; best[c] = Math.Max(best[c], v); sum[c] += v; }
        var top = Array.IndexOf(sum, sum.Max());
        return new(_kinds.ToDictionary(k => k.Class, k => k.At.Max(i => best[i])), _voices.Max(i => best[i]), _names[top], sum[top] / n)
        {
            Animal = _animals.Max(i => best[i]),
            Bang = _bangs.Max(i => best[i])
        };
    }

    /// <summary>How much each window sounds like a human voice.</summary>
    public float[] Speech(float[] x)
    {
        var (y, n) = Run(x);
        return [.. Enumerable.Range(0, n).Select(f => _voices.Max(i => y[f * _names.Length + i]))];
    }

    (float[] Y, int Frames) Run(float[] x)
    {
        using var r = _net.Run([NamedOnnxValue.CreateFromTensor("waveform", new DenseTensor<float>(Louder(x), [x.Length]))], ["output_0"]);
        var y = r[0].AsEnumerable<float>().ToArray();
        return (y, y.Length / _names.Length);
    }

    /// <summary>A sound far away is quiet, but the model learned from loud recordings. The gain is the same for the whole clip.</summary>
    static float[] Louder(float[] x)
    {
        var peak = x.Length == 0 ? 0 : x.Max(Math.Abs);
        if (peak < 1e-5f) return x;
        var g = Math.Clamp(0.5f / peak, 1, 100);
        return g == 1 ? x : [.. x.Select(v => v * g)];
    }

    public void Dispose() => _net.Dispose();
}
