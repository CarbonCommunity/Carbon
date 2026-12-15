using Carbon.Validation.Metadata;

namespace Carbon.Validation;

/// <summary>
///     Aligns two builds of the same method body so instruction indexes recorded against the old
///     build (injection indexes, branch targets) can be re-anchored onto the new build. Uses a
///     patience-diff over position-independent instruction keys: unique keys shared by both sides
///     anchor the alignment, equal runs are matched greedily between anchors.
/// </summary>
internal sealed class IlAlignment
{
	private readonly IlInstruction[] _old;
	private readonly IlInstruction[] _new;
	private readonly int[] _map;
	private readonly bool _ignoreLocals;

	public IlAlignment(IlInstruction[] oldInstructions, IlInstruction[] newInstructions, bool ignoreLocals = false)
	{
		_ignoreLocals = ignoreLocals;
		_old = oldInstructions;
		_new = newInstructions;
		_map = new int[oldInstructions.Length];
		Array.Fill(_map, -1);
		Align(0, oldInstructions.Length, 0, newInstructions.Length);
		MatchStretchedBranches();
	}

	/// <summary>
	///     Branch keys hold a relative distance, so a branch over inserted code doesn't align by key;
	///     match it when its neighbour and its target both line up.
	/// </summary>
	private void MatchStretchedBranches()
	{
		for (var i = 0; i < _old.Length; i++)
		{
			if (_map[i] >= 0 || !_old[i].IsBranch)
			{
				continue;
			}

			var candidate = i > 0 && _map[i - 1] >= 0 ? _map[i - 1] + 1 : i + 1 < _old.Length && _map[i + 1] >= 0 ? _map[i + 1] - 1 : -1;
			if (candidate >= 0 && candidate < _new.Length && _new[candidate].IsBranch
			    && _new[candidate].Name.Split('.')[0] == _old[i].Name.Split('.')[0]
			    && Map(_old[i].BranchTarget) is >= 0 and var target && target == _new[candidate].BranchTarget)
			{
				_map[i] = candidate;
			}
		}
	}

	public bool IsIdentity
	{
		get
		{
			if (_old.Length != _new.Length)
			{
				return false;
			}

			for (var i = 0; i < _old.Length; i++)
			{
				if (_map[i] != i || _old[i].AlignmentKey != _new[i].AlignmentKey)
				{
					return false;
				}
			}

			return true;
		}
	}

	/// <summary>Maps an old instruction index to its new index, or -1 when it has no counterpart.</summary>
	public int Map(int oldIndex)
	{
		return oldIndex >= 0 && oldIndex < _map.Length ? _map[oldIndex] : -1;
	}

	/// <summary>
	///     Maps a local slot of the old build to the slot the same code uses in the new build, or -1
	///     when the aligned code doesn't agree on one. Needs an alignment that ignores locals.
	/// </summary>
	public int MapLocal(int oldLocal)
	{
		var votes = new Dictionary<int, int>();
		for (var i = 0; i < _old.Length; i++)
		{
			if (_map[i] >= 0 && _old[i].Local == oldLocal && _new[_map[i]].Local >= 0)
			{
				var local = _new[_map[i]].Local;
				votes[local] = votes.TryGetValue(local, out var count) ? count + 1 : 1;
			}
		}

		var winner = votes.OrderByDescending(x => x.Value).FirstOrDefault();
		return votes.Count > 0 && winner.Value * 10 >= votes.Values.Sum() * 8 ? winner.Key : -1;
	}

	/// <summary>
	///     Best-effort proposal for where a deleted instruction's position lands in the new body:
	///     the mapping of the next surviving instruction, so an injection lands ahead of the same
	///     surviving code.
	/// </summary>
	public int ProposeNearby(int oldIndex)
	{
		for (var i = oldIndex + 1; i < _map.Length; i++)
		{
			if (_map[i] >= 0)
			{
				return _map[i];
			}
		}

		for (var i = oldIndex - 1; i >= 0; i--)
		{
			if (_map[i] >= 0)
			{
				return _map[i] + 1;
			}
		}

		return -1;
	}

	/// <summary>
	///     How trustworthy the mapping of a single index is, judged by how well the surrounding
	///     instructions agree.
	/// </summary>
	public AlignmentConfidence GetConfidence(int oldIndex, int newIndex)
	{
		if (newIndex < 0)
		{
			return AlignmentConfidence.None;
		}

		const int window = 3;
		var compared = 0;
		var matched = 0;
		for (var delta = -window; delta <= window; delta++)
		{
			var oldAt = oldIndex + delta;
			var newAt = StepOverInserted(newIndex, delta);
			var oldInside = oldAt >= 0 && oldAt < _old.Length;
			var newInside = newAt >= 0 && newAt < _new.Length;
			if (!oldInside && !newInside)
			{
				continue;
			}

			compared++;
			if (oldInside && newInside && (_map[oldAt] == newAt || _old[oldAt].AlignmentKey == _new[newAt].AlignmentKey))
			{
				matched++;
			}
		}

		if (compared == 0 || matched == compared)
		{
			return AlignmentConfidence.High;
		}

		return matched * 10 >= compared * 7 ? AlignmentConfidence.Medium : AlignmentConfidence.Low;
	}

	private int StepOverInserted(int index, int delta)
	{
		var step = Math.Sign(delta);
		for (var remaining = Math.Abs(delta); remaining > 0; remaining--)
		{
			index += step;
			while (index >= 0 && index < _new.Length && IsInserted(index))
			{
				index += step;
			}
		}

		return index;
	}

	private bool IsInserted(int index)
	{
		var key = _new[index].AlignmentKey;
		if (key.Contains("Profiling.Profiler::BeginSample", StringComparison.Ordinal) || key.Contains("Profiling.Profiler::EndSample", StringComparison.Ordinal))
		{
			return true;
		}

		if (key.StartsWith("ldstr:", StringComparison.Ordinal) && index + 1 < _new.Length
		                                                       && _new[index + 1].AlignmentKey.Contains("Profiling.Profiler::BeginSample", StringComparison.Ordinal))
		{
			return true;
		}

		return IsDelegateCache(index);
	}

	/// <summary>
	///     Newer compilers cache static method group delegates: "ldsfld cache, dup, brtrue, pop" ahead
	///     of the creation and "dup, stsfld cache" after it.
	/// </summary>
	private bool IsDelegateCache(int index)
	{
		bool At(int position, string key)
		{
			return position >= 0 && position < _new.Length && _new[position].AlignmentKey.StartsWith(key, StringComparison.Ordinal);
		}

		bool Cache(int position, string opCode)
		{
			return At(position, opCode) && _new[position].AlignmentKey.Contains("/<>O::", StringComparison.Ordinal);
		}

		return Cache(index, "ldsfld:") || Cache(index, "stsfld:")
		       || (At(index, "dup") && (Cache(index - 1, "ldsfld:") || Cache(index + 1, "stsfld:")))
		       || (At(index, "brtrue") && Cache(index - 2, "ldsfld:"))
		       || (At(index, "pop") && Cache(index - 3, "ldsfld:"));
	}

	/// <summary>
	///     Dice similarity over instruction-key bigrams; used to spot renamed methods by their bodies.
	/// </summary>
	public static double BodySimilarity(IlInstruction[] left, IlInstruction[] right)
	{
		if (left.Length == 0 || right.Length == 0)
		{
			return left.Length == right.Length ? 1 : 0;
		}

		if (left.Length == 1 || right.Length == 1)
		{
			return left[0].AlignmentKey == right[0].AlignmentKey && left.Length == right.Length ? 1 : 0;
		}

		var bigrams = new Dictionary<(string, string), int>();
		for (var i = 0; i < left.Length - 1; i++)
		{
			var key = (left[i].AlignmentKey, left[i + 1].AlignmentKey);
			bigrams[key] = bigrams.TryGetValue(key, out var count) ? count + 1 : 1;
		}

		var common = 0;
		for (var i = 0; i < right.Length - 1; i++)
		{
			var key = (right[i].AlignmentKey, right[i + 1].AlignmentKey);
			if (bigrams.TryGetValue(key, out var count) && count > 0)
			{
				bigrams[key] = count - 1;
				common++;
			}
		}

		return 2.0 * common / (left.Length - 1 + right.Length - 1);
	}

	private string Key(IlInstruction instruction)
	{
		return _ignoreLocals ? instruction.LocalAgnosticKey : instruction.AlignmentKey;
	}

	private void Align(int oldStart, int oldEnd, int newStart, int newEnd)
	{
		while (true)
		{
			// Fast path: strip the common prefix and suffix first.
			while (oldStart < oldEnd && newStart < newEnd && Key(_old[oldStart]) == Key(_new[newStart]))
			{
				_map[oldStart++] = newStart++;
			}

			while (oldEnd > oldStart && newEnd > newStart && Key(_old[oldEnd - 1]) == Key(_new[newEnd - 1]))
			{
				_map[--oldEnd] = --newEnd;
			}

			if (oldStart >= oldEnd || newStart >= newEnd)
			{
				return;
			}

			// Patience step: anchor on keys unique within both windows.
			var oldUnique = CollectUnique(_old, oldStart, oldEnd);
			var newUnique = CollectUnique(_new, newStart, newEnd);
			var anchors = new List<(int OldIndex, int NewIndex)>();
			foreach (var (key, oldIndex) in oldUnique)
			{
				if (newUnique.TryGetValue(key, out var newIndex))
				{
					anchors.Add((oldIndex, newIndex));
				}
			}

			if (anchors.Count == 0)
			{
				return;
			}

			anchors.Sort((a, b) => a.OldIndex.CompareTo(b.OldIndex));
			var chain = LongestIncreasingChain(anchors);
			if (chain.Count == 0)
			{
				return;
			}

			var previousOld = oldStart;
			var previousNew = newStart;
			foreach (var (oldIndex, newIndex) in chain)
			{
				Align(previousOld, oldIndex, previousNew, newIndex);
				_map[oldIndex] = newIndex;
				previousOld = oldIndex + 1;
				previousNew = newIndex + 1;
			}

			oldStart = previousOld;
			newStart = previousNew;
		}
	}

	private Dictionary<string, int> CollectUnique(IlInstruction[] instructions, int start, int end)
	{
		var counts = new Dictionary<string, int>(end - start);
		var positions = new Dictionary<string, int>(end - start);
		for (var i = start; i < end; i++)
		{
			var key = Key(instructions[i]);
			counts[key] = counts.TryGetValue(key, out var count) ? count + 1 : 1;
			positions[key] = i;
		}

		var unique = new Dictionary<string, int>();
		foreach (var (key, count) in counts)
		{
			if (count == 1)
			{
				unique.Add(key, positions[key]);
			}
		}

		return unique;
	}

	private static List<(int OldIndex, int NewIndex)> LongestIncreasingChain(List<(int OldIndex, int NewIndex)> anchors)
	{
		// Anchors are sorted by OldIndex; find the longest chain with strictly increasing NewIndex.
		var tailIndexes = new List<int>();
		var previousAnchor = new int[anchors.Count];
		Array.Fill(previousAnchor, -1);

		for (var i = 0; i < anchors.Count; i++)
		{
			var value = anchors[i].NewIndex;
			var low = 0;
			var high = tailIndexes.Count;
			while (low < high)
			{
				var middle = (low + high) / 2;
				if (anchors[tailIndexes[middle]].NewIndex < value)
				{
					low = middle + 1;
				}
				else
				{
					high = middle;
				}
			}

			if (low > 0)
			{
				previousAnchor[i] = tailIndexes[low - 1];
			}

			if (low == tailIndexes.Count)
			{
				tailIndexes.Add(i);
			}
			else
			{
				tailIndexes[low] = i;
			}
		}

		var chain = new List<(int OldIndex, int NewIndex)>();
		if (tailIndexes.Count == 0)
		{
			return chain;
		}

		for (var at = tailIndexes[^1]; at >= 0; at = previousAnchor[at])
		{
			chain.Add(anchors[at]);
		}

		chain.Reverse();
		return chain;
	}
}
