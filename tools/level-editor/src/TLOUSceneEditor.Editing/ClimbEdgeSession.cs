using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Editing;

/// <summary>
/// The Alt+click climb edge tool (no UI here, so it can be tested headless). A session holds chains of clicked points; every point, every chain break (Enter) and every
/// facing flip (F) is one command on the editor's normal UndoStack, so Ctrl+Z / Ctrl+Y walk back and forth through the points in the order they were made, across chains and
/// mixed with the move / rotate / hide edits. Finishing (Enter on an empty chain, Esc, leaving the tool) turns the chains into game-ready CoverEdge records
/// (tools/part1/p1_ledge_edges.py conventions) as ONE command on the FeatureDocument and drops the per-point commands.
/// </summary>
public sealed class ClimbEdgeSession
{
	public sealed class Chain
	{
		public readonly List<Vector3> Pts = new List<Vector3>();

		/// <summary>false = segments run in click order, true = reversed (p0 / p1 swapped, order reversed) so nf = (-dz, dx) faces the other side.</summary>
		public bool Rev;

		/// <summary>The facing was fixed from the camera side (at the second point) or by F.</summary>
		public bool RevSet;
	}

	public const float MaxPiece = 1.0f;
	public const float Cap = 0.3f;
	public const float TallRise = 1.6f;   // Part I: 0.85..1.15 m rises are plain (2,1,1,1); 2.0..2.6 m rises are (6,1,1,1) mains between (2,1,1,1) caps

	private readonly UndoStack _undo;

	public readonly List<Chain> Chains = new List<Chain> { new Chain() };

	public bool Finished { get; private set; }

	public event Action? Changed;

	/// <summary>Floor height below a world point (the side the player stands on); null = unknown (plain flags).</summary>
	public Func<Vector3, float?>? FloorAt;

	public ClimbEdgeSession(UndoStack undo)
	{
		_undo = undo;
	}

	public Chain Current => Chains[Chains.Count - 1];

	public int PointCount => Chains.Sum(c => c.Pts.Count);

	public bool HasAnything => PointCount > 0;

	public Vector3? LastPoint => Current.Pts.Count > 0 ? Current.Pts[Current.Pts.Count - 1] : null;

	private abstract class Cmd : IEditorCommand
	{
		protected readonly ClimbEdgeSession S;
		public string Description { get; }
		protected Cmd(ClimbEdgeSession s, string d) { S = s; Description = d; }
		public abstract void Apply();
		public abstract void Revert();
		public bool Owns(ClimbEdgeSession s) => S == s;
	}

	private sealed class PointCmd : Cmd
	{
		private readonly Vector3 _p;
		private readonly bool _prevRev, _prevRevSet, _newRev, _newRevSet;

		public PointCmd(ClimbEdgeSession s, Vector3 p, bool prevRev, bool prevRevSet, bool newRev, bool newRevSet) : base(s, "Climb edge point")
		{
			_p = p; _prevRev = prevRev; _prevRevSet = prevRevSet; _newRev = newRev; _newRevSet = newRevSet;
		}

		public override void Apply()
		{
			if (S.Finished) return;
			Chain c = S.Current;
			c.Pts.Add(_p);
			c.Rev = _newRev;
			c.RevSet = _newRevSet;
			S.Changed?.Invoke();
		}

		public override void Revert()
		{
			if (S.Finished) return;
			Chain c = S.Current;
			if (c.Pts.Count > 0) c.Pts.RemoveAt(c.Pts.Count - 1);
			c.Rev = _prevRev;
			c.RevSet = _prevRevSet;
			S.Changed?.Invoke();
		}
	}

	private sealed class BreakCmd : Cmd
	{
		public BreakCmd(ClimbEdgeSession s) : base(s, "Climb edge: next edge") { }

		public override void Apply()
		{
			if (S.Finished) return;
			S.Chains.Add(new Chain());
			S.Changed?.Invoke();
		}

		public override void Revert()
		{
			if (S.Finished) return;
			if (S.Chains.Count > 1) S.Chains.RemoveAt(S.Chains.Count - 1);
			S.Changed?.Invoke();
		}
	}

	private sealed class FlipCmd : Cmd
	{
		private readonly int _chain;
		private readonly bool _wasSet;

		public FlipCmd(ClimbEdgeSession s, int chain, bool wasSet) : base(s, "Climb edge: flip facing") { _chain = chain; _wasSet = wasSet; }

		public override void Apply()
		{
			if (S.Finished || _chain >= S.Chains.Count) return;
			S.Chains[_chain].Rev = !S.Chains[_chain].Rev;
			S.Chains[_chain].RevSet = true;
			S.Changed?.Invoke();
		}

		public override void Revert()
		{
			if (S.Finished || _chain >= S.Chains.Count) return;
			S.Chains[_chain].Rev = !S.Chains[_chain].Rev;
			S.Chains[_chain].RevSet = _wasSet;
			S.Changed?.Invoke();
		}
	}

	private void Do(IEditorCommand c)
	{
		c.Apply();
		_undo.Record(c);
	}

	/// <summary>Alt+click: the next point of the current chain. The facing is fixed from the camera side when the first segment appears. False = ignored (same spot).</summary>
	public bool AddPoint(Vector3 p, Vector3 camera)
	{
		if (Finished) return false;
		Chain c = Current;
		if (c.Pts.Count > 0 && (c.Pts[c.Pts.Count - 1] - p).LengthSquared() < 0.0004f) return false;
		bool rev = c.Rev, set = c.RevSet;
		if (c.Pts.Count == 1 && !c.RevSet)
		{
			Vector3 a = c.Pts[0];
			Vector3 d = p - a;
			Vector3 nf = new Vector3(-d.Z, 0f, d.X);
			Vector3 toCam = camera - (a + p) * 0.5f;
			rev = nf.X * toCam.X + nf.Z * toCam.Z < 0f;
			set = true;
		}
		Do(new PointCmd(this, p, c.Rev, c.RevSet, rev, set));
		return true;
	}

	/// <summary>Enter. Current chain has points: close it and start the next (true = continue). Current chain empty ("Enter twice"): returns false = the caller finishes the tool.</summary>
	public bool Enter()
	{
		if (Finished) return false;
		if (Current.Pts.Count == 0) return false;
		Do(new BreakCmd(this));
		return true;
	}

	/// <summary>F: flip the facing of the current chain (or the previous one when the current is still empty).</summary>
	public bool Flip()
	{
		if (Finished) return false;
		int i = Chains.Count - 1;
		if (Chains[i].Pts.Count == 0 && i > 0) i--;
		if (Chains[i].Pts.Count < 2) return false;
		Do(new FlipCmd(this, i, Chains[i].RevSet));
		return true;
	}

	private static bool SameXZ(Vector3 a, Vector3 b) => (a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z) < 1e-6f;

	/// <summary>The segments of a chain in emission order, endpoints already swapped for Rev: nf = (-dz, dx) of (p1 - p0).</summary>
	public static List<(Vector3 P0, Vector3 P1)> Segments(Chain c)
	{
		List<(Vector3, Vector3)> s = new List<(Vector3, Vector3)>();
		for (int i = 0; i + 1 < c.Pts.Count; i++)
		{
			if (!SameXZ(c.Pts[i], c.Pts[i + 1])) s.Add((c.Pts[i], c.Pts[i + 1]));
		}
		if (c.Rev)
		{
			s.Reverse();
			for (int i = 0; i < s.Count; i++) s[i] = (s[i].Item2, s[i].Item1);
		}
		return s;
	}

	public static Vector3 Facing(Vector3 p0, Vector3 p1)
	{
		Vector3 d = p1 - p0;
		Vector3 n = new Vector3(-d.Z, 0f, d.X);
		float l = n.Length();
		return l < 1e-6f ? new Vector3(0f, 0f, 1f) : n / l;
	}

	/// <summary>Game-ready records for every chain with a segment: pieces &lt;= 1 m, nf = (-dz, dx), nup = (0,1,0), prev / next links inside the chain (absolute from baseIndex).
	/// Flags per rise (edge height above the floor on the player's side): plain (2,1,1,1) below 1.6 m; (6,1,1,1) mains with (2,1,1,1) caps at the two chain ends from there on.</summary>
	public List<CoverEdge> Build(int baseIndex, out List<string> notes)
	{
		notes = new List<string>();
		List<CoverEdge> all = new List<CoverEdge>();
		int chainNo = 0;
		foreach (Chain c in Chains)
		{
			List<(Vector3 P0, Vector3 P1)> segs = Segments(c);
			if (segs.Count == 0) continue;
			chainNo++;
			List<bool> tall = new List<bool>();
			foreach (var sg in segs)
			{
				Vector3 mid = (sg.P0 + sg.P1) * 0.5f;
				float? floor = FloorAt?.Invoke(mid + Facing(sg.P0, sg.P1) * 0.5f);
				float rise = floor.HasValue ? mid.Y - floor.Value : 1f;
				tall.Add(rise >= TallRise);
				if (floor.HasValue && rise > 2.7f) notes.Add($"chain {chainNo}: rise {rise:0.0} m is above Part I's 2.6 m climbs");
				if (!floor.HasValue) notes.Add($"chain {chainNo}: no floor found on the player side, plain flags used");
			}
			int first = all.Count;
			for (int i = 0; i < segs.Count; i++)
			{
				var (p0, p1) = segs[i];
				Vector3 nf = Facing(p0, p1);
				float len = (p1 - p0).Length();
				float capA = tall[i] && i == 0 ? MathF.Min(Cap, len * 0.25f) : 0f;
				float capB = tall[i] && i == segs.Count - 1 ? MathF.Min(Cap, len * 0.25f) : 0f;
				int nMain = Math.Max(1, (int)MathF.Ceiling((len - capA - capB) / MaxPiece - 0.001f));
				List<(float T0, float T1, byte F0)> parts = new List<(float, float, byte)>();
				float stepT = (len - capA - capB) / nMain / len;
				float t = 0f;
				if (capA > 0f) { parts.Add((0f, capA / len, 2)); t = capA / len; }
				for (int k = 0; k < nMain; k++)
				{
					float t1 = k == nMain - 1 ? 1f - capB / len : t + stepT;
					parts.Add((t, t1, (byte)(tall[i] ? 6 : 2)));
					t = t1;
				}
				if (capB > 0f) parts.Add((1f - capB / len, 1f, 2));
				foreach (var pt in parts)
				{
					all.Add(new CoverEdge
					{
						P0 = Vector3.Lerp(p0, p1, pt.T0),
						P1 = Vector3.Lerp(p0, p1, pt.T1),
						NUp = Vector3.UnitY,
						NFace = nf,
						Flags0 = pt.F0, Flags1 = 1, Flags2 = 1, Flags3 = 1,
						Src = 4
					});
				}
			}
			for (int k = first; k < all.Count; k++)
			{
				all[k].PrevIndex = k > first ? (ushort)(baseIndex + k - 1) : ushort.MaxValue;
				all[k].NextIndex = k < all.Count - 1 ? (ushort)(baseIndex + k + 1) : ushort.MaxValue;
			}
		}
		return all;
	}

	/// <summary>Lines for the viewport. Kind 0 placed segment, 1 live preview, 2 facing arrow, 3 point marker.</summary>
	public List<(Vector3 A, Vector3 B, int Kind)> OverlayLines(Vector3? hover)
	{
		List<(Vector3, Vector3, int)> l = new List<(Vector3, Vector3, int)>();
		foreach (Chain c in Chains)
		{
			foreach (Vector3 p in c.Pts) l.Add((p, p + new Vector3(0f, 0.25f, 0f), 3));
			foreach (var sg in Segments(c))
			{
				l.Add((sg.P0, sg.P1, 0));
				Vector3 m = (sg.P0 + sg.P1) * 0.5f;
				Vector3 n = Facing(sg.P0, sg.P1);
				Vector3 tip = m + n * 0.35f;
				Vector3 side = Vector3.Normalize(sg.P1 - sg.P0 + new Vector3(0f, 1e-6f, 0f)) * 0.08f;
				l.Add((m, tip, 2));
				l.Add((tip, tip - n * 0.1f + side, 2));
				l.Add((tip, tip - n * 0.1f - side, 2));
			}
		}
		if (hover.HasValue && LastPoint.HasValue) l.Add((LastPoint.Value, hover.Value, 1));
		return l;
	}

	/// <summary>Turns the chains into edges on the document (one undo step) and removes the per-point commands. Returns the number of edge records added.</summary>
	public int Finish(FeatureDocument doc, out List<string> notes)
	{
		notes = new List<string>();
		if (Finished) return 0;
		int baseIndex = doc.Features?.Edges.Count ?? 0;
		List<CoverEdge> made = Build(baseIndex, out notes);
		Finished = true;
		_undo.RemoveWhere(c => c is Cmd k && k.Owns(this));
		if (made.Count > 0) doc.AppendEdges(made, $"Add {made.Count} climb edge piece(s)");
		Changed?.Invoke();
		return made.Count;
	}
}
