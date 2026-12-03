using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Viewport;

/// <summary>Live part of the Game view: models and copies of them (real shaders), the editor's marker meshes and lines, edited level meshes.
/// Messages go through a second shared block; live.h reads them.</summary>
public sealed partial class GameView
{
	private const int LiveSize = 64 << 20, LiveHead = 4096, MaxCopies = 8192 - MaxLit;

	private sealed class Model
	{
		public int Id = -1;
		public bool Failed;
		public int First, Count;
		public Matrix4x4[] M = Array.Empty<Matrix4x4>();
	}

	private MemoryMappedFile? _liveMap;
	private MemoryMappedViewAccessor? _live;
	private readonly Dictionary<string, Model> _models = new Dictionary<string, Model>(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<(object, int), int> _slots = new Dictionary<(object, int), int>();
	private readonly Stack<int> _freeSlots = new Stack<int>();
	private readonly Dictionary<int, (int Src, Matrix4x4 M)> _copies = new Dictionary<int, (int, Matrix4x4)>();
	private readonly Dictionary<int, long> _sentMeshes = new Dictionary<int, long>();
	private readonly List<(object Key, Model Model, Matrix4x4 World)> _want = new List<(object, Model, Matrix4x4)>();
	private readonly Queue<byte[]> _later = new Queue<byte[]>();
	private int _nextSlot, _nextModel, _lineVersion = -1, _instHash;
	private bool _instSent;

	/// <summary>Placed objects drawn with the game's shaders / marker meshes / lines of the editor drawn now.</summary>
	public int LiveModels { get; private set; }

	public int LiveMeshes { get; private set; }

	public int LiveLines { get; private set; }

	/// <summary>Level pieces drawn with an edited mesh; time the last collection of live objects took.</summary>
	public int Edited { get; private set; }

	public double LiveSyncMs { get; internal set; }

	/// <summary>Models still being read from the game.</summary>
	public static int ModelsWaiting => GameViewModels.Waiting;

	public static string ModelState(string art) => GameViewModels.Known(art);

	private void OpenLive(string name)
	{
		_liveMap = MemoryMappedFile.CreateNew(name + "-m", LiveSize);
		_live = _liveMap.CreateViewAccessor();
		GameViewModels.Setup(Folder, Cache, TextureDictionary.GameMainDir);
	}

	private void CloseLive()
	{
		MemoryMappedViewAccessor? l = _live;
		MemoryMappedFile? m = _liveMap;
		_live = null;
		_liveMap = null;
		l?.Dispose();
		m?.Dispose();
	}

	/// <summary>Starts collecting this tick's objects. False = the program has not taken the last message yet.</summary>
	internal bool BeginLive()
	{
		_want.Clear();
		_lit.Clear();
		LivePosed = 0;
		return Ready && _live != null && !_closed && _live.ReadUInt32(0) == _live.ReadUInt32(4);
	}

	/// <summary>An object with a model: true = it is drawn with the game's shaders (or will be in a moment and has no other picture).</summary>
	internal bool Place(object key, string art, Matrix4x4 world, string? own = null)
	{
		string? baked = own != null ? null : BakedFolder(art, world);
		string id = baked ?? (own != null ? art + "|" + own : art);   // own = a copy of the model for one object only
		if (!_models.TryGetValue(id, out Model? m))
		{
			GameViewModels.State s = baked != null ? GameViewModels.State.Ready : GameViewModels.Ask(art);
			if (s == GameViewModels.State.Reading)
			{
				return false;
			}
			_models[id] = m = new Model { Failed = s == GameViewModels.State.Failed || _nextModel >= 256 };
			if (!m.Failed)
			{
				m.Id = _nextModel++;
				string dir = baked ?? GameViewModels.Dir(art);
				byte[] d = File.ReadAllBytes(Path.Combine(dir, "draws.bin"));
				m.M = new Matrix4x4[BitConverter.ToInt32(d, 0)];
				Matrix4x4 pivot = Matrix4x4.Identity;
				if (LevelPrefabs.IsArt(art))
				{
					Newtonsoft.Json.Linq.JArray p = (Newtonsoft.Json.Linq.JArray)Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(LevelPrefabs.JsonPath(LevelPrefabs.NameOf(art))))["pivot"]!;
					pivot = Matrix4x4.CreateTranslation(-(float)p[0], -(float)p[1], -(float)p[2]);
				}
				for (int i = 0; i < m.M.Length; i++)
				{
					ReadOnlySpan<float> q = MemoryMarshal.Cast<byte, float>(d.AsSpan(8 + 1164 * i + 972, 64));
					m.M[i] = new Matrix4x4(q[0], q[4], q[8], 0, q[1], q[5], q[9], 0, q[2], q[6], q[10], 0, q[3], q[7], q[11], 1) * pivot;
				}
				byte[] name = Encoding.Default.GetBytes(dir.Replace('\\', '/') + "\0");
				_later.Enqueue(Message(1, w =>
				{
					w.Write(m.Id);
					w.Write(name);
				}));
			}
		}
		if (m.Failed || m.M.Length == 0)
		{
			return false;
		}
		if (m.Count == 0)
		{
			uint st = _live!.ReadUInt32(16 + 12 * m.Id + 8);
			if (st == 3)
			{
				m.Failed = true;
			}
			if (st != 2)
			{
				return false;
			}
			m.First = (int)_live.ReadUInt32(16 + 12 * m.Id);
			m.Count = (int)_live.ReadUInt32(16 + 12 * m.Id + 4);
		}
		_want.Add((key, m, world));
		return true;
	}

	private static byte[] Message(uint op, Action<BinaryWriter> body)
	{
		using MemoryStream s = new MemoryStream();
		using BinaryWriter w = new BinaryWriter(s);
		w.Write(op);
		w.Write(0u);
		body(w);
		w.Flush();
		int n = (int)s.Length - 8;
		while ((s.Length & 3) != 0)
		{
			w.Write((byte)0);
		}
		s.Position = 4;
		w.Write(n);
		w.Flush();
		return s.ToArray();
	}

	private static void Write(BinaryWriter w, in Matrix4x4 t)
	{
		w.Write(t.M11); w.Write(t.M21); w.Write(t.M31); w.Write(t.M41);
		w.Write(t.M12); w.Write(t.M22); w.Write(t.M32); w.Write(t.M42);
		w.Write(t.M13); w.Write(t.M23); w.Write(t.M33); w.Write(t.M43);
	}

	private IReadOnlyList<float[]> _lamps = Array.Empty<float[]>();

	/// <summary>The editor's own lamps: sent when they changed (message 12).</summary>
	internal void SendLamps(IReadOnlyList<float[]> l)
	{
		if (l.Count == _lamps.Count && l.Zip(_lamps).All(p => p.First.AsSpan().SequenceEqual(p.Second)))
		{
			return;
		}
		_lamps = l.Select(x => (float[])x.Clone()).ToList();
		_later.Enqueue(Message(12, w =>
		{
			w.Write(_lamps.Count);
			foreach (float[] f in _lamps)
			{
				w.Write(MemoryMarshal.AsBytes(f.AsSpan()));
			}
		}));
	}

	/// <summary>Sends everything that changed since the last call.</summary>
	internal void EndLive(List<(Mirror.CpuMesh Mesh, uint Rgba, int Style, Matrix4x4 World)>? meshes)
	{
		EndLit();
		// copies of models
		List<(int Slot, int Src, Matrix4x4 M)> ch = new List<(int, int, Matrix4x4)>();
		HashSet<(object, int)> live = new HashSet<(object, int)>();
		foreach ((object key, Model m, Matrix4x4 world) in _want)
		{
			for (int j = 0; j < m.Count && j < m.M.Length; j++)
			{
				live.Add((key, j));
				if (!_slots.TryGetValue((key, j), out int slot))
				{
					if (_freeSlots.Count == 0 && _nextSlot >= MaxCopies)
					{
						continue;
					}
					slot = _freeSlots.Count > 0 ? _freeSlots.Pop() : _nextSlot++;
					_slots[(key, j)] = slot;
				}
				Matrix4x4 w = m.M[j] * world;
				if (!_copies.TryGetValue(slot, out (int Src, Matrix4x4 M) was) || was.Src != m.First + j || was.M != w)
				{
					_copies[slot] = (m.First + j, w);
					ch.Add((slot, m.First + j, w));
				}
			}
		}
		foreach (KeyValuePair<(object, int), int> s in _slots.Where(s => !live.Contains(s.Key)).ToList())
		{
			_slots.Remove(s.Key);
			_copies.Remove(s.Value);
			_freeSlots.Push(s.Value);
			if (ch.All(c => c.Slot != s.Value))
			{
				ch.Add((s.Value, -1, default));
			}
		}
		LiveModels = _want.Count;
		if (ch.Count > 0)
		{
			_later.Enqueue(Message(2, w =>
			{
				w.Write(ch.Count);
				foreach ((int slot, int src, Matrix4x4 m) in ch)
				{
					w.Write(slot);
					w.Write(src);
					Write(w, m);
				}
			}));
		}
		if (meshes != null)
		{
			HashCode h = default;
			long now = Environment.TickCount64;
			foreach ((Mirror.CpuMesh mesh, uint rgba, int style, Matrix4x4 world) in meshes)
			{
				h.Add(mesh.Id);
				h.Add(rgba);
				h.Add(style);
				h.Add(world);
				mesh.Seen = now;
				if (!_sentMeshes.ContainsKey(mesh.Id))
				{
					_later.Enqueue(Message(3, w =>
					{
						w.Write(Slot(mesh.Id));
						w.Write(mesh.Verts.Length / 6);
						w.Write(mesh.Idx.Length);
						w.Write(MemoryMarshal.AsBytes(mesh.Verts.AsSpan()));
						w.Write(MemoryMarshal.AsBytes(mesh.Idx.AsSpan()));
					}));
				}
				_sentMeshes[mesh.Id] = now;
			}
			int hc = h.ToHashCode();
			if (!_instSent || hc != _instHash)
			{
				_instSent = true;
				_instHash = hc;
				_later.Enqueue(Message(5, w =>
				{
					w.Write(meshes.Count);
					foreach ((Mirror.CpuMesh mesh, uint rgba, int style, Matrix4x4 world) in meshes)
					{
						w.Write(Slot(mesh.Id));
						w.Write(rgba);
						w.Write(style);
						w.Write(0);
						Write(w, world);
					}
				}));
				foreach (int old in _sentMeshes.Where(s => s.Value < now - 5000).Select(s => s.Key).ToList())
				{
					_sentMeshes.Remove(old);
					int id = Slot(old);
					_meshSlots.Remove(old);
					_freeMeshes.Push(id);
					_later.Enqueue(Message(4, w => w.Write(id)));
				}
			}
			LiveMeshes = meshes.Count;
		}
		if (_lineVersion != Mirror.LineVersion)
		{
			_lineVersion = Mirror.LineVersion;
			LiveLines = Mirror.Lines.Count;
			_later.Enqueue(Message(6, w =>
			{
				w.Write(Mirror.Lines.Count);
				foreach (ScenePrimitive l in Mirror.Lines)
				{
					w.Write(l.A.X); w.Write(l.A.Y); w.Write(l.A.Z);
					w.Write(l.B.X); w.Write(l.B.Y); w.Write(l.B.Z);
					w.Write(l.Rgba);
					w.Write(l.Width);
				}
			}));
		}
		if (_later.Count == 0 || _live == null)
		{
			return;
		}
		int at = LiveHead;
		while (_later.Count > 0 && at + _later.Peek().Length < LiveSize)
		{
			byte[] b = _later.Dequeue();
			_live.WriteArray(at, b, 0, b.Length);
			at += b.Length;
		}
		if (at == LiveHead)
		{
			Log.Warn($"Game view: a message of {_later.Dequeue().Length >> 20} MB is too big, left out.");
			return;
		}
		_live.Write(8, (uint)(at - LiveHead));
		System.Threading.Thread.MemoryBarrier();
		_live.Write(0, _live.ReadUInt32(0) + 1);
	}

	private readonly Dictionary<int, int> _meshSlots = new Dictionary<int, int>();
	private readonly Stack<int> _freeMeshes = new Stack<int>();
	private int _nextMesh;

	private int Slot(int id)
	{
		if (!_meshSlots.TryGetValue(id, out int s))
		{
			_meshSlots[id] = s = _freeMeshes.Count > 0 ? _freeMeshes.Pop() : _nextMesh++;
		}
		return s;
	}

	/// <summary>A level mesh with moved vertices / deleted faces: the pieces that draw it take the new data. True = found.</summary>
	internal bool Edit(MapItem it, MeshData m, IReadOnlyList<Vector3> verts, IReadOnlyList<int> idx)
	{
		if (_draws == null || _counts == null || it.PlacementOffset <= 0 || idx.Count < 3 || !_draws.TryGetValue((Path.GetFileNameWithoutExtension(it.Source), (uint)it.PlacementOffset), out List<int>? list))
		{
			return false;
		}
		bool any = false;
		foreach (int i in list)
		{
			if (_counts[i] != (m.Vertices.Count, m.Indices.Count))
			{
				continue;
			}
			Vector3 lo = new Vector3(float.MaxValue), hi = new Vector3(float.MinValue);
			foreach (Vector3 v in verts)
			{
				Vector3 q = Vector3.Transform(v, _base![i]);
				lo = Vector3.Min(lo, q);
				hi = Vector3.Max(hi, q);
			}
			int draw = i;
			Vector3 c = (lo + hi) * 0.5f;
			float r = (hi - lo).Length() * 0.5f;
			_later.Enqueue(Message(7, w =>
			{
				w.Write(draw);
				w.Write(verts.Count);
				w.Write(idx.Count);
				w.Write(c.X); w.Write(c.Y); w.Write(c.Z); w.Write(r);
				foreach (Vector3 v in verts)
				{
					w.Write(v.X); w.Write(v.Y); w.Write(v.Z);
				}
				foreach (int x in idx)
				{
					w.Write((ushort)x);
				}
			}));
			any = true;
			Edited++;
		}
		return any;
	}
}
