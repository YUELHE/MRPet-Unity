using System.Collections.Generic;

internal sealed class IdleActionSelector
{
    internal readonly struct Candidate
    {
        public readonly PetPreview.Action Action;
        public readonly float Weight;
        public readonly string[] Tags;

        public Candidate(PetPreview.Action action, float weight, string[] tags)
        {
            Action = action;
            Weight = weight;
            Tags = tags;
        }
    }

    private const double CooldownSeconds = 90;
    private readonly List<Candidate> candidates;
    private readonly List<Candidate> eligible = new();
    private readonly Dictionary<PetPreview.Action, double> readyAt = new();
    private Candidate previous;

    public IdleActionSelector(List<Candidate> candidates) => this.candidates = candidates;

    public void RecordPlayback(PetPreview.Action action, double now) => readyAt[action] = now + CooldownSeconds;

    public bool TryChoose(double now, float random, out Candidate selected)
    {
        eligible.Clear();
        float totalWeight = 0f;
        foreach (Candidate candidate in candidates)
        {
            if (candidate.Action == previous.Action ||
                (readyAt.TryGetValue(candidate.Action, out double ready) && now < ready) ||
                Conflicts(previous.Tags, candidate.Tags))
            {
                continue;
            }
            eligible.Add(candidate);
            totalWeight += candidate.Weight;
        }

        selected = default;
        if (eligible.Count == 0)
        {
            return false;
        }

        selected = eligible[^1];
        float remaining = random * totalWeight;
        foreach (Candidate candidate in eligible)
        {
            remaining -= candidate.Weight;
            if (remaining < 0f)
            {
                selected = candidate;
                break;
            }
        }
        previous = selected;
        RecordPlayback(selected.Action, now);
        return true;
    }

    private static bool Conflicts(string[] a, string[] b)
    {
        if (a == null)
        {
            return false;
        }

        foreach (string tag in a)
        {
            string opposing = tag switch
            {
                "sleep" => "dance",
                "dance" => "sleep",
                "eat" => "workout",
                "workout" => "eat",
                "shy" => "angry",
                "angry" => "shy",
                _ => null
            };
            if (opposing != null && System.Array.IndexOf(b, opposing) >= 0)
            {
                return true;
            }
        }
        return false;
    }
}
