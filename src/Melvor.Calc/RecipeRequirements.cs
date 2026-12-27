// SPDX-License-Identifier: MIT
using System.Text.Json;
using Melvor.Core.Data;
using Melvor.Core.Progress;

namespace Melvor.Calc;

public static class RecipeRequirements
{
    /// <summary>
    /// A recipe's Requirements and DisplayRequirements other than skill levels, checked against the save (the
    /// level is checked by the calculator at the level it computes for). Unknown kinds count as met; no save: all met.
    /// </summary>
    public static Func<GameObject, bool> OtherThanLevel(PlayerState? state) => o =>
    {
        if (state is null) return true;
        foreach (var key in new[] { "Requirements", "DisplayRequirements" })
            if (o.Json.TryGetProperty(key, out var reqs) && reqs.ValueKind == JsonValueKind.Array)
                foreach (var r in reqs.EnumerateArray())
                    if (!(r.TryGetProperty("Type", out var t) && t.GetString() == "MelvorBase:Level") && state.Check(r) == false)
                        return false;
        return true;
    };
}
