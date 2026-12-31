using System.Globalization;
using System.Text;
using SoundMonitor.Core.Recognition;

namespace SoundMonitor.Core.Field;

/// <summary>What a person heard in the recording.</summary>
public enum Truth { Chainsaw, Vehicle, Gunshot, Firecrackers, Thunder, Animal, Other, CannotTell }

/// <param name="Recorder">The recorder that was played.</param>
/// <param name="Class">What the list said at that time, and with which rating.</param>
public sealed record EarAnswer(DateTime FromUtc, DateTime ToUtc, string Recorder, SoundClass Class, Trust Trust, Truth Truth);

/// <summary>How often the list was right for one kind and rating. Sounds that nobody could recognise are not counted.</summary>
/// <param name="Mistakes">What the others really were, the most frequent first.</param>
public sealed record Score(SoundClass Class, Trust Trust, int Listed, int Answered, int Right, IReadOnlyList<(Truth Truth, int Count)> Mistakes);

/// <summary>
/// Answers from people who played the sounds. They are examples and a measure of how good the list is. No model is trained on them,
/// and they do not change the list.
/// </summary>
public static class Answers
{
    public const string FileName = "answers.csv";
    const string Head = "from_utc;to_utc;recorder;listed_as;with_the_model;really_was", Time = "yyyy-MM-dd HH:mm:ss";

    public static List<EarAnswer> Load(string folder)
    {
        var path = Path.Combine(folder, FileName);
        var res = new List<EarAnswer>();
        if (!File.Exists(path)) return res;
        foreach (var (line, no) in File.ReadLines(path).Select((l, i) => (l, i + 1)).Skip(1).Where(l => l.l.Trim(';', ' ') != ""))
        {
            var c = line.Split(';');
            // an unreadable answer must not disappear when the file is saved again
            if (c.Length < 6 || !When(c[0], out var a) || !When(c[1], out var b) || !Enum.TryParse<SoundClass>(c[3], out var k)
                || !Enum.TryParse<Trust>(c[4], out var t) || !Enum.TryParse<Truth>(c[5], out var r))
                throw new FieldException($"{FileName}, line {no}: the answer cannot be read. If the file was saved from Excel, the format of the times has probably changed. Restore them as 2027-01-20 20:04:00, or move the file elsewhere.");
            res.Add(new(a, b, c[2], k, t, r));
        }
        return res;

        static bool When(string s, out DateTime t) => DateTime.TryParseExact(s, Time, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out t);
    }

    /// <summary>The old file stays whole if writing fails.</summary>
    public static void Save(string folder, IEnumerable<EarAnswer> all)
    {
        var s = new StringBuilder(Head + "\n");
        foreach (var a in all.OrderBy(a => a.FromUtc))
            s.Append(string.Create(CultureInfo.InvariantCulture, $"{a.FromUtc:yyyy-MM-dd HH:mm:ss};{a.ToUtc:yyyy-MM-dd HH:mm:ss};{a.Recorder};{a.Class};{a.Trust};{a.Truth}\n"));
        var path = Path.Combine(folder, FileName);
        File.WriteAllText(path + ".new", s.ToString(), new UTF8Encoding(true));
        File.Move(path + ".new", path, true);
    }

    /// <summary>The answer for a sound, also after the recordings were gone through again and the times moved a little.</summary>
    public static EarAnswer? For(Find f, IEnumerable<EarAnswer> all) => all.Where(a => a.Recorder == f.Loudest)
        .Select(a => (A: a, Both: (Math.Min(a.ToUtc.Ticks, f.ToUtc.Ticks) - Math.Max(a.FromUtc.Ticks, f.FromUtc.Ticks)) / (double)Math.Max((a.ToUtc - a.FromUtc).Ticks, (f.ToUtc - f.FromUtc).Ticks)))
        .Where(x => x.Both > 0.5).OrderByDescending(x => x.Both).Select(x => x.A).FirstOrDefault();

    /// <summary>Puts in a new answer instead of the old one for the same sound.</summary>
    public static void Set(List<EarAnswer> all, Find f, Truth truth)
    {
        if (For(f, all) is { } old) all.Remove(old);
        all.Add(new(f.FromUtc, f.ToUtc, f.Loudest, f.Class, f.Trust, truth));
    }

    public static bool Right(Find f, Truth t) => t == (f.Trust == Trust.MaybeAnimal ? Truth.Animal : f.Class switch
    {
        SoundClass.Chainsaw => Truth.Chainsaw,
        SoundClass.Vehicle => Truth.Vehicle,
        SoundClass.Gunshot => Truth.Gunshot,
        SoundClass.Firecrackers => Truth.Firecrackers,
        SoundClass.Thunder => Truth.Thunder,
        _ => Truth.CannotTell
    });

    public static List<Score> Check(IReadOnlyList<Find> finds, IReadOnlyList<EarAnswer> all) =>
        [.. finds.Select(f => (F: f, T: For(f, all)?.Truth)).GroupBy(x => (x.F.Class, x.F.Trust)).OrderBy(g => g.Key.Class).ThenBy(g => g.Key.Trust).Select(g =>
        {
            var said = g.Where(x => x.T is not null and not Truth.CannotTell).ToList();
            var wrong = said.Where(x => !Right(x.F, x.T!.Value)).GroupBy(x => x.T!.Value).Select(w => (w.Key, w.Count())).OrderByDescending(w => w.Item2).ToList();
            return new Score(g.Key.Class, g.Key.Trust, g.Count(), said.Count, said.Count(x => Right(x.F, x.T!.Value)), wrong);
        })];

    /// <summary>The next sound worth playing: from the kind and rating with the fewest answers, so that something is soon known about each.</summary>
    public static Find? Next(IReadOnlyList<Find> finds, IReadOnlyList<EarAnswer> all) =>
        finds.GroupBy(f => (f.Class, f.Trust)).Select(g => (Done: g.Count(f => For(f, all) is not null), Open: g.FirstOrDefault(f => For(f, all) is null)))
            .Where(g => g.Open is not null).OrderBy(g => g.Done).ThenBy(g => g.Open!.FromUtc).FirstOrDefault().Open;
}
