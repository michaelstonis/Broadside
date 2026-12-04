using Broadside.Objects;

namespace Broadside.Viewer;

/// <summary>
/// A change made to the document outside the history that its recorded steps must be rebased over (#867): a peer's annotation change
/// an <see cref="AnnotationSyncSession"/> applied, or the effect of a step dropped from the history, which stays in the document. Each
/// container it changed comes with its state before and after, and the names (<c>NM</c>) of the annotations it touched.
/// </summary>
/// <remarks>Not a spec feature. The containers are COS dictionaries and arrays (ISO 32000-2 §7.3.6, §7.3.7); names are <c>NM</c> (§12.5.2, Table 166).</remarks>
internal sealed class ForeignChange
{
    private ForeignChange(IReadOnlyList<(CosObject Live, CosObject Before, CosObject After)> containers, IReadOnlySet<string> names)
    {
        Containers = containers;
        Names = names;
    }

    /// <summary>Gets each container the change changed, with its state before and after the change.</summary>
    public IReadOnlyList<(CosObject Live, CosObject Before, CosObject After)> Containers { get; }

    /// <summary>Gets the names of the annotations the change added, modified or removed.</summary>
    public IReadOnlySet<string> Names { get; }

    /// <summary>
    /// What changed between two captures of the same page (<see cref="StateEditStep.CapturePage"/>): a container captured before and
    /// not after (an annotation removed from the page) is compared with its live state.
    /// </summary>
    public static ForeignChange Between(CosSnapshot before, CosSnapshot after, Func<CosObject?, CosObject?> resolve)
    {
        Dictionary<CosObject, CosObject> later = after.ToDictionary();
        var containers = new List<(CosObject, CosObject, CosObject)>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<CosObject>(ReferenceEqualityComparer.Instance);
        foreach ((CosObject live, CosObject copy) in before.States)
        {
            seen.Add(live);
            bool kept = later.TryGetValue(live, out CosObject? next);
            next ??= CosSnapshot.Copy(live);
            if (!CosObject.DeepEquals(copy, next))
            {
                containers.Add((live, copy, next));
                AddName(names, copy, resolve);
            }
            else if (!kept)
            {
                AddName(names, copy, resolve); // an annotation taken off the page
            }
        }

        foreach ((CosObject live, CosObject copy) in after.States)
        {
            if (!seen.Contains(live))
            {
                AddName(names, copy, resolve); // an annotation put on the page
            }
        }

        return new ForeignChange(containers, names);
    }

    /// <summary>
    /// The effect of a step dropped from the history, which stays as it is: forward (before to after) for a step that was applied,
    /// backward for one on the redo stack, which never will be. Every built-in step a group holds, in the order it took effect.
    /// </summary>
    public static IEnumerable<ForeignChange> Effect(IEditStep step, bool applied, Func<CosObject?, CosObject?> resolve)
    {
        switch (step)
        {
            case StateEditStep state:
                CosSnapshot from = applied ? state.Before : state.After;
                Dictionary<CosObject, CosObject> to = (applied ? state.After : state.Before).ToDictionary();
                var containers = new List<(CosObject, CosObject, CosObject)>();
                foreach ((CosObject live, CosObject copy) in from.States)
                {
                    if (to.TryGetValue(live, out CosObject? next) && !CosObject.DeepEquals(copy, next))
                    {
                        containers.Add((live, copy, next));
                    }
                }

                yield return new ForeignChange(containers, HistoryRebase.ChangedNames(state, resolve));
                break;
            case GroupEditStep group:
                for (int i = 0; i < group.Steps.Count; i++)
                {
                    foreach (ForeignChange change in Effect(group.Steps[applied ? i : group.Steps.Count - 1 - i], applied, resolve))
                    {
                        yield return change;
                    }
                }

                break;
        }
    }

    private static void AddName(HashSet<string> names, CosObject copy, Func<CosObject?, CosObject?> resolve)
    {
        if (HistoryRebase.NameOf(copy, resolve) is { } name)
        {
            names.Add(name);
        }
    }
}

/// <summary>
/// Rebases a recorded step over changes made outside the history (#867), in the manner of an operational transform for the simple
/// cases: a step keeps the changes it did not make, so it can still be undone and redone. A step conflicts, and must be dropped, when
/// it added, modified or removed an annotation the change touched (by <c>NM</c>), or changed the same container entry.
/// </summary>
/// <remarks>
/// Not a spec feature. Annotation dictionaries (ISO 32000-2 §12.5.2) are taken whole; a page's <c>Annots</c> array (§7.7.3.3, Table
/// 31) is merged element by element, and the page dictionary entry by entry.
/// </remarks>
internal static class HistoryRebase
{
    private static readonly CosName NameKey = new("NM");

    /// <summary>
    /// Prepares the step's rebase over the changes, applied in order; the returned action commits it. <see langword="null"/>, with
    /// the reason, when the step conflicts with one of them. App-defined steps hold no state and are left as they are.
    /// </summary>
    public static Action? Prepare(IEditStep step, IReadOnlyList<ForeignChange> changes, Func<CosObject?, CosObject?> resolve, out string? reason)
    {
        reason = null;
        switch (step)
        {
            case StateEditStep state:
                return PrepareState(state, changes, resolve, out reason);
            case GroupEditStep group:
                var commits = new List<Action>(group.Steps.Count);
                for (int i = group.Steps.Count - 1; i >= 0; i--)
                {
                    if (Prepare(group.Steps[i], changes, resolve, out reason) is not { } commit)
                    {
                        return null;
                    }

                    commits.Add(commit);
                }

                return () => commits.ForEach(static commit => commit());
            default:
                return static () => { };
        }
    }

    /// <summary>The names of the annotations a step added, modified or removed.</summary>
    public static HashSet<string> ChangedNames(StateEditStep step, Func<CosObject?, CosObject?> resolve)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        Dictionary<CosObject, CosObject> after = step.After.ToDictionary();
        var seen = new HashSet<CosObject>(ReferenceEqualityComparer.Instance);
        foreach ((CosObject live, CosObject copy) in step.Before.States)
        {
            seen.Add(live);
            if ((!after.TryGetValue(live, out CosObject? next) || !CosObject.DeepEquals(copy, next)) && NameOf(copy, resolve) is { } name)
            {
                names.Add(name);
            }
        }

        foreach ((CosObject live, CosObject copy) in step.After.States)
        {
            if (!seen.Contains(live) && NameOf(copy, resolve) is { } name)
            {
                names.Add(name);
            }
        }

        return names;
    }

    /// <summary>The annotation name (<c>NM</c>) of a captured dictionary, or <see langword="null"/>.</summary>
    public static string? NameOf(CosObject copy, Func<CosObject?, CosObject?> resolve) =>
        copy is CosDictionary dictionary && resolve(dictionary.TryGetValue(NameKey, out CosObject? name) ? name : null) is CosString text
            ? text.DecodeText()
            : null;

    private static Action? PrepareState(StateEditStep step, IReadOnlyList<ForeignChange> changes, Func<CosObject?, CosObject?> resolve, out string? reason)
    {
        reason = null;
        HashSet<string> names = ChangedNames(step, resolve);
        foreach (ForeignChange change in changes)
        {
            if (change.Names.FirstOrDefault(names.Contains) is { } name)
            {
                reason = $"\"{step.Name}\" changed annotation {name}, which was changed since outside the edit history.";
                return null;
            }
        }

        var pages = new HashSet<CosObject>(step.Pages.Select(static page => page.Dictionary), ReferenceEqualityComparer.Instance);
        Dictionary<CosObject, CosObject> before = step.Before.ToDictionary();
        Dictionary<CosObject, CosObject> after = step.After.ToDictionary();

        // Rebased copies, made on first change so the step's own copies stay as they are until the commit.
        var newBefore = new Dictionary<CosObject, CosObject>(ReferenceEqualityComparer.Instance);
        var newAfter = new Dictionary<CosObject, CosObject>(ReferenceEqualityComparer.Instance);
        static CosObject? Working(Dictionary<CosObject, CosObject> copies, Dictionary<CosObject, CosObject> rebased, CosObject live)
        {
            if (rebased.TryGetValue(live, out CosObject? copy))
            {
                return copy;
            }

            if (!copies.TryGetValue(live, out CosObject? original))
            {
                return null;
            }

            copy = CosSnapshot.Copy(original);
            rebased[live] = copy;
            return copy;
        }

        foreach (ForeignChange change in changes)
        {
            foreach ((CosObject live, CosObject r0, CosObject r1) in change.Containers)
            {
                if (!before.ContainsKey(live) && !after.ContainsKey(live))
                {
                    continue; // the step does not hold the container
                }

                CosObject? b = Working(before, newBefore, live);
                CosObject? a = Working(after, newAfter, live);
                bool merged = (live, r0, r1) switch
                {
                    (CosDictionary, CosDictionary old, CosDictionary next) when pages.Contains(live) =>
                        b is CosDictionary bd && a is CosDictionary ad && MergeEntries(old, next, bd, ad),
                    (CosArray, CosArray old, CosArray next) => MergeArray(old, next, b as CosArray, a as CosArray),
                    _ => Replace(r1, b, a, newBefore, newAfter, live),
                };

                if (!merged)
                {
                    reason = $"\"{step.Name}\" changed what was changed since outside the edit history.";
                    return null;
                }
            }
        }

        if (newBefore.Count == 0 && newAfter.Count == 0)
        {
            return static () => { };
        }

        CosSnapshot rebasedBefore = step.Before.WithCopies(newBefore);
        CosSnapshot rebasedAfter = step.After.WithCopies(newAfter);
        return () => step.Rebase(rebasedBefore, rebasedAfter);
    }

    /// <summary>A container the step did not change takes the change's state whole; one it changed conflicts.</summary>
    private static bool Replace(
        CosObject next, CosObject? b, CosObject? a, Dictionary<CosObject, CosObject> newBefore, Dictionary<CosObject, CosObject> newAfter, CosObject live)
    {
        if (b is null || a is null || !CosObject.DeepEquals(b, a))
        {
            return false;
        }

        newBefore[live] = CosSnapshot.Copy(next);
        newAfter[live] = CosSnapshot.Copy(next);
        return true;
    }

    /// <summary>A page dictionary: each entry the change changed is taken when the step left it alone, or merged when both hold arrays.</summary>
    private static bool MergeEntries(CosDictionary old, CosDictionary next, CosDictionary b, CosDictionary a)
    {
        foreach (CosName key in old.Keys.Concat(next.Keys).Distinct().ToList())
        {
            CosObject? v0 = old.TryGetValue(key, out CosObject? x) ? x : null;
            CosObject? v1 = next.TryGetValue(key, out CosObject? y) ? y : null;
            if (CosObject.DeepEquals(v0, v1))
            {
                continue;
            }

            CosObject? vb = b.TryGetValue(key, out CosObject? p) ? p : null;
            CosObject? va = a.TryGetValue(key, out CosObject? q) ? q : null;
            if (CosObject.DeepEquals(vb, va))
            {
                Set(b, key, v1);
                Set(a, key, v1);
                continue;
            }

            if (v0 is CosArray or null && v1 is CosArray or null && vb is CosArray or null && va is CosArray or null)
            {
                // A direct Annots array the step created, or changed, and the change changed too: merge the elements.
                var mb = vb as CosArray ?? [];
                var ma = va as CosArray ?? [];
                if (!MergeArray((CosArray?)v0 ?? [], (CosArray?)v1 ?? [], mb, ma))
                {
                    return false;
                }

                if (vb is not null || mb.Count > 0)
                {
                    b[key] = mb;
                }

                if (va is not null || ma.Count > 0)
                {
                    a[key] = ma;
                }

                continue;
            }

            return false;
        }

        return true;
    }

    private static void Set(CosDictionary dictionary, CosName key, CosObject? value)
    {
        if (value is null)
        {
            dictionary.Remove(key);
        }
        else
        {
            dictionary[key] = CosSnapshot.Copy(value);
        }
    }

    /// <summary>
    /// An array, element by element: what the change removed goes from both states, what it inserted goes into both after the element
    /// that precedes it. An element the step added or removed itself, and the change too, conflicts. A missing state (an array the step
    /// created, or that was not there after it) is left missing.
    /// </summary>
    private static bool MergeArray(CosArray old, CosArray next, CosArray? b, CosArray? a)
    {
        var matched = new bool[old.Count];
        var inserted = new List<int>();
        for (int i = 0; i < next.Count; i++)
        {
            int at = -1;
            for (int j = 0; j < old.Count; j++)
            {
                if (!matched[j] && CosObject.DeepEquals(old[j], next[i]))
                {
                    at = j;
                    break;
                }
            }

            if (at < 0)
            {
                inserted.Add(i);
            }
            else
            {
                matched[at] = true;
            }
        }

        for (int j = 0; j < old.Count; j++)
        {
            if (matched[j])
            {
                continue;
            }

            int ib = IndexOf(b, old[j]);
            int ia = IndexOf(a, old[j]);
            if ((ib >= 0) != (ia >= 0))
            {
                return false; // the step added or removed the element the change removed
            }

            if (ib >= 0)
            {
                b!.RemoveAt(ib);
                a!.RemoveAt(ia);
            }
        }

        foreach (int i in inserted)
        {
            CosObject element = next[i];
            int ib = IndexOf(b, element);
            int ia = IndexOf(a, element);
            if (ib >= 0 || ia >= 0)
            {
                if ((ib >= 0) != (ia >= 0))
                {
                    return false;
                }

                continue;
            }

            Insert(b, next, i);
            Insert(a, next, i);
        }

        return true;
    }

    /// <summary>Inserts <c>next[index]</c> after the nearest element before it that the array holds, or first.</summary>
    private static void Insert(CosArray? array, CosArray next, int index)
    {
        if (array is null)
        {
            return;
        }

        int position = 0;
        for (int i = index - 1; i >= 0; i--)
        {
            int found = IndexOf(array, next[i]);
            if (found >= 0)
            {
                position = found + 1;
                break;
            }
        }

        array.Insert(position, CosSnapshot.Copy(next[index]));
    }

    private static int IndexOf(CosArray? array, CosObject element)
    {
        if (array is null)
        {
            return -1;
        }

        for (int i = 0; i < array.Count; i++)
        {
            if (CosObject.DeepEquals(array[i], element))
            {
                return i;
            }
        }

        return -1;
    }
}
