namespace SoundMonitor.Core.Recognition;

/// <summary>What the rules and the model say together. Every sound stays visible, whatever the level.</summary>
public enum Trust
{
    /// <summary>The model was tried only on chainsaws, so it has no say about other kinds.</summary>
    NotChecked,
    /// <summary>Both hear a chainsaw.</summary>
    Confirmed,
    /// <summary>The rules say chainsaw, and the model hears only some engine. Real chainsaws are often among these.</summary>
    Unsure,
    /// <summary>The rules say chainsaw, but the model hears neither a chainsaw nor an engine.</summary>
    Doubtful,
    /// <summary>The rules say something else, or nothing, but the model hears a chainsaw.</summary>
    MaybeChainsaw
}

public static class Together
{
    /// <param name="rules">What the rules recognised, or null if they heard nothing.</param>
    /// <param name="model">Null if the model did not listen.</param>
    public static Trust Of(SoundClass? rules, Scores? model) => (rules, model?.Class) switch
    {
        (_, null) => Trust.NotChecked,
        (SoundClass.Chainsaw, SoundClass.Chainsaw) => Trust.Confirmed,
        (SoundClass.Chainsaw, _) => model!.ByClass[SoundClass.Vehicle] >= Scores.Enough ? Trust.Unsure : Trust.Doubtful,
        (_, SoundClass.Chainsaw) => Trust.MaybeChainsaw,
        _ => Trust.NotChecked
    };
}
