using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Editing;

namespace TLOUSceneEditor;

/// <summary>Headless check of the climb edge tool: <c>TLOUSceneEditor.exe --selftest-edges [repo-with-tools/maps/data]</c>. Report in logs\selftest-edges.txt, exit code 0 = all passed.</summary>
public static class EdgeSelfTest
{
	public static int Run(string? repo)
	{
		StringBuilder rep = new StringBuilder();
		int fail = 0;
		void Check(bool ok, string what)
		{
			if (!ok) fail++;
			string line = (ok ? "PASS " : "FAIL ") + what;
			rep.AppendLine(line);
			try { Console.WriteLine(line); } catch { }
		}

		Vector3 cam = new Vector3(0f, 1.7f, -5f);          // looks +z at a wall edge at z = 0: the player side is -z
		UndoStack undo = new UndoStack();
		FeatureDocument doc = new FeatureDocument();
		doc.AttachUndo(undo);
		doc.Load(new FeatureDbInfo());
		ClimbEdgeSession s = new ClimbEdgeSession(undo) { FloorAt = p => 0f };

		// chain 1: three clicks west -> east at y 1.1 (polyline: 2 segments)
		Check(s.AddPoint(new Vector3(0f, 1.1f, 0f), cam), "first point placed");
		Check(!s.AddPoint(new Vector3(0.001f, 1.1f, 0f), cam), "same spot ignored");
		Check(s.AddPoint(new Vector3(2.5f, 1.1f, 0f), cam), "second point placed");
		Check(s.AddPoint(new Vector3(2.5f, 1.1f, 1.0f), cam), "third point extends the chain");
		Check(s.PointCount == 3 && s.Chains.Count == 1, "3 points in 1 chain");
		var seg = ClimbEdgeSession.Segments(s.Current);
		Check(seg.Count == 2, "2 segments");
		Vector3 nf = ClimbEdgeSession.Facing(seg[1].P0, seg[1].P1);   // chain emitted reversed: the first clicked segment is last
		Check(Vector3.Dot(nf, cam - (seg[1].P0 + seg[1].P1) * 0.5f) > 0f, $"first clicked segment faces the camera side (nf {nf.X:0.##},{nf.Z:0.##})");
		// Enter -> next chain; Enter again with nothing added -> finish
		Check(s.Enter(), "Enter with points starts a new chain");
		Check(s.Chains.Count == 2 && s.Current.Pts.Count == 0, "new empty chain");
		// chain 2 from the other side: camera at +z looking back, same wall points reversed in click order
		Vector3 cam2 = new Vector3(10f, 1.7f, 5f);
		s.AddPoint(new Vector3(5f, 1.1f, 0f), cam2);
		s.AddPoint(new Vector3(7f, 1.1f, 0f), cam2);
		var seg2 = ClimbEdgeSession.Segments(s.Current);
		Vector3 nf2 = ClimbEdgeSession.Facing(seg2[0].P0, seg2[0].P1);
		Check(Vector3.Dot(nf2, cam2 - (seg2[0].P0 + seg2[0].P1) * 0.5f) > 0f, $"second chain faces ITS camera side (nf {nf2.X:0.##},{nf2.Z:0.##}), opposite of chain 1");
		bool flipped = s.Flip();
		var seg2f = ClimbEdgeSession.Segments(s.Current);
		Check(flipped && Vector3.Dot(ClimbEdgeSession.Facing(seg2f[0].P0, seg2f[0].P1), nf2) < 0f, "F flips the facing");

		// undo: flip, point, point(2nd of chain 2), break, points of chain 1 ... all through the one UndoStack
		undo.Undo();
		Check(Vector3.Dot(ClimbEdgeSession.Facing(ClimbEdgeSession.Segments(s.Current)[0].P0, ClimbEdgeSession.Segments(s.Current)[0].P1), nf2) > 0f, "undo restores the facing");
		undo.Undo();
		Check(s.Current.Pts.Count == 1 && s.Chains.Count == 2, "undo removes the second point of chain 2");
		undo.Undo();
		Check(s.Current.Pts.Count == 0 && s.Chains.Count == 2, "undo removes the first point of chain 2");
		undo.Undo();
		Check(s.Chains.Count == 1 && s.Current.Pts.Count == 3, "undo of Enter goes back into chain 1");
		undo.Undo();
		Check(s.Current.Pts.Count == 2, "undo goes back through chain 1 (3 -> 2 points)");
		undo.Redo();
		undo.Redo();
		Check(s.Chains.Count == 2 && s.Current.Pts.Count == 0, "redo x2 = third point + Enter again");
		undo.Redo();
		undo.Redo();
		Check(s.Current.Pts.Count == 2, "redo re-places chain 2");
		Check(!s.Enter() == false, "Enter on a chain with points starts the next");
		Check(!s.Enter(), "Enter twice (no new point) = finish");
		// finishing -> one undo step on the document
		doc.Features!.Edges.Add(new CoverEdge { P0 = new Vector3(100, 0, 0), P1 = new Vector3(101, 0, 0) });
		int before = doc.Features.Edges.Count;
		int made = s.Finish(doc, out List<string> notes);
		Check(made > 0 && doc.Features.Edges.Count == before + made, $"finish added {made} pieces after the existing {before}");
		Check(undo.NextUndoDescription != null && undo.NextUndoDescription.StartsWith("Add "), "undo top = ONE 'Add N climb edge piece(s)' step (point commands dropped)");
		List<CoverEdge> added = doc.Features.Edges.Skip(before).ToList();
		Check(added.All(e => (e.P1 - e.P0).Length() <= 1.0005f), "every piece <= 1 m");
		Check(added.All(e => e.NUp == Vector3.UnitY && e.Src == 4 && e.Flags1 == 1 && e.Flags2 == 1 && e.Flags3 == 1), "nup (0,1,0), flags1..3 = 1, source = user");
		Check(added.All(e => e.Flags0 == 2), "rise 1.1 m -> plain (2,1,1,1)");
		Check(added.All(e => { Vector3 d = e.P1 - e.P0; Vector3 n = new Vector3(-d.Z, 0f, d.X); n = Vector3.Normalize(n); return (n - e.NFace).Length() < 1e-3f; }), "nf = (-dz, dx) of every piece");
		Check(added[0].PrevIndex == ushort.MaxValue && added[0].NextIndex == before + 1 && added[1].PrevIndex == before, "prev / next chain links are absolute");
		int chainEnds = added.Count(e => e.NextIndex == ushort.MaxValue);
		Check(chainEnds == 2, "two chains = two chain ends");
		undo.Undo();
		Check(doc.Features.Edges.Count == before, "Ctrl+Z removes the whole batch");
		undo.Redo();
		Check(doc.Features.Edges.Count == before + made, "Ctrl+Y brings it back");

		// tall rise: 2.4 m -> (6,1,1,1) mains between (2,1,1,1) caps
		UndoStack u2 = new UndoStack();
		FeatureDocument d2 = new FeatureDocument();
		d2.AttachUndo(u2);
		d2.Load(new FeatureDbInfo());
		ClimbEdgeSession t = new ClimbEdgeSession(u2) { FloorAt = p => p.Y - 2.4f };
		t.AddPoint(new Vector3(0, 2.4f, 0), cam);
		t.AddPoint(new Vector3(3.0f, 2.4f, 0), cam);
		t.Finish(d2, out _);
		List<CoverEdge> tall = d2.Features!.Edges;
		Check(tall.Count >= 4 && tall[0].Flags0 == 2 && tall[^1].Flags0 == 2 && tall.Skip(1).Take(tall.Count - 2).All(e => e.Flags0 == 6), $"2.4 m rise: cap(2) + {tall.Count - 2} mains(6) + cap(2)");
		Check(tall.All(e => (e.P1 - e.P0).Length() <= 1.0005f), "tall pieces <= 1 m");
		Check(Math.Abs(tall.Sum(e => (e.P1 - e.P0).Length()) - 3.0f) < 1e-3f, "pieces cover the whole 3 m");

		// generated edges are read-only
		doc.Features.Edges.Add(new CoverEdge { P0 = Vector3.Zero, P1 = Vector3.UnitX, Src = 3 });
		int gi = doc.Features.Edges.Count - 1;
		doc.MoveEndpointWelded(gi, false, new Vector3(9, 9, 9));
		doc.DeleteEdge(gi);
		Check(doc.Features.Edges.Count == gi + 1 && doc.Features.Edges[gi].P0 == Vector3.Zero, "generated edge cannot be moved or deleted");

		// shipped set + user file round trip
		if (repo != null && File.Exists(ShippedEdges.PakJson(repo, "p1-bookstore")))
		{
			string tmp = Path.Combine(Path.GetTempPath(), "edge-selftest-" + Environment.ProcessId);
			Directory.CreateDirectory(Path.Combine(tmp, "tools", "maps", "data"));
			FeatureDbInfo? db = ShippedEdges.Load(repo, tmp, "p1-bookstore", out string note);
			Check(db != null, "p1-bookstore merged featuredb loads: " + note);
			if (db != null)
			{
				int[] bySrc = new int[5];
				foreach (CoverEdge e in db.Edges) bySrc[e.Src]++;
				Check(db.Edges.Count > 1188 && bySrc[0] == 1188 && bySrc[3] > 0 && bySrc[2] > 0, $"sources: stock {bySrc[0]}, rails/windows {bySrc[1]}, pile {bySrc[2]}, ledges {bySrc[3]}");
				CoverEdge? l0 = db.Edges.FirstOrDefault(e => e.Src == 3);
				Check(l0 != null && Math.Abs(l0.P0.Y - 1.209f) < 0.01f, "first ledge edge is the measured ledge 1 (y 1.209)");
				db.Edges.AddRange(added);   // user edges with absolute links of a different base
				int first = db.Edges.Count - added.Count;
				for (int i = first; i < db.Edges.Count; i++)
				{
					CoverEdge e = db.Edges[i];
					if (e.PrevIndex != ushort.MaxValue) e.PrevIndex = (ushort)(e.PrevIndex - before + first);
					if (e.NextIndex != ushort.MaxValue) e.NextIndex = (ushort)(e.NextIndex - before + first);
				}
				string? f = ShippedEdges.SaveUser(tmp, "p1-bookstore", db);
				Check(f != null && File.Exists(f), "user edges file written");
				FeatureDbInfo? back = ShippedEdges.Load(repo, tmp, "p1-bookstore", out string note2);
				int userBack = back?.Edges.Count(e => e.Src == 4) ?? 0;
				Check(back != null && userBack == added.Count, $"user edges round trip: {userBack} of {added.Count}");
				if (back != null && userBack > 0)
				{
					CoverEdge a = back.Edges.First(e => e.Src == 4);
					Check(a.PrevIndex == ushort.MaxValue && back.Edges[a.NextIndex].Src == 4, "user chain links re-based after the merged set");
				}
			}
			try { Directory.Delete(tmp, true); } catch { }
		}
		else
		{
			rep.AppendLine("SKIP shipped set (no repo with data/p1-bookstore-pak.json passed)");
		}

		rep.AppendLine(fail == 0 ? "ALL PASSED" : $"{fail} FAILED");
		try { Console.WriteLine(fail == 0 ? "ALL PASSED" : $"{fail} FAILED"); } catch { }
		try
		{
			Directory.CreateDirectory(AppPaths.LogDirectory);
			File.WriteAllText(Path.Combine(AppPaths.LogDirectory, "selftest-edges.txt"), rep.ToString());
		}
		catch { }
		return fail == 0 ? 0 : 1;
	}
}
